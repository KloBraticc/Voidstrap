using System.Windows;
using System.Windows.Threading;
using DiscordRPC;
using DiscordRPC.Logging;
using DiscordRPC.Message;
using Voidstrap.UI;

namespace Voidstrap.Integrations;

internal static class VoidstrapDiscordStatus
{
    private const string ApplicationId = "1459679943498661910";

    private const string LogIdent = "DiscordRPC";

    private const string DiscordInvite = "https://discord.gg/bzdbHHytFR";

    private static readonly TimeSpan SettleDelay = TimeSpan.FromSeconds(1);

    private static readonly DateTime SessionStart = DateTime.UtcNow;

    private static Dispatcher? _dispatcher;

    private static CancellationTokenSource? _lifetime;

    private static bool _installed;

    private static bool _started;

    private static bool _enabled;

    private static DiscordRpcClient? _client;

    private static object? _confirmedClient;

    private static bool _ready;

    private static DateTime _retryAtUtc;

    private static bool _failureLogged;

    private static bool _clearedLogged;

    private static DateTime _lastUpdate = DateTime.MinValue;

    private static bool _suppressed;

    private static string? _shownKey;

    private static string? _pendingKey;

    private static DispatcherTimer? _settleTimer;

    private static DateTime _lastRobloxCheck = DateTime.MinValue;

    private static volatile bool _robloxRunning;

    private static int _robloxCheckRunning;

    public static void Install()
    {
        if (_installed)
            return;
        _installed = true;
        WindowActivity.Changed += WindowActivity_Changed;
    }

    private static void WindowActivity_Changed(object? sender, EventArgs e)
    {
        if (!_started)
        {
            if (sender is not Window window)
                return;
            Start(window);
            return;
        }
        Refresh(true);
    }

    private static void Start(Window window)
    {
        Dispatcher dispatcher = window.Dispatcher;
        if (_started || dispatcher.HasShutdownStarted)
            return;
        _started = true;
        _dispatcher = dispatcher;
        _enabled = App.Settings.Prop.VoidRPC;
        _lifetime = new CancellationTokenSource();
        _settleTimer = new DispatcherTimer(DispatcherPriority.Background, dispatcher) { Interval = SettleDelay };
        _settleTimer.Tick += SettleTimer_Tick;
        dispatcher.ShutdownStarted += Dispatcher_ShutdownStarted;
        CancellationToken token = _lifetime.Token;
        _ = Task.Run(() => SuperviseAsync(token), token);
        if (window is not (Voidstrap.UI.Elements.Settings.MainWindow or Voidstrap.UI.Elements.Dialogs.LaunchMenuDialog))
            _ = LoadAccountAsync(_lifetime.Token);
    }

