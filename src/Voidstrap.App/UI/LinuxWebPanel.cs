using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using static Voidstrap.UI.LinuxWebKitInterop;

namespace Voidstrap.UI;

internal sealed class LinuxWebPanel : FrameworkElement, IDisposable
{
    private static readonly object StartLock = new();

    private static readonly List<GSourceFunc> PendingCallbacks = new();

    private static readonly Dictionary<string, IntPtr> WebContexts = new(StringComparer.Ordinal);

    private static Thread? _gtkThread;

    private static bool _gtkReady;

    private static bool _webKitReady;

    private static Task<bool>? _webKitInstallTask;

    private const int RtldLazyGlobal = 0x101;

    private const int HardwareAccelerationNever = 2;

    private const uint PaintInterval = 33;

    private const int PaintPriority = 300;

    private const int CrashesPerMinute = 3;

    private const int WebKitProcessTerminatedByApi = 2;

    internal const int WebKitLoadFinished = 3;

    private static IntPtr _display;

    private readonly List<Delegate> _handlers = new();

    private IntPtr _window;

    private IntPtr _view;

    private uint _childXid;

    private uint _hostXid;

    private bool _disposed;

    private bool _created;

    private long _requestedAt;

    private Rect _lastRect;

    public required string Source { get; init; }

    public string? AccentColor { get; set; }

    public string? ThemeFolder { get; set; }

    public Voidstrap.UI.Elements.Bootstrapper.CustomDialog? Owner { get; set; }

    public bool AllowDrag { get; set; }

    public LinuxWebPanel()
    {
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        LayoutUpdated += OnLayoutUpdated;
    }

    internal static IntPtr Display => _display;

    public static bool IsSupported => Voidstrap.Utility.Platform.UsesLinuxHost && EnsureGtk();

    internal static bool EnsureWebKit()
    {
        if (!Voidstrap.Utility.Platform.UsesLinuxHost)
            return false;
        if (_webKitReady)
            return true;

        lock (StartLock)
        {
            if (_webKitReady)
                return true;

            ClearEglBlockSymlinks();
            PreloadSystemEgl();
            if (NativeLibrary.TryLoad(WebKit, out _))
            {
                _webKitReady = true;
                return true;
            }

            return false;
        }
    }

    internal static async Task<bool> EnsureWebKitInstalledAsync()
    {
        if (_webKitReady || await Task.Run(EnsureWebKit))
            return true;

        Task<bool> install;
        lock (StartLock)
        {
            install = _webKitReady ? Task.FromResult(true) : _webKitInstallTask ??= InstallWebKitAsync();
        }

        return await install;
    }

    private static async Task<bool> InstallWebKitAsync()
    {
        const string LOG_IDENT = "LinuxWebPanel::InstallWebKitAsync";
        try
        {
            App.Logger?.WriteLine(LOG_IDENT, "WebKitGTK 4.1 is missing, installing it automatically");
            Voidstrap.Platform.OperationResult result = await Voidstrap.Platform.Linux.LinuxInstallationUpdates
                .InstallWebKitPrerequisiteAsync(new Voidstrap.Core.SystemProcessService())
                .ConfigureAwait(false);
            if (!result.Succeeded)
            {
                App.Logger?.WriteWarning(LOG_IDENT, "WebKitGTK 4.1 could not be installed: " + (result.Failure?.Message ?? "unknown error"));
                return false;
            }

            bool loaded = EnsureWebKit();
            if (!loaded)
                App.Logger?.WriteWarning(LOG_IDENT, "WebKitGTK 4.1 remained unavailable after installation");
            return loaded;
        }
        catch (Exception ex)
        {
            App.Logger?.WriteWarning(LOG_IDENT, "WebKitGTK 4.1 installation failed: " + ex.Message);
            return false;
        }
        finally
        {
            lock (StartLock)
            {
                if (!_webKitReady)
                    _webKitInstallTask = null;
            }
        }
    }

