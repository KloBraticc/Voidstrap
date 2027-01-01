using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Windows;

namespace Voidstrap;

public sealed class Logger : IDisposable
{
    private const int MaxHistoryEntries = 500;

    private const int MaxPendingEntries = 10000;

    private const int MaxEntryCharacters = 32768;

    private const int MaxLogFiles = 10;

    private const int WriterBufferSize = 4096;

    private const int MaxIdleBufferCharacters = 65536;

    private const string ContinuationIndent = "    ";

    private static readonly TimeSpan FlushTimeout = TimeSpan.FromSeconds(2);

    private static readonly bool EchoToStandardError = Environment.GetEnvironmentVariable("VOIDSTRAP_STDERR_LOG") == "1";

    private readonly record struct Entry(
        DateTime Time,
        LogSeverity Severity,
        int ThreadId,
        string Identifier,
        string Message,
        string SourceFile,
        int SourceLine
    );

    private readonly Lock _entriesLock = new();

    private readonly Queue<Entry> _history = new(MaxHistoryEntries);

    private readonly StringBuilder _buffer = new();

    private List<Entry> _pending = new();

    private List<Entry> _writing = new();

    private int _skippedEntries;

    private int _writingThreadId;

    private StreamWriter? _writer;

    private bool _disposed;

    public bool Initialized => _writer != null;

    public bool NoWriteMode { get; private set; }

    public string? FileLocation { get; private set; }

    public string AsDocument => string.Join('\n', GetHistory());

    public void Initialize(bool useTempDir = false)
    {
        const string LOG_IDENT = "Logger::Initialize";

        if (Initialized || _disposed)
        {
            WriteLine(LOG_IDENT, "Logger is already initialized");
            return;
        }

        string directory = useTempDir || string.IsNullOrWhiteSpace(Paths.Logs) ? Paths.TempLogs : Paths.Logs;
        string started = DateTime.UtcNow.ToString("yyyyMMdd'T'HHmmssfff'Z'", CultureInfo.InvariantCulture);
        string path = Path.Combine(directory, $"Voidstrap_{started}_{Environment.ProcessId}.log");
        try
        {
            Directory.CreateDirectory(directory);
            FileStream stream = new(path, FileMode.Create, FileAccess.Write, FileShare.Read, bufferSize: 0);
            lock (_entriesLock)
            {
                _writer = new StreamWriter(stream, bufferSize: WriterBufferSize);
                _pending.AddRange(_history);
                FileLocation = path;
                NoWriteMode = false;
            }
            WriteLine(LOG_IDENT, "Logger initialized at " + path);
            Task.Run(() => CleanupOldLogs(directory, path));
        }
        catch (UnauthorizedAccessException)
        {
            if (NoWriteMode)
                return;
            WriteWarning(LOG_IDENT, "No write access to " + directory);
            Frontend.ShowMessageBox(string.Format(Strings.Logger_NoWriteMode, directory), MessageBoxImage.Exclamation);
            NoWriteMode = true;
        }
        catch (Exception ex)
        {
            WriteWarning(LOG_IDENT, "Failed to initialize at " + directory + ": " + ex.Message);
        }
    }

    public void Write(
        LogSeverity severity,
        string identifier,
        string message,
        [CallerFilePath] string sourceFile = "",
        [CallerLineNumber] int sourceLine = 0
    ) => AddEntry(severity, identifier, message, sourceFile, sourceLine);

    public void WriteLine(
        string identifier,
        string message,
        [CallerFilePath] string sourceFile = "",
        [CallerLineNumber] int sourceLine = 0
    ) => AddEntry(LogSeverity.Info, identifier, message, sourceFile, sourceLine);

    public void WriteWarning(
        string identifier,
        string message,
        [CallerFilePath] string sourceFile = "",
        [CallerLineNumber] int sourceLine = 0
    ) => AddEntry(LogSeverity.Warning, identifier, message, sourceFile, sourceLine);

