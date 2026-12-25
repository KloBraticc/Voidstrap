using System.Windows;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Interop;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Voidstrap.Models.Entities;
using Voidstrap.Utility;

namespace Voidstrap.Integrations;

public sealed class SpotifyEngine
{
    private const string LOG_IDENT = "SpotifyEngine";

#if !CROSSPLAT
    private const long WebCacheBudgetBytes = 96L * 1024 * 1024;
#endif

    private static readonly TimeSpan IdleLimit = TimeSpan.FromSeconds(60);

    private static readonly TimeSpan PrewarmLimit = TimeSpan.FromMinutes(10);

    private static readonly TimeSpan LowMemoryDelay = TimeSpan.FromSeconds(20);

    private static readonly TimeSpan ResumeWindow = TimeSpan.FromSeconds(60);

    private static readonly TimeSpan PausedDelay = TimeSpan.FromSeconds(8);

    private static readonly TimeSpan RecentAudio = TimeSpan.FromSeconds(15);

    private const string PlayerUrl = "https://open.spotify.com/";

    private const string LinuxNoEmeGuard = "(function(){if(typeof navigator.requestMediaKeySystemAccess==='undefined'){try{Object.defineProperty(navigator,'webdriver',{get:function(){return true;},configurable:true});}catch(e){}}})();";

    internal const string Arguments =
        "--autoplay-policy=no-user-gesture-required --lang=en-US --accept-lang=en-US --process-per-site --disk-cache-size=52428800 --media-cache-size=10485760 "
        + "--disable-background-networking --disable-extensions --disable-sync --disable-translate --disable-features=msWebOOUI,msPdfOOUI,TranslateUI,AutofillServerCommunication,OptimizationHints,MediaRouter,CalculateNativeWinOcclusion --disable-backgrounding-occluded-windows";

