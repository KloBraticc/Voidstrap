using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using static Voidstrap.UI.LinuxWebKitInterop;

namespace Microsoft.Web.WebView2.Core
{
    public enum CoreWebView2HostResourceAccessKind
    {
        Deny,
        Allow,
        DenyCors,
    }

    public enum CoreWebView2PermissionState
    {
        Default,
        Allow,
        Deny,
    }

    public enum CoreWebView2WebResourceContext
    {
        All,
    }

    public enum CoreWebView2MemoryUsageTargetLevel
    {
        Normal,
        Low,
    }

    public enum CoreWebView2BrowsingDataKinds
    {
        AllSite,
    }

    public class CoreWebView2Profile
    {
        private const uint WebKitWebsiteDataAll = (1u << 14) - 1;

        private static readonly ConcurrentDictionary<nint, TaskCompletionSource> PendingClears = new();

        private static readonly GAsyncReadyCallback ClearReadyCallback = OnClearReady;

        private static readonly IntPtr ClearReadyCallbackPtr = Marshal.GetFunctionPointerForDelegate(ClearReadyCallback);

        private static long _nextClearToken;

        private readonly CoreWebView2Environment _environment;

        internal CoreWebView2Profile(CoreWebView2Environment environment)
        {
            _environment = environment;
        }

        public Task ClearBrowsingDataAsync(CoreWebView2BrowsingDataKinds dataKinds)
        {
            if (!Voidstrap.Utility.Platform.UsesLinuxHost || !LinuxWebPanel.IsSupported)
                return Task.CompletedTask;

            TaskCompletionSource done = new(TaskCreationOptions.RunContinuationsAsynchronously);
            nint token = (nint)Interlocked.Increment(ref _nextClearToken);
            PendingClears[token] = done;

            LinuxWebPanel.Post(() =>
            {
                try
                {
                    IntPtr context = CoreWebView2Environment.GetOrCreateWebKitContext(_environment.UserDataFolder);
                    IntPtr manager = webkit_web_context_get_website_data_manager(context);
                    webkit_website_data_manager_clear(manager, WebKitWebsiteDataAll, 0, IntPtr.Zero, ClearReadyCallbackPtr, token);
                }
                catch (Exception ex)
                {
                    if (PendingClears.TryRemove(token, out TaskCompletionSource? failed))
                        failed.TrySetException(ex);
                }
            });

            return done.Task;
        }

        private static void OnClearReady(IntPtr sourceObject, IntPtr result, IntPtr userData)
        {
            if (!PendingClears.TryRemove(userData, out TaskCompletionSource? done))
                return;

            if (webkit_website_data_manager_clear_finish(sourceObject, result, out IntPtr error))
            {
                done.TrySetResult();
                return;
            }

            if (error != IntPtr.Zero)
                g_error_free(error);
            done.TrySetException(new InvalidOperationException("The website data could not be cleared"));
        }
    }

    public class CoreWebView2Settings
    {
        private CoreWebView2? _owner;

        private bool _areDefaultContextMenusEnabled;

        private bool _areDevToolsEnabled;

        internal void Attach(CoreWebView2 owner) => _owner = owner;

        public bool AreDefaultContextMenusEnabled
        {
            get => _areDefaultContextMenusEnabled;
            set => _areDefaultContextMenusEnabled = value;
        }

        public bool AreDevToolsEnabled
        {
            get => _areDevToolsEnabled;
            set
            {
                _areDevToolsEnabled = value;
                _owner?.ApplyDevToolsSetting(value);
            }
        }

        public bool AreHostObjectsAllowed { get; set; }

        public bool IsWebMessageEnabled { get; set; }

        public bool IsStatusBarEnabled { get; set; }

        public bool IsBuiltInErrorPageEnabled { get; set; }

        public bool IsZoomControlEnabled { get; set; }

        public bool AreBrowserAcceleratorKeysEnabled { get; set; }

        public bool IsPasswordAutosaveEnabled { get; set; }

        public bool IsGeneralAutofillEnabled { get; set; }

        public bool IsSwipeNavigationEnabled { get; set; }
    }

    public class CoreWebView2WebResourceResponse
    {
    }

    public class CoreWebView2WebResourceRequest
    {
        public string Uri { get; set; } = string.Empty;
    }

    public class CoreWebView2EnvironmentOptions
    {
        public string AdditionalBrowserArguments { get; }

        public CoreWebView2EnvironmentOptions()
        {
            AdditionalBrowserArguments = string.Empty;
        }

        public CoreWebView2EnvironmentOptions(string additionalBrowserArguments)
        {
            AdditionalBrowserArguments = additionalBrowserArguments ?? string.Empty;
        }
    }

    public class CoreWebView2Environment
    {
        private const string LOG_IDENT = "CoreWebView2Environment";

        private static readonly Dictionary<string, IntPtr> SharedContexts = new(StringComparer.Ordinal);

        private readonly string _userDataFolder;

        public CoreWebView2Environment()
            : this(null)
        {
        }

        private CoreWebView2Environment(string? userDataFolder)
        {
            _userDataFolder = string.IsNullOrWhiteSpace(userDataFolder)
                ? Path.Combine(Voidstrap.Paths.UserData, "WebView2")
                : Path.GetFullPath(userDataFolder);
        }

        internal string UserDataFolder => _userDataFolder;

        public static Task<CoreWebView2Environment> CreateAsync(
            string? browserExecutableFolder = null,
            string? userDataFolder = null,
            CoreWebView2EnvironmentOptions? options = null)
        {
            return Task.FromResult(new CoreWebView2Environment(userDataFolder));
        }