    private static async Task LoadAccountAsync(CancellationToken token)
    {
        try
        {
            await Task.Run(() => Voidstrap.Utility.SavedAccounts.RefreshCurrentAsync(token), token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            App.Logger.WriteWarning(LogIdent, "The account picture could not be loaded: " + ex.Message);
        }
    }

    private static void SettleTimer_Tick(object? sender, EventArgs e)
    {
        _settleTimer?.Stop();
        Refresh(true);
    }

    private static void ForgetShown()
    {
        _shownKey = null;
        _pendingKey = null;
        _settleTimer?.Stop();
    }

    private static void Dispatcher_ShutdownStarted(object? sender, EventArgs e)
    {
        if (_dispatcher != null)
            _dispatcher.ShutdownStarted -= Dispatcher_ShutdownStarted;
        WindowActivity.Changed -= WindowActivity_Changed;
        if (_settleTimer != null)
        {
            _settleTimer.Stop();
            _settleTimer.Tick -= SettleTimer_Tick;
            _settleTimer = null;
        }
        _lifetime?.Cancel();
        _lifetime?.Dispose();
        _lifetime = null;
        Release();
    }

    public static void SetEnabled(bool enabled)
    {
        _enabled = enabled;
        if (_client == null)
            return;
        if (!enabled)
        {
            _client.ClearPresence();
            ForgetShown();
            App.Logger.WriteLine(LogIdent, "DiscordRPC disabled.");
            return;
        }
        Refresh(true);
        App.Logger.WriteLine(LogIdent, "DiscordRPC enabled.");
    }

    public static void Refresh(bool force = false)
    {
        if (force)
            _lastUpdate = DateTime.MinValue;
        Update();
    }

    private static async Task SuperviseAsync(CancellationToken token)
    {
        Dispatcher? dispatcher = _dispatcher;
        if (dispatcher == null)
            return;
        try
        {
            while (!token.IsCancellationRequested)
            {
                if (_enabled && _client == null && DateTime.UtcNow >= _retryAtUtc && DiscordIpc.TryFindPipe(out int pipe))
                {
                    if (Voidstrap.Utility.Platform.UsesLinuxHost && Interlocked.Exchange(ref _robloxCheckRunning, 1) == 0)
                    {
                        RefreshRobloxRunning();
                        _lastRobloxCheck = DateTime.UtcNow;
                    }
                    await dispatcher.InvokeAsync(() => CreateClient(pipe), DispatcherPriority.Background, token);
                }

                if (_enabled && _ready)
                    await dispatcher.InvokeAsync(Update, DispatcherPriority.Background, token);

                await Task.Delay(DiscordIpc.PollInterval, token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (TaskCanceledException) { }
    }

    private static void CreateClient(int pipe)
    {
        if (_lifetime == null || !_enabled || _client != null)
            return;

        DiscordRpcLogger logger = new DiscordRpcLogger("DiscordRichPresence::App") { Level = LogLevel.Warning };
        DiscordRpcClient client = DiscordIpc.CreateClient(
            ApplicationId,
            pipe,
            static () => Voidstrap.Utility.Branding.Name + " " + VoidstrapPresence.PlatformName,
            logger
        );
        client.SkipIdenticalPresence = false;
        client.OnReady += Client_OnReady;
        client.OnError += Client_OnError;
        client.OnConnectionFailed += Client_OnConnectionFailed;
        client.OnClose += Client_OnClose;
        client.OnPresenceUpdate += Client_OnPresenceUpdate;
        _client = client;
        try
        {
            client.Initialize();
        }
        catch
        {
            LogDisconnectOnce();
            Release();
        }
    }

    private static void Post(Action action)
    {
        Dispatcher? dispatcher = _dispatcher;
        if (dispatcher != null && !dispatcher.HasShutdownStarted)
            dispatcher.BeginInvoke(action);
    }

    private static void Client_OnConnectionFailed(object sender, ConnectionFailedMessage e) => Post(() => RetryLater(sender));

    private static void Client_OnClose(object sender, CloseMessage e) => Post(() => RetryLater(sender));

    private static void Client_OnError(object sender, ErrorMessage e)
    {
        App.Logger.WriteWarning(LogIdent, "DiscordRPC Error: " + e.Message);
    }

    private static void Client_OnPresenceUpdate(object sender, PresenceMessage e)
    {
        if (!ReferenceEquals(sender, _client) || ReferenceEquals(sender, _confirmedClient))
            return;
        _confirmedClient = sender;
        _failureLogged = false;
        _clearedLogged = false;
        App.Logger.WriteLine(LogIdent, "Discord confirmed the Voidstrap activity");
    }

    private static void Client_OnReady(object sender, ReadyMessage e) => Post(() => OnReady(sender));

    private static void OnReady(object sender)
    {
        if (_lifetime == null || !ReferenceEquals(sender, _client))
            return;
        _ready = true;
        _failureLogged = false;
        _clearedLogged = false;
        ForgetShown();
        _lastUpdate = DateTime.MinValue;
        _suppressed = false;
        App.Logger.WriteLine(LogIdent, "Discord RPC is ready for " + Voidstrap.Utility.Branding.Name + " " + VoidstrapPresence.PlatformName);
        Update();
    }

    private static void RetryLater(object client)
    {
        if (!ReferenceEquals(client, _client))
            return;
        LogDisconnectOnce();
        _retryAtUtc = DateTime.UtcNow + DiscordIpc.RetryDelay;
        Release();
    }

    private static void LogDisconnectOnce()
    {
        if (_failureLogged)
            return;
        _failureLogged = true;
        _clearedLogged = false;
        App.Logger.WriteLine(LogIdent, "The Discord connection closed, connecting again as soon as Discord is open");
    }

    private static void Release()
    {
        DiscordRpcClient? client = _client;
        _client = null;
        _ready = false;
        if (client == null)
            return;

        client.OnReady -= Client_OnReady;
        client.OnError -= Client_OnError;
        client.OnConnectionFailed -= Client_OnConnectionFailed;
        client.OnClose -= Client_OnClose;
        client.OnPresenceUpdate -= Client_OnPresenceUpdate;
        DiscordIpc.Close(client);
        if (!_clearedLogged)
        {
            _clearedLogged = true;
            App.Logger.WriteLine(LogIdent, "Cleared the Voidstrap status and closed the connection");
        }
    }

    private static bool IsRobloxRunning()
    {
        if (_lastRobloxCheck == DateTime.MinValue && Interlocked.Exchange(ref _robloxCheckRunning, 1) == 0)
        {
            _lastRobloxCheck = DateTime.UtcNow;
            RefreshRobloxRunning();
            return _robloxRunning;
        }
        if ((DateTime.UtcNow - _lastRobloxCheck).TotalMilliseconds >= 1000.0 && Interlocked.Exchange(ref _robloxCheckRunning, 1) == 0)
        {
            _lastRobloxCheck = DateTime.UtcNow;
            _ = Task.Run(RefreshRobloxRunning);
        }
        return _robloxRunning;
    }

    private static void RefreshRobloxRunning()
    {
        try
        {
            _robloxRunning = Voidstrap.Utility.Platform.UsesLinuxHost
                ? (
                    Voidstrap.Platform.Linux.LinuxMocktailRuntimeProvider.IsMocktailRunningNow()
                    || Voidstrap.Platform.Linux.LinuxSoberProcessProbe.IsRunningNow()
                    || IsLinuxStudioRunning()
                )
                : (
                    Voidstrap.Utility.Platform.IsMacOS
                        ? Voidstrap.Utility.MacRobloxProcesses.IsGameRunning()
                        : Voidstrap.Utility.ProcessScan.Any(Voidstrap.Utility.Platform.RobloxPlayerProcessName)
                ) || Voidstrap.Utility.ProcessScan.Any(Voidstrap.Utility.Platform.RobloxStudioProcessName);
        }
        catch
        {
            _robloxRunning = false;
        }
        finally
        {
            Interlocked.Exchange(ref _robloxCheckRunning, 0);
        }
    }

    private static bool IsLinuxStudioRunning()
    {
        if (!Voidstrap.Platform.Linux.LinuxFlatpakHost.IsSandboxed)
            return Voidstrap.Platform.Linux.LinuxVinegarProcessProbe.HasStudioProcess();
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(2));
        return new Voidstrap.Platform.Linux.LinuxVinegarProcessProbe(new Voidstrap.Core.SystemProcessService())
            .IsRunningAsync(timeout.Token)
            .GetAwaiter()
            .GetResult();
    }

    private static VoidstrapPresenceContext Describe(Window? window)
    {
        if (WindowActivity.IdleFor.TotalMilliseconds >= App.PresenceIdleMs)
            return new VoidstrapPresenceContext("", Voidstrap.Utility.RpcText.Mark("Idle"));
        if (window is Voidstrap.UI.Elements.Settings.MainWindow main)
            return main.GetDiscordStatus();
        if (window is Voidstrap.UI.Elements.Dialogs.LaunchMenuDialog)
            return new VoidstrapPresenceContext("", Voidstrap.Utility.RpcText.Mark("Launch Menu"));
        string title = (window?.Title ?? "").Trim();
        return new VoidstrapPresenceContext("", title.Length >= 2 ? title : Voidstrap.Utility.RpcText.Mark("Idle"));
    }

    private static Window? FallbackWindow()
    {
        Window? last = WindowActivity.Last;
        if (last != null)
            return last;
        if (Application.Current == null)
            return null;
        foreach (Window window in Application.Current.Windows)
        {
            if (window is Voidstrap.UI.Elements.Settings.MainWindow && window.IsVisible)
                return window;
        }
        return null;
    }

    private static void Update()
    {
        DiscordRpcClient? client = _client;
        if (client == null || !_ready || !_enabled || !DiscordIpc.IsReady(client))
            return;
        if (IsRobloxRunning())
        {
            if (!_suppressed)
            {
                try
                {
                    client.ClearPresence();
                }
                catch { }
                _suppressed = true;
                App.Logger.WriteLine(LogIdent, "Roblox is running, hid the Voidstrap status so the game status shows");
                ForgetShown();
            }
            return;
        }
        _suppressed = false;
        if ((DateTime.UtcNow - _lastUpdate).TotalMilliseconds < 1500.0)
            return;
        _lastUpdate = DateTime.UtcNow;

        try
        {
            DiscordRPC.RichPresence presence = Build(Describe(WindowActivity.Active ?? FallbackWindow()));
            string key = KeyOf(presence);
            if (key == _shownKey)
            {
                _pendingKey = null;
                _settleTimer?.Stop();
                return;
            }
            if (_shownKey != null && key != _pendingKey)
            {
                _pendingKey = key;
                _settleTimer?.Stop();
                _settleTimer?.Start();
                return;
            }
            if (_settleTimer?.IsEnabled == true || !client.SetPresenceSafe(presence))
                return;
            _shownKey = key;
            _pendingKey = null;
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning(LogIdent, "SetPresence failed: " + ex.Message);
        }
    }

    private static DiscordRPC.RichPresence Build(VoidstrapPresenceContext context)
    {
        string name = Voidstrap.Utility.Branding.Name;
        string logo = Voidstrap.Utility.Branding.RpcLogoUrl;
        string logoText = name + (string.IsNullOrWhiteSpace(App.Version) ? "" : " v" + App.Version);
        string details = DiscordPresenceGuard.Text(context.Details);
        string state = DiscordPresenceGuard.Text(context.State);
        string image = VoidstrapPresence.IsWebUrl(context.ImageUrl) ? DiscordPresenceGuard.Key(context.ImageUrl) : "";
        string? link = VoidstrapPresence.IsWebUrl(context.ButtonUrl) ? context.ButtonUrl : null;

        Assets assets = new() { LargeImageUrl = link ?? App.ProjectWebsite };
        if (image.Length > 0)
        {
            (assets.LargeImageKey, assets.LargeImageText) = (image, details);
            (assets.SmallImageKey, assets.SmallImageText) = (logo, logoText);
        }
        else
        {
            (assets.LargeImageKey, assets.LargeImageText) = (logo, logoText);
            if (Voidstrap.Utility.SavedAccounts.Current is { } account && DiscordPresenceGuard.Key(account.AvatarUrl) is { Length: > 0 } avatar)
            {
                assets.SmallImageKey = avatar;
                assets.SmallImageText = DiscordPresenceGuard.Text(
                    string.IsNullOrWhiteSpace(account.DisplayName) ? account.Username : account.DisplayName
                );
            }
        }

        DiscordRPC.Button download = new()
        {
            Label = DiscordPresenceGuard.Label(Voidstrap.Utility.RpcText.Mark("Get") + " " + name, "Get"),
            Url = App.ProjectDownloadLink,
        };
        DiscordRPC.Button[] buttons =
            link != null
                ? [new() { Label = context.ButtonLabel, Url = link }, download]
                : [download, new() { Label = Voidstrap.Utility.RpcText.Mark("Join the Discord"), Url = DiscordInvite }];
        return new DiscordRPC.RichPresence
        {
            Details = details.Length >= 2 ? details : name,
            DetailsUrl = link,
            State = state.Length >= 2 ? state : null,
            StatusDisplay = StatusDisplayType.Name,
            Timestamps = new Timestamps(SessionStart),
            Assets = assets,
            Buttons = buttons,
        };
    }

    private static string KeyOf(DiscordRPC.RichPresence presence) =>
        Voidstrap.Utility.RpcText.Render(
            string.Join(
                '\n',
                presence.Details,
                presence.State,
                presence.DetailsUrl,
                presence.Assets.LargeImageKey,
                presence.Assets.SmallImageKey,
                presence.Assets.SmallImageText,
                presence.Buttons[0].Label,
                presence.Buttons[1].Label
            )
        );
}
