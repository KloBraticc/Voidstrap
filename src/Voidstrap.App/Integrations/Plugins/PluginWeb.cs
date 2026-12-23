using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using System.Windows;
#if !CROSSPLAT
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using System.Windows.Interop;
#endif

namespace Voidstrap.Integrations.Plugins;

internal static partial class PluginWeb
{
#if CROSSPLAT
    private const string LOG_IDENT = "PluginWeb";

    private static readonly Dictionary<string, List<IntPtr>> LinuxWindows = [];

    private static readonly List<Delegate> LinuxHandlers = [];

    private sealed record LinuxWebRequest(string Mod, HashSet<string> Hosts, string Url, string Title, double Width, double Height, bool Fullscreen, bool Docked, string[] Scripts);

    private static readonly object LinuxWebKitGate = new();

    private static readonly List<LinuxWebRequest> PendingLinuxWebRequests = [];

    private static IntPtr _linuxGtkLibrary;

    private static IntPtr _linuxWebKitLibrary;

    private static Task? _linuxWebKitInstallTask;

    private sealed class MacWebWindow : Window
    {
        private readonly string _start;

        private readonly HashSet<string> _hosts;

        private readonly string[] _scripts;

        private readonly Guid _profile;

        private Voidstrap.Platform.MacOS.MacOSWebView? _view;

        public string Mod { get; }

        public MacWebWindow(string mod, HashSet<string> hosts, string start, string[] scripts)
        {
            Mod = mod;
            _hosts = hosts;
            _start = start;
            _scripts = scripts.Where(script => script.Length > 0).ToArray();
            _profile = ProfileOf(mod);
            Background = System.Windows.Media.Brushes.Black;
            ContentRendered += OnHostReady;
            LayoutUpdated += OnHostReady;
            Activated += OnHostReady;
            SizeChanged += OnResized;
            Closed += OnClosed;
        }

        private void OnHostReady(object? sender, EventArgs e)
        {
            if (_view != null)
                return;
            try
            {
                nint native = Voidstrap.UI.MacWindowMode.ResolveNativeWindow(this);
                if (native == 0)
                    return;
                _view = new Voidstrap.Platform.MacOS.MacOSWebView(native, "", "", _scripts, 0, uri => IsAllowedFrame(uri, _hosts), _start, _profile, mainFrameOnly: false);
                Place();
            }
            catch (Exception ex)
            {
                App.Logger.WriteLine(LOG_IDENT, Mod + ": the web window could not start: " + ex.Message);
                Close();
            }
        }

        private void OnResized(object sender, SizeChangedEventArgs e) => Place();

        private void Place() => _view?.SetFrame(0, 0, ActualWidth, ActualHeight, true);

        private void OnClosed(object? sender, EventArgs e)
        {
            ContentRendered -= OnHostReady;
            LayoutUpdated -= OnHostReady;
            Activated -= OnHostReady;
            SizeChanged -= OnResized;
            Closed -= OnClosed;
            _view?.Dispose();
            _view = null;
            Untrack(Mod);
        }
    }

    private sealed class MacDockSurface : FrameworkElement, IDisposable
    {
        private readonly string _mod;

        private readonly HashSet<string> _hosts;

        private readonly string _start;

        private readonly string[] _scripts;

        private readonly Action _failed;

        private Voidstrap.Platform.MacOS.MacOSWebView? _view;

        private Window? _host;

        private Rect _lastRect = Rect.Empty;

        private bool _lastVisible;

        private bool _disposed;

        public MacDockSurface(string mod, HashSet<string> hosts, string start, string[] scripts, Action failed)
        {
            _mod = mod;
            _hosts = hosts;
            _start = start;
            _scripts = scripts.Where(script => script.Length > 0).ToArray();
            _failed = failed;
            Loaded += OnLoaded;
            LayoutUpdated += OnLayoutUpdated;
            IsVisibleChanged += OnIsVisibleChanged;
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            _host = Window.GetWindow(this);
            Sync();
        }

        private void OnLayoutUpdated(object? sender, EventArgs e) => Sync();

        private void OnIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e) => Sync();

        private void Sync()
        {
            if (_disposed || _host == null)
                return;
            if (_view == null && !TryCreate(_host))
                return;
            Rect rect = TransformToAncestor(_host).TransformBounds(new Rect(0, 0, ActualWidth, ActualHeight));
            bool visible = IsVisible && _host.IsVisible;
            if (rect == _lastRect && visible == _lastVisible)
                return;
            _lastRect = rect;
            _lastVisible = visible;
            _view?.SetFrame(rect.X, rect.Y, rect.Width, rect.Height, visible);
        }

