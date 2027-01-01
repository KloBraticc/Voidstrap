using Message = Voidstrap.Models.VoidstrapRPC.Message;

namespace Voidstrap.Integrations;

public sealed partial class WindowController : IDisposable
{
    private const string RobloxTitle = "Roblox";
    private const int MinWidth = 200;
    private const int MinHeight = 150;
    private const byte MinAlpha = 26;
    private const int MaxTitleLength = 256;

    private static readonly TimeSpan RetryDelay = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan CloseWait = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan AnnouncedReadTime = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan ActiveReadTime = TimeSpan.FromSeconds(5);

    private readonly ActivityWatcher _activityWatcher;
    private readonly int _processId;
    private readonly Func<IntPtr> _findWindow;
    private readonly Action<IntPtr, string?> _setTitle;
    private readonly object _gate = new();
    private readonly AutoResetEvent _signal = new(false);
    private readonly HashSet<string> _reportedCommands = [];
    private readonly Thread _worker;
    private Request _wanted;
    private long _universeId;
    private bool _markersStale;
    private bool _disposed;

    private record struct Request
    {
        public double? X;
        public double? Y;
        public double? Width;
        public double? Height;
        public double? ScaleWidth;
        public double? ScaleHeight;
        public bool Borderless;
        public string? Title;
        public double? Transparency;
        public uint? Color;
        public bool? UseAlpha;

        public readonly bool HasBounds => X.HasValue || Y.HasValue || Width.HasValue || Height.HasValue;

        public readonly bool ColorKey => UseAlpha == false || (UseAlpha == null && Color.HasValue);

        public readonly bool Solid => Transparency is double value ? value >= 1 : !ColorKey;

        public void ClearBounds()
        {
            X = Y = Width = Height = null;
        }

        public void ClearTransparency()
        {
            Transparency = null;
            Color = null;
            UseAlpha = null;
        }
    }

    public WindowController(ActivityWatcher activityWatcher, int processId, Func<IntPtr> findWindow, Action<IntPtr, string?> setTitle)
    {
        _activityWatcher = activityWatcher;
        _processId = processId;
        _findWindow = findWindow;
        _setTitle = setTitle;
        _activityWatcher.OnRPCMessage += OnRpcMessage;
        _activityWatcher.OnGameJoin += OnGameJoin;
        _activityWatcher.OnGameLeave += OnGameLeave;
        _worker = new Thread(Run) { IsBackground = true, Name = "WindowController", Priority = ThreadPriority.AboveNormal };
        ApplySettings();
        _worker.Start();
    }

    internal static bool Handles(string? command)
    {
        return command
            is "StartWindow"
                or "StopWindow"
                or "SetWindow"
                or "ResetWindow"
                or "SetWindowBorderless"
                or "SetWindowTitle"
                or "SetWindowTransparency"
                or "RequestWindowPermission";
    }

    public void ApplySettings()
    {
        AppSettings prop = App.Settings.Prop;
        lock (_gate)
        {
            if (_disposed)
                return;
            if (!prop.WindowControlEnabled)
                _wanted = default;
            if (!prop.WindowControlMove)
            {
                _wanted.ClearBounds();
                _wanted.Borderless = false;
            }
            if (!prop.WindowControlTitle)
                _wanted.Title = null;
            if (!prop.WindowControlTransparency)
                _wanted.ClearTransparency();
            _activityWatcher.ExpectsGameMessages = prop.WindowControlEnabled;
            _reportedCommands.Clear();
            _markersStale = true;
            _signal.Set();
        }
    }

    private void OnGameJoin(object? sender, EventArgs e) => StartGame(_activityWatcher.Data.UniverseId);

    private void OnGameLeave(object? sender, EventArgs e) => StartGame(0);

    private void StartGame(long universeId)
    {
        lock (_gate)
        {
            if (_disposed)
                return;
            _universeId = universeId;
            _wanted = default;
            _reportedCommands.Clear();
            _markersStale = true;
            _signal.Set();
        }
    }

