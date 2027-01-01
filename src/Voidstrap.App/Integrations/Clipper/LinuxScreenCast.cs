#if CROSSPLAT
using System.Collections;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Tmds.DBus;
#endif

namespace Voidstrap.Integrations.Clipper;

internal sealed record LinuxScreenCastStream(int Descriptor, uint Node, int Width, int Height);

internal static partial class LinuxScreenCast
{
#if !CROSSPLAT
    public static Task<LinuxScreenCastStream?> OpenAsync(CancellationToken token) => Task.FromResult<LinuxScreenCastStream?>(null);

    public static void Close() { }
#else
    private const string PortalService = "org.freedesktop.portal.Desktop";

    private const int SetDescriptorFlags = 2;

    private static readonly ObjectPath PortalPath = new("/org/freedesktop/portal/desktop");

    private static Connection? _connection;

    private static ObjectPath _session;

    private static LinuxScreenCastStream? _stream;

    private static CloseSafeHandle? _remote;

    private static string TokenPath => Path.Combine(Paths.Config, "ScreenCastToken");

    public static async Task<LinuxScreenCastStream?> OpenAsync(CancellationToken token)
    {
        const string LOG_IDENT = "LinuxScreenCast::OpenAsync";
        try
        {
            _stream ??= await ShareAsync(token).ConfigureAwait(false);
            if (_stream != null)
                return _stream with { Descriptor = await OpenRemoteAsync().ConfigureAwait(false) };
        }
        catch (OperationCanceledException)
        {
            Close();
            throw;
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning(LOG_IDENT, "The screen could not be shared: " + ex.GetBaseException().Message);
        }
        Close();
        return null;
    }

    public static void Close()
    {
        _stream = null;
        _remote?.Dispose();
        _remote = null;
        _connection?.Dispose();
        _connection = null;
    }

    private static async Task<int> OpenRemoteAsync()
    {
        if (Utility.Platform.IsFreeBSD)
            return -1;
        _remote?.Dispose();
        _remote = await _connection!
            .CreateProxy<IScreenCastPortal>(PortalService, PortalPath)
            .OpenPipeWireRemoteAsync(_session, new Dictionary<string, object>())
            .ConfigureAwait(false);
        int descriptor = (int)_remote.DangerousGetHandle();
        return fcntl(descriptor, SetDescriptorFlags, 0) == 0
            ? descriptor
            : throw new IOException("The stream could not be passed to the recorder");
    }

    private static async Task<LinuxScreenCastStream?> ShareAsync(CancellationToken token)
    {
        const string LOG_IDENT = "LinuxScreenCast::ShareAsync";
        Close();
        Connection connection = LinuxSessionBus.Open(LinuxSessionBus.RequireAddress());
        _connection = connection;
        ConnectionInfo info = await connection.ConnectAsync().ConfigureAwait(false);
        string sender = info.LocalName.TrimStart(':').Replace('.', '_');
        IScreenCastPortal portal = connection.CreateProxy<IScreenCastPortal>(PortalService, PortalPath);
        uint version = await portal.GetAsync<uint>("version").ConfigureAwait(false);
        uint cursorModes = await portal.GetAsync<uint>("AvailableCursorModes").ConfigureAwait(false);
        uint sourceTypes = await portal.GetAsync<uint>("AvailableSourceTypes").ConfigureAwait(false);

        Dictionary<string, object> create = new() { ["session_handle_token"] = NewToken() };
        IDictionary<string, object>? created = await RequestAsync(sender, create, portal.CreateSessionAsync, token).ConfigureAwait(false);
        if (created == null || !created.TryGetValue("session_handle", out object? handle) || handle is not string session)
        {
            App.Logger.WriteWarning(LOG_IDENT, "The desktop did not open a screen sharing session");
            return null;
        }
        _session = new ObjectPath(session);

        Dictionary<string, object> select = new() { ["types"] = sourceTypes & 3u, ["multiple"] = false };
        if ((cursorModes & 1) != 0)
            select["cursor_mode"] = 1u;
        if (version >= 4)
        {
            select["persist_mode"] = 2u;
            string restore = ReadToken();
            if (restore.Length > 0)
                select["restore_token"] = restore;
        }
        IDictionary<string, object>? started = await RequestAsync(
                sender,
                select,
                options => portal.SelectSourcesAsync(_session, options),
                token
            )
            .ConfigureAwait(false);
        if (started != null)
        {
            Dictionary<string, object> start = [];
            started = await RequestAsync(sender, start, options => portal.StartAsync(_session, string.Empty, options), token)
                .ConfigureAwait(false);
        }
        if (started == null || ReadStream(started) is not { } stream)
        {
            App.Logger.WriteWarning(LOG_IDENT, "Sharing the screen was not allowed");
            WriteToken(string.Empty);
            return null;
        }
        if (started.TryGetValue("restore_token", out object? next) && next is string restoreToken)
            WriteToken(restoreToken);
        App.Logger.WriteLine(LOG_IDENT, $"The desktop shares {stream.Width}x{stream.Height}");
        return stream;
    }