        public async Task<CoreWebView2Controller> CreateCoreWebView2ControllerAsync(IntPtr parent)
        {
            if (!Voidstrap.Utility.Platform.UsesLinuxHost || !LinuxWebPanel.IsSupported)
                return new CoreWebView2Controller(this);

            if (!await LinuxWebPanel.EnsureWebKitInstalledAsync())
                return new CoreWebView2Controller(this);

            Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
            CoreWebView2Controller controller = new(this);
            TaskCompletionSource<bool> created = new(TaskCreationOptions.RunContinuationsAsynchronously);

            LinuxWebPanel.Post(() =>
            {
                try
                {
                    IntPtr window = gtk_offscreen_window_new();
                    gtk_window_resize(window, 1280, 900);
                    IntPtr view = CreateWebViewForContext(_userDataFolder);
                    gtk_widget_set_size_request(view, 1280, 900);
                    gtk_container_add(window, view);
                    gtk_widget_realize(window);
                    gtk_widget_show_all(window);
                    controller.CoreWebView2.Attach(window, view, dispatcher);
                    created.TrySetResult(true);
                }
                catch (Exception ex)
                {
                    Voidstrap.App.Logger?.WriteLine(LOG_IDENT, "The Linux offscreen WebView could not start: " + ex.Message);
                    created.TrySetResult(false);
                }
            });

            await created.Task;
            return controller;
        }

        internal Task<bool> AttachToWindowAsync(CoreWebView2 core, IntPtr window, Dispatcher dispatcher)
        {
            TaskCompletionSource<bool> created = new(TaskCreationOptions.RunContinuationsAsynchronously);

            LinuxWebPanel.Post(() =>
            {
                try
                {
                    IntPtr view = CreateWebViewForContext(_userDataFolder);
                    core.Attach(window, view, dispatcher);
                    created.TrySetResult(true);
                }
                catch (Exception ex)
                {
                    Voidstrap.App.Logger?.WriteLine(LOG_IDENT, "The Linux WebView control could not start: " + ex.Message);
                    created.TrySetResult(false);
                }
            });

            return created.Task;
        }

        internal static IntPtr GetOrCreateWebKitContext(string userDataFolder)
        {
            if (SharedContexts.TryGetValue(userDataFolder, out IntPtr existing) && existing != IntPtr.Zero)
                return existing;

            string dataDir = Path.Combine(userDataFolder, "WebKitData");
            string cacheDir = Path.Combine(userDataFolder, "WebKitCache");
            Directory.CreateDirectory(dataDir);
            Directory.CreateDirectory(cacheDir);

            IntPtr manager = webkit_website_data_manager_new("base-data-directory", dataDir, "base-cache-directory", cacheDir, IntPtr.Zero);
            IntPtr context = webkit_web_context_new_with_website_data_manager(manager);
            IntPtr cookies = webkit_web_context_get_cookie_manager(context);
            if (cookies != IntPtr.Zero)
                webkit_cookie_manager_set_persistent_storage(cookies, Path.Combine(dataDir, "cookies.sqlite"), 1);

            SharedContexts[userDataFolder] = context;
            return context;
        }

        private static IntPtr CreateWebViewForContext(string userDataFolder)
        {
            IntPtr context = GetOrCreateWebKitContext(userDataFolder);
            return webkit_web_view_new_with_context(context);
        }

        public CoreWebView2WebResourceResponse CreateWebResourceResponse(
            Stream? content,
            int statusCode,
            string reasonPhrase,
            string headers)
        {
            return new CoreWebView2WebResourceResponse();
        }
    }

    public class CoreWebView2WebMessageReceivedEventArgs
    {
        private readonly string _text;

        public CoreWebView2WebMessageReceivedEventArgs()
            : this(string.Empty, "\"\"", string.Empty)
        {
        }

        internal CoreWebView2WebMessageReceivedEventArgs(string text, string json, string source)
        {
            _text = text;
            Source = source;
            WebMessageAsJson = json;
        }

        public string Source { get; }

        public string WebMessageAsJson { get; set; }

        public string TryGetWebMessageAsString() => _text;
    }

    public class CoreWebView2NavigationCompletedEventArgs
    {
        public bool IsSuccess { get; set; }
    }

    public class CoreWebView2Controller
    {
        private System.Drawing.Rectangle _bounds;

        private bool _isVisible;

        internal CoreWebView2Controller()
            : this(new CoreWebView2Environment())
        {
        }

        internal CoreWebView2Controller(CoreWebView2Environment environment)
        {
            CoreWebView2 = new CoreWebView2(environment);
        }

        public CoreWebView2 CoreWebView2 { get; }

        public System.Drawing.Rectangle Bounds
        {
            get => _bounds;
            set
            {
                _bounds = value;
                CoreWebView2.SetBounds(value.Width, value.Height);
            }
        }

        public bool IsVisible
        {
            get => _isVisible;
            set => _isVisible = value;
        }

        public void Close()
        {
            CoreWebView2.Shutdown();
        }
    }

    public class CoreWebView2SourceChangedEventArgs
    {
    }

    public class CoreWebView2NewWindowRequestedEventArgs
    {
        public CoreWebView2NewWindowRequestedEventArgs()
        {
            Uri = string.Empty;
        }

        internal CoreWebView2NewWindowRequestedEventArgs(string uri)
        {
            Uri = uri;
        }

        public string Uri { get; }

        public bool Handled { get; set; }
    }

    public class CoreWebView2NavigationStartingEventArgs
    {
        public string Uri { get; set; } = string.Empty;

        public bool Cancel { get; set; }
    }

    public class CoreWebView2DownloadStartingEventArgs
    {
        public bool Cancel { get; set; }
    }

    public class CoreWebView2PermissionRequestedEventArgs
    {
        public CoreWebView2PermissionState State { get; set; }
    }