    public void WriteException(
        string identifier,
        Exception ex,
        [CallerFilePath] string sourceFile = "",
        [CallerLineNumber] int sourceLine = 0
    )
    {
        AddEntry(LogSeverity.Error, identifier, Describe(ex), sourceFile, sourceLine);
        AppNotifications.RecordError(identifier, ex);
    }

    public void WriteException(
        string identifier,
        string message,
        Exception ex,
        [CallerFilePath] string sourceFile = "",
        [CallerLineNumber] int sourceLine = 0
    )
    {
        AddEntry(LogSeverity.Error, identifier, message + ": " + Describe(ex), sourceFile, sourceLine);
        AppNotifications.RecordError(identifier, ex);
    }

    public IReadOnlyList<string> GetHistory(LogSeverity minimum = LogSeverity.Info)
    {
        Entry[] entries;
        lock (_entriesLock)
            entries = _history.ToArray();

        List<string> lines = new(entries.Length);
        StringBuilder builder = new();
        foreach (Entry entry in entries)
        {
            if (entry.Severity < minimum)
                continue;
            AppendEntry(builder.Clear(), entry);
            lines.Add(builder.ToString());
        }
        return lines;
    }

    public void Flush()
    {
        try
        {
            AppNotifications.Flush();
        }
        catch { }
        WaitUntilWritten();
    }

    public void Dispose()
    {
        lock (_entriesLock)
            _disposed = true;
        if (WaitUntilWritten())
            CloseFile();
    }

    private void AddEntry(LogSeverity severity, string identifier, string message, string sourceFile, int sourceLine)
    {
        int threadId = Environment.CurrentManagedThreadId;
        Entry entry;
        bool writesNow;
        lock (_entriesLock)
        {
            if (_disposed)
                return;
            entry = new Entry(DateTime.UtcNow, severity, threadId, identifier, message, sourceFile, sourceLine);
            if (_history.Count == MaxHistoryEntries)
                _history.Dequeue();
            _history.Enqueue(entry);
            writesNow = _writer != null && QueueEntry(entry);
        }
        if (writesNow)
            WritePending();
        if (EchoToStandardError)
            Echo(entry);
    }

    private bool QueueEntry(in Entry entry)
    {
        if (_pending.Count < MaxPendingEntries)
            _pending.Add(entry);
        else
            _skippedEntries++;
        if (_writingThreadId != 0)
            return false;
        _writingThreadId = entry.ThreadId;
        return true;
    }

    private void WritePending()
    {
        try
        {
            while (TakePending(out StreamWriter? writer, out int skipped))
                WriteBatch(writer, skipped);
        }
        catch (Exception ex)
        {
            CloseFile();
            NoWriteMode = true;
            Volatile.Write(ref _writingThreadId, 0);
            WriteWarning("Logger::WritePending", "The log file can no longer be written: " + ex.Message);
        }
    }

    private bool TakePending([NotNullWhen(true)] out StreamWriter? writer, out int skipped)
    {
        lock (_entriesLock)
        {
            writer = _writer;
            skipped = _skippedEntries;
            if (writer == null || _pending.Count == 0)
            {
                _writingThreadId = 0;
                return false;
            }
            _skippedEntries = 0;
            (_pending, _writing) = (_writing, _pending);
            return true;
        }
    }

    private void WriteBatch(StreamWriter writer, int skipped)
    {
        try
        {
            foreach (Entry entry in _writing)
            {
                AppendEntry(_buffer, entry);
                _buffer.AppendLine();
            }
            if (skipped > 0)
                _buffer.Append(skipped).AppendLine(" log lines are missing here, they came in faster than they could be saved");
            writer.Write(_buffer);
            writer.Flush();
        }
        finally
        {
            _writing.Clear();
            if (_writing.Capacity > MaxHistoryEntries)
                _writing.Capacity = 0;
            _buffer.Clear();
            if (_buffer.Capacity > MaxIdleBufferCharacters)
                _buffer.Capacity = MaxIdleBufferCharacters;
        }
    }