        private bool TryCreate(Window host)
        {
            nint native = Voidstrap.UI.MacWindowMode.ResolveNativeWindow(host);
            if (native == 0)
                return false;
            try
            {
                _view = new Voidstrap.Platform.MacOS.MacOSWebView(native, "", "", _scripts, 0, uri => IsAllowedFrame(uri, _hosts), _start, ProfileOf(_mod), mainFrameOnly: false);
                return true;
            }
            catch (Exception ex)
            {
                App.Logger.WriteLine(LOG_IDENT, _mod + ": the docked page could not start: " + ex.Message);
                _failed();
                return false;
            }
        }

        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;
            Loaded -= OnLoaded;
            LayoutUpdated -= OnLayoutUpdated;
            IsVisibleChanged -= OnIsVisibleChanged;
            _view?.Dispose();
            _view = null;
            _host = null;
            GC.SuppressFinalize(this);
        }
    }

    private static Guid ProfileOf(string mod) => new(System.Security.Cryptography.MD5.HashData(System.Text.Encoding.UTF8.GetBytes(mod)));

    private sealed class LinuxDockSurface : FrameworkElement, IDisposable
    {
        private const uint PaintInterval = 33;

        private const int LowPriority = 300;

        private const int RevertToParent = 2;

        private readonly string _mod;

        private readonly HashSet<string> _hosts;

        private readonly string _start;

        private readonly string[] _scripts;

        private readonly Action _failed;

        private readonly List<Delegate> _owned = [];

        private Voidstrap.UI.LinuxWebKitInterop.GSourceFunc? _paint;

        private Window? _host;

        private Rect _lastRect = Rect.Empty;

        private uint _hostXid;

        private uint _childXid;

        private IntPtr _window;

        private IntPtr _view;

        private volatile bool _visible = true;

        private volatile bool _disposed;

        public LinuxDockSurface(string mod, HashSet<string> hosts, string start, string[] scripts, Action failed)
        {
            _mod = mod;
            _hosts = hosts;
            _start = start;
            _scripts = scripts;
            _failed = failed;
            Loaded += OnLoaded;
            LayoutUpdated += OnLayoutUpdated;
            IsVisibleChanged += OnIsVisibleChanged;
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            Loaded -= OnLoaded;
            _host = Window.GetWindow(this);
            _hostXid = _host == null ? 0 : (uint)Voidstrap.Platform.Linux.LinuxWindowInterop.FindOwnWindowByTitle(_host.Title ?? "");
            if (_host == null || _hostXid == 0)
            {
                App.Logger.WriteLine(LOG_IDENT, _mod + ": the Voidstrap window could not be found for the docked page");
                _failed();
                return;
            }
            _host.PreviewMouseDown += OnHostMouseDown;
            Rect rect = Measure(_host);
            _lastRect = rect;
            string data = PluginFiles.WebDataOf(_mod);
            Directory.CreateDirectory(data);
            Voidstrap.UI.LinuxWebPanel.Post(() => Create(data, rect));
        }

        private Rect Measure(Window host) => TransformToAncestor(host).TransformBounds(new Rect(0, 0, ActualWidth, ActualHeight));

        private void Create(string data, Rect rect)
        {
            if (_disposed)
                return;
            _view = CreateLinuxView(_mod, _hosts, _scripts, data, _owned);
            _window = Voidstrap.UI.LinuxWebKitInterop.gtk_window_new(Voidstrap.UI.LinuxWebKitInterop.GtkWindowPopup);
            Voidstrap.UI.LinuxWebKitInterop.gtk_window_set_decorated(_window, false);
            Resize(rect);
            Voidstrap.UI.LinuxWebKitInterop.PermissionHandler pressed = (_, _, _) =>
            {
                TakeFocus();
                return false;
            };
            Voidstrap.UI.LinuxWebKitInterop.LoadChangedHandler loaded = OnLoadChanged;
            _owned.AddRange([pressed, loaded]);
            lock (LinuxHandlers)
                LinuxHandlers.AddRange(_owned);
            Connect(_view, "button-press-event", pressed);
            Connect(_view, "load-changed", loaded);
            Voidstrap.UI.LinuxWebKitInterop.gtk_container_add(_window, _view);
            Voidstrap.UI.LinuxWebKitInterop.gtk_widget_realize(_window);
            Voidstrap.UI.LinuxWebKitInterop.gtk_widget_show_all(_window);
            IntPtr surface = Voidstrap.UI.LinuxWebKitInterop.gtk_widget_get_window(_window);
            _childXid = surface == IntPtr.Zero ? 0 : Voidstrap.UI.LinuxWebKitInterop.gdk_x11_window_get_xid(surface);
            if (_childXid == 0 || Voidstrap.UI.LinuxWebPanel.Display == IntPtr.Zero)
            {
                App.Logger.WriteLine(LOG_IDENT, _mod + ": the docked page could not be placed in the Voidstrap window");
                Dispatcher.BeginInvoke(_failed);
                return;
            }
            Embed(rect);
            Voidstrap.UI.LinuxWebKitInterop.webkit_web_view_load_uri(_view, _start);
            _paint = _ => Paint();
            Voidstrap.UI.LinuxWebKitInterop.g_timeout_add_full(LowPriority, PaintInterval, _paint, IntPtr.Zero, IntPtr.Zero);
        }

        private void Resize(Rect rect) =>
            Voidstrap.UI.LinuxWebKitInterop.gtk_window_resize(_window, Math.Max(1, (int)rect.Width), Math.Max(1, (int)rect.Height));

        private void Embed(Rect rect)
        {
            IntPtr display = Voidstrap.UI.LinuxWebPanel.Display;
            _ = Voidstrap.UI.LinuxWebKitInterop.XReparentWindow(display, _childXid, _hostXid, (int)rect.X, (int)rect.Y);
            _ = Voidstrap.UI.LinuxWebKitInterop.XFlush(display);
            Refresh(rect);
        }

        private void Refresh(Rect rect)
        {
            Voidstrap.UI.LinuxWebKitInterop.gtk_widget_hide(_window);
            Resize(rect);
            Voidstrap.UI.LinuxWebKitInterop.gtk_window_move(_window, (int)rect.X, (int)rect.Y);
            if (!_visible)
                return;
            Voidstrap.UI.LinuxWebKitInterop.gtk_widget_show_all(_window);
            Voidstrap.UI.LinuxWebKitInterop.gtk_widget_queue_draw(_view);
        }

        private void OnLoadChanged(IntPtr view, int loadEvent, IntPtr data)
        {
            if (loadEvent == Voidstrap.UI.LinuxWebPanel.WebKitLoadFinished && !_disposed && _childXid != 0)
                Refresh(_lastRect);
        }

        private bool Paint()
        {
            if (_disposed || _window == IntPtr.Zero)
                return false;
            IntPtr surface = Voidstrap.UI.LinuxWebKitInterop.gtk_widget_get_window(_window);
            if (surface != IntPtr.Zero && _visible)
            {
                Voidstrap.UI.LinuxWebKitInterop.gdk_window_invalidate_rect(surface, IntPtr.Zero, true);
                Voidstrap.UI.LinuxWebKitInterop.gdk_window_process_updates(surface, true);
            }
            return true;
        }

        private void TakeFocus()
        {
            if (_disposed || _childXid == 0)
                return;
            _ = Voidstrap.UI.LinuxWebKitInterop.XSetInputFocus(Voidstrap.UI.LinuxWebPanel.Display, _childXid, RevertToParent, 0);
            _ = Voidstrap.UI.LinuxWebKitInterop.XFlush(Voidstrap.UI.LinuxWebPanel.Display);
            Voidstrap.UI.LinuxWebKitInterop.gtk_widget_grab_focus(_view);
        }

        private void OnHostMouseDown(object sender, System.Windows.Input.MouseButtonEventArgs e) => Voidstrap.UI.LinuxWebPanel.Post(ReturnFocus);

        private void ReturnFocus()
        {
            if (_hostXid == 0)
                return;
            _ = Voidstrap.UI.LinuxWebKitInterop.XSetInputFocus(Voidstrap.UI.LinuxWebPanel.Display, _hostXid, RevertToParent, 0);
            _ = Voidstrap.UI.LinuxWebKitInterop.XFlush(Voidstrap.UI.LinuxWebPanel.Display);
        }

        private void OnLayoutUpdated(object? sender, EventArgs e)
        {
            if (_disposed || _host == null || !IsLoaded)
                return;
            Rect rect = Measure(_host);
            if (rect == _lastRect)
                return;
            _lastRect = rect;
            Move(rect);
        }

        private void OnIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            _visible = IsVisible;
            Move(_lastRect);
        }

        private void Move(Rect rect) =>
            Voidstrap.UI.LinuxWebPanel.Post(() =>
            {
                if (_disposed || _window == IntPtr.Zero || _childXid == 0)
                    return;
                Refresh(rect);
            });

        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;
            Loaded -= OnLoaded;
            LayoutUpdated -= OnLayoutUpdated;
            IsVisibleChanged -= OnIsVisibleChanged;
            if (_host != null)
                _host.PreviewMouseDown -= OnHostMouseDown;
            _host = null;
            Voidstrap.UI.LinuxWebPanel.Post(() =>
            {
                ReturnFocus();
                if (_window != IntPtr.Zero)
                    Voidstrap.UI.LinuxWebKitInterop.gtk_widget_destroy(_window);
                _window = IntPtr.Zero;
                lock (LinuxHandlers)
                    foreach (Delegate handler in _owned)
                        LinuxHandlers.Remove(handler);
            });
            GC.SuppressFinalize(this);
        }
    }

    private const string AdShim = """
        (function () {
          const bad = /(^|\.)(nitropay\.com|doubleclick\.net|googlesyndication\.com|googletagmanager\.com|google-analytics\.com|googleadservices\.com|adnxs\.com|amazon-adsystem\.com|rubiconproject\.com|pubmatic\.com|criteo\.com)$/i;
          const blocked = u => { try { return bad.test(new URL(u, location.href).hostname); } catch { return false; } };
          for (const proto of [HTMLScriptElement.prototype, HTMLIFrameElement.prototype, HTMLImageElement.prototype]) {
            const d = Object.getOwnPropertyDescriptor(proto, 'src');
            Object.defineProperty(proto, 'src', { get: d.get, set(v) { if (!blocked(v)) d.set.call(this, v); }, configurable: true });
          }
          const attr = Element.prototype.setAttribute;
          Element.prototype.setAttribute = function (n, v) { if (String(n).toLowerCase() === 'src' && blocked(v)) return; return attr.call(this, n, v); };
          const f = window.fetch;
          window.fetch = function (u, o) { const t = typeof u === 'string' ? u : u && u.url; return blocked(t) ? Promise.reject(new TypeError('blocked')) : f.call(this, u, o); };
          window.open = function () { return null; };
        })();
        """;

    private static bool IsAllowedFrame(string uri, HashSet<string> hosts) =>
        uri.StartsWith("about:", StringComparison.OrdinalIgnoreCase)
        || uri.StartsWith("blob:https://", StringComparison.OrdinalIgnoreCase)
        || IsAllowedUrl(uri, hosts);

    public static JsonObject Open(PluginManifest manifest, JsonObject request)
    {
        WebRequest page = Read(manifest, request);
        if (page.Refused != null)
            return page.Refused;
        string mod = manifest.Name;
        string[] scripts = [AdShim, CssScript(page.Css)];
        if (Voidstrap.Utility.Platform.IsMacOS)
        {
            if (page.Docked)
                return OpenDocked(new PluginWebDock.Request(mod, page.Title, page.Width, failed => new MacDockSurface(mod, page.Hosts, page.Url, scripts, failed)));
            Track(mod);
            Application.Current?.Dispatcher.BeginInvoke(
                new Action(() =>
                {
                    MacWebWindow window = new(mod, page.Hosts, page.Url, scripts)
                    {
                        Title = mod + ": " + page.Title,
                        Width = page.Width,
                        Height = page.Height,
                        WindowState = page.Fullscreen ? System.Windows.WindowState.Maximized : System.Windows.WindowState.Normal,
                    };
                    window.Show();
                })
            );
            return Opened(docked: false);
        }
        LinuxWebRequest linuxRequest = new(mod, page.Hosts, page.Url, page.Title, page.Width, page.Height, page.Fullscreen, page.Docked, scripts);
        if (EnsureLinuxWebKit())
            return StartLinux(linuxRequest);
        if (!Voidstrap.Utility.Platform.IsLinux)
        {
            App.Logger.WriteLine(LOG_IDENT, mod + ": WebKitGTK is not installed on this system");
            return Refused("WebKitGTK is not installed on this system");
        }
        QueueLinuxWebRequest(linuxRequest);
        return Opened(page.Docked);
    }

    private static JsonObject StartLinux(LinuxWebRequest request)
    {
        if (!Voidstrap.UI.LinuxWebPanel.EnsureGtk())
        {
            App.Logger.WriteLine(LOG_IDENT, request.Mod + ": the GTK web page could not start in this desktop session");
            return Refused("the web page could not start in this desktop session");
        }
        if (request.Docked)
            return OpenDocked(new PluginWebDock.Request(request.Mod, request.Title, request.Width, failed => new LinuxDockSurface(request.Mod, request.Hosts, request.Url, request.Scripts, failed)));
        Track(request.Mod);
        string data = PluginFiles.WebDataOf(request.Mod);
        Directory.CreateDirectory(data);
        Voidstrap.UI.LinuxWebPanel.Post(() => OpenLinux(request, data));
        App.Logger.WriteLine("VoidstrapMods", request.Mod + ": opened a web window");
        return Opened(docked: false);
    }

    private static bool EnsureLinuxWebKit()
    {
        lock (LinuxWebKitGate)
        {
            if (_linuxWebKitLibrary == IntPtr.Zero && Voidstrap.UI.LinuxWebPanel.EnsureWebKit())
                NativeLibrary.TryLoad(Voidstrap.UI.LinuxWebKitInterop.WebKit, out _linuxWebKitLibrary);
            if (_linuxGtkLibrary == IntPtr.Zero)
                NativeLibrary.TryLoad(Voidstrap.UI.LinuxWebKitInterop.Gtk, out _linuxGtkLibrary);
            return _linuxGtkLibrary != IntPtr.Zero && _linuxWebKitLibrary != IntPtr.Zero;
        }
    }

    private static void QueueLinuxWebRequest(LinuxWebRequest request)
    {
        TaskCompletionSource completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (LinuxWebKitGate)
        {
            PendingLinuxWebRequests.Add(request);
            if (_linuxWebKitInstallTask != null)
                return;
            _linuxWebKitInstallTask = completion.Task;
        }

        _ = InstallLinuxWebKitAndOpenAsync(completion);
    }

    private static async Task InstallLinuxWebKitAndOpenAsync(TaskCompletionSource completion)
    {
        List<LinuxWebRequest> requests = [];
        try
        {
            App.Logger.WriteLine(LOG_IDENT, "WebKitGTK is missing, installing the Linux web runtime");
            Voidstrap.Platform.OperationResult installed = await Voidstrap.Platform.Linux.LinuxInstallationUpdates
                .InstallWebKitPrerequisiteAsync(new Voidstrap.Core.SystemProcessService())
                .ConfigureAwait(false);
            if (!installed.Succeeded)
            {
                App.Logger.WriteLine(LOG_IDENT, "The Linux web runtime could not be prepared: " + installed.Failure?.Message);
                return;
            }
            if (!EnsureLinuxWebKit())
            {
                App.Logger.WriteLine(LOG_IDENT, "WebKitGTK remained unavailable after installation");
                return;
            }
            if (!Voidstrap.UI.LinuxWebPanel.EnsureGtk())
            {
                App.Logger.WriteLine(LOG_IDENT, "GTK could not start in this desktop session");
                return;
            }

            lock (LinuxWebKitGate)
            {
                requests = PendingLinuxWebRequests.ToList();
                PendingLinuxWebRequests.Clear();
                _linuxWebKitInstallTask = null;
            }
            if (Application.Current?.Dispatcher is { HasShutdownStarted: false } dispatcher)
                await dispatcher.InvokeAsync(() =>
                {
                    foreach (LinuxWebRequest request in requests)
                        StartLinux(request);
                });
        }
        catch (Exception ex)
        {
            App.Logger.WriteLine(LOG_IDENT, "The Linux web runtime setup failed: " + ex.Message);
        }
        finally
        {
            lock (LinuxWebKitGate)
            {
                if (ReferenceEquals(_linuxWebKitInstallTask, completion.Task))
                {
                    PendingLinuxWebRequests.Clear();
                    _linuxWebKitInstallTask = null;
                }
            }
            completion.TrySetResult();
        }
    }

    private static IntPtr CreateLinuxView(string mod, HashSet<string> hosts, string[] scripts, string data, List<Delegate> owned)
    {
        IntPtr manager = Voidstrap.UI.LinuxWebKitInterop.webkit_website_data_manager_new("base-data-directory", data, "base-cache-directory", Path.Combine(data, "cache"), IntPtr.Zero);
        IntPtr view = Voidstrap.UI.LinuxWebKitInterop.webkit_web_view_new_with_context(Voidstrap.UI.LinuxWebKitInterop.webkit_web_context_new_with_website_data_manager(manager));
        IntPtr settings = Voidstrap.UI.LinuxWebKitInterop.webkit_web_view_get_settings(view);
        Voidstrap.UI.LinuxWebKitInterop.webkit_settings_set_enable_developer_extras(settings, false);
        Voidstrap.UI.LinuxWebKitInterop.webkit_settings_set_javascript_can_open_windows_automatically(settings, false);
        Voidstrap.UI.LinuxWebKitInterop.webkit_settings_set_hardware_acceleration_policy(settings, 2);
        IntPtr content = Voidstrap.UI.LinuxWebKitInterop.webkit_web_view_get_user_content_manager(view);
        foreach (string source in scripts.Where(script => script.Length > 0))
            Voidstrap.UI.LinuxWebKitInterop.webkit_user_content_manager_add_script(content, Voidstrap.UI.LinuxWebKitInterop.webkit_user_script_new(source, 0, 0, IntPtr.Zero, IntPtr.Zero));
        Voidstrap.UI.LinuxWebKitInterop.DecidePolicyHandler policy = (_, decision, type, _) => DecideLinux(mod, hosts, decision, type);
        Voidstrap.UI.LinuxWebKitInterop.ContextMenuHandler menu = (_, _, _, _, _) => true;
        Voidstrap.UI.LinuxWebKitInterop.PermissionHandler permission = (_, permissionRequest, _) =>
        {
            Voidstrap.UI.LinuxWebKitInterop.webkit_permission_request_deny(permissionRequest);
            return true;
        };
        owned.AddRange([policy, menu, permission]);
        Connect(view, "decide-policy", policy);
        Connect(view, "context-menu", menu);
        Connect(view, "permission-request", permission);
        return view;
    }

    private static void OpenLinux(LinuxWebRequest request, string data)
    {
        string mod = request.Mod;
        List<Delegate> owned = [];
        IntPtr view = CreateLinuxView(mod, request.Hosts, request.Scripts, data, owned);
        IntPtr window = Voidstrap.UI.LinuxWebKitInterop.gtk_window_new(0);
        Voidstrap.UI.LinuxWebKitInterop.DestroyHandler destroyed = (_, _) =>
        {
            lock (LinuxWindows)
            {
                if (LinuxWindows.TryGetValue(mod, out List<IntPtr>? open))
                {
                    open.Remove(window);
                    if (open.Count == 0)
                        LinuxWindows.Remove(mod);
                }
            }
            Untrack(mod);
            lock (LinuxHandlers)
                foreach (Delegate handler in owned)
                    LinuxHandlers.Remove(handler);
        };
        owned.Add(destroyed);
        lock (LinuxHandlers)
            LinuxHandlers.AddRange(owned);
        Connect(window, "destroy", destroyed);
        Voidstrap.UI.LinuxWebKitInterop.gtk_window_set_title(window, mod + ": " + request.Title);
        Voidstrap.UI.LinuxWebKitInterop.gtk_window_resize(window, (int)request.Width, (int)request.Height);
        Voidstrap.UI.LinuxWebKitInterop.gtk_container_add(window, view);
        if (request.Fullscreen)
            Voidstrap.UI.LinuxWebKitInterop.gtk_window_fullscreen(window);
        Voidstrap.UI.LinuxWebKitInterop.gtk_widget_show_all(window);
        Voidstrap.UI.LinuxWebKitInterop.webkit_web_view_load_uri(view, request.Url);
        lock (LinuxWindows)
        {
            if (!LinuxWindows.TryGetValue(mod, out List<IntPtr>? list))
                LinuxWindows[mod] = list = [];
            list.Add(window);
        }
    }

    private static void Connect(IntPtr target, string signal, Delegate handler) =>
        Voidstrap.UI.LinuxWebKitInterop.g_signal_connect_data(target, signal, Marshal.GetFunctionPointerForDelegate(handler), IntPtr.Zero, IntPtr.Zero, 0);

    private static bool DecideLinux(string mod, HashSet<string> hosts, IntPtr decision, int type)
    {
        bool allowed = false;
        if (type == 0)
        {
            IntPtr action = Voidstrap.UI.LinuxWebKitInterop.webkit_navigation_policy_decision_get_navigation_action(decision);
            IntPtr request = action == IntPtr.Zero ? IntPtr.Zero : Voidstrap.UI.LinuxWebKitInterop.webkit_navigation_action_get_request(action);
            string? uri = request == IntPtr.Zero ? null : Marshal.PtrToStringUTF8(Voidstrap.UI.LinuxWebKitInterop.webkit_uri_request_get_uri(request));
            allowed = uri != null && IsAllowedFrame(uri, hosts);
        }
        else if (type == 2)
        {
            allowed = Voidstrap.UI.LinuxWebKitInterop.webkit_response_policy_decision_is_mime_type_supported(decision);
        }
        if (allowed)
            return false;
        App.Logger.WriteLine("VoidstrapMods", mod + ": blocked a web window navigation, popup or download");
        Voidstrap.UI.LinuxWebKitInterop.webkit_policy_decision_ignore(decision);
        return true;
    }

    private static void CloseWindows(string mod)
    {
        if (Voidstrap.Utility.Platform.IsMacOS)
        {
            Application.Current?.Dispatcher.BeginInvoke(
                new Action(() =>
                {
                    foreach (MacWebWindow window in Application.Current.Windows.OfType<MacWebWindow>().Where(window => window.Mod == mod).ToList())
                        window.Close();
                })
            );
            return;
        }
        lock (LinuxWebKitGate)
            PendingLinuxWebRequests.RemoveAll(request => request.Mod == mod);
        bool hasWindows;
        lock (LinuxWindows)
            hasWindows = LinuxWindows.Count > 0;
        if (Voidstrap.Utility.Platform.UsesLinuxHost && hasWindows)
            Voidstrap.UI.LinuxWebPanel.Post(() =>
            {
                List<IntPtr>? snapshot;
                lock (LinuxWindows)
                    snapshot = LinuxWindows.TryGetValue(mod, out List<IntPtr>? open) ? open.ToList() : null;
                if (snapshot != null)
                    foreach (IntPtr window in snapshot)
                        Voidstrap.UI.LinuxWebKitInterop.gtk_widget_destroy(window);
            });
    }