    public class CoreWebView2ContextMenuRequestedEventArgs
    {
        public bool Handled { get; set; }
    }

    public class CoreWebView2WebResourceRequestedEventArgs
    {
        public CoreWebView2WebResourceRequest Request { get; } = new();

        public CoreWebView2WebResourceResponse? Response { get; set; }
    }

    public class CoreWebView2
    {
        private const string LOG_IDENT = "CoreWebView2";

        private const int HardwareAccelerationNever = 2;

        private const int WebKitLoadCommitted = 2;

        private const int WebKitLoadFinished = 3;

        private const string DesktopUserAgent = "Mozilla/5.0 (X11; Linux x86_64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36";

        private static readonly ConcurrentDictionary<nint, TaskCompletionSource<string>> PendingEvaluations = new();

        private static readonly GAsyncReadyCallback EvaluationReadyCallback = OnEvaluationReady;

        private static readonly IntPtr EvaluationReadyCallbackPtr = Marshal.GetFunctionPointerForDelegate(EvaluationReadyCallback);

        private static long _nextEvalToken;

        private readonly List<Delegate> _handlers = new();

        private Dispatcher? _dispatcher;

        private IntPtr _window;

        private IntPtr _view;

        private IntPtr _manager;

        private string _source = string.Empty;

        private bool _isPlayingAudio;

        private bool _isMuted;

        private bool _loadCommitted;

        private CoreWebView2MemoryUsageTargetLevel _memoryUsageTargetLevel;

        private bool _closed;

        internal CoreWebView2()
            : this(new CoreWebView2Environment())
        {
        }

        internal CoreWebView2(CoreWebView2Environment environment)
        {
            Environment = environment;
            Profile = new CoreWebView2Profile(environment);
            Settings.Attach(this);
        }

        public CoreWebView2MemoryUsageTargetLevel MemoryUsageTargetLevel
        {
            get => _memoryUsageTargetLevel;
            set => _memoryUsageTargetLevel = value;
        }

        public string Source => _source;

        public bool IsDocumentPlayingAudio => _isPlayingAudio;

        public bool IsMuted
        {
            get => _isMuted;
            set
            {
                _isMuted = value;
                if (!_closed && _view != IntPtr.Zero)
                    webkit_web_view_set_is_muted(_view, value);
            }
        }

        public CoreWebView2Settings Settings { get; } = new();

        public CoreWebView2Environment Environment { get; }

        public CoreWebView2Profile Profile { get; }

        public event EventHandler<CoreWebView2SourceChangedEventArgs>? SourceChanged;

        public event EventHandler<object>? IsDocumentPlayingAudioChanged;

        public event EventHandler<CoreWebView2WebMessageReceivedEventArgs>? WebMessageReceived;

        public event EventHandler<CoreWebView2NavigationCompletedEventArgs>? NavigationCompleted;

        public event EventHandler<CoreWebView2NewWindowRequestedEventArgs>? NewWindowRequested;

        public event EventHandler<CoreWebView2NavigationStartingEventArgs>? NavigationStarting;

        public event EventHandler<CoreWebView2DownloadStartingEventArgs>? DownloadStarting
        {
            add { }
            remove { }
        }

        public event EventHandler<CoreWebView2PermissionRequestedEventArgs>? PermissionRequested
        {
            add { }
            remove { }
        }

        public event EventHandler<CoreWebView2ContextMenuRequestedEventArgs>? ContextMenuRequested
        {
            add { }
            remove { }
        }

        public event EventHandler<CoreWebView2WebResourceRequestedEventArgs>? WebResourceRequested
        {
            add { }
            remove { }
        }

        internal void SetWindow(IntPtr window) => _window = window;

        internal void Attach(IntPtr window, IntPtr view, Dispatcher dispatcher)
        {
            _window = window;
            _view = view;
            _dispatcher = dispatcher;
            _manager = webkit_web_view_get_user_content_manager(view);

            IntPtr settings = webkit_web_view_get_settings(view);
            if (settings != IntPtr.Zero)
            {
                webkit_settings_set_enable_javascript(settings, true);
                webkit_settings_set_enable_html5_local_storage(settings, true);
                webkit_settings_set_enable_html5_database(settings, true);
                webkit_settings_set_enable_mediasource(settings, true);
                webkit_settings_set_enable_encrypted_media(settings, true);
                webkit_settings_set_media_playback_requires_user_gesture(settings, false);
                webkit_settings_set_enable_developer_extras(settings, Settings.AreDevToolsEnabled);
                webkit_settings_set_javascript_can_open_windows_automatically(settings, false);
                webkit_settings_set_hardware_acceleration_policy(settings, HardwareAccelerationNever);
                webkit_settings_set_user_agent(settings, DesktopUserAgent);
            }

            if (_manager != IntPtr.Zero)
            {
                webkit_user_content_manager_register_script_message_handler(_manager, "voidstrap");
                ScriptMessageHandler messageHandler = OnScriptMessage;
                _handlers.Add(messageHandler);
                g_signal_connect_data(_manager, "script-message-received::voidstrap", Marshal.GetFunctionPointerForDelegate(messageHandler), IntPtr.Zero, IntPtr.Zero, 0);
                AddUserScript(_manager, LinuxWebPanel.WebPanelBridge);
            }

            LoadChangedHandler loadHandler = OnLoadChanged;
            _handlers.Add(loadHandler);
            g_signal_connect_data(view, "load-changed", Marshal.GetFunctionPointerForDelegate(loadHandler), IntPtr.Zero, IntPtr.Zero, 0);

            GNotifyHandler uriHandler = OnUriChanged;
            _handlers.Add(uriHandler);
            g_signal_connect_data(view, "notify::uri", Marshal.GetFunctionPointerForDelegate(uriHandler), IntPtr.Zero, IntPtr.Zero, 0);

            GNotifyHandler audioHandler = OnAudioChanged;
            _handlers.Add(audioHandler);
            g_signal_connect_data(view, "notify::is-playing-audio", Marshal.GetFunctionPointerForDelegate(audioHandler), IntPtr.Zero, IntPtr.Zero, 0);

            DecidePolicyHandler policyHandler = OnDecidePolicy;
            _handlers.Add(policyHandler);
            g_signal_connect_data(view, "decide-policy", Marshal.GetFunctionPointerForDelegate(policyHandler), IntPtr.Zero, IntPtr.Zero, 0);

            ContextMenuHandler contextHandler = OnContextMenu;
            _handlers.Add(contextHandler);
            g_signal_connect_data(view, "context-menu", Marshal.GetFunctionPointerForDelegate(contextHandler), IntPtr.Zero, IntPtr.Zero, 0);

            PermissionHandler permissionHandler = OnPermissionRequest;
            _handlers.Add(permissionHandler);
            g_signal_connect_data(view, "permission-request", Marshal.GetFunctionPointerForDelegate(permissionHandler), IntPtr.Zero, IntPtr.Zero, 0);
        }