    private const string Bridge = """
        window.__vsSpotify = {
          missingEncryptedMedia: function () { return typeof navigator.requestMediaKeySystemAccess !== 'function'; },
          text: function (e) { return e ? (e.textContent || '').trim() : ''; },
          cover: function (scope) {
            if (!scope) return null;
            var imgs = scope.querySelectorAll('img');
            for (var i = 0; i < imgs.length; i++) {
              var src = imgs[i].currentSrc || imgs[i].src || '';
              if (!src || /^data:/i.test(src) || /\.gif(\?|#|$)/i.test(src) || /equali[sz]/i.test(src)) continue;
              return src;
            }
            return null;
          },
          items: function (root) {
            var seen = {}, out = [];
            var links = (root || document).querySelectorAll('a[href^="/playlist/"],a[href^="/album/"],a[href^="/track/"],a[href^="/collection/tracks"]');
            for (var i = 0; i < links.length && out.length < 60; i++) {
              var a = links[i], href = a.getAttribute('href');
              if (seen[href]) continue;
              var name = this.text(a);
              if (!name) continue;
              seen[href] = 1;
              var box = a.closest('[data-testid="tracklist-row"],[role="row"],[data-encore-id="card"],[data-testid="top-result-card"],li') || a.parentElement;
              var artist = box ? this.text(box.querySelector('a[href^="/artist/"]')) : '';
              out.push({ href: href, name: name, detail: artist, image: this.cover(box) });
            }
            return out;
          },
          library: function () {
            var out = [], seen = {}, titles = document.querySelectorAll('[id^="listrow-title-spotify:"]');
            for (var i = 0; i < titles.length && out.length < 100; i++) {
              var uri = titles[i].id.replace('listrow-title-', ''), parts = uri.split(':'), href = null;
              if (parts[1] === 'user' && parts[3] === 'collection') href = '/collection/tracks';
              else if (parts[1] === 'collection') href = '/collection/tracks';
              else if (parts.length >= 3) href = '/' + parts[1] + '/' + parts[2];
              if (!href || seen[href]) continue;
              seen[href] = 1;
              var row = titles[i], img = null;
              for (var up = 0; up < 8 && row && !img; up++) { img = this.cover(row); row = row.parentElement; }
              var sub = document.getElementById('listrow-subtitle-' + uri);
              out.push({ href: href, name: this.text(titles[i]), detail: this.text(sub), image: img });
            }
            return out.length ? out : this.items(document.querySelector('main') || document);
          },
          results: function () {
            return this.items(document.querySelector('main,[data-testid="grid-search-results"]') || document);
          },
          state: function () {
            if (!document.querySelector('[data-testid="global-nav-bar"]')) return null;
            var w = document.querySelector('[data-testid="now-playing-widget"]');
            var img = this.cover(w);
            var session = navigator.mediaSession || {}, meta = session.metadata || null;
            var art = meta && meta.artwork && meta.artwork.length ? meta.artwork[meta.artwork.length - 1].src : null;
            return {
              signedIn: !document.querySelector('[data-testid="login-button"],[data-testid="signup-button"]') && !!document.querySelector('[data-testid="user-widget-link"],[data-testid="user-widget-avatar"]'),
              title: meta && meta.title ? meta.title : (w ? this.text(w.querySelector('[data-testid="context-item-link"]')) : ''),
              artist: meta && meta.artist ? meta.artist : (w ? this.text(w.querySelector('[data-testid="context-item-info-artist"]')) : ''),
              image: art || img,
              playing: session.playbackState === 'playing',
              position: this.text(document.querySelector('[data-testid="playback-position"]')),
              duration: this.text(document.querySelector('[data-testid="playback-duration"]')),
              progress: this.fraction('[data-testid="playback-progressbar"] input[type="range"]'),
              volume: this.fraction('[data-testid="volume-bar"] input[type="range"]'),
              shuffle: this.shuffleOn(),
              repeat: this.repeatState(),
              liked: this.isLiked(this.likeButton())
            };
          },
          isLiked: function (b) { return !!b && (b.getAttribute('aria-checked') === 'true' || /^Add to playlist/.test(b.getAttribute('aria-label') || '')); },
          playerArea: function () {
            return document.querySelector('[data-testid="player-controls"]') || document.querySelector('[data-testid="now-playing-bar"]') || document.querySelector('footer') || document;
          },
          labeled: function (scope, pattern) {
            var buttons = scope.querySelectorAll('button[aria-label]');
            for (var i = 0; i < buttons.length; i++) {
              if (pattern.test(buttons[i].getAttribute('aria-label') || '')) return buttons[i];
            }
            return null;
          },
          shuffleOn: function () {
            var b = this.shuffleButton();
            if (!b) return false;
            var checked = b.getAttribute('aria-checked');
            if (checked) return checked === 'true';
            var accent = '.encore-internal-color-text-bright-accent';
            return b.matches(accent) || !!b.querySelector(accent) || /^(Disable|Enable Smart)/i.test(b.getAttribute('aria-label') || '');
          },
          shuffleButton: function () {
            return document.querySelector('[data-testid="control-button-shuffle"]') || this.labeled(this.playerArea(), /shuffle/i) || document.querySelector('[data-testid="general-controls"] button');
          },
          controlButton: function (id) {
            var b = document.querySelector('[data-testid="' + id + '"]');
            if (b) return b;
            var area = this.playerArea();
            if (id === 'control-button-playpause') return this.labeled(area, /^(play|pause)$/i);
            if (id === 'control-button-repeat') return this.labeled(area, /repeat/i);
            if (id === 'control-button-skip-back') return this.labeled(area, /^previous/i);
            if (id === 'control-button-skip-forward') return this.labeled(area, /^next/i);
            return null;
          },
          repeatState: function () {
            var b = this.controlButton('control-button-repeat');
            if (!b) return 'false';
            var checked = b.getAttribute('aria-checked');
            if (checked) return checked;
            var label = b.getAttribute('aria-label') || '';
            if (/^disable/i.test(label)) return 'mixed';
            return /repeat one/i.test(label) ? 'true' : 'false';
          },
          likeButton: function () {
            var scopes = [document.querySelector('[data-testid="now-playing-widget"]'), document.querySelector('[data-testid="now-playing-bar"]')];
            for (var i = 0; i < scopes.length; i++) {
              if (!scopes[i]) continue;
              var b = scopes[i].querySelector('[data-testid="add-button"]') || this.labeled(scopes[i], /liked songs|^add to|^save to|^remove from/i);
              if (b) return b;
            }
            return null;
          },
          press: function (b) {
            if (!b) return false;
            var r = b.getBoundingClientRect(), o = { bubbles: true, cancelable: true, view: window, clientX: r.left + 2, clientY: r.top + 2, button: 0, pointerId: 1, isPrimary: true };
            b.dispatchEvent(new PointerEvent('pointerdown', o));
            b.dispatchEvent(new MouseEvent('mousedown', o));
            b.dispatchEvent(new PointerEvent('pointerup', o));
            b.dispatchEvent(new MouseEvent('mouseup', o));
            b.click();
            return true;
          },
          shuffle: function () { return this.spot(this.shuffleButton()); },
          control: function (id) { return this.spot(this.controlButton(id)); },
          spot: function (b) {
            if (!b) return null;
            var r = b.getBoundingClientRect();
            if (r.bottom > innerHeight || r.top < 0 || r.right > innerWidth || r.left < 0) {
              b.scrollIntoView({ block: 'nearest', inline: 'nearest' });
              r = b.getBoundingClientRect();
            }
            var x = r.left + r.width / 2, y = r.top + r.height / 2;
            var hit = r.width > 0 && x >= 0 && y >= 0 && x < innerWidth && y < innerHeight ? document.elementFromPoint(x, y) : null;
            if (hit && (hit === b || b.contains(hit))) return { x: x, y: y };
            return { pressed: this.press(b) };
          },
          fraction: function (selector) {
            var r = document.querySelector(selector);
            if (!r) return 0;
            var min = Number(r.min || 0), max = Number(r.max || 1);
            return max > min ? (Number(r.value) - min) / (max - min) : 0;
          },
          setRange: function (selector, value) {
            var r = document.querySelector(selector);
            if (!r) return false;
            var min = Number(r.min || 0), max = Number(r.max || 1);
            Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, 'value').set.call(r, String(min + (max - min) * value));
            r.dispatchEvent(new Event('input', { bubbles: true }));
            r.dispatchEvent(new Event('change', { bubbles: true }));
            return true;
          },
          seek: function (value) { return this.setRange('[data-testid="playback-progressbar"] input[type="range"]', value); },
          volume: function (value) { return this.setRange('[data-testid="volume-bar"] input[type="range"]', value); },
          like: function () {
            return this.spot(this.likeButton());
          },
          rows: function () {
            var out = [], seen = {}, rows = document.querySelectorAll('[data-testid="tracklist-row"]');
            for (var i = 0; i < rows.length; i++) {
              var a = rows[i].querySelector('a[href^="/track/"]');
              if (!a || seen[a.getAttribute('href')]) continue;
              seen[a.getAttribute('href')] = 1;
              out.push({ href: a.getAttribute('href'), name: this.text(a), detail: this.text(rows[i].querySelector('a[href^="/artist/"]')), image: this.cover(rows[i]) });
            }
            return out;
          },
          playRow: function (href) {
            var a = document.querySelector('[data-testid="tracklist-row"] a[href="' + href + '"]');
            var row = a ? a.closest('[data-testid="tracklist-row"]') : null;
            if (!row) return false;
            row.dispatchEvent(new MouseEvent('dblclick', { bubbles: true, cancelable: true, view: window }));
            return true;
          },
          stale: [],
          go: function (path) {
            if (location.pathname !== path) this.stale = Array.from(document.querySelectorAll('main [data-testid="play-button"]'));
            history.pushState({}, '', path);
            dispatchEvent(new PopStateEvent('popstate', { state: {} }));
          },
          click: function (id) {
            var b = document.querySelector('[data-testid="' + id + '"]');
            return this.press(b);
          },
          playPage: function (path, name, settled) {
            if (location.pathname !== path) return false;
            var bar = document.querySelector('main [data-testid="action-bar-row"]');
            var b = bar ? bar.querySelector('[data-testid="play-button"]') : null;
            if (!b && !bar && settled && !/^\/(track|album|playlist|collection)\b/.test(path)) b = document.querySelector('main [data-testid="play-button"]');
            if (!b) return false;
            var title = document.querySelector('main h1');
            var named = settled && !!title && title.textContent.trim() === name;
            if (this.stale.indexOf(b) >= 0 && !named) return false;
            if (!/^Pause/i.test(b.getAttribute('aria-label') || '')) b.click();
            return true;
          }
        };
        """;