    private static LinuxScreenCastStream? ReadStream(IDictionary<string, object> results)
    {
        if (!results.TryGetValue("streams", out object? streams) || streams is not IEnumerable list)
            return null;
        foreach (object? entry in list)
        {
            if (entry is not ITuple { Length: 2 } stream || stream[0] is not uint node)
                continue;
            (int Width, int Height) shape = (1920, 1080);
            if (
                stream[1] is IDictionary<string, object> properties
                && properties.TryGetValue("size", out object? size)
                && size is ITuple { Length: 2 } pair
                && pair[0] is int width and > 0
                && pair[1] is int height and > 0
            )
                shape = (width, height);
            return new LinuxScreenCastStream(-1, node, shape.Width, shape.Height);
        }
        return null;
    }

    private static async Task<IDictionary<string, object>?> RequestAsync(
        string sender,
        IDictionary<string, object> options,
        Func<IDictionary<string, object>, Task<ObjectPath>> call,
        CancellationToken token
    )
    {
        string name = NewToken();
        options["handle_token"] = name;
        ObjectPath expected = new("/org/freedesktop/portal/desktop/request/" + sender + "/" + name);
        TaskCompletionSource<(uint Response, IDictionary<string, object> Results)> answer = new(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        IDisposable watch = await WatchAsync(expected).ConfigureAwait(false);
        try
        {
            ObjectPath handle = await call(options).ConfigureAwait(false);
            if (handle != expected)
            {
                watch.Dispose();
                watch = await WatchAsync(handle).ConfigureAwait(false);
            }
            (uint response, IDictionary<string, object> results) = await answer
                .Task.WaitAsync(TimeSpan.FromMinutes(3), token)
                .ConfigureAwait(false);
            return response == 0 ? results : null;
        }
        finally
        {
            watch.Dispose();
        }

        Task<IDisposable> WatchAsync(ObjectPath path) =>
            _connection!
                .CreateProxy<Voidstrap.UI.IPortalRequest>(PortalService, path)
                .WatchResponseAsync(value => answer.TrySetResult(value), error => answer.TrySetException(error));
    }

    private static string NewToken() => "voidstrap" + Guid.NewGuid().ToString("N");

    private static string ReadToken()
    {
        try
        {
            return File.Exists(TokenPath) ? File.ReadAllText(TokenPath).Trim() : string.Empty;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return string.Empty;
        }
    }

    private static void WriteToken(string value)
    {
        const string LOG_IDENT = "LinuxScreenCast::WriteToken";
        try
        {
            Directory.CreateDirectory(Paths.Config);
            File.WriteAllText(TokenPath, value);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            App.Logger.WriteWarning(LOG_IDENT, "The screen sharing choice could not be saved: " + ex.Message);
        }
    }

    [LibraryImport("libc", SetLastError = true)]
    private static partial int fcntl(int descriptor, int command, int flags);
#endif
}

#if CROSSPLAT
[DBusInterface("org.freedesktop.portal.ScreenCast")]
public interface IScreenCastPortal : IDBusObject
{
    Task<ObjectPath> CreateSessionAsync(IDictionary<string, object> options);

    Task<ObjectPath> SelectSourcesAsync(ObjectPath session, IDictionary<string, object> options);

    Task<ObjectPath> StartAsync(ObjectPath session, string parentWindow, IDictionary<string, object> options);

    Task<CloseSafeHandle> OpenPipeWireRemoteAsync(ObjectPath session, IDictionary<string, object> options);

    Task<T> GetAsync<T>(string prop);
}
#endif