        internal void ApplyDevToolsSetting(bool enabled)
        {
            if (_closed || _view == IntPtr.Zero || !Voidstrap.Utility.Platform.UsesLinuxHost || !LinuxWebPanel.IsSupported)
                return;

            LinuxWebPanel.Post(() =>
            {
                if (_closed || _view == IntPtr.Zero)
                    return;

                IntPtr settings = webkit_web_view_get_settings(_view);
                if (settings != IntPtr.Zero)
                    webkit_settings_set_enable_developer_extras(settings, enabled);
            });
        }

        internal void SetBounds(int width, int height)
        {
            if (_closed || _view == IntPtr.Zero || width <= 0 || height <= 0 || !Voidstrap.Utility.Platform.UsesLinuxHost || !LinuxWebPanel.IsSupported)
                return;

            LinuxWebPanel.Post(() =>
            {
                if (_closed || _view == IntPtr.Zero)
                    return;

                gtk_widget_set_size_request(_view, width, height);
                if (_window != IntPtr.Zero)
                    gtk_window_resize(_window, width, height);
            });
        }

        internal void Shutdown()
        {
            if (_closed)
                return;

            _closed = true;
            IntPtr view = _view;
            IntPtr window = _window;
            _view = IntPtr.Zero;
            _window = IntPtr.Zero;
            _manager = IntPtr.Zero;
            _handlers.Clear();

            if (!Voidstrap.Utility.Platform.UsesLinuxHost || !LinuxWebPanel.IsSupported)
                return;

            if (view != IntPtr.Zero || window != IntPtr.Zero)
            {
                LinuxWebPanel.Post(() =>
                {
                    if (view != IntPtr.Zero)
                        webkit_web_view_stop_loading(view);

                    if (window != IntPtr.Zero)
                        gtk_widget_destroy(window);
                    else if (view != IntPtr.Zero)
                        gtk_widget_destroy(view);
                });
            }
        }

        public void SetVirtualHostNameToFolderMapping(string hostName, string folderPath, CoreWebView2HostResourceAccessKind accessKind)
        {
        }

        public void AddWebResourceRequestedFilter(string uri, CoreWebView2WebResourceContext resourceContext)
        {
        }

        public async Task<string> AddScriptToExecuteOnDocumentCreatedAsync(string javaScript)
        {
            if (_closed || string.IsNullOrEmpty(javaScript) || !Voidstrap.Utility.Platform.UsesLinuxHost || !LinuxWebPanel.IsSupported)
                return string.Empty;

            TaskCompletionSource<string> done = new(TaskCreationOptions.RunContinuationsAsynchronously);
            LinuxWebPanel.Post(() =>
            {
                try
                {
                    if (!_closed && _manager != IntPtr.Zero)
                        AddUserScript(_manager, javaScript);

                    done.TrySetResult(string.Empty);
                }
                catch (Exception ex)
                {
                    Voidstrap.App.Logger?.WriteLine(LOG_IDENT, "A startup script could not be added: " + ex.Message);
                    done.TrySetResult(string.Empty);
                }
            });

            return await done.Task;
        }

        public Task<string> ExecuteScriptAsync(string javaScript)
        {
            if (_closed || _view == IntPtr.Zero || string.IsNullOrEmpty(javaScript) || !Voidstrap.Utility.Platform.UsesLinuxHost || !LinuxWebPanel.IsSupported)
                return Task.FromResult("null");

            TaskCompletionSource<string> done = new(TaskCreationOptions.RunContinuationsAsynchronously);
            nint token = (nint)Interlocked.Increment(ref _nextEvalToken);
            PendingEvaluations[token] = done;

            LinuxWebPanel.Post(() =>
            {
                if (_closed || _view == IntPtr.Zero)
                {
                    if (PendingEvaluations.TryRemove(token, out TaskCompletionSource<string>? cancelled))
                        cancelled.TrySetResult("null");
                    return;
                }

                try
                {
                    webkit_web_view_evaluate_javascript(_view, javaScript, -1, null, null, IntPtr.Zero, EvaluationReadyCallbackPtr, token);
                }
                catch (Exception ex)
                {
                    Voidstrap.App.Logger?.WriteLine(LOG_IDENT, "A script evaluation failed: " + ex.Message);
                    if (PendingEvaluations.TryRemove(token, out TaskCompletionSource<string>? failed))
                        failed.TrySetResult("null");
                }
            });

            return done.Task;
        }