    private const int PlayAttempts = 50;

    private const int SettledAttempt = 10;

    private static readonly TimeSpan PlayAttemptDelay = TimeSpan.FromMilliseconds(300);

    private static readonly HttpClient HttpClient = VpnHttpClient.Create(TimeSpan.FromSeconds(15));

    private int _playRequest;

    private CoreWebView2Controller? _controller;

    private CoreWebView2Environment? _environment;

    private Task<bool>? _starting;

    private TaskCompletionSource? _ready;

    private HwndSource? _host;

    private DispatcherTimer? _idleTimer;

    private DateTime _silentSince;

    private int _views;

    private bool _everViewed;

    private bool _lowMemory;

    private DateTime _lastAudioAt;

    private bool _resuming;

    private bool _signingOut;

    public static SpotifyEngine Shared { get; } = new();

    public event EventHandler? AudioStarted;

    public void AddView()
    {
        _views++;
        _everViewed = true;
        SetLowMemory(false);
    }

    public void RemoveView()
    {
        _views = Math.Max(0, _views - 1);
        if (_views > 0)
            return;
        _silentSince = DateTime.UtcNow;
    }

    public bool HasViews => _views > 0;

    public int SignOutCount { get; private set; }

    public async Task PauseIfPlayingAsync()
    {
        if (IsPlayingAudio)
            await PressAsync("control-button-playpause");
    }

    private void IdleTimer_Tick(object? sender, EventArgs e)
    {
        if (IsPlayingAudio)
        {
            _lastAudioAt = DateTime.UtcNow;
            KeepPlayerResponsive();
            KeepResumeMarker();
        }
        else if (DateTime.UtcNow - _lastAudioAt >= PausedDelay)
        {
            DropResumeMarker();
        }
        if (_views > 0 || IsPlayingAudio || _resuming)
        {
            _silentSince = DateTime.UtcNow;
            return;
        }
        TimeSpan silent = DateTime.UtcNow - _silentSince;
        if (silent >= (_everViewed ? IdleLimit : PrewarmLimit))
            Shutdown();
        else if (silent >= LowMemoryDelay)
            SetLowMemory(true);
    }

