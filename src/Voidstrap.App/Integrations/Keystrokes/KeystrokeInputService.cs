using Voidstrap.Integrations.Overlays;

namespace Voidstrap.Integrations.Keystrokes;

internal static partial class KeystrokeInputService
{
    private static readonly Lock SyncGate = new();
    private static readonly Dictionary<string, HashSet<int>> HeldCodes = new(StringComparer.OrdinalIgnoreCase);
    private static CancellationTokenSource? _session;
    private static Thread? _thread;
    private static IDisposable? _trackerLease;
    private static long _mouseDx;
    private static long _mouseDy;

    public static event Action<string, bool>? KeyChanged;

    public static bool IsDown(string name)
    {
        lock (SyncGate)
            return HeldCodes.ContainsKey(name);
    }

    public static (double Dx, double Dy) TakeMouseMotion() =>
        (Interlocked.Exchange(ref _mouseDx, 0), Interlocked.Exchange(ref _mouseDy, 0));

    public static void Start()
    {
        lock (SyncGate)
        {
            if (_session != null)
                return;

            CancellationTokenSource session = new();
            Thread? previous = _thread;
            Thread thread = new(() => RunSession(previous, session)) { Name = "KeystrokeInput", IsBackground = true };
            if (OperatingSystem.IsWindows())
                thread.SetApartmentState(ApartmentState.STA);
            _session = session;
            _thread = thread;
            _trackerLease = RobloxWindowTracker.Acquire();
            RobloxWindowTracker.Changed += OnRobloxWindowChanged;
            thread.Start();
        }
    }

    public static void Stop()
    {
        lock (SyncGate)
        {
            if (_session is not { } session)
                return;

            _session = null;
            RobloxWindowTracker.Changed -= OnRobloxWindowChanged;
            _trackerLease?.Dispose();
            _trackerLease = null;
            session.Cancel();
            ReleaseAll();
            TakeMouseMotion();
        }
    }

    private static void RunSession(Thread? previous, CancellationTokenSource session)
    {
        const string LOG_IDENT = "KeystrokeInputService::RunSession";

        try
        {
            previous?.Join();
            if (Voidstrap.Utility.Platform.IsWindows)
                RunWindowsInput(session.Token);
            else if (Voidstrap.Utility.Platform.UsesLinuxHost)
                RunLinuxInput(session.Token);
            else if (Voidstrap.Utility.Platform.IsMacOS)
                RunMacInput(session.Token);
        }
        catch (Exception ex)
        {
            App.Logger.WriteException(LOG_IDENT, ex);
        }
        finally
        {
            ReleaseAll();
            lock (SyncGate)
                session.Dispose();
        }
    }

    private static void OnRobloxWindowChanged(object? sender, RobloxWindowRect rect)
    {
        if (!HasGameFocus())
            ReleaseAll();
    }

    private static bool HasGameFocus()
    {
        if (Voidstrap.Utility.Platform.IsWindows)
            return RobloxWindowTracker.IsRobloxForeground();
        if (LinuxGameOverlay.Active)
            return true;
        RobloxWindowRect rect = RobloxWindowTracker.Current;
        return rect.Valid ? rect.Foreground : OverlayHub.InGame;
    }

    private static void AddMouseMotion(int dx, int dy)
    {
        if ((dx == 0 && dy == 0) || !HasGameFocus())
            return;
        Interlocked.Add(ref _mouseDx, dx);
        Interlocked.Add(ref _mouseDy, dy);
    }

    private static void Report(int code, string? name, bool isDown, CancellationToken session)
    {
        if (isDown && !HasGameFocus())
            return;

        name ??= "#" + code.ToString(CultureInfo.InvariantCulture);
        lock (SyncGate)
        {
            if (session.IsCancellationRequested)
                return;
            HeldCodes.TryGetValue(name, out HashSet<int>? codes);
            if (!isDown)
            {
                if (codes == null || !codes.Remove(code) || codes.Count > 0)
                    return;
                HeldCodes.Remove(name);
                Raise(name, false);
                return;
            }
            if (codes != null)
            {
                codes.Add(code);
                return;
            }
            HeldCodes[name] = [code];
            Raise(name, true);
        }
        KeystrokeAudioService.PlayPress(name);
    }

    private static void ReleaseAll() => ReleaseWhere(static _ => true);

    private static void ReleaseWhere(Func<int, bool> released)
    {
        lock (SyncGate)
        {
            foreach ((string name, HashSet<int> codes) in HeldCodes.ToArray())
            {
                codes.RemoveWhere(code => released(code));
                if (codes.Count > 0)
                    continue;
                HeldCodes.Remove(name);
                Raise(name, false);
            }
        }
    }

    private static void Raise(string name, bool isDown)
    {
        const string LOG_IDENT = "KeystrokeInputService::Raise";

        try
        {
            KeyChanged?.Invoke(name, isDown);
        }
        catch (Exception ex)
        {
            App.Logger.WriteException(LOG_IDENT, ex);
        }
    }
}