        public async Task<string> CallDevToolsProtocolMethodAsync(string method, string parameters)
        {
            if (_closed || _view == IntPtr.Zero || !string.Equals(method, "Input.dispatchMouseEvent", StringComparison.Ordinal))
                return "{}";

            try
            {
                using JsonDocument doc = JsonDocument.Parse(parameters);
                JsonElement root = doc.RootElement;
                string type = root.TryGetProperty("type", out JsonElement t) ? t.GetString() ?? string.Empty : string.Empty;
                double x = root.TryGetProperty("x", out JsonElement xElem) ? xElem.GetDouble() : 0d;
                double y = root.TryGetProperty("y", out JsonElement yElem) ? yElem.GetDouble() : 0d;

                string jsType = JsonSerializer.Serialize(type);
                string xVal = x.ToString(CultureInfo.InvariantCulture);
                string yVal = y.ToString(CultureInfo.InvariantCulture);
                string script = $$"""
                    (function () {
                      var el = document.elementFromPoint({{xVal}}, {{yVal}});
                      if (!el) return false;
                      var btn = el.closest('button,a,[role="button"]') || el;
                      var t = {{jsType}};
                      var o = { bubbles: true, cancelable: true, view: window, clientX: {{xVal}}, clientY: {{yVal}}, button: 0, pointerId: 1, isPrimary: true };
                      if (t === 'mouseMoved') {
                        btn.dispatchEvent(new PointerEvent('pointermove', o));
                        btn.dispatchEvent(new MouseEvent('mousemove', o));
                      } else if (t === 'mousePressed') {
                        btn.dispatchEvent(new PointerEvent('pointerdown', o));
                        btn.dispatchEvent(new MouseEvent('mousedown', o));
                      } else if (t === 'mouseReleased') {
                        btn.dispatchEvent(new PointerEvent('pointerup', o));
                        btn.dispatchEvent(new MouseEvent('mouseup', o));
                        btn.click();
                      }
                      return true;
                    })()
                    """;
                await ExecuteScriptAsync(script);
            }
            catch (JsonException)
            {
            }

            return "{}";
        }

        public void Navigate(string uri)
        {
            if (_closed || _view == IntPtr.Zero || string.IsNullOrWhiteSpace(uri) || !Voidstrap.Utility.Platform.UsesLinuxHost || !LinuxWebPanel.IsSupported)
                return;

            LinuxWebPanel.Post(() =>
            {
                if (!_closed && _view != IntPtr.Zero)
                    webkit_web_view_load_uri(_view, uri);
            });
        }

        public void Reload()
        {
            if (_closed || _view == IntPtr.Zero || !Voidstrap.Utility.Platform.UsesLinuxHost || !LinuxWebPanel.IsSupported)
                return;

            LinuxWebPanel.Post(() =>
            {
                if (!_closed && _view != IntPtr.Zero)
                    webkit_web_view_reload(_view);
            });
        }

        private static void AddUserScript(IntPtr manager, string source)
        {
            IntPtr script = webkit_user_script_new(source, 0, 0, IntPtr.Zero, IntPtr.Zero);
            if (script == IntPtr.Zero)
                return;

            webkit_user_content_manager_add_script(manager, script);
            webkit_user_script_unref(script);
        }

        private static void OnEvaluationReady(IntPtr sourceObject, IntPtr result, IntPtr userData)
        {
            if (!PendingEvaluations.TryRemove(userData, out TaskCompletionSource<string>? tcs))
                return;

            try
            {
                IntPtr value = webkit_web_view_evaluate_javascript_finish(sourceObject, result, out IntPtr error);
                if (error != IntPtr.Zero)
                {
                    Voidstrap.App.Logger?.WriteLine(LOG_IDENT, "Script evaluation returned an error");
                    g_error_free(error);
                    tcs.TrySetResult("null");
                    return;
                }

                if (value == IntPtr.Zero)
                {
                    tcs.TrySetResult("null");
                    return;
                }

                try
                {
                    if (jsc_value_is_undefined(value) || jsc_value_is_null(value))
                    {
                        tcs.TrySetResult("null");
                        return;
                    }

                    IntPtr jsonPtr = jsc_value_to_json(value, 0);
                    if (jsonPtr == IntPtr.Zero)
                    {
                        tcs.TrySetResult("null");
                        return;
                    }

                    try
                    {
                        tcs.TrySetResult(Marshal.PtrToStringUTF8(jsonPtr) ?? "null");
                    }
                    finally
                    {
                        g_free(jsonPtr);
                    }
                }
                finally
                {
                    g_object_unref(value);
                }
            }
            catch (Exception ex)
            {
                Voidstrap.App.Logger?.WriteLine(LOG_IDENT, "Script evaluation threw " + ex.GetType().Name);
                tcs.TrySetResult("null");
            }
        }

        private void OnLoadChanged(IntPtr view, int loadEvent, IntPtr data)
        {
            if (_closed)
                return;

            if (loadEvent < WebKitLoadCommitted)
            {
                _loadCommitted = false;
                return;
            }

            _loadCommitted = true;
            SyncSource();
            if (loadEvent == WebKitLoadFinished)
            {
                RaiseOnUi(() => NavigationCompleted?.Invoke(this, new CoreWebView2NavigationCompletedEventArgs { IsSuccess = true }));
            }
        }

        private void OnUriChanged(IntPtr instance, IntPtr pspec, IntPtr data)
        {
            if (!_closed && _loadCommitted)
                SyncSource();
        }

        private void OnAudioChanged(IntPtr instance, IntPtr pspec, IntPtr data)
        {
            if (_closed || _view == IntPtr.Zero)
                return;

            bool playing = webkit_web_view_is_playing_audio(_view);
            if (playing == _isPlayingAudio)
                return;

            _isPlayingAudio = playing;
            RaiseOnUi(() => IsDocumentPlayingAudioChanged?.Invoke(this, EventArgs.Empty));
        }