    private void Core_AudioChanged(object? sender, object e)
    {
        _lastAudioAt = DateTime.UtcNow;
        if (!IsPlayingAudio)
            return;
        SetLowMemory(false);
        KeepPlayerResponsive();
        KeepResumeMarker();
        AudioStarted?.Invoke(this, EventArgs.Empty);
    }

    private static string ResumePath => Path.Combine(Paths.Cache, "SpotifyResume");

    private static (int ProcessId, long StartTicks)? ReadResumeOwner()
    {
        if (!File.Exists(ResumePath))
            return null;
        string[] lines = File.ReadAllLines(ResumePath);
        if (
            lines.Length < 2
            || !int.TryParse(lines[0], NumberStyles.None, CultureInfo.InvariantCulture, out int processId)
            || !long.TryParse(lines[1], NumberStyles.None, CultureInfo.InvariantCulture, out long startTicks)
        )
            return null;
        return (processId, startTicks);
    }

    private static void KeepResumeMarker()
    {
        try
        {
            if (ReadResumeOwner()?.ProcessId == Environment.ProcessId)
            {
                File.SetLastWriteTimeUtc(ResumePath, DateTime.UtcNow);
                return;
            }
            using Process current = Process.GetCurrentProcess();
            File.WriteAllLines(
                ResumePath,
                [
                    Environment.ProcessId.ToString(CultureInfo.InvariantCulture),
                    current.StartTime.ToUniversalTime().Ticks.ToString(CultureInfo.InvariantCulture),
                ]
            );
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException) { }
    }

