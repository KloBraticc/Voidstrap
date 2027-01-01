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

    public enum CoreWebView2WebErrorStatus
    {
        Unknown,
        OperationCanceled,
        CannotConnect,
    }

    public enum CoreWebView2ProcessFailedKind
    {
        BrowserProcessExited,
        RenderProcessExited,
        RenderProcessUnresponsive,
    }

    public enum CoreWebView2ProcessFailedReason
    {
        Unexpected,
        Unresponsive,
        Terminated,
        Crashed,
        OutOfMemory,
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
                    IntPtr context = LinuxWebPanel.GetOrCreateContext(_environment.UserDataFolder);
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

        public bool IsReputationCheckingRequired { get; set; }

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
        private readonly string _userDataFolder;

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
            CoreWebView2 core = await CreateViewAsync(
                (_, view) =>
                {
                    IntPtr window = gtk_offscreen_window_new();
                    gtk_window_resize(window, 1280, 900);
                    gtk_widget_set_size_request(view, 1280, 900);
                    gtk_container_add(window, view);
                    gtk_widget_realize(window);
                    gtk_widget_show_all(window);
                    return window;
                }
            );
            return new CoreWebView2Controller(core);
        }

        internal async Task<CoreWebView2> CreateViewAsync(Func<CoreWebView2, IntPtr, IntPtr> host)
        {
            if (!Voidstrap.Utility.Platform.UsesLinuxHost || !LinuxWebPanel.IsSupported || !await LinuxWebPanel.EnsureWebKitInstalledAsync())
                throw new PlatformNotSupportedException("No web engine is available on this system");

            Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
            CoreWebView2 core = new(this);
            TaskCompletionSource created = new(TaskCreationOptions.RunContinuationsAsynchronously);
            LinuxWebPanel.Post(() =>
            {
                try
                {
                    IntPtr view = webkit_web_view_new_with_context(LinuxWebPanel.GetOrCreateContext(_userDataFolder));
                    core.Attach(host(core, view), view, dispatcher);
                    created.TrySetResult();
                }
                catch (Exception ex)
                {
                    created.TrySetException(ex);
                }
            });
            await created.Task;
            return core;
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

        public CoreWebView2WebErrorStatus WebErrorStatus { get; set; }
    }

    public class CoreWebView2ProcessFailedEventArgs
    {
        internal CoreWebView2ProcessFailedEventArgs(CoreWebView2ProcessFailedKind kind, CoreWebView2ProcessFailedReason reason)
        {
            ProcessFailedKind = kind;
            Reason = reason;
        }

        public CoreWebView2ProcessFailedKind ProcessFailedKind { get; }

        public CoreWebView2ProcessFailedReason Reason { get; }

        public int ExitCode { get; }
    }

    public class CoreWebView2Controller
    {
        private System.Drawing.Rectangle _bounds;

        private bool _isVisible;

        internal CoreWebView2Controller(CoreWebView2 core)
        {
            CoreWebView2 = core;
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

        private const int WebKitNetworkErrorCancelled = 302;

        private const int WebKitPolicyErrorInterrupted = 102;

        private const string ErrorPageStart = "<!doctype html><body style=\"margin:0;height:100vh;display:grid;place-items:center;text-align:center;background:#121212;color:#d0d0d0;font:15px sans-serif\">";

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

        private string _requested = string.Empty;

        private bool _isPlayingAudio;

        private bool _isMuted;

        private bool _loadCommitted;

        private CoreWebView2WebErrorStatus? _loadError;

        private bool _loadingErrorPage;

        private CoreWebView2MemoryUsageTargetLevel _memoryUsageTargetLevel;

        private bool _closed;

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
                LinuxWebPanel.Post(() =>
                {
                    if (_view != IntPtr.Zero)
                        webkit_web_view_set_is_muted(_view, value);
                });
            }
        }

        public CoreWebView2Settings Settings { get; } = new();

        public CoreWebView2Environment Environment { get; }

        public CoreWebView2Profile Profile { get; }

        public event EventHandler<CoreWebView2SourceChangedEventArgs>? SourceChanged;

        public event EventHandler<object>? IsDocumentPlayingAudioChanged;

        public event EventHandler<CoreWebView2WebMessageReceivedEventArgs>? WebMessageReceived;

        public event EventHandler<CoreWebView2NavigationCompletedEventArgs>? NavigationCompleted;

        public event EventHandler<CoreWebView2ProcessFailedEventArgs>? ProcessFailed;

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

        internal IntPtr View => _view;

        internal IntPtr Window
        {
            get => _window;
            set => _window = value;
        }

        internal void Connect(IntPtr target, string signal, Delegate handler) => LinuxWebKitInterop.Connect(target, signal, handler, _handlers);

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
                Connect(_manager, "script-message-received::voidstrap", new ScriptMessageHandler(OnScriptMessage));
                AddScript(_manager, LinuxWebPanel.WebPanelBridge);
            }

            Connect(view, "destroy", new DestroyHandler(OnDestroyed));
            Connect(view, "load-changed", new LoadChangedHandler(OnLoadChanged));
            Connect(view, "load-failed", new LoadFailedHandler(OnLoadFailed));
            Connect(view, "web-process-terminated", new ProcessTerminatedHandler(OnProcessTerminated));
            Connect(view, "notify::is-web-process-responsive", new GNotifyHandler(OnResponsiveChanged));
            Connect(view, "notify::uri", new GNotifyHandler(OnUriChanged));
            Connect(view, "notify::is-playing-audio", new GNotifyHandler(OnAudioChanged));
            Connect(view, "decide-policy", new DecidePolicyHandler(OnDecidePolicy));
            Connect(view, "context-menu", new ContextMenuHandler(OnContextMenu));
            Connect(view, "permission-request", new PermissionHandler(OnPermissionRequest));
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
            LinuxWebPanel.Post(() =>
            {
                if (_view != IntPtr.Zero)
                {
                    LinuxWebPanel.EndIfHung(_view);
                    webkit_web_view_stop_loading(_view);
                    gtk_widget_destroy(_window == IntPtr.Zero ? _view : _window);
                }
                GC.KeepAlive(this);
            });
        }

        private void OnDestroyed(IntPtr view, IntPtr data)
        {
            _view = IntPtr.Zero;
            _window = IntPtr.Zero;
            _manager = IntPtr.Zero;
            if (!_closed)
                RaiseProcessFailed(CoreWebView2ProcessFailedKind.BrowserProcessExited, CoreWebView2ProcessFailedReason.Unexpected);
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
                        AddScript(_manager, javaScript);

                    done.TrySetResult(string.Empty);
                }
                catch (Exception ex)
                {
                    Voidstrap.App.Logger?.WriteWarning(LOG_IDENT, "A startup script could not be added: " + ex.Message);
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
                    Voidstrap.App.Logger?.WriteWarning(LOG_IDENT, "A script evaluation failed: " + ex.Message);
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

            _requested = uri;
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

            if (_source.Length == 0)
            {
                Navigate(_requested);
                return;
            }

            LinuxWebPanel.Post(() =>
            {
                if (!_closed && _view != IntPtr.Zero)
                    webkit_web_view_reload(_view);
            });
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
                    Voidstrap.App.Logger?.WriteWarning(LOG_IDENT, "Script evaluation returned an error");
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

                    tcs.TrySetResult(TakeText(jsonPtr));
                }
                finally
                {
                    g_object_unref(value);
                }
            }
            catch (Exception ex)
            {
                Voidstrap.App.Logger?.WriteWarning(LOG_IDENT, "Script evaluation threw " + ex.GetType().Name);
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
                _loadError = null;
                return;
            }

            _loadCommitted = true;
            SyncSource();
            if (loadEvent != WebKitLoadFinished)
                return;

            CoreWebView2WebErrorStatus? error = _loadError;
            _loadError = null;
            if (_loadingErrorPage && error != CoreWebView2WebErrorStatus.CannotConnect)
            {
                _loadingErrorPage = false;
                return;
            }

            CoreWebView2NavigationCompletedEventArgs args = new() { IsSuccess = error == null, WebErrorStatus = error ?? CoreWebView2WebErrorStatus.Unknown };
            RaiseOnUi(() => NavigationCompleted?.Invoke(this, args));
        }

        private bool OnLoadFailed(IntPtr view, int loadEvent, IntPtr failingUri, IntPtr error, IntPtr data)
        {
            GError details = error == IntPtr.Zero ? default : Marshal.PtrToStructure<GError>(error);
            bool interrupted = (details.Domain == webkit_network_error_quark() && details.Code == WebKitNetworkErrorCancelled)
                || (details.Domain == webkit_policy_error_quark() && details.Code == WebKitPolicyErrorInterrupted);
            _loadError = interrupted ? CoreWebView2WebErrorStatus.OperationCanceled : CoreWebView2WebErrorStatus.CannotConnect;
            if (_closed || interrupted)
                return true;

            string message = Marshal.PtrToStringUTF8(details.Message) ?? string.Empty;
            Voidstrap.App.Logger?.WriteWarning(LOG_IDENT, "A page could not be loaded: " + message);
            _loadingErrorPage = true;
            webkit_web_view_load_alternate_html(view, ErrorPageStart + WebUtility.HtmlEncode(message), Marshal.PtrToStringUTF8(failingUri), null);
            return true;
        }

        private void OnProcessTerminated(IntPtr view, int reason, IntPtr data)
        {
            if (_closed)
                return;

            _isPlayingAudio = false;
            RaiseProcessFailed(CoreWebView2ProcessFailedKind.RenderProcessExited, reason switch
            {
                0 => CoreWebView2ProcessFailedReason.Crashed,
                1 => CoreWebView2ProcessFailedReason.OutOfMemory,
                2 => CoreWebView2ProcessFailedReason.Terminated,
                _ => CoreWebView2ProcessFailedReason.Unexpected,
            });
        }

        private void OnResponsiveChanged(IntPtr instance, IntPtr pspec, IntPtr data)
        {
            if (!_closed && !webkit_web_view_get_is_web_process_responsive(instance))
                RaiseProcessFailed(CoreWebView2ProcessFailedKind.RenderProcessUnresponsive, CoreWebView2ProcessFailedReason.Unresponsive);
        }

        private void RaiseProcessFailed(CoreWebView2ProcessFailedKind kind, CoreWebView2ProcessFailedReason reason)
        {
            CoreWebView2ProcessFailedEventArgs args = new(kind, reason);
            RaiseOnUi(() => ProcessFailed?.Invoke(this, args));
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

                string text = TakeText(jsc_value_to_string(value));
                IntPtr jsonPtr = jsc_value_to_json(value, 0);
                string json = jsonPtr == IntPtr.Zero ? JsonSerializer.Serialize(text) : TakeText(jsonPtr);

                RaiseOnUi(() => WebMessageReceived?.Invoke(this, new CoreWebView2WebMessageReceivedEventArgs(text, json, _source)));
            }
            catch (Exception ex)
            {
                Voidstrap.App.Logger?.WriteWarning(LOG_IDENT, "A script message failed: " + ex.Message);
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

        private const int MaxReparentRetries = 6;

        private DispatcherTimer? _reparentTimer;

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
                if (CoreWebView2 is { } core)
                    LinuxWebPanel.Post(() => ApplyBackgroundColor(core.View));
            }
        }

        private void ApplyBackgroundColor(IntPtr view)
        {
            if (view == IntPtr.Zero || _defaultBackgroundColor == System.Drawing.Color.Empty)
                return;

            GdkRGBA rgba = new()
            {
                Red = _defaultBackgroundColor.R / 255d,
                Green = _defaultBackgroundColor.G / 255d,
                Blue = _defaultBackgroundColor.B / 255d,
                Alpha = _defaultBackgroundColor.A / 255d,
            };
            webkit_web_view_set_background_color(view, ref rgba);
        }

        public async Task EnsureCoreWebView2Async(Core.CoreWebView2Environment? environment = null)
        {
            if (_disposed || CoreWebView2 != null)
                return;

            Core.CoreWebView2Environment resolved = environment ?? await Core.CoreWebView2Environment.CreateAsync();
            Core.CoreWebView2 core = await resolved.CreateViewAsync(
                (created, view) =>
                {
                    ApplyBackgroundColor(view);
                    created.Connect(view, "button-press-event", new ButtonEventHandler(OnGtkButtonPress));
                    return IntPtr.Zero;
                }
            );
            if (_disposed)
            {
                core.Shutdown();
                return;
            }

            CoreWebView2 = core;
            core.NavigationCompleted += OnCoreNavigationCompleted;
            TryEmbedInHostWindow();
        }

        private void OnCoreNavigationCompleted(object? sender, Core.CoreWebView2NavigationCompletedEventArgs e)
        {
            if (CoreWebView2 is { } core && _childXid != 0)
                LinuxWebPanel.Post(() => RefreshGtkWindow(core));
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            if (_childXid == 0)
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
            if (CoreWebView2 is not { } core || core.Window != IntPtr.Zero)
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
                if (_disposed || core.View == IntPtr.Zero || core.Window != IntPtr.Zero)
                    return;

                int width = Math.Max(1, (int)rect.Width);
                int height = Math.Max(1, (int)rect.Height);
                IntPtr window = gtk_window_new(GtkWindowPopup);
                gtk_window_set_decorated(window, false);
                gtk_window_resize(window, width, height);
                gtk_container_add(window, core.View);
                core.Window = window;
                gtk_widget_realize(window);
                gtk_widget_show_all(window);

                IntPtr gdkWindow = gtk_widget_get_window(window);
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
                RefreshGtkWindow(core);
                LinuxWebPanel.KeepPainting(() => core.Window);
            });
        }

        private void RefreshGtkWindow(Core.CoreWebView2 core)
        {
            if (core.Window == IntPtr.Zero)
                return;

            gtk_widget_hide(core.Window);
            gtk_widget_show_all(core.Window);
            gtk_widget_queue_draw(core.View);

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
            if (CoreWebView2 is not { } core)
                return;

            int width = host != null && host.ActualWidth > 100 ? (int)host.ActualWidth : 520;
            int height = host != null && host.ActualHeight > 100 ? (int)host.ActualHeight : 680;

            LinuxWebPanel.Post(() =>
            {
                if (_disposed || core.View == IntPtr.Zero || core.Window != IntPtr.Zero)
                    return;

                IntPtr window = gtk_window_new(0);
                gtk_window_set_title(window, title);
                gtk_window_resize(window, width, height);
                gtk_container_add(window, core.View);
                core.Window = window;
                core.Connect(window, "delete-event", new ButtonEventHandler(OnStandaloneClosing));
                gtk_widget_show_all(window);
                LinuxWebPanel.KeepPainting(() => core.Window);
            });
        }

        private bool OnStandaloneClosing(IntPtr window, IntPtr evt, IntPtr data)
        {
            Dispatcher.BeginInvoke(
                new Action(() =>
                {
                    if (Window.GetWindow(this) is { } host)
                        host.Close();
                    else
                        Dispose();
                })
            );
            return true;
        }

        private void SyncBounds()
        {
            if (CoreWebView2 is not { } core || _childXid == 0)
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
                if (core.Window == IntPtr.Zero)
                    return;

                int width = Math.Max(1, (int)rect.Width);
                int height = Math.Max(1, (int)rect.Height);
                gtk_window_resize(core.Window, width, height);
                IntPtr display = LinuxWebPanel.Display;
                if (display != IntPtr.Zero && _childXid != 0)
                {
                    _ = XMoveResizeWindow(display, _childXid, (int)rect.X, (int)rect.Y, (uint)width, (uint)height);
                    _ = XFlush(display);
                    RefreshGtkWindow(core);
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

            gtk_widget_grab_focus(widget);
            return false;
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