        private void OnScriptMessage(IntPtr manager, IntPtr result, IntPtr data)
        {
            if (_closed)
                return;

            try
            {
                IntPtr value = webkit_javascript_result_get_js_value(result);
                if (value == IntPtr.Zero)
                    return;

                IntPtr textPtr = jsc_value_to_string(value);
                string text = Marshal.PtrToStringUTF8(textPtr) ?? string.Empty;
                IntPtr jsonPtr = jsc_value_to_json(value, 0);
                string json = jsonPtr == IntPtr.Zero ? JsonSerializer.Serialize(text) : Marshal.PtrToStringUTF8(jsonPtr) ?? JsonSerializer.Serialize(text);
                if (jsonPtr != IntPtr.Zero)
                    g_free(jsonPtr);

                RaiseOnUi(() => WebMessageReceived?.Invoke(this, new CoreWebView2WebMessageReceivedEventArgs(text, json, _source)));
            }
            catch (Exception ex)
            {
                Voidstrap.App.Logger?.WriteLine(LOG_IDENT, "A script message failed: " + ex.Message);
            }
        }

        private bool OnDecidePolicy(IntPtr view, IntPtr decision, int decisionType, IntPtr data)
        {
            try
            {
                if (decisionType == 1)
                {
                    string uri = ReadDecisionUri(decision);
                    webkit_policy_decision_ignore(decision);
                    if (!string.IsNullOrEmpty(uri))
                        RaiseOnUi(() => NewWindowRequested?.Invoke(this, new CoreWebView2NewWindowRequestedEventArgs(uri)));
                    return true;
                }

                if (decisionType == 0 && NavigationStarting != null)
                {
                    string uri = ReadDecisionUri(decision);
                    CoreWebView2NavigationStartingEventArgs args = new() { Uri = uri };
                    if (_dispatcher != null && !_dispatcher.HasShutdownStarted && !_dispatcher.CheckAccess())
                        _dispatcher.Invoke(() => NavigationStarting?.Invoke(this, args));
                    else
                        NavigationStarting?.Invoke(this, args);

                    if (args.Cancel)
                    {
                        webkit_policy_decision_ignore(decision);
                        return true;
                    }
                }
            }
            catch (Exception)
            {
            }

            return false;
        }

        private static string ReadDecisionUri(IntPtr decision)
        {
            IntPtr action = webkit_navigation_policy_decision_get_navigation_action(decision);
            if (action == IntPtr.Zero)
                return string.Empty;

            IntPtr request = webkit_navigation_action_get_request(action);
            if (request == IntPtr.Zero)
                return string.Empty;

            return Marshal.PtrToStringUTF8(webkit_uri_request_get_uri(request)) ?? string.Empty;
        }

        private bool OnContextMenu(IntPtr view, IntPtr menu, IntPtr evt, IntPtr hitTest, IntPtr data)
        {
            return !Settings.AreDefaultContextMenusEnabled;
        }

        private bool OnPermissionRequest(IntPtr view, IntPtr request, IntPtr data)
        {
            if (_closed || request == IntPtr.Zero)
                return false;

            try
            {
                nuint mediaKeyType = webkit_media_key_system_permission_request_get_type();
                if (mediaKeyType != 0 && g_type_check_instance_is_a(request, mediaKeyType))
                {
                    webkit_permission_request_allow(request);
                    return true;
                }
            }
            catch (Exception)
            {
            }

            return false;
        }

        private void SyncSource()
        {
            if (_view == IntPtr.Zero)
                return;

            string uri = Marshal.PtrToStringUTF8(webkit_web_view_get_uri(_view)) ?? string.Empty;
            if (string.IsNullOrEmpty(uri) || string.Equals(uri, _source, StringComparison.Ordinal))
                return;

            _source = uri;
            RaiseOnUi(() => SourceChanged?.Invoke(this, new CoreWebView2SourceChangedEventArgs()));
        }

        private void RaiseOnUi(Action action)
        {
            if (_closed)
                return;

            Dispatcher? dispatcher = _dispatcher ?? Application.Current?.Dispatcher;
            if (dispatcher == null || dispatcher.HasShutdownStarted)
                return;

            if (dispatcher.CheckAccess())
                action();
            else
                dispatcher.BeginInvoke(action);
        }
    }
}

namespace Microsoft.Web.WebView2.Wpf
{
    public class WebView2 : System.Windows.Controls.Control, IDisposable
    {
        private const string LOG_IDENT = "WebView2";

        private const uint PaintPumpInterval = 33;

        private const int MaxReparentRetries = 6;

        private readonly List<Delegate> _handlers = new();

        private DispatcherTimer? _reparentTimer;

        private GSourceFunc? _paintPump;

        private IntPtr _gtkWindow;

        private IntPtr _gtkView;

        private uint _childXid;

        private uint _hostXid;

        private int _reparentRetries;

        private Rect _lastRect;

        private System.Drawing.Color _defaultBackgroundColor;

        private bool _disposed;

        public WebView2()
        {
            Loaded += OnLoaded;
            Unloaded += OnUnloaded;
            LayoutUpdated += OnLayoutUpdated;
            SizeChanged += OnSizeChanged;
        }

        public Core.CoreWebView2? CoreWebView2 { get; private set; }

        public System.Drawing.Color DefaultBackgroundColor
        {
            get => _defaultBackgroundColor;
            set
            {
                _defaultBackgroundColor = value;
                if (_gtkView != IntPtr.Zero && Voidstrap.Utility.Platform.UsesLinuxHost && LinuxWebPanel.IsSupported)
                    LinuxWebPanel.Post(ApplyBackgroundColor);
            }
        }