    private bool WaitUntilWritten()
    {
        int threadId = Environment.CurrentManagedThreadId;
        return SpinWait.SpinUntil(
            () =>
            {
                int writingThreadId = Volatile.Read(ref _writingThreadId);
                return writingThreadId == 0 || writingThreadId == threadId;
            },
            FlushTimeout
        );
    }

    private void CloseFile()
    {
        StreamWriter? writer;
        lock (_entriesLock)
        {
            writer = _writer;
            _writer = null;
            _pending.Clear();
        }
        try
        {
            writer?.Dispose();
        }
        catch { }
    }

    private static string Describe(Exception ex) => $"(0x{ex.HResult:X8}) {ex}";

    private static void AppendEntry(StringBuilder builder, in Entry entry)
    {
        string severity = entry.Severity switch
        {
            LogSeverity.Error => "ERROR",
            LogSeverity.Warning => "WARN ",
            _ => "INFO ",
        };
        builder.Append(
            CultureInfo.InvariantCulture,
            $"{entry.Time:yyyy-MM-dd'T'HH:mm:ss.fff'Z'} {severity} {entry.ThreadId,3} [{entry.Identifier}] "
        );

        ReadOnlySpan<char> message = HideUserProfile(entry.Message).AsSpan().TrimEnd();
        int omitted = Math.Max(0, message.Length - MaxEntryCharacters);
        bool firstLine = true;
        foreach (ReadOnlySpan<char> line in message[..^omitted].EnumerateLines())
        {
            if (!firstLine)
                builder.AppendLine().Append(ContinuationIndent);
            builder.Append(line);
            if (firstLine)
                builder.Append(" (").Append(FileName(entry.SourceFile)).Append(':').Append(entry.SourceLine).Append(')');
            firstLine = false;
        }
        if (omitted > 0)
            builder.AppendLine().Append(ContinuationIndent).Append(omitted).Append(" more characters were left out");
    }

    private static ReadOnlySpan<char> FileName(string path) => path.AsSpan(path.AsSpan().LastIndexOfAny('/', '\\') + 1);

    private static string HideUserProfile(string message)
    {
        if (string.IsNullOrEmpty(message) || string.IsNullOrEmpty(Paths.UserProfile))
            return message;
        return OperatingSystem.IsWindows()
            ? message.Replace(Paths.UserProfile, "%UserProfile%", StringComparison.OrdinalIgnoreCase)
            : message.Replace(Paths.UserProfile, "~", StringComparison.Ordinal);
    }

    private static void Echo(in Entry entry)
    {
        StringBuilder builder = new();
        AppendEntry(builder, entry);
        try
        {
            Console.Error.WriteLine(builder);
            Console.Error.Flush();
        }
        catch (IOException) { }
    }

    private void CleanupOldLogs(string directory, string currentLog)
    {
        const string LOG_IDENT = "Logger::CleanupOldLogs";

        FileInfo[] files;
        try
        {
            files = new DirectoryInfo(directory).GetFiles("Voidstrap_*.log");
            Array.Sort(files, static (a, b) => b.LastWriteTimeUtc.CompareTo(a.LastWriteTimeUtc));
        }
        catch (Exception ex)
        {
            WriteWarning(LOG_IDENT, "Could not read the log folder: " + ex.Message);
            return;
        }

        int removed = 0;
        int locked = 0;
        foreach (FileInfo file in files.Skip(MaxLogFiles))
        {
            if (string.Equals(file.FullName, currentLog, StringComparison.OrdinalIgnoreCase))
                continue;
            try
            {
                file.Delete();
                removed++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                locked++;
            }
        }
        if (removed > 0 || locked > 0)
            WriteLine(LOG_IDENT, $"Kept the newest {MaxLogFiles} logs, removed {removed}, still in use {locked}");
    }
}