    private void OnRpcMessage(object? sender, Message message)
    {
        const string LOG_IDENT = "WindowController::OnRpcMessage";
        if (!Handles(message.Command))
            return;
        AppSettings prop = App.Settings.Prop;
        bool allowed =
            prop.WindowControlEnabled
            && message.Command switch
            {
                "SetWindow" or "ResetWindow" or "SetWindowBorderless" => prop.WindowControlMove,
                "SetWindowTitle" => prop.WindowControlTitle,
                "SetWindowTransparency" => prop.WindowControlTransparency,
                _ => true,
            };
        lock (_gate)
        {
            if (_disposed)
                return;
            if (_reportedCommands.Add(message.Command))
                App.Logger.WriteLine(LOG_IDENT, "The game sent " + message.Command + (allowed ? string.Empty : ", ignored because it is turned off"));
            if (!allowed)
                return;
            switch (message.Command)
            {
                case "StopWindow":
                    _wanted = default;
                    break;
                case "ResetWindow":
                    _wanted.ClearBounds();
                    break;
                case "SetWindow":
                    MergeWindow(Read<WindowMessage>(message));
                    break;
                case "SetWindowBorderless":
                    _wanted.Borderless = message.Data.ValueKind == JsonValueKind.True;
                    break;
                case "SetWindowTitle":
                    _wanted.Title = message.Data.ValueKind == JsonValueKind.String ? CleanTitle(message.Data.GetString()) : null;
                    break;
                case "SetWindowTransparency":
                    MergeTransparency(Read<WindowTransparencyMessage>(message));
                    break;
                case "RequestWindowPermission":
                    _markersStale = true;
                    break;
            }
            _activityWatcher.ReadFasterFor(message.Command == "StartWindow" ? AnnouncedReadTime : ActiveReadTime);
            _signal.Set();
        }
    }

    private void MergeWindow(WindowMessage? data)
    {
        if (data == null)
            return;
        if (data.Reset == true)
        {
            _wanted.ClearBounds();
            return;
        }
        if (data.ScaleWidth > 0)
            _wanted.ScaleWidth = data.ScaleWidth;
        if (data.ScaleHeight > 0)
            _wanted.ScaleHeight = data.ScaleHeight;
        _wanted.X = data.X ?? _wanted.X;
        _wanted.Y = data.Y ?? _wanted.Y;
        _wanted.Width = data.Width ?? _wanted.Width;
        _wanted.Height = data.Height ?? _wanted.Height;
    }

    private void MergeTransparency(WindowTransparencyMessage? data)
    {
        if (data == null)
            return;
        _wanted.Transparency = data.Transparency ?? _wanted.Transparency;
        _wanted.Color = ParseColor(data.Color) ?? _wanted.Color;
        _wanted.UseAlpha = data.UseAlpha ?? _wanted.UseAlpha;
    }

    private static T? Read<T>(Message message)
        where T : class
    {
        try
        {
            return message.Data.ValueKind == JsonValueKind.Object ? message.Data.Deserialize<T>() : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static uint? ParseColor(string? text)
    {
        if (text == null)
            return null;
        ReadOnlySpan<char> digits = text.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? text.AsSpan(2) : text;
        return uint.TryParse(digits, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint color) ? color & 0x00FFFFFF : null;
    }

    private static string? CleanTitle(string? title)
    {
        if (title == null)
            return null;
        title = string.Concat(title.Select(static c => char.IsControl(c) ? ' ' : c)).Trim();
        if (title.Length > MaxTitleLength)
            title = title[..(char.IsHighSurrogate(title[MaxTitleLength - 1]) ? MaxTitleLength - 1 : MaxTitleLength)];
        return title.Length == 0 || title == RobloxTitle ? null : title;
    }

    private void Run()
    {
        const string LOG_IDENT = "WindowController::Run";
        WindowControlMarkers markers = new(_processId);
        bool settled = true;
        bool closing = false;
        while (!closing)
        {
            _signal.WaitOne(settled ? Timeout.InfiniteTimeSpan : RetryDelay);
            Request wanted;
            long universeId;
            bool markersStale;
            lock (_gate)
            {
                wanted = _wanted;
                universeId = _universeId;
                markersStale = _markersStale;
                _markersStale = false;
                closing = _disposed;
            }
            try
            {
                if (markersStale)
                    UpdateMarkers(markers, universeId, closing);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                App.Logger.WriteWarning(LOG_IDENT, "The window control permission files could not be updated: " + ex.Message);
            }
            try
            {
                settled = Apply(wanted);
            }
            catch (Exception ex)
            {
                settled = true;
                App.Logger.WriteException(LOG_IDENT, ex);
            }
        }
    }

    private static void UpdateMarkers(WindowControlMarkers markers, long universeId, bool closing)
    {
        AppSettings prop = App.Settings.Prop;
        if (closing || !prop.WindowControlEnabled)
            markers.Remove();
        else
            markers.Publish(universeId, prop.WindowControlMove, prop.WindowControlTitle, prop.WindowControlTransparency);
    }

    public void Dispose()
    {
        const string LOG_IDENT = "WindowController::Dispose";
        lock (_gate)
        {
            if (_disposed)
                return;
            _disposed = true;
            _wanted = default;
            _markersStale = true;
            _activityWatcher.OnRPCMessage -= OnRpcMessage;
            _activityWatcher.OnGameJoin -= OnGameJoin;
            _activityWatcher.OnGameLeave -= OnGameLeave;
            _activityWatcher.ExpectsGameMessages = false;
            _signal.Set();
        }
        if (_worker.Join(CloseWait))
            _signal.Dispose();
        else
            App.Logger.WriteWarning(LOG_IDENT, "Roblox is not responding, the window is restored once it answers");
        GC.SuppressFinalize(this);
    }
}