        private void ApplyBackgroundColor()
        {
            if (_disposed || _gtkView == IntPtr.Zero || _defaultBackgroundColor == System.Drawing.Color.Empty)
                return;

            GdkRGBA rgba = new()
            {
                Red = _defaultBackgroundColor.R / 255d,
                Green = _defaultBackgroundColor.G / 255d,
                Blue = _defaultBackgroundColor.B / 255d,
                Alpha = _defaultBackgroundColor.A / 255d,
            };
            webkit_web_view_set_background_color(_gtkView, ref rgba);
        }

        public async Task EnsureCoreWebView2Async(Core.CoreWebView2Environment? environment = null)
        {
            if (_disposed || CoreWebView2 != null)
                return;

            Core.CoreWebView2Environment resolved = environment ?? await Core.CoreWebView2Environment.CreateAsync();
            Core.CoreWebView2 core = new(resolved);

            if (!Voidstrap.Utility.Platform.UsesLinuxHost || !LinuxWebPanel.IsSupported || !await LinuxWebPanel.EnsureWebKitInstalledAsync())
            {
                CoreWebView2 = core;
                return;
            }

            Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
            TaskCompletionSource<bool> created = new(TaskCreationOptions.RunContinuationsAsynchronously);

            LinuxWebPanel.Post(() =>
            {
                try
                {
                    if (_disposed)
                    {
                        created.TrySetResult(false);
                        return;
                    }

                    IntPtr context = Core.CoreWebView2Environment.GetOrCreateWebKitContext(resolved.UserDataFolder);
                    _gtkView = webkit_web_view_new_with_context(context);
                    ApplyBackgroundColor();

                    ButtonEventHandler pressHandler = OnGtkButtonPress;
                    _handlers.Add(pressHandler);
                    g_signal_connect_data(_gtkView, "button-press-event", Marshal.GetFunctionPointerForDelegate(pressHandler), IntPtr.Zero, IntPtr.Zero, 0);

                    core.Attach(IntPtr.Zero, _gtkView, dispatcher);
                    created.TrySetResult(true);
                }
                catch (Exception ex)
                {
                    Voidstrap.App.Logger?.WriteLine(LOG_IDENT, "The WebView2 GTK host could not be created: " + ex.Message);
                    created.TrySetResult(false);
                }
            });

            await created.Task;
            if (_disposed)
                return;

            CoreWebView2 = core;
            core.NavigationCompleted += OnCoreNavigationCompleted;
            TryEmbedInHostWindow();
        }

        private void OnCoreNavigationCompleted(object? sender, Core.CoreWebView2NavigationCompletedEventArgs e)
        {
            if (_disposed || _gtkWindow == IntPtr.Zero || _childXid == 0)
                return;

            LinuxWebPanel.Post(RefreshGtkWindow);
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            if (!_disposed && CoreWebView2 != null && _childXid == 0)
                TryEmbedInHostWindow();
        }

        private void OnUnloaded(object sender, RoutedEventArgs e)
        {
            Dispose();
        }

        private void OnSizeChanged(object sender, SizeChangedEventArgs e)
        {
            SyncBounds();
        }

        private void OnLayoutUpdated(object? sender, EventArgs e)
        {
            SyncBounds();
        }

        private void TryEmbedInHostWindow()
        {
            if (_disposed || _gtkView == IntPtr.Zero || _gtkWindow != IntPtr.Zero)
                return;

            Window? host = Window.GetWindow(this);
            if (host == null)
            {
                StartReparentRetryTimer();
                return;
            }

            uint hostXid = ResolveHostWindow(host);
            if (hostXid == 0)
            {
                StartReparentRetryTimer();
                return;
            }

            StopReparentRetryTimer();
            _hostXid = hostXid;
            Rect rect = ResolveRect(host);
            if (rect.Width < 1d || rect.Height < 1d)
                rect = new Rect(0d, 38d, Math.Max(1d, host.ActualWidth), Math.Max(1d, host.ActualHeight - 38d));
            _lastRect = rect;

            LinuxWebPanel.Post(() =>
            {
                if (_disposed || _gtkView == IntPtr.Zero || _gtkWindow != IntPtr.Zero)
                    return;

                int width = Math.Max(1, (int)rect.Width);
                int height = Math.Max(1, (int)rect.Height);
                _gtkWindow = gtk_window_new(GtkWindowPopup);
                gtk_window_set_decorated(_gtkWindow, false);
                gtk_window_resize(_gtkWindow, width, height);
                gtk_container_add(_gtkWindow, _gtkView);
                CoreWebView2?.SetWindow(_gtkWindow);
                gtk_widget_realize(_gtkWindow);
                gtk_widget_show_all(_gtkWindow);

                IntPtr gdkWindow = gtk_widget_get_window(_gtkWindow);
                if (gdkWindow == IntPtr.Zero)
                    return;

                _childXid = gdk_x11_window_get_xid(gdkWindow);
                IntPtr display = LinuxWebPanel.Display;
                if (_childXid == 0 || display == IntPtr.Zero)
                    return;

                int reparent = XReparentWindow(display, _childXid, _hostXid, (int)rect.X, (int)rect.Y);
                _ = XMoveResizeWindow(display, _childXid, (int)rect.X, (int)rect.Y, (uint)width, (uint)height);
                _ = XMapWindow(display, _childXid);
                _ = XFlush(display);
                Voidstrap.App.Logger?.WriteLine(LOG_IDENT, $"child {_childXid:X} reparent {reparent} into {_hostXid:X} at {rect.X:F0},{rect.Y:F0} {width}x{height}");
                RefreshGtkWindow();
                StartPaintPump();
            });
        }