    private static void DropResumeMarker()
    {
        try
        {
            if (ReadResumeOwner()?.ProcessId == Environment.ProcessId)
                File.Delete(ResumePath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static (int ProcessId, long StartTicks)? FindResumeOwner()
    {
        try
        {
            (int ProcessId, long StartTicks)? owner = ReadResumeOwner();
            if (owner == null || owner.Value.ProcessId == Environment.ProcessId)
                return null;
            if (DateTime.UtcNow - File.GetLastWriteTimeUtc(ResumePath) > ResumeWindow)
            {
                File.Delete(ResumePath);
                return null;
            }
            return owner;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static bool IsAlive((int ProcessId, long StartTicks) owner)
    {
        try
        {
            using Process process = Process.GetProcessById(owner.ProcessId);
            return !process.HasExited && process.StartTime.ToUniversalTime().Ticks == owner.StartTicks;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    private async Task ResumeAfterRestartAsync((int ProcessId, long StartTicks) owner)
    {
        _resuming = true;
        try
        {
            for (int wait = 0; wait < 20 && IsAlive(owner); wait++)
                await Task.Delay(500);
            if (IsAlive(owner) || ReadResumeOwner() != owner)
                return;
            File.Delete(ResumePath);
            App.Logger.WriteLine(LOG_IDENT, "Resuming the music that was playing before Voidstrap restarted");
            await ResumePlaybackAsync();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            App.Logger.WriteLine(LOG_IDENT, "The music could not be resumed: " + ex.GetType().Name);
        }
        finally
        {
            _resuming = false;
        }
    }

    private async Task ResumePlaybackAsync()
    {
        int request = _playRequest;
        for (int attempt = 0; attempt < 10 && _controller != null; attempt++)
        {
            if (request != _playRequest)
                return;
            if (IsPlayingAudio)
            {
                App.Logger.WriteLine(LOG_IDENT, "The music is playing again");
                return;
            }
            SpotifyState? state = await GetStateAsync();
            if (request != _playRequest)
                return;
            if (state is { SignedIn: true, Playing: false } && state.Title.Length > 0)
            {
                await PressAsync("control-button-playpause");
                await Task.Delay(3000);
            }
            else
            {
                await Task.Delay(1500);
            }
        }
        if (_controller != null && !IsPlayingAudio)
            App.Logger.WriteLine(LOG_IDENT, "The music did not start again");
    }

#if !CROSSPLAT
    private void Core_ProcessFailed(object? sender, CoreWebView2ProcessFailedEventArgs e)
    {
        bool wasPlaying = DateTime.UtcNow - _lastAudioAt < RecentAudio;
        App.Logger.WriteLine(LOG_IDENT, $"A player process failed: {e.ProcessFailedKind}, {e.Reason}, exit code {e.ExitCode}");
        if (e.ProcessFailedKind == CoreWebView2ProcessFailedKind.BrowserProcessExited)
        {
            Shutdown();
            if (wasPlaying)
                _ = RestartAndResumeAsync();
            return;
        }
        if (e.ProcessFailedKind is CoreWebView2ProcessFailedKind.RenderProcessExited or CoreWebView2ProcessFailedKind.RenderProcessUnresponsive)
            Reload();
        if (wasPlaying)
            _ = RecoverPlaybackAsync();
    }

    private async Task RestartAndResumeAsync()
    {
        await Task.Delay(1000);
        if (await EnsureStartedAsync())
            await RecoverPlaybackAsync();
    }

    private async Task RecoverPlaybackAsync()
    {
        if (_resuming)
            return;
        _resuming = true;
        try
        {
            await Task.Delay(2000);
            await ResumePlaybackAsync();
        }
        finally
        {
            _resuming = false;
        }
    }
#endif

#if !CROSSPLAT
    private void Environment_ProcessInfosChanged(object? sender, object e)
    {
        KeepPlayerResponsive();
    }
#endif

    private void KeepPlayerResponsive()
    {
#if !CROSSPLAT
        CoreWebView2Environment? environment = _environment;
        if (environment == null || !Voidstrap.Utility.Platform.IsWindows)
            return;
        foreach (CoreWebView2ProcessInfo info in environment.GetProcessInfos())
            MemoryManager.RestoreNormalPriority(info.ProcessId, info.Kind == CoreWebView2ProcessKind.Renderer);
#endif
    }

    private static string LibraryCachePath => Path.Combine(Paths.Cache, "SpotifyLibrary.json");

    public static List<SpotifyItem> ReadCachedLibrary()
    {
        try
        {
            return File.Exists(LibraryCachePath) ? JsonSerializer.Deserialize<List<SpotifyItem>>(File.ReadAllText(LibraryCachePath)) ?? new List<SpotifyItem>() : new List<SpotifyItem>();
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            App.Logger.WriteLine(LOG_IDENT, "Ignored the saved library: " + ex.GetType().Name);
            return new List<SpotifyItem>();
        }
    }

    public static void SaveCachedLibrary(List<SpotifyItem>? items)
    {
        try
        {
            if (items == null)
                File.Delete(LibraryCachePath);
            else
                File.WriteAllText(LibraryCachePath, JsonSerializer.Serialize(items));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            App.Logger.WriteLine(LOG_IDENT, "The library could not be saved: " + ex.GetType().Name);
        }
    }

    public static string UserDataFolder => Path.Combine(Paths.UserData, "SpotifyWebView");

    public static bool IsSupported => Voidstrap.Utility.Platform.IsWindows || (Voidstrap.Utility.Platform.UsesLinuxHost && Voidstrap.UI.LinuxWebPanel.IsSupported);

    public bool IsRunning => _controller != null;

    internal string CurrentSource => _controller?.CoreWebView2.Source ?? string.Empty;

    public bool IsPlayingAudio => _controller?.CoreWebView2.IsDocumentPlayingAudio == true;

    public static void Prewarm()
    {
        if (!IsSupported)
            return;
        SpotifyEngine engine = Shared;
        if (engine._controller != null || engine._starting != null || !App.Settings.Prop.SpotifySignedIn)
            return;
        App.Logger.WriteLine(LOG_IDENT, "Prewarming the hidden player before the panel is opened");
        _ = Voidstrap.UI.PortableOverlay.RunAsync(Application.Current, engine.EnsureStartedAsync);
    }

    public Task<bool> EnsureStartedAsync()
    {
        if (!IsSupported)
            return Task.FromResult(false);
        if (_controller != null)
            return Task.FromResult(true);
        return _starting ??= StartAsync();
    }

    private async Task<bool> StartAsync()
    {
        try
        {
            if (Voidstrap.Utility.Platform.IsWindows)
            {
                _host = new HwndSource(new HwndSourceParameters("VoidstrapSpotifyHost")
                {
                    WindowStyle = unchecked((int)0x90000000),
                    ExtendedWindowStyle = 0x08000080,
                    PositionX = -32000,
                    PositionY = -32000,
                    Width = 1,
                    Height = 1
                });
            }
            _environment = await CoreWebView2Environment.CreateAsync(null, UserDataFolder, new CoreWebView2EnvironmentOptions(Arguments));
#if !CROSSPLAT
            _environment.ProcessInfosChanged += Environment_ProcessInfosChanged;
#endif
            KeepPlayerResponsive();
            CoreWebView2Controller controller = await _environment.CreateCoreWebView2ControllerAsync(_host?.Handle ?? IntPtr.Zero);
            controller.Bounds = new Rectangle(-6000, -6000, 1280, 900);
            controller.IsVisible = true;
            CoreWebView2 core = controller.CoreWebView2;
            core.Settings.AreDevToolsEnabled = false;
            if (Voidstrap.Utility.Platform.UsesLinuxHost)
                await core.AddScriptToExecuteOnDocumentCreatedAsync(LinuxNoEmeGuard);
            await core.AddScriptToExecuteOnDocumentCreatedAsync(Bridge);
            _ready = new TaskCompletionSource();
            core.NavigationCompleted += Core_NavigationCompleted;
            core.IsDocumentPlayingAudioChanged += Core_AudioChanged;
#if !CROSSPLAT
            core.ProcessFailed += Core_ProcessFailed;
#endif
            core.Navigate(PlayerUrl);
            _controller = controller;
#if !CROSSPLAT
            _ = TrimWebCacheAsync(core);
#endif
            _lowMemory = false;
            _silentSince = DateTime.UtcNow;
            _idleTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
            _idleTimer.Tick += IdleTimer_Tick;
            _idleTimer.Start();
            await Task.WhenAny(_ready.Task, Task.Delay(15000));
            if (FindResumeOwner() is { } owner)
                _ = ResumeAfterRestartAsync(owner);
            return true;
        }
        catch (System.Runtime.InteropServices.COMException ex) when (ex.HResult == unchecked((int)0x80004004))
        {
            App.Logger.WriteLine(LOG_IDENT, "The hidden player start was cancelled");
            Shutdown();
            return false;
        }
        catch (Exception ex)
        {
            App.Logger.WriteLine(LOG_IDENT, "The hidden player could not start: " + ex.GetType().Name);
            Shutdown();
            return false;
        }
        finally
        {
            _starting = null;
        }
    }

#if !CROSSPLAT
    private static async Task TrimWebCacheAsync(CoreWebView2 core)
    {
        try
        {
            string profile = Path.Combine(UserDataFolder, "EBWebView", "Default");
            long bytes = await Task.Run(() =>
                DirectorySize(Path.Combine(profile, "Cache"))
                + DirectorySize(Path.Combine(profile, "Service Worker", "CacheStorage"))
            );
            if (bytes <= WebCacheBudgetBytes)
                return;
            await core.Profile.ClearBrowsingDataAsync(CoreWebView2BrowsingDataKinds.CacheStorage | CoreWebView2BrowsingDataKinds.DiskCache);
            App.Logger.WriteLine(LOG_IDENT, $"Cleared {bytes / 1048576} MB of cached player files, the sign in is kept");
        }
        catch (Exception ex)
        {
            App.Logger.WriteLine(LOG_IDENT, "The player cache could not be trimmed: " + ex.GetType().Name);
        }
    }

    private static long DirectorySize(string directory)
    {
        long total = 0;
        try
        {
            if (!Directory.Exists(directory))
                return 0;
            foreach (string file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
            {
                try
                {
                    total += new FileInfo(file).Length;
                }
                catch { }
            }
        }
        catch { }
        return total;
    }
#endif

    private void Core_NavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs e)
    {
        _ready?.TrySetResult();
    }

    public void Reload()
    {
        _controller?.CoreWebView2.Navigate(PlayerUrl);
    }

    public async Task<bool> SignOutAsync()
    {
        if (_signingOut || !await EnsureStartedAsync() || _controller == null)
            return false;
        _signingOut = true;
        try
        {
            CoreWebView2 core = _controller.CoreWebView2;
            _ready = new TaskCompletionSource();
            core.Navigate("about:blank");
            await Task.WhenAny(_ready.Task, Task.Delay(3000));
            await core.Profile.ClearBrowsingDataAsync(CoreWebView2BrowsingDataKinds.AllSite);
            SignOutCount++;
            DropResumeMarker();
            SaveCachedLibrary(null);
            App.Settings.Prop.SpotifySignedIn = false;
            App.Settings.Save();
            App.Logger.WriteLine(LOG_IDENT, "Signed out of Spotify");
            return true;
        }
        catch (Exception ex)
        {
            App.Logger.WriteLine(LOG_IDENT, "The sign out failed: " + ex.GetType().Name);
            return false;
        }
        finally
        {
            _ready = new TaskCompletionSource();
            Reload();
            await Task.WhenAny(_ready.Task, Task.Delay(3000));
            _signingOut = false;
        }
    }

    private void SetLowMemory(bool low)
    {
        if (_controller == null || low == _lowMemory)
            return;
        _lowMemory = low;
        _controller.CoreWebView2.MemoryUsageTargetLevel = low ? CoreWebView2MemoryUsageTargetLevel.Low : CoreWebView2MemoryUsageTargetLevel.Normal;
    }

    private async Task<JsonDocument?> RunAsync(string expression)
    {
        if (_controller == null)
            return null;
        try
        {
            string json = await _controller.CoreWebView2.ExecuteScriptAsync("window.__vsSpotify ? JSON.stringify(window.__vsSpotify." + expression + ") : null");
            if (string.IsNullOrEmpty(json) || json == "null")
                return null;
            string? inner = JsonSerializer.Deserialize<string>(json);
            return inner is null or "null" ? null : JsonDocument.Parse(inner);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or ObjectDisposedException or System.Runtime.InteropServices.COMException)
        {
            App.Logger.WriteLine(LOG_IDENT, "A player request failed: " + ex.GetType().Name);
            return null;
        }
    }

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    public async Task<SpotifyState?> GetStateAsync()
    {
        if (_signingOut)
            return null;
        using JsonDocument? document = await RunAsync("state()");
        if (document == null || _signingOut)
            return null;
        JsonElement root = document.RootElement;
        return new SpotifyState(root.GetProperty("signedIn").GetBoolean(), Text(root, "title") ?? "", Text(root, "artist") ?? "", Text(root, "image"), IsPlayingAudio || root.GetProperty("playing").GetBoolean(), Text(root, "position") ?? "", Text(root, "duration") ?? "", root.GetProperty("progress").GetDouble(), root.GetProperty("volume").GetDouble(), root.GetProperty("shuffle").GetBoolean(), Text(root, "repeat") ?? "false", root.GetProperty("liked").GetBoolean());
    }

    private async Task<List<SpotifyItem>> ReadItemsAsync(string expression)
    {
        using JsonDocument? document = await RunAsync(expression);
        if (document == null)
            return new List<SpotifyItem>();
        return document
            .RootElement.EnumerateArray()
            .Select(static item => new SpotifyItem(Text(item, "href") ?? "", Text(item, "name") ?? "", Text(item, "detail") ?? "", Text(item, "image")))
            .ToList();
    }

    internal async Task<bool> MissingEncryptedMediaAsync()
    {
        using JsonDocument? result = await RunAsync("missingEncryptedMedia()");
        return result?.RootElement.ValueKind == JsonValueKind.True;
    }

    internal async Task<string> DiagnosePageAsync()
    {
        if (_controller == null)
            return "controller null";
        try
        {
            string json = await _controller.CoreWebView2.ExecuteScriptAsync(
                "(function(){var nav=!!document.querySelector('[data-testid=\"global-nav-bar\"]');var login=!!document.querySelector('[data-testid=\"login-button\"]');var txt=document.body?document.body.innerText:'';var drm=/protected content is not enabled/i.test(txt);return JSON.stringify({nav:nav,login:login,drm:drm});})()"
            );
            if (string.IsNullOrEmpty(json) || json == "null")
                return "script empty";
            string? inner = JsonSerializer.Deserialize<string>(json);
            if (string.IsNullOrEmpty(inner))
                return "script invalid";
            using JsonDocument doc = JsonDocument.Parse(inner);
            JsonElement root = doc.RootElement;
            bool nav = root.TryGetProperty("nav", out JsonElement navEl) && navEl.ValueKind == JsonValueKind.True;
            bool login = root.TryGetProperty("login", out JsonElement loginEl) && loginEl.ValueKind == JsonValueKind.True;
            bool drm = root.TryGetProperty("drm", out JsonElement drmEl) && drmEl.ValueKind == JsonValueKind.True;
            return $"nav {nav}, login {login}, drm {drm}";
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or ObjectDisposedException or System.Runtime.InteropServices.COMException)
        {
            return "diag " + ex.GetType().Name;
        }
    }

    private async Task<List<SpotifyItem>> WaitForItemsAsync(string expression)
    {
        bool reloadedForDrm = false;
        for (int attempt = 0; attempt < 16; attempt++)
        {
            List<SpotifyItem> items = await ReadItemsAsync(expression);
            if (items.Count > 0)
                return items;
            if (!reloadedForDrm && attempt == 4 && expression == "library()")
            {
                string diag = await DiagnosePageAsync();
                if (diag.Contains("drm True", StringComparison.Ordinal))
                {
                    reloadedForDrm = true;
                    App.Logger.WriteLine(LOG_IDENT, "Reloading the Spotify player after a protected content screen");
                    Reload();
                }
            }
            await Task.Delay(500);
        }
        return new List<SpotifyItem>();
    }

    public Task<List<SpotifyItem>> GetLibraryAsync() => WaitForItemsAsync("library()");

    public async Task<List<SpotifyItem>> SearchAsync(string query)
    {
        (await RunAsync("go(" + JsonSerializer.Serialize("/search/" + Uri.EscapeDataString(query)) + ")"))?.Dispose();
        await Task.Delay(700);
        return await WaitForItemsAsync("results()");
    }

    public async Task PlayAsync(SpotifyItem item)
    {
        const string LOG_IDENT = "SpotifyEngine::PlayAsync";
        if (!item.Href.StartsWith('/'))
            return;
        int request = ++_playRequest;
        string href = JsonSerializer.Serialize(item.Href);
        string name = JsonSerializer.Serialize(item.Name.Trim());
        (await RunAsync("go(" + href + ")"))?.Dispose();
        for (int attempt = 0; attempt < PlayAttempts; attempt++)
        {
            await Task.Delay(PlayAttemptDelay);
            if (request != _playRequest)
                return;
            string settled = attempt >= SettledAttempt ? "true" : "false";
            using JsonDocument? clicked = await RunAsync("playPage(" + href + "," + name + "," + settled + ")");
            if (clicked?.RootElement.ValueKind == JsonValueKind.True)
                return;
        }
        App.Logger.WriteLine(LOG_IDENT, $"The page for {item.Href} did not offer a play button in time");
    }

    public async Task<List<SpotifyItem>> OpenAsync(string href)
    {
        (await RunAsync("go(" + JsonSerializer.Serialize(href) + ")"))?.Dispose();
        await Task.Delay(700);
        return await WaitForItemsAsync("rows()");
    }

    public Task<List<SpotifyItem>> GetQueueAsync() => OpenAsync("/queue");

    public async Task PlayRowAsync(SpotifyItem item)
    {
        _playRequest++;
        (await RunAsync("playRow(" + JsonSerializer.Serialize(item.Href) + ")"))?.Dispose();
    }

    public async Task PressAsync(string control)
    {
        await ClickAsync("control(" + JsonSerializer.Serialize(control) + ")");
    }

    public static async Task<List<SpotifyItem>> FillImagesAsync(List<SpotifyItem> items)
    {
        using SemaphoreSlim gate = new(6);
        SpotifyItem[] filled = await Task.WhenAll(items.Select(item => FillImageAsync(item, gate)));
        return filled.ToList();
    }

    private static async Task<SpotifyItem> FillImageAsync(SpotifyItem item, SemaphoreSlim gate)
    {
        if (!string.IsNullOrEmpty(item.Image) || item.Href.StartsWith("/collection", StringComparison.Ordinal))
            return item;
        await gate.WaitAsync().ConfigureAwait(false);
        try
        {
            string url = "https://open.spotify.com/oembed?url=" + Uri.EscapeDataString(PlayerUrl.TrimEnd('/') + item.Href);
            using JsonDocument document = JsonDocument.Parse(await Http.GetStringBoundedAsync(HttpClient, url).ConfigureAwait(false));
            return item with { Image = Text(document.RootElement, "thumbnail_url") };
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or TaskCanceledException)
        {
            return item;
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task SeekAsync(double value)
    {
        (await RunAsync("seek(" + value.ToString(System.Globalization.CultureInfo.InvariantCulture) + ")"))?.Dispose();
    }

    public void SetMuted(bool muted)
    {
        if (_controller != null)
            _controller.CoreWebView2.IsMuted = muted;
    }

    public async Task SetVolumeAsync(double value)
    {
        (await RunAsync("volume(" + value.ToString(System.Globalization.CultureInfo.InvariantCulture) + ")"))?.Dispose();
    }

    private async Task ClickAsync(string target)
    {
        using JsonDocument? spot = await RunAsync(target);
        if (_controller == null || spot == null || spot.RootElement.ValueKind != JsonValueKind.Object)
        {
            App.Logger.WriteLine(LOG_IDENT, "A player button was not found: " + target);
            return;
        }
        if (!spot.RootElement.TryGetProperty("x", out JsonElement xValue) || !spot.RootElement.TryGetProperty("y", out JsonElement yValue))
            return;
        double x = xValue.GetDouble();
        double y = yValue.GetDouble();
        foreach (string type in new[] { "mouseMoved", "mousePressed", "mouseReleased" })
        {
            string parameters = JsonSerializer.Serialize(new { type, x, y, button = type == "mouseMoved" ? "none" : "left", clickCount = type == "mouseMoved" ? 0 : 1 });
            try
            {
                await _controller.CoreWebView2.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent", parameters);
            }
            catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException or ArgumentException or System.Runtime.InteropServices.COMException)
            {
                App.Logger.WriteLine(LOG_IDENT, "A player click failed: " + ex.GetType().Name);
                return;
            }
        }
    }

    public async Task ToggleShuffleAsync()
    {
        await ClickAsync("shuffle()");
    }

    public async Task ToggleLikeAsync()
    {
        await ClickAsync("like()");
    }

    public void Shutdown()
    {
        if (_idleTimer != null)
        {
            _idleTimer.Stop();
            _idleTimer.Tick -= IdleTimer_Tick;
            _idleTimer = null;
        }
        CoreWebView2Controller? controller = _controller;
        _controller = null;
        try
        {
            if (controller != null)
            {
                controller.CoreWebView2.NavigationCompleted -= Core_NavigationCompleted;
                controller.CoreWebView2.IsDocumentPlayingAudioChanged -= Core_AudioChanged;
#if !CROSSPLAT
                controller.CoreWebView2.ProcessFailed -= Core_ProcessFailed;
#endif
                controller.Close();
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException or System.Runtime.InteropServices.COMException)
        {
            App.Logger.WriteLine(LOG_IDENT, "The hidden player was already closed: " + ex.GetType().Name);
        }
#if !CROSSPLAT
        if (_environment != null)
            _environment.ProcessInfosChanged -= Environment_ProcessInfosChanged;
#endif
        _environment = null;
        _host?.Dispose();
        _host = null;
    }
}