#else
    private sealed class WebSurface : System.Windows.Controls.Border, IDisposable
    {
        private readonly string _mod;

        private readonly HashSet<string> _hosts;

        private readonly string _start;

        private readonly string _dataFolder;

        private readonly string _css;

        private readonly Action _failed;

        private readonly WebView2 _view = new();

        private CoreWebView2? _core;

        private bool _started;

        private bool _disposed;

        private int _crashes;

        private int _blockedLogs;

        public event Action<bool>? PageFullscreenChanged;

        public WebSurface(string mod, HashSet<string> hosts, string start, string css, Action failed)
        {
            _mod = mod;
            _hosts = hosts;
            _start = start;
            _dataFolder = PluginFiles.WebDataOf(mod);
            _css = css;
            _failed = failed;
            Background = System.Windows.Media.Brushes.Black;
            Child = _view;
            Loaded += OnLoaded;
        }

        public void SetMemoryTarget(CoreWebView2MemoryUsageTargetLevel level)
        {
            if (_core != null)
                _core.MemoryUsageTargetLevel = level;
        }

        private async void OnLoaded(object sender, RoutedEventArgs e)
        {
            if (_started)
                return;
            _started = true;
            try
            {
                Directory.CreateDirectory(_dataFolder);
                CoreWebView2EnvironmentOptions options = new(
                    "--force_high_performance_gpu --enable-gpu-rasterization --disable-renderer-backgrounding --disable-background-timer-throttling --disable-features=CalculateNativeWinOcclusion,Translate,OptimizationHints,MediaRouter,AutofillServerCommunication,SpareRendererForSitePerProcess --disable-sync --disable-extensions --disable-background-networking --disable-component-update --disable-default-apps --no-first-run --no-default-browser-check --process-per-site --renderer-process-limit=2 --js-flags=--max-old-space-size=4096 --host-resolver-rules=\"MAP * ~NOTFOUND, " + string.Join(", ", _hosts.Select(host => "EXCLUDE " + host)) + "\""
                );
                CoreWebView2Environment environment = await CoreWebView2Environment.CreateAsync(null, _dataFolder, options);
                await _view.EnsureCoreWebView2Async(environment);
                if (_disposed)
                    return;
                _core = _view.CoreWebView2;
                CoreWebView2Settings settings = _core.Settings;
                settings.AreDevToolsEnabled = false;
                settings.AreHostObjectsAllowed = false;
                settings.IsWebMessageEnabled = false;
                settings.IsPasswordAutosaveEnabled = false;
                settings.IsGeneralAutofillEnabled = false;
                settings.AreDefaultContextMenusEnabled = false;
                settings.AreBrowserAcceleratorKeysEnabled = false;
                settings.IsStatusBarEnabled = false;
                settings.IsZoomControlEnabled = false;
                settings.IsBuiltInErrorPageEnabled = false;
                _view.DefaultBackgroundColor = System.Drawing.Color.Black;
                _core.NavigationStarting += OnNavigationStarting;
                _core.FrameNavigationStarting += OnFrameNavigationStarting;
                foreach (string host in AdHosts)
                {
                    _core.AddWebResourceRequestedFilter("*://" + host + "/*", CoreWebView2WebResourceContext.All);
                    _core.AddWebResourceRequestedFilter("*://*." + host + "/*", CoreWebView2WebResourceContext.All);
                }
                _core.ProcessFailed += OnProcessFailed;
                _core.ContainsFullScreenElementChanged += OnPageFullscreen;
                _core.WebResourceRequested += OnResourceRequested;
                if (_css.Length > 0)
                    await _core.AddScriptToExecuteOnDocumentCreatedAsync(CssScript(_css));
                if (_disposed)
                    return;
                _core.NewWindowRequested += OnNewWindow;
                _core.DownloadStarting += OnDownload;
                _core.PermissionRequested += OnPermission;
                _core.Navigate(_start);
            }
            catch (Exception) when (_disposed) { }
            catch (Exception ex)
            {
                App.Logger.WriteLine("VoidstrapMods", _mod + ": the web page could not start: " + ex.Message);
                _failed();
            }
        }

        private void OnNavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs e)
        {
            if (!IsAllowedUrl(e.Uri, _hosts))
            {
                e.Cancel = true;
                if (_blockedLogs++ < 5)
                    App.Logger.WriteLine("VoidstrapMods", _mod + ": blocked a web window navigation to a host outside its list");
            }
        }

        private void OnFrameNavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs e)
        {
            if (e.Uri.StartsWith("about:", StringComparison.OrdinalIgnoreCase) || e.Uri.StartsWith("blob:https://", StringComparison.OrdinalIgnoreCase))
                return;
            OnNavigationStarting(sender, e);
        }

        private void OnResourceRequested(object? sender, CoreWebView2WebResourceRequestedEventArgs e)
        {
            if (Uri.TryCreate(e.Request.Uri, UriKind.Absolute, out Uri? uri) && AdHosts.Any(host => uri.Host == host || uri.Host.EndsWith("." + host, StringComparison.OrdinalIgnoreCase)))
                e.Response = _core!.Environment.CreateWebResourceResponse(null, 403, "Blocked", "");
        }

        private void OnProcessFailed(object? sender, CoreWebView2ProcessFailedEventArgs e)
        {
            App.Logger.WriteLine("VoidstrapMods", _mod + ": web window process failed: " + e.ProcessFailedKind + ", " + e.Reason + ", exit code " + e.ExitCode);
            if (e.ProcessFailedKind == CoreWebView2ProcessFailedKind.BrowserProcessExited)
            {
                Dispatcher.BeginInvoke(_failed);
                return;
            }
            if (e.ProcessFailedKind is CoreWebView2ProcessFailedKind.RenderProcessExited or CoreWebView2ProcessFailedKind.RenderProcessUnresponsive && _crashes++ < 3)
                Dispatcher.BeginInvoke(new Action(() => _core?.Reload()));
        }

        private void OnPageFullscreen(object? sender, object e)
        {
            if (_core != null)
                PageFullscreenChanged?.Invoke(_core.ContainsFullScreenElement);
        }

        private void OnNewWindow(object? sender, CoreWebView2NewWindowRequestedEventArgs e) => e.Handled = true;

        private void OnDownload(object? sender, CoreWebView2DownloadStartingEventArgs e)
        {
            e.Cancel = true;
            App.Logger.WriteLine("VoidstrapMods", _mod + ": blocked a download in a web window");
        }

        private void OnPermission(object? sender, CoreWebView2PermissionRequestedEventArgs e) => e.State = CoreWebView2PermissionState.Deny;

        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;
            Loaded -= OnLoaded;
            if (_core != null)
            {
                _core.NavigationStarting -= OnNavigationStarting;
                _core.FrameNavigationStarting -= OnFrameNavigationStarting;
                _core.WebResourceRequested -= OnResourceRequested;
                _core.ProcessFailed -= OnProcessFailed;
                _core.ContainsFullScreenElementChanged -= OnPageFullscreen;
                _core.NewWindowRequested -= OnNewWindow;
                _core.DownloadStarting -= OnDownload;
                _core.PermissionRequested -= OnPermission;
                _core = null;
            }
            _view.Dispose();
            GC.SuppressFinalize(this);
        }
    }

    private sealed class WebWindow : Window
    {
        private readonly WebSurface _surface;

        private HwndSource? _source;

        private bool _fullscreen;

        private System.Windows.WindowState _stateBeforeFullscreen = System.Windows.WindowState.Normal;

        public string Mod { get; }

        public WebWindow(string mod, HashSet<string> hosts, string start, string css, bool fullscreen)
        {
            Mod = mod;
            _surface = new WebSurface(mod, hosts, start, css, Close);
            _surface.PageFullscreenChanged += OnPageFullscreen;
            Content = _surface;
            SourceInitialized += OnSourceInitialized;
            Activated += OnActivated;
            Deactivated += OnDeactivated;
            Closed += OnClosed;
            if (fullscreen)
                ToggleFullscreen();
        }

        private void OnPageFullscreen(bool wanted)
        {
            if (wanted != _fullscreen)
                ToggleFullscreen();
        }

        private void ToggleFullscreen()
        {
            _fullscreen = !_fullscreen;
            if (_fullscreen)
            {
                _stateBeforeFullscreen = WindowState;
                WindowState = System.Windows.WindowState.Normal;
                WindowStyle = WindowStyle.None;
                WindowState = System.Windows.WindowState.Maximized;
            }
            else
            {
                WindowStyle = WindowStyle.SingleBorderWindow;
                WindowState = _stateBeforeFullscreen;
            }
        }

        private void OnSourceInitialized(object? sender, EventArgs e)
        {
            _source = HwndSource.FromHwnd(new WindowInteropHelper(this).Handle);
            _source?.AddHook(OnWindowMessage);
        }

        private void OnActivated(object? sender, EventArgs e)
        {
            RegisterHotKey(new WindowInteropHelper(this).Handle, FullscreenHotKey, 0, VirtualKeyF11);
            _surface.SetMemoryTarget(CoreWebView2MemoryUsageTargetLevel.Normal);
        }

        private void OnDeactivated(object? sender, EventArgs e)
        {
            UnregisterHotKey(new WindowInteropHelper(this).Handle, FullscreenHotKey);
            _surface.SetMemoryTarget(CoreWebView2MemoryUsageTargetLevel.Low);
        }

        private IntPtr OnWindowMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (message == WindowMessageHotKey && wParam == FullscreenHotKey)
            {
                ToggleFullscreen();
                handled = true;
            }
            return IntPtr.Zero;
        }

        private void OnClosed(object? sender, EventArgs e)
        {
            Closed -= OnClosed;
            SourceInitialized -= OnSourceInitialized;
            Activated -= OnActivated;
            Deactivated -= OnDeactivated;
            UnregisterHotKey(new WindowInteropHelper(this).Handle, FullscreenHotKey);
            _source?.RemoveHook(OnWindowMessage);
            _surface.PageFullscreenChanged -= OnPageFullscreen;
            _surface.Dispose();
            Untrack(Mod);
        }
    }

    private const int FullscreenHotKey = 0x5646;

    private const int WindowMessageHotKey = 0x0312;

    private const uint VirtualKeyF11 = 0x7A;

    [LibraryImport("user32.dll", EntryPoint = "RegisterHotKey")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint key);

    [LibraryImport("user32.dll", EntryPoint = "UnregisterHotKey")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool UnregisterHotKey(IntPtr window, int id);

    private static readonly string[] AdHosts =
    [
        "nitropay.com",
        "doubleclick.net",
        "googlesyndication.com",
        "googletagmanager.com",
        "google-analytics.com",
        "googleadservices.com",
        "adnxs.com",
        "amazon-adsystem.com",
        "rubiconproject.com",
        "pubmatic.com",
        "criteo.com",
    ];

#endif

    private static string CssScript(string css) =>
        css.Length == 0
            ? ""
            : "(css=>{if(window!==window.top)return;try{const sheet=new CSSStyleSheet();sheet.replaceSync(css);document.adoptedStyleSheets=[...document.adoptedStyleSheets,sheet];}catch{const style=document.createElement('style');style.textContent=css;const add=()=>{if(!style.isConnected)(document.head||document.documentElement).appendChild(style);};add();document.addEventListener('DOMContentLoaded',add);window.addEventListener('load',add);}})("
                + System.Text.Json.JsonSerializer.Serialize(css)
                + ");";

    private static bool IsAllowedUrl(string url, HashSet<string> hosts) =>
        Uri.TryCreate(url, UriKind.Absolute, out Uri? uri)
        && uri.Scheme == Uri.UriSchemeHttps
        && hosts.Contains(uri.Host)
        && !uri.Host.EndsWith("roblox.com", StringComparison.OrdinalIgnoreCase)
        && !PluginNative.IsCollectingHost(uri.Host);

    private static readonly Dictionary<string, int> OpenWindows = new(StringComparer.Ordinal);

    private static void Track(string mod)
    {
        lock (OpenWindows)
            OpenWindows[mod] = OpenWindows.GetValueOrDefault(mod) + 1;
    }

    private static void Untrack(string mod)
    {
        lock (OpenWindows)
            if (OpenWindows.TryGetValue(mod, out int count))
            {
                if (count > 1)
                    OpenWindows[mod] = count - 1;
                else
                    OpenWindows.Remove(mod);
            }
    }

    private static JsonObject Opened(bool docked) =>
        new()
        {
            ["ok"] = true,
            ["reason"] = "",
            ["docked"] = docked,
        };

    private static JsonObject Refused(string reason) =>
        new()
        {
            ["ok"] = false,
            ["reason"] = reason,
            ["docked"] = false,
        };

    private static JsonObject OpenDocked(PluginWebDock.Request request) =>
        PluginWebDock.Open(request) is { } reason ? Refused(reason) : Opened(docked: true);

    public static bool Close(string mod)
    {
        bool open = PluginWebDock.IsOpen(mod);
        lock (OpenWindows)
            open |= OpenWindows.ContainsKey(mod);
        CloseFor(mod);
        return open;
    }

    public static void CloseFor(string mod)
    {
        PluginWebDock.Close(mod);
        CloseWindows(mod);
    }

#if !CROSSPLAT
    public static JsonObject Open(PluginManifest manifest, JsonObject request)
    {
        WebRequest page = Read(manifest, request);
        if (page.Refused != null)
            return page.Refused;
        string mod = manifest.Name;
        if (page.Docked)
            return OpenDocked(new PluginWebDock.Request(mod, page.Title, page.Width, failed => new WebSurface(mod, page.Hosts, page.Url, page.Css, failed)));
        Track(mod);
        Application.Current?.Dispatcher.BeginInvoke(
            new Action(() =>
            {
                WebWindow window = new(mod, page.Hosts, page.Url, page.Css, page.Fullscreen)
                {
                    Title = mod + ": " + page.Title,
                    Width = page.Width,
                    Height = page.Height,
                };
                window.Show();
            })
        );
        App.Logger.WriteLine("VoidstrapMods", mod + ": opened a web window");
        return Opened(docked: false);
    }

    private static void CloseWindows(string mod) =>
        Application.Current?.Dispatcher.BeginInvoke(
            new Action(() =>
            {
                foreach (WebWindow window in Application.Current.Windows.OfType<WebWindow>().Where(window => window.Mod == mod).ToList())
                    window.Close();
            })
        );
#endif

    private sealed record WebRequest(
        string Url,
        HashSet<string> Hosts,
        string Title,
        double Width,
        double Height,
        string Css,
        bool Fullscreen,
        bool Docked,
        JsonObject? Refused
    );

    private static WebRequest Read(PluginManifest manifest, JsonObject request)
    {
        string url = request["url"]?.ToString() ?? "";
        HashSet<string> hosts = new(manifest.NetworkHosts, StringComparer.OrdinalIgnoreCase);
        string css = request["css"]?.ToString() ?? "";
        string dock = request["dock"]?.ToString() ?? "";
        bool docked = dock.Length > 0;
        string? reason = null;
        if (!IsAllowedUrl(url, hosts))
            reason = "the url must be https, its host listed under network in plugin.json, and never roblox.com";
        else if (url.Length > 512 || (new Uri(url).Query.Length > 64 && !ModLibraryReview.AllowedHosts.Contains(new Uri(url).Host)))
            reason = "the url is too long, sites outside the trusted list allow a query of 64 characters at most";
        else if (css.Contains("url(", StringComparison.OrdinalIgnoreCase) || css.Contains("@import", StringComparison.OrdinalIgnoreCase) || css.Contains("http", StringComparison.OrdinalIgnoreCase) || css.Contains("image-set", StringComparison.OrdinalIgnoreCase))
            reason = "css cannot load anything from other addresses";
        else if (css.Length > 8000)
            reason = "css can be at most 8000 characters";
        else if (docked && dock != "right")
            reason = "dock can only be right";
        double? width = request["width"] is JsonValue w && w.TryGetValue(out double wide) ? wide : null;
        return new WebRequest(
            url,
            hosts,
            request["title"]?.ToString() ?? manifest.Name,
            docked ? Math.Clamp(width ?? PluginWebDock.DefaultWidth, PluginWebDock.MinWidth, PluginWebDock.MaxWidth) : Math.Clamp(width ?? 900, 240, 2400),
            request["height"] is JsonValue h && h.TryGetValue(out double tall) ? Math.Clamp(tall, 200, 1600) : 620,
            css,
            request["fullscreen"] is JsonValue full && full.TryGetValue(out bool wantFull) && wantFull,
            docked,
            reason == null ? null : Refused(reason)
        );
    }
}