    private static void ClearEglBlockSymlinks()
    {
        try
        {
            string? cache = Environment.GetEnvironmentVariable("XDG_CACHE_HOME");
            if (string.IsNullOrWhiteSpace(cache))
                cache = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".cache");
            string blockDir = Path.Combine(cache, "voidstrap", "egl-off");
            if (!Directory.Exists(blockDir))
                return;

            foreach (string name in new[] { "libEGL.so.1", "libEGL.so" })
            {
                string link = Path.Combine(blockDir, name);
                if (!File.Exists(link))
                    continue;
                string? target = new FileInfo(link).LinkTarget;
                if (target != null && (target.Contains("libm.so", StringComparison.Ordinal) || target.Contains("libc.so", StringComparison.Ordinal)))
                    File.Delete(link);
            }
        }
        catch (Exception)
        {
        }
    }

    private static void PreloadSystemEgl()
    {
        ClearEglBlockSymlinks();
        string[] candidates =
        [
            "/usr/lib/x86_64-linux-gnu/libEGL.so.1",
            "/usr/lib/aarch64-linux-gnu/libEGL.so.1",
            "/usr/lib64/libEGL.so.1",
            "/usr/lib/libEGL.so.1",
            "/lib/x86_64-linux-gnu/libEGL.so.1",
            "/lib64/libEGL.so.1",
            "/lib/libEGL.so.1",
            "/run/current-system/sw/lib/libEGL.so.1",
        ];

        foreach (string candidate in candidates)
        {
            try
            {
                if (!File.Exists(candidate))
                    continue;
                string? target = new FileInfo(candidate).LinkTarget;
                if (target != null && (target.Contains("libm.so", StringComparison.Ordinal) || target.Contains("libc.so", StringComparison.Ordinal)))
                    continue;
                if (dlopen(candidate, RtldLazyGlobal) != IntPtr.Zero)
                    return;
            }
            catch (Exception)
            {
            }
        }
    }

    internal static bool EnsureGtk()
    {
        const string LOG_IDENT = "LinuxWebPanel::EnsureGtk";
        lock (StartLock)
        {
            if (_gtkReady)
                return true;

            if (_gtkThread != null)
                return _gtkReady;

            long start = System.Diagnostics.Stopwatch.GetTimestamp();
            try
            {
                _ = setenv("GDK_BACKEND", "x11", 1);
                Environment.SetEnvironmentVariable("GDK_BACKEND", "x11");
                ManualResetEventSlim started = new();
                _gtkThread = new Thread(() =>
                {
                    try
                    {
                        int argc = 0;
                        IntPtr argv = IntPtr.Zero;
                        _gtkReady = gtk_init_check(ref argc, ref argv);
                        if (_gtkReady)
                            gdk_x11_display_error_trap_push(gdk_display_get_default());
                        _display = XOpenDisplay(null);
                    }
                    catch (Exception ex)
                    {
                        _gtkReady = false;
                        _gtkThread = null;
                        App.Logger?.WriteWarning(LOG_IDENT, "GTK could not be loaded: " + ex.Message);
                    }
                    started.Set();
                    if (_gtkReady)
                        gtk_main();
                })
                {
                    IsBackground = true,
                    Name = "Voidstrap web panel"
                };

                _gtkThread.Start();
                started.Wait(5000);
                if (!_gtkReady)
                    App.Logger?.WriteWarning(LOG_IDENT, "The portable web engine could not start");
                else
                    App.Logger?.WriteLine(LOG_IDENT, $"engine thread ready in {Elapsed(start)}ms");

                return _gtkReady;
            }
            catch (Exception ex)
            {
                App.Logger?.WriteWarning(LOG_IDENT, "The portable web engine is unavailable: " + ex.Message);
                return false;
            }
        }
    }

    internal static void Post(Action action) =>
        g_idle_add(
            Hold(() =>
            {
                action();
                return false;
            }),
            IntPtr.Zero
        );

    internal static void KeepPainting(Func<IntPtr> window) =>
        g_timeout_add_full(PaintPriority, PaintInterval, Hold(() => Paint(window())), IntPtr.Zero, IntPtr.Zero);

    private static bool Paint(IntPtr window)
    {
        if (window == IntPtr.Zero)
            return false;

        IntPtr surface = gtk_widget_get_window(window);
        if (surface != IntPtr.Zero)
        {
            gdk_window_invalidate_rect(surface, IntPtr.Zero, true);
            gdk_window_process_updates(surface, true);
        }

        return true;
    }

    private static GSourceFunc Hold(Func<bool> action)
    {
        const string LOG_IDENT = "LinuxWebPanel::Hold";
        GSourceFunc callback = null!;
        callback = _ =>
        {
            bool again = false;
            try
            {
                again = action();
            }
            catch (Exception ex)
            {
                App.Logger?.WriteWarning(LOG_IDENT, "A web panel operation failed: " + ex.Message);
            }

            if (!again)
            {
                lock (PendingCallbacks)
                    PendingCallbacks.Remove(callback);
            }

            return again;
        };

        lock (PendingCallbacks)
            PendingCallbacks.Add(callback);

        return callback;
    }

    internal static IntPtr GetOrCreateContext(string folder) =>
        GetOrCreateContext(Path.Combine(folder, "WebKitData"), Path.Combine(folder, "WebKitCache"));

    internal static IntPtr GetOrCreateContext(string dataDir, string cacheDir)
    {
        if (WebContexts.TryGetValue(dataDir, out IntPtr existing))
            return existing;

        Directory.CreateDirectory(dataDir);
        Directory.CreateDirectory(cacheDir);

        IntPtr manager = webkit_website_data_manager_new("base-data-directory", dataDir, "base-cache-directory", cacheDir, IntPtr.Zero);
        IntPtr context = webkit_web_context_new_with_website_data_manager(manager);
        IntPtr cookies = webkit_web_context_get_cookie_manager(context);
        if (cookies != IntPtr.Zero)
            webkit_cookie_manager_set_persistent_storage(cookies, Path.Combine(dataDir, "cookies.sqlite"), 1);

        WebContexts[dataDir] = context;
        return context;
    }

    internal static void EndIfHung(IntPtr view)
    {
        if (view != IntPtr.Zero && !webkit_web_view_get_is_web_process_responsive(view))
            webkit_web_view_terminate_web_process(view);
    }

    internal static ProcessTerminatedHandler OpenAgainAfterCrash(string page, string start, Action failed)
    {
        const string LOG_IDENT = "LinuxWebPanel::OpenAgainAfterCrash";
        RestartLimit crashes = new(CrashesPerMinute);
        return (view, reason, _) =>
        {
            if (reason == WebKitProcessTerminatedByApi)
                return;

            App.Logger?.WriteWarning(LOG_IDENT, $"The process of {page} ended, reason {reason}");
            if (crashes.TryUse())
                webkit_web_view_load_uri(view, start);
            else
                failed();
        };
    }

    private async void OnLoaded(object sender, RoutedEventArgs e) =>
        await PortableOverlay.RunAsync(this, OpenAsync);

    private async Task OpenAsync()
    {
        const string LOG_IDENT = "LinuxWebPanel::OpenAsync";
        if (_created || _disposed || !IsSupported)
            return;

        _requestedAt = System.Diagnostics.Stopwatch.GetTimestamp();
        if (!await EnsureWebKitInstalledAsync() || _created || _disposed || Window.GetWindow(this) is not { } host)
            return;

        _hostXid = ResolveHostWindow(host);
        if (_hostXid == 0)
        {
            App.Logger?.WriteWarning(LOG_IDENT, "The host window could not be resolved for " + (host.Title ?? "no title"));
            return;
        }

        _created = true;
        Rect rect = ResolveRect(host);
        App.Logger?.WriteLine(LOG_IDENT,
            $"host {_hostXid:X} rect {rect.X:F0},{rect.Y:F0} {rect.Width:F0}x{rect.Height:F0} source {Source}");
        _lastRect = rect;
        string accent = AccentColor ?? "#0078d4";
        Color behind = FindColorBehind();
        Post(() => Create(accent, rect, behind));
    }

    // The page lives in an X11 window of its own that cannot be see-through, it would turn black where the page is empty
    private Color FindColorBehind()
    {
        for (DependencyObject? element = VisualTreeHelper.GetParent(this); element is not null; element = VisualTreeHelper.GetParent(element))
        {
            Brush? brush = element switch
            {
                System.Windows.Controls.Border border => border.Background,
                System.Windows.Controls.Panel panel => panel.Background,
                System.Windows.Controls.Control control => control.Background,
                _ => null,
            };
            if (brush is SolidColorBrush { Color.A: byte.MaxValue } solid)
                return solid.Color;
            if (brush is GradientBrush { GradientStops.Count: > 0 } gradient)
                return gradient.GradientStops[gradient.GradientStops.Count / 2].Color;
        }
        return Colors.Black;
    }

    private void Create(string accent, Rect rect, Color behind)
    {
        if (_disposed)
            return;

        _window = gtk_window_new(GtkWindowPopup);
        Connect(_window, "destroy", new DestroyHandler(OnDestroyed), _handlers);
        gtk_window_set_decorated(_window, false);
        gtk_window_resize(_window, Math.Max(1, (int)rect.Width), Math.Max(1, (int)rect.Height));

        _view = webkit_web_view_new_with_context(GetOrCreateContext(Paths.WebViewData));
        IntPtr manager = webkit_web_view_get_user_content_manager(_view);
        webkit_user_content_manager_register_script_message_handler(manager, "voidstrap");
        Connect(manager, "script-message-received::voidstrap", new ScriptMessageHandler(OnScriptMessage), _handlers);
        AddScript(manager, "window.__vsAccentColor = " + System.Text.Json.JsonSerializer.Serialize(accent) + ";");
        AddScript(manager, WebPanelBridge);
        AddScript(manager, Voidstrap.UI.Elements.Bootstrapper.CustomDialog.WebPanelApi);

        IntPtr settings = webkit_web_view_get_settings(_view);
        webkit_settings_set_enable_developer_extras(settings, false);
        webkit_settings_set_hardware_acceleration_policy(settings, HardwareAccelerationNever);
        webkit_settings_set_javascript_can_open_windows_automatically(settings, false);
        webkit_settings_set_enable_html5_database(settings, false);
        webkit_settings_set_enable_html5_local_storage(settings, false);

        GdkRGBA background = new() { Red = behind.R / 255d, Green = behind.G / 255d, Blue = behind.B / 255d, Alpha = 1d };
        webkit_web_view_set_background_color(_view, ref background);

        Connect(_view, "decide-policy", new DecidePolicyHandler(OnDecidePolicy), _handlers);
        Connect(_view, "load-changed", new LoadChangedHandler(OnLoadChanged), _handlers);
        Connect(_view, "context-menu", new ContextMenuHandler(OnContextMenu), _handlers);
        Connect(_view, "web-process-terminated", OpenAgainAfterCrash("the launcher panel", Source, () => Dispatcher.BeginInvoke(new Action(Dispose))), _handlers);

        gtk_container_add(_window, _view);
        gtk_widget_realize(_window);
        gtk_widget_show_all(_window);

        IntPtr gdkWindow = gtk_widget_get_window(_window);
        if (gdkWindow == IntPtr.Zero)
            return;

        _childXid = gdk_x11_window_get_xid(gdkWindow);
        if (_childXid == 0 || _display == IntPtr.Zero)
            return;

        int reparent = XReparentWindow(_display, _childXid, _hostXid, (int)rect.X, (int)rect.Y);
        _ = XFlush(_display);
        App.Logger?.WriteLine("LinuxWebPanel::Create",
            $"child {_childXid:X} reparent {reparent} into {_hostXid:X} at {rect.X:F0},{rect.Y:F0}");

        Refresh();

        webkit_web_view_load_uri(_view, Source);
        KeepPainting(() => _disposed ? IntPtr.Zero : _window);
    }

    private void OnLoadChanged(IntPtr view, int loadEvent, IntPtr data)
    {
        const string LOG_IDENT = "LinuxWebPanel::OnLoadChanged";
        if (loadEvent != WebKitLoadFinished || _disposed)
            return;

        App.Logger?.WriteLine(LOG_IDENT, $"panel ready in {Elapsed(_requestedAt)}ms");
        Refresh();
        Dispatcher.BeginInvoke(new Action(() => Owner?.RequestWebPanelState()));
    }

    public void Evaluate(string script)
    {
        if (_disposed || string.IsNullOrEmpty(script))
            return;

        Post(() =>
        {
            if (_view != IntPtr.Zero)
                webkit_web_view_evaluate_javascript(_view, script, -1, null, null, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        });
    }

    private void Refresh()
    {
        if (_window == IntPtr.Zero || _childXid == 0)
            return;

        gtk_widget_hide(_window);
        gtk_widget_show_all(_window);

        if (_view != IntPtr.Zero)
            gtk_widget_queue_draw(_view);

        if (_display != IntPtr.Zero)
        {
            _ = XMapWindow(_display, _childXid);
            _ = XFlush(_display);
        }
    }

    private static long Elapsed(long from)
    {
        return (long)((System.Diagnostics.Stopwatch.GetTimestamp() - from) * 1000d / System.Diagnostics.Stopwatch.Frequency);
    }

    private void OnScriptMessage(IntPtr manager, IntPtr result, IntPtr data)
    {
        try
        {
            IntPtr value = webkit_javascript_result_get_js_value(result);
            if (value == IntPtr.Zero)
                return;

            string message = TakeText(jsc_value_to_string(value));
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (message == "voidstrap:cancel")
                    Owner?.HandleWebPanelCancel();
                else if (message == "voidstrap:drag" && AllowDrag)
                    Owner?.HandleWebPanelDrag();
            }));
        }
        catch (Exception ex)
        {
            App.Logger?.WriteWarning("LinuxWebPanel::OnScriptMessage", "A panel message failed: " + ex.Message);
        }
    }

    internal const string WebPanelBridge = """
		window.chrome = window.chrome || {};
		window.chrome.webview = window.chrome.webview || {
			postMessage: function (message) {
				try { window.webkit.messageHandlers.voidstrap.postMessage(message); } catch (e) {}
			}
		};
		""";

    private bool OnDecidePolicy(IntPtr view, IntPtr decision, int decisionType, IntPtr data)
    {
        try
        {
            if (decisionType == 1)
            {
                webkit_policy_decision_ignore(decision);
                return true;
            }

            if (decisionType == 2)
            {
                if (!webkit_response_policy_decision_is_mime_type_supported(decision))
                {
                    webkit_policy_decision_ignore(decision);
                    return true;
                }

                return false;
            }

            IntPtr action = webkit_navigation_policy_decision_get_navigation_action(decision);
            if (action == IntPtr.Zero)
                return false;

            IntPtr request = webkit_navigation_action_get_request(action);
            if (request == IntPtr.Zero)
                return false;

            string? uri = Marshal.PtrToStringUTF8(webkit_uri_request_get_uri(request));
            if (IsAllowed(ThemeFolder, uri))
                return false;

            App.Logger?.WriteWarning("LinuxWebPanel::OnDecidePolicy", "Blocked navigation to " + (uri ?? "an unknown target"));
            webkit_policy_decision_ignore(decision);
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    internal static bool IsAllowed(string? folder, string? uri)
    {
        if (string.IsNullOrEmpty(uri))
            return false;

        if (!Uri.TryCreate(uri, UriKind.Absolute, out Uri? parsed))
            return false;

        if (parsed.Scheme == Uri.UriSchemeFile)
        {
            if (string.IsNullOrEmpty(folder))
                return false;

            string root = System.IO.Path.GetFullPath(folder);
            string target = System.IO.Path.GetFullPath(parsed.LocalPath);
            string relative = System.IO.Path.GetRelativePath(root, target);
            return relative != ".."
                && !relative.StartsWith(".." + System.IO.Path.DirectorySeparatorChar, StringComparison.Ordinal);
        }

        return parsed.Scheme == Uri.UriSchemeHttps
            && string.Equals(parsed.Host, "cdn.jsdelivr.net", StringComparison.OrdinalIgnoreCase);
    }

    private bool OnContextMenu(IntPtr view, IntPtr menu, IntPtr evt, IntPtr hitTest, IntPtr data)
    {
        return true;
    }

    private void OnLayoutUpdated(object? sender, EventArgs e)
    {
        if (!_created || _disposed || _childXid == 0)
            return;

        Window? host = Window.GetWindow(this);
        if (host == null)
            return;

        Rect rect = ResolveRect(host);
        if (Math.Abs(rect.X - _lastRect.X) < 0.5d
            && Math.Abs(rect.Y - _lastRect.Y) < 0.5d
            && Math.Abs(rect.Width - _lastRect.Width) < 0.5d
            && Math.Abs(rect.Height - _lastRect.Height) < 0.5d)
        {
            return;
        }

        _lastRect = rect;
        Post(() =>
        {
            if (_window == IntPtr.Zero)
                return;

            gtk_window_resize(_window, Math.Max(1, (int)rect.Width), Math.Max(1, (int)rect.Height));
            if (_display != IntPtr.Zero && _childXid != 0)
            {
                _ = XReparentWindow(_display, _childXid, _hostXid, (int)rect.X, (int)rect.Y);
                _ = XFlush(_display);
                Refresh();
            }
        });
    }

    private Rect ResolveRect(Window host)
    {
        try
        {
            GeneralTransform transform = TransformToAncestor(host);
            Point origin = transform.Transform(new Point(0d, 0d));
            return new Rect(origin.X, origin.Y, ActualWidth, ActualHeight);
        }
        catch (Exception)
        {
            return _lastRect;
        }
    }

    private static uint ResolveHostWindow(Window host)
    {
        try
        {
            nint handle = Voidstrap.Platform.Linux.LinuxWindowInterop.FindOwnWindowByTitle(host.Title ?? string.Empty);
            return handle == 0 ? 0u : (uint)handle;
        }
        catch (Exception)
        {
            return 0;
        }
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        Dispose();
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        Loaded -= OnLoaded;
        Unloaded -= OnUnloaded;
        LayoutUpdated -= OnLayoutUpdated;

        if (_created)
            Post(Destroy);

        GC.SuppressFinalize(this);
    }

    private void Destroy()
    {
        if (_window != IntPtr.Zero)
            gtk_widget_destroy(_window);
        GC.KeepAlive(this);
    }

    private void OnDestroyed(IntPtr window, IntPtr data)
    {
        EndIfHung(_view);
        _window = IntPtr.Zero;
        _view = IntPtr.Zero;
    }
}