        private void RefreshGtkWindow()
        {
            if (_disposed || _gtkWindow == IntPtr.Zero || _childXid == 0)
                return;

            gtk_widget_hide(_gtkWindow);
            gtk_widget_show_all(_gtkWindow);
            if (_gtkView != IntPtr.Zero)
                gtk_widget_queue_draw(_gtkView);

            IntPtr display = LinuxWebPanel.Display;
            if (display != IntPtr.Zero)
            {
                _ = XMapWindow(display, _childXid);
                _ = XFlush(display);
            }
        }

        private void StartReparentRetryTimer()
        {
            if (_reparentTimer != null || _reparentRetries >= MaxReparentRetries)
                return;

            _reparentTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            _reparentTimer.Tick += ReparentTimer_Tick;
            _reparentTimer.Start();
        }

        private void StopReparentRetryTimer()
        {
            if (_reparentTimer == null)
                return;

            _reparentTimer.Stop();
            _reparentTimer.Tick -= ReparentTimer_Tick;
            _reparentTimer = null;
        }

        private void ReparentTimer_Tick(object? sender, EventArgs e)
        {
            if (_disposed || _childXid != 0)
            {
                StopReparentRetryTimer();
                return;
            }

            _reparentRetries++;
            Window? host = Window.GetWindow(this);
            if (host != null && ResolveHostWindow(host) != 0)
            {
                TryEmbedInHostWindow();
                return;
            }

            if (_reparentRetries < MaxReparentRetries)
                return;

            StopReparentRetryTimer();
            ShowStandaloneFallbackWindow(host?.Title ?? "Spotify", host);
        }

        private void ShowStandaloneFallbackWindow(string title, Window? host)
        {
            int width = host != null && host.ActualWidth > 100 ? (int)host.ActualWidth : 520;
            int height = host != null && host.ActualHeight > 100 ? (int)host.ActualHeight : 680;

            LinuxWebPanel.Post(() =>
            {
                if (_disposed || _gtkView == IntPtr.Zero || _gtkWindow != IntPtr.Zero)
                    return;

                _gtkWindow = gtk_window_new(0);
                gtk_window_set_title(_gtkWindow, title);
                gtk_window_resize(_gtkWindow, width, height);
                gtk_container_add(_gtkWindow, _gtkView);
                CoreWebView2?.SetWindow(_gtkWindow);
                gtk_widget_show_all(_gtkWindow);
                StartPaintPump();
            });
        }

        private void SyncBounds()
        {
            if (_disposed || _childXid == 0 || _gtkWindow == IntPtr.Zero)
                return;

            Window? host = Window.GetWindow(this);
            if (host == null)
            {
                StartReparentRetryTimer();
                return;
            }

            Rect rect = ResolveRect(host);
            if (rect.Width < 1d || rect.Height < 1d)
                return;

            if (Math.Abs(rect.X - _lastRect.X) < 0.5d
                && Math.Abs(rect.Y - _lastRect.Y) < 0.5d
                && Math.Abs(rect.Width - _lastRect.Width) < 0.5d
                && Math.Abs(rect.Height - _lastRect.Height) < 0.5d)
            {
                return;
            }

            _lastRect = rect;
            LinuxWebPanel.Post(() =>
            {
                if (_disposed || _gtkWindow == IntPtr.Zero)
                    return;

                int width = Math.Max(1, (int)rect.Width);
                int height = Math.Max(1, (int)rect.Height);
                gtk_window_resize(_gtkWindow, width, height);
                IntPtr display = LinuxWebPanel.Display;
                if (display != IntPtr.Zero && _childXid != 0)
                {
                    _ = XMoveResizeWindow(display, _childXid, (int)rect.X, (int)rect.Y, (uint)width, (uint)height);
                    _ = XFlush(display);
                    RefreshGtkWindow();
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

        private bool OnGtkButtonPress(IntPtr widget, IntPtr evt, IntPtr data)
        {
            IntPtr display = LinuxWebPanel.Display;
            if (display != IntPtr.Zero && _childXid != 0)
            {
                _ = XSetInputFocus(display, _childXid, 1, 0);
                _ = XFlush(display);
            }

            if (_gtkView != IntPtr.Zero)
                gtk_widget_grab_focus(_gtkView);

            return false;
        }

        private void StartPaintPump()
        {
            if (_paintPump != null)
                return;

            _paintPump = _ =>
            {
                if (_disposed || _gtkWindow == IntPtr.Zero)
                    return false;

                IntPtr gdkWindow = gtk_widget_get_window(_gtkWindow);
                if (gdkWindow != IntPtr.Zero)
                {
                    gdk_window_invalidate_rect(gdkWindow, IntPtr.Zero, true);
                    gdk_window_process_updates(gdkWindow, true);
                }

                return true;
            };

            g_timeout_add(PaintPumpInterval, _paintPump, IntPtr.Zero);
        }

        public void Dispose()
        {
            if (_disposed)
                return;

            _disposed = true;
            Loaded -= OnLoaded;
            Unloaded -= OnUnloaded;
            LayoutUpdated -= OnLayoutUpdated;
            SizeChanged -= OnSizeChanged;
            StopReparentRetryTimer();

            _handlers.Clear();
            _childXid = 0;
            _gtkView = IntPtr.Zero;
            _gtkWindow = IntPtr.Zero;
            if (CoreWebView2 != null)
            {
                CoreWebView2.NavigationCompleted -= OnCoreNavigationCompleted;
                CoreWebView2.Shutdown();
                CoreWebView2 = null;
            }
            GC.SuppressFinalize(this);
        }
    }

    public class WebView2CompositionControl : WebView2
    {
    }
}
