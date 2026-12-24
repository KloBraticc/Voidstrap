using System.Numerics;
using System.Runtime.InteropServices;
using Voidstrap.Integrations.AntiAliasing;
using Voidstrap.Integrations.FrameGeneration;
using Voidstrap.Integrations.MotionBlur;
using Voidstrap.Integrations.RiShade;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DirectComposition;
using Vortice.DXGI;
using Vortice.Mathematics;
using D3D11 = Vortice.Direct3D11.D3D11;
using DCompApi = Vortice.DirectComposition.DComp;
using Interop = Voidstrap.Integrations.AntiAliasing.AntiAliasingInterop;

namespace Voidstrap.Integrations.Overlays
{
    internal sealed partial class OverlayCompositor
    {
        private const string ClassName = "VoidstrapOverlayCompositor";
        private const string CaptureWindowName = "Voidstrap Game Output";
        private const string LOG_IDENT = "Overlays";
        private const int HudX = 18;
        private const int HudY = 120;
        private const int BackBuffers = 3;
        private const long HomepageMediaProbeIntervalMs = 1000;
        private const double OverlayRefreshIntervalMs = 250.0;

        private Interop.WndProcDelegate? _wndProc;
        private IntPtr _hwnd;
        private ushort _classAtom;
        private IntPtr _hInstance;
        private bool _outputShown;
        private bool _displayChanged;

        private ID3D11Device? _device;
        private ID3D11DeviceContext? _context;
        private IDXGIFactory2? _factory;
        private OutputImage? _output;
        private OutputImage? _onScreen;
        private IDCompositionDevice? _dcompDevice;
        private IDCompositionTarget? _dcompTarget;
        private IDCompositionVisual? _dcompVisual;

        private IDXGIOutputDuplication? _duplication;
        private RiShadeWgc? _wgc;
        private IntPtr _wgcHwnd;
        private double _wgcRebindAtMs;
        private int _outputLeft;
        private int _outputTop;
        private int _outputRight;
        private int _outputBottom;
        private IntPtr _displayMonitor;
        private int _captureFailures;
        private bool _deviceLost;
        private int _stableCaptureFrames;
        private long _captureUnstableSinceMs;
        private long _lastRecreateMs;
        private double _windowCaptureRetryAtMs;
        private double _captureRestartAllowedAtMs;
        private bool _firstCaptureLogged;
        private bool? _recordingVisible;
        private double _captureSrcMs;
        private long _lastFreshTick;
        private bool _stallHidden;

        private ID3D11VertexShader? _vs;
        private ID3D11PixelShader? _psPass;
        private ID3D11PixelShader? _psCropSrgb;
        private ID3D11PixelShader? _psOverlay;
        private ID3D11PixelShader? _psHomeBackground;
        private ID3D11SamplerState? _sampler;
        private ID3D11Buffer? _cbuffer;
        private ID3D11BlendState? _hudBlend;

        private HomepageBackgroundMedia? _homepageMedia;
        private HomepageVideoDecoder? _homepageVideo;
        private string _homepageMediaPath = "";
        private string _homepageMediaRequestedPath = "";
        private string _homepageMediaResolvedPath = "";
        private long _homepageMediaProbeMs;
        private ID3D11Texture2D? _homepageMediaTexture;
        private ID3D11ShaderResourceView? _homepageMediaSrv;
        private int _homepageMediaWidth;
        private int _homepageMediaHeight;
        private long _homepageMediaVersion;
        private bool _homepageMediaUploaded;
        private volatile bool _homepageRepaintDue = true;
        private double _homepageIdleNextMs;

        private readonly OverlayCrosshair _crosshair = new OverlayCrosshair();
        private double _crosshairRefreshMs;

        private readonly RenderImage?[] _stages = new RenderImage?[2];
        private RenderImage? _raw;
        private bool _rawValid;
        private Vector4 _dims;

        private readonly AntiAliasingOverlay _aa = new AntiAliasingOverlay();
        private readonly MotionBlurOverlay _motionBlur = new MotionBlurOverlay();
        private bool _aaAttached;
        private bool _mbAttached;
        private long _aaAttachRetryAt;
        private long _mbAttachRetryAt;

        private int _width;
        private int _height;
        private int _rectLeft;
        private int _rectTop;
        private double _refreshHz = 60.0;

        private IntPtr _robloxHwnd;
        private bool _hiddenByFocus;
        private int _pendingW;
        private int _pendingH;
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private double _lastHwndResolve;
        private long _nextVisibilityCheckMs;
        private long _nextFollowMs;
        private int _threadPriority;

        private long _captured;
        private long _presented;
        private long _generated;
        private long _capturedAtLastLog;
        private long _presentedAtLastLog;
        private long _generatedAtLastLog;
        private double _lastStatsLog;
        private string _chain = "";
        private (bool, bool, bool) _loggedStages;

        private double _lastSettingsCheckSec;
        private DateTime _settingsFileTimeUtc;
        private Task _settingsCheck = Task.CompletedTask;

        [LibraryImport("user32.dll")]
        private static partial uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);

        private static double QpcMs => Stopwatch.GetTimestamp() * 1000.0 / Stopwatch.Frequency;

        private void UpdateThreadPriority()
        {
            int priority =
                _timeline.Generating ? CompositorPriority.TimeCritical
                : OverlayHub.InGame ? CompositorPriority.Highest
                : CompositorPriority.BelowNormal;
            if (priority == _threadPriority)
                return;
            _threadPriority = priority;
            CompositorPriority.SetThread(priority);
        }

        public void Run(CancellationToken token)
        {
            try
            {
                CompositorPriority.LeaveEfficiencyMode();
                ResolveRobloxHwnd();
                if (!TryGetRobloxRect(out var rect))
                {
                    App.Logger.WriteLine(LOG_IDENT, "Roblox window disappeared before compositor start");
                    return;
                }
                _rectLeft = rect.Left;
                _rectTop = rect.Top;
                _width = Math.Max(16, rect.Right - rect.Left);
                _height = Math.Max(16, rect.Bottom - rect.Top);
                App.Logger.WriteLine(LOG_IDENT, $"Starting compositor for Roblox at {_rectLeft},{_rectTop} size {_width}x{_height}");

                CreateWindow();
                CreateDevice();
                ProtectDevice();
                ResolveRobloxHwnd();
                RefreshDisplayRate();
                CreateCapture();
                CreateComposition();
                CreatePipeline();

                App.Logger.WriteLine(
                    LOG_IDENT,
                    $"Compositor started. Anti Aliasing {AntiAliasingSettings.MethodNames[AntiAliasingSettings.MethodIndex]}, Motion Blur {MotionBlurSettings.Describe()}, Frame Generation {(FrameGenSettings.Enabled ? "on" : "off")}, display {_refreshHz:0}Hz"
                );
                OverlayHub.SetCompositorLive(true);

                while (!token.IsCancellationRequested)
                {
                    while (Interop.PeekMessageW(out Interop.MSG msg, IntPtr.Zero, 0, 0, Interop.PM_REMOVE))
                    {
                        Interop.TranslateMessage(ref msg);
                        Interop.DispatchMessageW(ref msg);
                    }

                    if (_deviceLost)
                    {
                        App.Logger.WriteLine(LOG_IDENT, "Restarting the compositor session to recover");
                        break;
                    }

                    OverlayHub.CompositorHeartbeat();
                    if (OverlayHub.TakeCompositorStallHidden())
                    {
                        App.Logger.WriteLine(LOG_IDENT, "Compositor responded again, its window returns with the next frame");
                        _lastFreshTick = Environment.TickCount64;
                        HideOutput();
                    }

                    if (!OverlayHub.HomepageBackgroundActive)
                        ReleaseHomepageResources();

                    if (!OverlaySettings.AnyEnabled)
                    {
                        App.Logger.WriteLine(LOG_IDENT, "All overlays turned off, closing the compositor");
                        break;
                    }

                    if (!UpdateVisibility(token))
                        continue;

                    FollowRoblox();
                    ReloadSettingsIfChanged();
                    UpdateThreadPriority();
                    RenderFrame(token);
                    LogStatsIfDue();
                }
            }
            catch (Exception ex)
            {
                App.Logger.WriteException("OverlayCompositor::Run", ex);
            }
            finally
            {
                Cleanup();
            }
        }

        private IntPtr WindowProcedure(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam)
        {
            const uint SetCursorMessage = 0x0020;
            const uint DisplayChangeMessage = 0x007E;
            if (message == SetCursorMessage)
            {
                Interop.SetCursor(Interop.LoadCursorW(IntPtr.Zero, (IntPtr)32512));
                return 1;
            }
            if (message == DisplayChangeMessage)
                _displayChanged = true;
            return Interop.DefWindowProcW(hwnd, message, wParam, lParam);
        }

        private void CreateWindow()
        {
            _hInstance = Interop.GetModuleHandleW(null);
            _wndProc = WindowProcedure;
            IntPtr classNamePtr = Marshal.StringToHGlobalUni(ClassName);
            try
            {
                var wc = new Interop.WNDCLASSEXW
                {
                    cbSize = (uint)Marshal.SizeOf<Interop.WNDCLASSEXW>(),
                    lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProc),
                    hInstance = _hInstance,
                    hCursor = Interop.LoadCursorW(IntPtr.Zero, (IntPtr)32512),
                    lpszClassName = classNamePtr,
                };
                _classAtom = Interop.RegisterClassExW(ref wc);

                int exStyle =
                    Interop.WS_EX_NOACTIVATE
                    | Interop.WS_EX_TOOLWINDOW
                    | Interop.WS_EX_TRANSPARENT
                    | Interop.WS_EX_TOPMOST
                    | Interop.WS_EX_LAYERED
                    | Interop.WS_EX_NOREDIRECTIONBITMAP;
                _hwnd = Interop.CreateWindowExW(
                    exStyle,
                    new IntPtr(_classAtom),
                    CaptureWindowName,
                    Interop.WS_POPUP,
                    _rectLeft,
                    _rectTop,
                    _width,
                    _height,
                    IntPtr.Zero,
                    IntPtr.Zero,
                    _hInstance,
                    IntPtr.Zero
                );
                OverlayHub.SetCompositorWindow(_hwnd);
                Interop.SetLayeredWindowAttributes(_hwnd, 0, 255, Interop.LWA_ALPHA);
                Interop.SetWindowPos(
                    _hwnd,
                    Interop.HWND_TOPMOST,
                    _rectLeft,
                    _rectTop,
                    _width,
                    _height,
                    Interop.SWP_NOACTIVATE
                );
                App.Logger.WriteLine(LOG_IDENT, "Compositor window created, click through");
            }
            finally
            {
                Marshal.FreeHGlobal(classNamePtr);
            }
        }

        private const DeviceCreationFlags DeviceFlags =
            DeviceCreationFlags.BgraSupport | DeviceCreationFlags.PreventInternalThreadingOptimizations;

        private static readonly FeatureLevel[] _featureLevels = new[] { FeatureLevel.Level_11_1, FeatureLevel.Level_11_0 };

        private void CreateDevice()
        {
            _factory = DXGI.CreateDXGIFactory2<IDXGIFactory2>(false);

            IDXGIAdapter1? chosen = FindRobloxRenderAdapter();
            try
            {
                int cx = _rectLeft + _width / 2;
                int cy = _rectTop + _height / 2;
                for (uint i = 0; chosen == null; i++)
                {
                    var res = _factory.EnumAdapters1(i, out var adapter);
                    if (res.Failure || adapter == null)
                        break;
                    bool owns = false;
                    for (uint j = 0; !owns; j++)
                    {
                        var ores = adapter.EnumOutputs(j, out var output);
                        if (ores.Failure || output == null)
                            break;
                        try
                        {
                            var dc = output.Description.DesktopCoordinates;
                            owns = cx >= dc.Left && cx < dc.Right && cy >= dc.Top && cy < dc.Bottom;
                        }
                        finally
                        {
                            output.Dispose();
                        }
                    }
                    if (owns)
                        chosen = adapter;
                    else
                        adapter.Dispose();
                }
            }
            catch (Exception ex)
            {
                App.Logger.WriteLine(LOG_IDENT, "Adapter probe failed, using the default adapter: " + ex.Message);
            }

            try
            {
                if (chosen != null)
                {
                    CreateD3DDevice(chosen, DriverType.Unknown).CheckError();
                    App.Logger.WriteLine(
                        LOG_IDENT,
                        $"D3D11 device created on {chosen.Description1.Description}, feature level {_device!.FeatureLevel}"
                    );
                    return;
                }
            }
            catch (Exception ex)
            {
                App.Logger.WriteLine(LOG_IDENT, "Device creation on the display adapter failed: " + ex.Message);
                _context?.Dispose();
                _device?.Dispose();
                _context = null;
                _device = null;
            }
            finally
            {
                chosen?.Dispose();
            }

            try
            {
                CreateD3DDevice(null, DriverType.Hardware).CheckError();
                App.Logger.WriteLine(LOG_IDENT, $"D3D11 device created on the default adapter, feature level {_device!.FeatureLevel}");
            }
            catch (Exception ex)
            {
                App.Logger.WriteLine(LOG_IDENT, "Hardware device unavailable, using the software rasterizer: " + ex.Message);
                _context?.Dispose();
                _device?.Dispose();
                _context = null;
                _device = null;
                D3D11
                    .D3D11CreateDevice(
                        (IDXGIAdapter?)null,
                        DriverType.Warp,
                        DeviceCreationFlags.BgraSupport,
                        _featureLevels,
                        out _device,
                        out _context
                    )
                    .CheckError();
                App.Logger.WriteLine(LOG_IDENT, $"WARP device created, feature level {_device!.FeatureLevel}");
            }
        }

        private IDXGIAdapter1? FindRobloxRenderAdapter()
        {
            try
            {
                List<IDXGIAdapter1> hardware = new();
                for (uint i = 0; ; i++)
                {
                    if (_factory!.EnumAdapters1(i, out IDXGIAdapter1? adapter).Failure || adapter == null)
                        break;
                    if ((adapter.Description1.Flags & AdapterFlags.Software) != 0)
                        adapter.Dispose();
                    else
                        hardware.Add(adapter);
                }
                IDXGIAdapter1? match = null;
                if (
                    hardware.Count > 1
                    && _robloxHwnd != IntPtr.Zero
                    && GetWindowThreadProcessId(_robloxHwnd, out uint pid) != 0
                    && ProcessGpuAdapter.FindRenderAdapterLuid((int)pid) is long luid
                )
                {
                    foreach (IDXGIAdapter1 adapter in hardware)
                    {
                        var id = adapter.Description1.Luid;
                        if (((long)id.HighPart << 32 | id.LowPart) == luid)
                        {
                            match = adapter;
                            break;
                        }
                    }
                }
                foreach (IDXGIAdapter1 adapter in hardware)
                {
                    if (!ReferenceEquals(adapter, match))
                        adapter.Dispose();
                }
                if (match != null)
                    App.Logger.WriteLine(
                        LOG_IDENT,
                        $"Roblox renders on {match.Description1.Description}, the compositor uses the same GPU"
                    );
                return match;
            }
            catch (Exception ex)
            {
                App.Logger.WriteLine(LOG_IDENT, "Could not find the GPU Roblox renders on, using the display's GPU: " + ex.Message);
                return null;
            }
        }

        private void ProtectDevice()
        {
            try
            {
                using ID3D11Multithread multithread = _device!.QueryInterface<ID3D11Multithread>();
                multithread.SetMultithreadProtected(true);
            }
            catch (Exception ex)
            {
                App.Logger.WriteLine(LOG_IDENT, "Graphics device thread protection is unavailable: " + ex.Message);
            }
            try
            {
                using IDXGIDevice dxgiDevice = _device!.QueryInterface<IDXGIDevice>();
                App.Logger.WriteLine(
                    LOG_IDENT,
                    CompositorPriority.SetGpu(true) & dxgiDevice.SetGPUThreadPriority(7).Success
                        ? "Compositor GPU priority raised so Roblox rendering cannot starve the overlay"
                        : "Compositor GPU priority could not be raised, Windows did not allow it"
                );
            }
            catch (Exception ex)
            {
                App.Logger.WriteLine(LOG_IDENT, "Compositor GPU priority is unavailable: " + ex.Message);
            }
        }

        private SharpGen.Runtime.Result CreateD3DDevice(IDXGIAdapter? adapter, DriverType driverType)
        {
            SharpGen.Runtime.Result result = D3D11.D3D11CreateDevice(
                adapter,
                driverType,
                DeviceFlags | DeviceCreationFlags.VideoSupport,
                _featureLevels,
                out _device,
                out _context
            );
            if (result.Success)
                return result;
            _context?.Dispose();
            _device?.Dispose();
            return D3D11.D3D11CreateDevice(adapter, driverType, DeviceFlags, _featureLevels, out _device, out _context);
        }

        private void CreateCapture()
        {
            if (_robloxHwnd == IntPtr.Zero || !Interop.IsWindow(_robloxHwnd))
                ResolveRobloxHwnd();

            _wgc = _robloxHwnd != IntPtr.Zero ? RiShadeWgc.TryCreate(_device!, _robloxHwnd) : null;
            _wgcHwnd = _wgc != null ? _robloxHwnd : IntPtr.Zero;
            if (_wgc == null && _robloxHwnd != IntPtr.Zero)
                App.Logger.WriteLine(
                    LOG_IDENT,
                    "Window capture unavailable for the Roblox window, falling back to desktop duplication which is limited to the monitor refresh rate"
                );
            if (_wgc != null)
            {
                SetRecordingVisibility(true);
                App.Logger.WriteLine(LOG_IDENT, "Using window capture for the Roblox window");
                return;
            }
            if (!CreateDuplicationForRect(_rectLeft, _rectTop))
                App.Logger.WriteLine(LOG_IDENT, "Could not create desktop duplication, will retry while running");
        }

        private void SetRecordingVisibility(bool visible)
        {
            if (_recordingVisible == visible || _hwnd == IntPtr.Zero)
                return;
            uint affinity = visible ? Interop.WDA_NONE : Interop.WDA_EXCLUDEFROMCAPTURE;
            if (!Interop.SetWindowDisplayAffinity(_hwnd, affinity))
            {
                App.Logger.WriteLine(
                    LOG_IDENT,
                    visible
                        ? "Could not make the game output visible to recording software"
                        : "Could not protect screen capture fallback from feedback"
                );
                return;
            }
            _recordingVisible = visible;
            App.Logger.WriteLine(
                LOG_IDENT,
                visible ? "OBS output ready as Voidstrap Game Output" : "OBS output paused while screen capture fallback prevents feedback"
            );
        }

        private void CreateComposition()
        {
            _output = CreateOutput(BackBuffers);
            using var dxgiDevice = _device!.QueryInterface<IDXGIDevice>();
            _dcompDevice = DCompApi.DCompositionCreateDevice<IDCompositionDevice>(dxgiDevice);
            _dcompDevice.CreateTargetForHwnd(_hwnd, true, out _dcompTarget);
            _dcompVisual = _dcompDevice.CreateVisual();
            _dcompTarget!.SetRoot(_dcompVisual);
            _dcompDevice.Commit();
            App.Logger.WriteLine(LOG_IDENT, "DirectComposition swapchain attached to the compositor window");
        }

        private OutputImage CreateOutput(int buffers) => new(_factory!, _device!, _width, _height, buffers);

        private void SetQueuedFrames(uint count)
        {
            if (_device == null || _device.DeviceRemovedReason.Failure)
                return;
            using var dxgiDevice = _device.QueryInterface<IDXGIDevice1>();
            dxgiDevice.MaximumFrameLatency = count;
        }

        private void SetContent(OutputImage? image)
        {
            RetireOutput(_onScreen);
            _onScreen = image;
            _dcompVisual!.SetContent(image?.Chain);
            _dcompDevice!.Commit();
        }

        private void ShowOutput(OutputImage image)
        {
            if (_onScreen != image)
                SetContent(image);
            if (_outputShown)
                return;
            _outputShown = true;
            Interop.ShowWindow(_hwnd, Interop.SW_SHOWNOACTIVATE);
            AssertZOrder();
            OverlayDiagnostics.RaiseOverlayWindows();
        }

        private void HideOutput()
        {
            if (!_outputShown)
                return;
            _outputShown = false;
            _homepageRepaintDue = true;
            Interop.ShowWindow(_hwnd, Interop.SW_HIDE);
            SetContent(null);
        }

        private ID3D11PixelShader CompilePs(string entry) =>
            _device!.CreatePixelShader(OverlayShaderCompiler.Compile(OverlayShaders.Source, entry, "ps_5_0"));

        private void CreatePipeline()
        {
            _vs = _device!.CreateVertexShader(OverlayShaderCompiler.Compile(OverlayShaders.Source, "VSMain", "vs_5_0"));
            _psPass = CompilePs("PSPass");
            _psCropSrgb = CompilePs("PSCropSrgb");
            _psOverlay = CompilePs("PSOverlay");

            _hudBlend = _device.CreateBlendState(
                new BlendDescription(Blend.SourceAlpha, Blend.InverseSourceAlpha, Blend.One, Blend.InverseSourceAlpha)
            );
            _crosshair.Init(_device);

            _sampler = _device.CreateSamplerState(
                new SamplerDescription
                {
                    Filter = Filter.MinMagMipLinear,
                    AddressU = TextureAddressMode.Clamp,
                    AddressV = TextureAddressMode.Clamp,
                    AddressW = TextureAddressMode.Clamp,
                    ComparisonFunc = ComparisonFunction.Never,
                    MinLOD = 0,
                    MaxLOD = float.MaxValue,
                }
            );

            _cbuffer = _device.CreateBuffer(
                new BufferDescription
                {
                    ByteWidth = (uint)Marshal.SizeOf<OverlayParams>(),
                    BindFlags = BindFlags.ConstantBuffer,
                    Usage = ResourceUsage.Default,
                    CPUAccessFlags = CpuAccessFlags.None,
                }
            );

            CreateSizedResources();
        }

        private RenderImage CreateImage() => new(_device!, _width, _height);

        private RenderImage Stage(int index) => _stages[index] ??= CreateImage();

        private void CreateSizedResources()
        {
            RenderImage? previous = _raw;
            _raw = null;
            ReleaseSizedResources();
            _raw = CreateImage();
            if (previous != null && _rawValid)
            {
                _context!.ClearRenderTargetView(_raw.Target, new Color4(18f / 255f, 18f / 255f, 21f / 255f, 1f));
                _context.CopySubresourceRegion(
                    _raw.Texture,
                    0,
                    0,
                    0,
                    0,
                    previous.Texture,
                    0,
                    new Box(0, 0, 0, Math.Min(previous.Width, _width), Math.Min(previous.Height, _height), 1)
                );
            }
            previous?.Dispose();
            _homepageRepaintDue = true;
            if (_homepageMedia != null && _homepageMediaWidth > 0 && _homepageMediaWidth < _width && _homepageMediaHeight < _height)
            {
                ReleaseHomepageMedia();
                _homepageMediaPath = "";
            }
            _dims = new Vector4(_width, _height, 1f / _width, 1f / _height);
            _captureSrcMs = 0;
            ResizeFrameGen();
        }

        private void ReleaseSizedResources()
        {
            _raw?.Dispose();
            _raw = null;
            for (int i = 0; i < _stages.Length; i++)
            {
                _stages[i]?.Dispose();
                _stages[i] = null;
            }
        }

        private bool CreateDuplicationForRect(int left, int top)
        {
            try
            {
                SetRecordingVisibility(false);
                _duplication?.Dispose();
                _duplication = null;
                using var dxgiDevice = _device!.QueryInterface<IDXGIDevice>();
                dxgiDevice.GetAdapter(out var adapter).CheckError();
                try
                {
                    int cx = left + _width / 2;
                    int cy = top + _height / 2;
                    for (uint i = 0; ; i++)
                    {
                        var res = adapter.EnumOutputs(i, out var output);
                        if (res.Failure || output == null)
                            break;
                        try
                        {
                            var dc = output.Description.DesktopCoordinates;
                            bool contains = cx >= dc.Left && cx < dc.Right && cy >= dc.Top && cy < dc.Bottom;
                            if (contains)
                            {
                                _outputLeft = dc.Left;
                                _outputTop = dc.Top;
                                _outputRight = dc.Right;
                                _outputBottom = dc.Bottom;
                                using var output1 = output.QueryInterface<IDXGIOutput1>();
                                _duplication = output1.DuplicateOutput(_device!);
                                _captureFailures = 0;
                                App.Logger.WriteLine(
                                    LOG_IDENT,
                                    $"Screen capture active on monitor at {dc.Left},{dc.Top} to {dc.Right},{dc.Bottom}"
                                );
                                return true;
                            }
                        }
                        finally
                        {
                            output.Dispose();
                        }
                    }
                    return false;
                }
                finally
                {
                    adapter.Dispose();
                }
            }
            catch (Exception ex)
            {
                App.Logger.WriteException("OverlayCompositor::CreateDuplication", ex);
                return false;
            }
        }

        private void RebindCaptureIfWindowChanged()
        {
            if (_wgc == null || _robloxHwnd == IntPtr.Zero || _robloxHwnd == _wgcHwnd)
                return;

            App.Logger.WriteLine(LOG_IDENT, $"Roblox window handle changed, rebinding window capture to 0x{_robloxHwnd.ToInt64():X}");
            _wgc.Dispose();
            _wgc = RiShadeWgc.TryCreate(_device!, _robloxHwnd);
            _wgcHwnd = _wgc != null ? _robloxHwnd : IntPtr.Zero;
            if (_wgc == null)
            {
                App.Logger.WriteLine(LOG_IDENT, "Window capture failed on the new window, falling back to desktop duplication");
                CreateDuplicationForRect(_rectLeft, _rectTop);
            }
            else
            {
                _duplication?.Dispose();
                _duplication = null;
                SetRecordingVisibility(true);
            }
            ResetFrameGen();
        }

        private bool TryRestoreWindowCapture()
        {
            double nowMs = _clock.Elapsed.TotalMilliseconds;
            if (_wgc != null || nowMs < _windowCaptureRetryAtMs)
                return _wgc != null;
            _windowCaptureRetryAtMs = nowMs + 2000.0;
            ResolveRobloxHwnd();
            if (_robloxHwnd == IntPtr.Zero || !Interop.IsWindow(_robloxHwnd))
                return false;
            _wgc = RiShadeWgc.TryCreate(_device!, _robloxHwnd);
            if (_wgc == null)
                return false;
            _wgcHwnd = _robloxHwnd;
            _duplication?.Dispose();
            _duplication = null;
            SetRecordingVisibility(true);
            ResetFrameGen();
            App.Logger.WriteLine(LOG_IDENT, "Window capture restored, OBS output resumed with the finished compositor frame");
            return true;
        }

        private void ResolveRobloxHwnd()
        {
            try
            {
                IntPtr handle = RobloxLightingOverlay.RobloxWindow.GetHandle();
                if (handle != IntPtr.Zero)
                    _robloxHwnd = handle;
            }
            catch { }
        }

        private bool TryGetRobloxRect(out Interop.RECT rect)
        {
            rect = default;
            if (_robloxHwnd == IntPtr.Zero || !Interop.IsWindow(_robloxHwnd))
            {
                _robloxHwnd = IntPtr.Zero;
                ResolveRobloxHwnd();
                if (_robloxHwnd == IntPtr.Zero)
                    return false;
            }
            if (!Interop.GetWindowRect(_robloxHwnd, out rect))
            {
                _robloxHwnd = IntPtr.Zero;
                return false;
            }
            if (
                Interop.DwmGetWindowAttribute(
                    _robloxHwnd,
                    Interop.DWMWA_EXTENDED_FRAME_BOUNDS,
                    out Interop.RECT visible,
                    Marshal.SizeOf<Interop.RECT>()
                ) == 0
                && visible.Right > visible.Left
                && visible.Bottom > visible.Top
                && visible.Left >= rect.Left
                && visible.Top >= rect.Top
                && visible.Right <= rect.Right
                && visible.Bottom <= rect.Bottom
            )
                rect = visible;
            IntPtr monitor = Interop.MonitorFromWindow(_robloxHwnd, Interop.MONITOR_DEFAULTTONEAREST);
            if (monitor != IntPtr.Zero)
            {
                var mi = new Interop.MONITORINFO { cbSize = (uint)Marshal.SizeOf<Interop.MONITORINFO>() };
                if (Interop.GetMonitorInfoW(monitor, ref mi))
                {
                    int mw = mi.rcMonitor.Right - mi.rcMonitor.Left;
                    int mh = mi.rcMonitor.Bottom - mi.rcMonitor.Top;
                    if (Math.Abs((rect.Right - rect.Left) - mw) < 6 && Math.Abs((rect.Bottom - rect.Top) - mh) < 6)
                        rect = mi.rcMonitor;
                }
            }
            return true;
        }

        private static readonly uint OwnProcessId = (uint)Environment.ProcessId;

        private bool IsOwnWindowOverGame(IntPtr fg)
        {
            if (fg == IntPtr.Zero || _robloxHwnd == IntPtr.Zero)
                return false;
            if (GetWindowThreadProcessId(fg, out uint pid) == 0 || pid != OwnProcessId)
                return false;
            if ((Interop.GetWindowLongPtrW(fg, Interop.GWL_EXSTYLE) & Interop.WS_EX_TOPMOST) == 0)
                return false;
            if (!Interop.GetWindowRect(fg, out var own) || !Interop.GetWindowRect(_robloxHwnd, out var game))
                return false;
            return Math.Min(own.Right, game.Right) > Math.Max(own.Left, game.Left)
                && Math.Min(own.Bottom, game.Bottom) > Math.Max(own.Top, game.Top);
        }

        private bool UpdateVisibility(CancellationToken token)
        {
            long tick = Environment.TickCount64;
            if (!_hiddenByFocus && tick < _nextVisibilityCheckMs)
                return true;
            _nextVisibilityCheckMs = tick + 250;
            if (_robloxHwnd == IntPtr.Zero)
                ResolveRobloxHwnd();
            IntPtr fg = Interop.GetForegroundWindow();
            bool robloxActive =
                _robloxHwnd != IntPtr.Zero && fg == _robloxHwnd
                || (_hwnd != IntPtr.Zero && fg == _hwnd)
                || OverlayDiagnostics.IsOverlayHandle(fg)
                || RobloxWindowTracker.IsRobloxForeground()
                || RobloxWindowTracker.IsHiddenShellForeground(fg, _robloxHwnd)
                || IsOwnWindowOverGame(fg);
            if (robloxActive || (fg == IntPtr.Zero && !_hiddenByFocus))
            {
                if (_hiddenByFocus)
                {
                    _hiddenByFocus = false;
                    _lastFreshTick = Environment.TickCount64;
                    _stallHidden = false;
                    _homepageRepaintDue = true;
                    App.Logger.WriteLine(LOG_IDENT, "Roblox is in the foreground again, the overlay is rendering");
                    _windowCaptureRetryAtMs = 0;
                    TryRestoreWindowCapture();
                }
                return true;
            }
            if (!_hiddenByFocus)
            {
                _hiddenByFocus = true;
                App.Logger.WriteLine(
                    LOG_IDENT,
                    $"Idle, Roblox is not the foreground window (roblox 0x{_robloxHwnd.ToInt64():X}, foreground 0x{fg.ToInt64():X}), nothing renders until it comes back"
                );
                HideOutput();
                ResetFrameGen();
                _rawValid = false;
                _wgc?.Dispose();
                _wgc = null;
                _wgcHwnd = IntPtr.Zero;
            }
            double now = _clock.Elapsed.TotalSeconds;
            if (now - _lastHwndResolve > 5.0)
            {
                _lastHwndResolve = now;
                _robloxHwnd = IntPtr.Zero;
                ResolveRobloxHwnd();
            }
            token.WaitHandle.WaitOne(250);
            return false;
        }

        private void FollowRoblox()
        {
            long tick = Environment.TickCount64;
            if (tick < _nextFollowMs)
                return;
            _nextFollowMs = tick + 250;
            if (_displayChanged)
            {
                _displayChanged = false;
                RefreshDisplayRate();
            }
            if (!TryGetRobloxRect(out var rect))
                return;
            if (rect.Left <= -30000 || rect.Top <= -30000)
                return;
            int w = Math.Max(16, rect.Right - rect.Left);
            int h = Math.Max(16, rect.Bottom - rect.Top);
            if (rect.Left != _rectLeft || rect.Top != _rectTop || w != _width || h != _height)
                _nextFollowMs = tick + 16;
            if (rect.Left == _rectLeft && rect.Top == _rectTop && w == _width && h == _height)
            {
                _pendingW = 0;
                _pendingH = 0;
                return;
            }

            bool sizeChanged = w != _width || h != _height;
            IntPtr currentMonitor = Interop.MonitorFromWindow(_robloxHwnd, Interop.MONITOR_DEFAULTTONEAREST);
            bool monitorChanged = currentMonitor != IntPtr.Zero && currentMonitor != _displayMonitor;
            if (sizeChanged && (w != _pendingW || h != _pendingH))
            {
                _pendingW = w;
                _pendingH = h;
                _rectLeft = rect.Left;
                _rectTop = rect.Top;
                Interop.SetWindowPos(_hwnd, IntPtr.Zero, _rectLeft, _rectTop, w, h, Interop.SWP_NOACTIVATE | Interop.SWP_NOZORDER);
                return;
            }

            _rectLeft = rect.Left;
            _rectTop = rect.Top;
            _width = w;
            _height = h;
            _pendingW = 0;
            _pendingH = 0;

            if (sizeChanged)
            {
                App.Logger.WriteLine(LOG_IDENT, $"Roblox window resized, rebuilding targets at {_width}x{_height}");
                _context!.OMSetRenderTargets((ID3D11RenderTargetView?)null!);
                if (_onScreen == _output)
                    _onScreen = null;
                _output!.Dispose();
                _output = CreateOutput(BackBuffers);
                CreateSizedResources();
                RefreshDisplayRate();
                if (_wgc == null)
                    CreateDuplicationForRect(_rectLeft, _rectTop);
            }
            else if (monitorChanged)
            {
                App.Logger.WriteLine(LOG_IDENT, "Roblox moved to another monitor, refreshing capture and pacing");
                RefreshDisplayRate();
                if (_wgc == null)
                    CreateDuplicationForRect(_rectLeft, _rectTop);
                _homepageRepaintDue = true;
            }
            else if (_wgc == null)
            {
                int cx = _rectLeft + _width / 2;
                int cy = _rectTop + _height / 2;
                bool sameOutput = cx >= _outputLeft && cx < _outputRight && cy >= _outputTop && cy < _outputBottom;
                if (!sameOutput)
                {
                    App.Logger.WriteLine(LOG_IDENT, "Roblox moved to another monitor, reacquiring capture");
                    RefreshDisplayRate();
                    CreateDuplicationForRect(_rectLeft, _rectTop);
                }
            }
            RebindCaptureIfWindowChanged();
            AssertZOrder();
        }

        private void AssertZOrder()
        {
            Interop.SetWindowPos(_hwnd, IntPtr.Zero, _rectLeft, _rectTop, _width, _height, Interop.SWP_NOACTIVATE | Interop.SWP_NOZORDER);
        }

        private void RefreshDisplayRate()
        {
            _refreshHz = QueryRefreshHz();
            ResetFrameGen();
        }

        private double QueryRefreshHz()
        {
            try
            {
                IntPtr target = _robloxHwnd != IntPtr.Zero ? _robloxHwnd : _hwnd;
                IntPtr mon = Interop.MonitorFromWindow(target, Interop.MONITOR_DEFAULTTONEAREST);
                if (mon == IntPtr.Zero)
                    return 60.0;
                _displayMonitor = mon;
                var mi = new Interop.MONITORINFOEXW { cbSize = (uint)Marshal.SizeOf<Interop.MONITORINFOEXW>() };
                if (!Interop.GetMonitorInfoW(mon, ref mi))
                    return 60.0;
                var dm = new Interop.DEVMODEW { dmSize = (ushort)Marshal.SizeOf<Interop.DEVMODEW>() };
                if (Interop.EnumDisplaySettingsW(mi.szDevice, Interop.ENUM_CURRENT_SETTINGS, ref dm) && dm.dmDisplayFrequency > 1)
                    return dm.dmDisplayFrequency;
            }
            catch (Exception ex)
            {
                App.Logger.WriteLine(LOG_IDENT, "Could not read the display refresh rate, assuming 60Hz: " + ex.Message);
            }
            return 60.0;
        }

        private static Vector4 ReadHomepageBackgroundColor()
        {
            return ReadHomepageColor(App.Settings.Prop.HomepageBackgroundOverlayColor, new Vector4(18f / 255f, 18f / 255f, 21f / 255f, 1f));
        }

        private static Vector4 ReadHomepageGradientColor()
        {
            return ReadHomepageColor(App.Settings.Prop.HomepageBackgroundOverlayGradientColor, new Vector4(91f / 255f, 46f / 255f, 1f, 1f));
        }

        private static Vector4 ReadHomepageColor(string? value, Vector4 fallback)
        {
            value ??= "";
            if (
                value.Length == 7
                && value[0] == '#'
                && int.TryParse(
                    value.AsSpan(1),
                    System.Globalization.NumberStyles.HexNumber,
                    System.Globalization.CultureInfo.InvariantCulture,
                    out int rgb
                )
            )
            {
                return new Vector4(((rgb >> 16) & 0xFF) / 255f, ((rgb >> 8) & 0xFF) / 255f, (rgb & 0xFF) / 255f, 1f);
            }
            return fallback;
        }

        private void RestartWindowCapture()
        {
            _captureRestartAllowedAtMs = _clock.Elapsed.TotalMilliseconds + 8000.0;
            _wgc?.Dispose();
            _wgc = null;
            _wgcHwnd = IntPtr.Zero;
            ResolveRobloxHwnd();
            if (_robloxHwnd != IntPtr.Zero && Interop.IsWindow(_robloxHwnd))
            {
                _wgc = RiShadeWgc.TryCreate(_device!, _robloxHwnd);
                _wgcHwnd = _wgc != null ? _robloxHwnd : IntPtr.Zero;
            }
            if (_wgc == null)
            {
                App.Logger.WriteLine(LOG_IDENT, "Window capture recovery failed, using screen capture until it can retry");
                CreateDuplicationForRect(_rectLeft, _rectTop);
                _windowCaptureRetryAtMs = _clock.Elapsed.TotalMilliseconds + 2000.0;
            }
            else
            {
                _duplication?.Dispose();
                _duplication = null;
                SetRecordingVisibility(true);
            }
            ResetFrameGen();
        }

        private bool HandleCaptureUnstable(string reason)
        {
            _stableCaptureFrames = 0;
            long now = Environment.TickCount64;
            if (_captureUnstableSinceMs == 0)
                _captureUnstableSinceMs = now;
            _captureFailures++;
            if (_captureFailures == 1 || _captureFailures % 30 == 0)
                App.Logger.WriteLine(LOG_IDENT, $"{reason}, reacquiring the monitor");
            if (now - _captureUnstableSinceMs > 20000)
            {
                App.Logger.WriteLine(LOG_IDENT, "Screen capture stayed unstable, ending this compositor session");
                _deviceLost = true;
                return false;
            }
            if (now - _lastRecreateMs >= 500)
            {
                _lastRecreateMs = now;
                CreateDuplicationForRect(_rectLeft, _rectTop);
            }
            Thread.Sleep(_captureFailures < 4 ? 1 : 8);
            return false;
        }

        private bool RecoverClosedCapture()
        {
            if (!_wgc!.IsClosed)
                return false;
            _wgcHwnd = IntPtr.Zero;
            double nowMs = _clock.Elapsed.TotalMilliseconds;
            if (nowMs >= _wgcRebindAtMs)
            {
                _wgcRebindAtMs = nowMs + 1000.0;
                ResolveRobloxHwnd();
                if (_robloxHwnd != IntPtr.Zero && Interop.IsWindow(_robloxHwnd))
                {
                    RebindCaptureIfWindowChanged();
                    return true;
                }
            }
            App.Logger.WriteLine(LOG_IDENT, "Captured window closed, restarting the session");
            _deviceLost = true;
            return true;
        }

        private void LogFirstCapture(string source)
        {
            if (_firstCaptureLogged)
                return;
            _firstCaptureLogged = true;
            App.Logger.WriteLine(LOG_IDENT, $"First frame captured at {_width}x{_height} via {source}, compositor is live");
        }

        private bool CaptureFrame(bool measureOnly)
        {
            if (_raw == null)
                return false;

            if (_wgc == null && TryRestoreWindowCapture())
                return false;

            if (_wgc != null)
            {
                if (RecoverClosedCapture())
                    return false;
                bool fresh = false;
                while (
                    _wgc.TryCopyFrame(_context!, measureOnly ? null : _raw.Texture, _width, _height, out double captured)
                )
                {
                    fresh = true;
                    _captured++;
                    _captureSrcMs = captured;
                    ObserveFrame(captured);
                }
                if (fresh && !measureOnly)
                    LogFirstCapture("window capture");
                return fresh;
            }

            if (measureOnly)
            {
                _duplication?.Dispose();
                _duplication = null;
                return false;
            }

            if (_duplication == null)
                return HandleCaptureUnstable("Screen capture not available");

            IDXGIResource? desktopResource = null;
            bool acquired = false;
            try
            {
                var result = _duplication.AcquireNextFrame(16, out var frameInfo, out desktopResource);
                if (result == Vortice.DXGI.ResultCode.WaitTimeout)
                    return false;
                if (result == Vortice.DXGI.ResultCode.AccessLost || result.Failure || desktopResource == null)
                    return HandleCaptureUnstable("Capture access lost");
                acquired = true;
                _stableCaptureFrames++;
                if (_stableCaptureFrames >= 15)
                {
                    _captureUnstableSinceMs = 0;
                    _captureFailures = 0;
                }
                if (frameInfo.LastPresentTime == 0 && _rawValid)
                    return false;
                _captureSrcMs = frameInfo.LastPresentTime != 0 ? frameInfo.LastPresentTime * 1000.0 / Stopwatch.Frequency : 0;

                using var desktopTex = desktopResource.QueryInterface<ID3D11Texture2D>();
                int srcLeft = _rectLeft - _outputLeft;
                int srcTop = _rectTop - _outputTop;
                var desc = desktopTex.Description;
                int right = Math.Min(srcLeft + _width, (int)desc.Width);
                int bottom = Math.Min(srcTop + _height, (int)desc.Height);
                srcLeft = Math.Max(0, srcLeft);
                srcTop = Math.Max(0, srcTop);
                if (right <= srcLeft || bottom <= srcTop)
                    return false;

                if (desc.Format == Format.B8G8R8A8_UNorm)
                {
                    var box = new Box(srcLeft, srcTop, 0, right, bottom, 1);
                    _context!.CopySubresourceRegion(_raw.Texture, 0, 0, 0, 0, desktopTex, 0, box);
                }
                else
                {
                    using var desktopSrv = _device!.CreateShaderResourceView(desktopTex);
                    _context!.VSSetShader(_vs);
                    _context.PSSetConstantBuffer(0, _cbuffer);
                    _context.PSSetSampler(0, _sampler);
                    _context.IASetInputLayout(null);
                    _context.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
                    _context.RSSetViewport(new Viewport(0, 0, _width, _height, 0, 1));
                    _context.UpdateSubresource(
                        new OverlayParams
                        {
                            Dims = _dims,
                            SrcRect = new Vector4(
                                (float)srcLeft / desc.Width,
                                (float)srcTop / desc.Height,
                                (float)(right - srcLeft) / desc.Width,
                                (float)(bottom - srcTop) / desc.Height
                            ),
                            Interp = Vector4.Zero,
                        },
                        _cbuffer!
                    );
                    DrawBlit(_psCropSrgb!, _raw.Target, desktopSrv);
                }
                _captured++;
                LogFirstCapture("desktop duplication");
                return true;
            }
            finally
            {
                desktopResource?.Dispose();
                if (acquired)
                    _duplication.ReleaseFrame();
            }
        }

        private static readonly ID3D11ShaderResourceView[] _nullSrvs = new ID3D11ShaderResourceView[3];

        private void DrawBlit(ID3D11PixelShader ps, ID3D11RenderTargetView target, ID3D11ShaderResourceView input)
        {
            _context!.VSSetShader(_vs);
            _context.PSSetConstantBuffer(0, _cbuffer);
            _context.PSSetSampler(0, _sampler);
            _context.IASetInputLayout(null);
            _context.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
            _context.RSSetViewport(new Viewport(0, 0, _width, _height, 0, 1));
            _context.PSSetShaderResources(0, _nullSrvs);
            _context.OMSetRenderTargets(target);
            _context.PSSetShader(ps);
            _context.PSSetShaderResource(0, input);
            _context.Draw(3, 0);
            _context.PSSetShaderResources(0, _nullSrvs);
        }

        private void DrawHomepage(ID3D11RenderTargetView target, ID3D11ShaderResourceView input, ID3D11ShaderResourceView? media)
        {
            _psHomeBackground ??= CompilePs("PSHomeBackground");
            _context!.VSSetShader(_vs);
            _context.PSSetConstantBuffer(0, _cbuffer);
            _context.PSSetSampler(0, _sampler);
            _context.IASetInputLayout(null);
            _context.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
            _context.RSSetViewport(new Viewport(0, 0, _width, _height, 0, 1));
            _context.PSSetShaderResources(0, _nullSrvs);
            _context.OMSetRenderTargets(target);
            _context.PSSetShader(_psHomeBackground);
            _context.PSSetShaderResource(0, input);
            _context.PSSetShaderResource(1, media!);
            _context.Draw(3, 0);
            _context.PSSetShaderResources(0, _nullSrvs);
        }

        private bool TryHomepageIdlePresent()
        {
            if (!OverlayHub.HomepageBackgroundActive)
                return false;
            double now = _clock.Elapsed.TotalMilliseconds;
            if (now < _homepageIdleNextMs)
                return false;
            _homepageIdleNextMs = now + 1000.0 / Math.Max(30.0, _refreshHz);
            _homepageMediaUploaded = false;
            bool hasMedia = UpdateHomepageMedia();
            if (!_rawValid || _raw == null || _output == null)
                return false;
            if (!_homepageRepaintDue && !_homepageMediaUploaded)
                return false;
            _homepageRepaintDue = false;
            ComposeHomepage(_output.Target, _raw.Read, hasMedia);
            return Present();
        }

        private bool UpdateHomepageMedia()
        {
            try
            {
                string path =
                    OverlaySettings.HomepageBackgroundMode == "Media" ? App.Settings.Prop.HomepageBackgroundOverlayMediaPath ?? "" : "";
                if (!string.Equals(path, _homepageMediaRequestedPath, StringComparison.OrdinalIgnoreCase))
                {
                    _homepageMediaRequestedPath = path;
                    _homepageMediaProbeMs = 0;
                }
                long nowMs = Environment.TickCount64;
                if (nowMs - _homepageMediaProbeMs >= HomepageMediaProbeIntervalMs)
                {
                    _homepageMediaProbeMs = nowMs;
                    _homepageMediaResolvedPath = path.Length > 0 && File.Exists(path) ? path : "";
                }
                string resolved = _homepageMediaResolvedPath;
                if (!string.Equals(resolved, _homepageMediaPath, StringComparison.OrdinalIgnoreCase))
                {
                    ReleaseHomepageMedia();
                    _homepageMediaPath = resolved;
                    if (resolved.Length > 0)
                    {
                        _homepageVideo = TryCreateHomepageVideo(resolved);
                        if (_homepageVideo == null)
                            _homepageMedia = new HomepageBackgroundMedia(resolved, _refreshHz, _width, _height);
                    }
                }
                if (_homepageVideo != null)
                {
                    if (!_homepageVideo.Failed)
                    {
                        if (_homepageVideo.Update(_context!))
                            _homepageMediaUploaded = true;
                        return _homepageVideo.HasFrame;
                    }
                    string failedPath = _homepageMediaPath;
                    ReleaseHomepageMedia();
                    _homepageMediaPath = failedPath;
                    _homepageMedia = new HomepageBackgroundMedia(failedPath, _refreshHz, _width, _height);
                }
                if (_homepageMedia == null)
                    return false;
                _homepageMedia.TryReadFrame(_homepageMediaVersion, UploadHomepageMediaFrame);
                return _homepageMediaSrv != null;
            }
            catch (Exception ex)
            {
                App.Logger.WriteLine(LOG_IDENT, "The homepage background media failed, continuing without it: " + ex.Message);
                ReleaseHomepageMedia();
                _homepageMediaPath = "";
                _homepageMediaResolvedPath = "";
                return false;
            }
        }

        private HomepageVideoDecoder? TryCreateHomepageVideo(string path)
        {
            if (Voidstrap.Utility.Platform.UsesLinuxHost)
                return null;
            string extension = Path.GetExtension(path).ToLowerInvariant();
            if (extension is not (".mp4" or ".m4v" or ".webm" or ".avi" or ".mov" or ".wmv" or ".mpeg" or ".mpg" or ".mkv"))
                return null;
            try
            {
                HomepageVideoDecoder video = new HomepageVideoDecoder(_device!, path);
                _homepageMediaSrv = video.Srv;
                _homepageMediaWidth = video.Width;
                _homepageMediaHeight = video.Height;
                App.Logger.WriteLine(LOG_IDENT, $"Homepage background video is decoding on the GPU at {video.Width}x{video.Height}");
                return video;
            }
            catch (Exception ex)
            {
                App.Logger.WriteLine(
                    LOG_IDENT,
                    "GPU video decoding is unavailable for the homepage background, using the software player: " + ex.Message
                );
                return null;
            }
        }

        private void UploadHomepageMediaFrame(byte[] pixels, int width, int height, long version)
        {
            if (_homepageMediaTexture == null || width != _homepageMediaWidth || height != _homepageMediaHeight)
            {
                _homepageMediaSrv?.Dispose();
                _homepageMediaTexture?.Dispose();
                _homepageMediaTexture = _device!.CreateTexture2D(
                    new Texture2DDescription
                    {
                        Width = (uint)width,
                        Height = (uint)height,
                        MipLevels = 1,
                        ArraySize = 1,
                        Format = Format.B8G8R8A8_UNorm,
                        SampleDescription = new SampleDescription(1, 0),
                        Usage = ResourceUsage.Dynamic,
                        BindFlags = BindFlags.ShaderResource,
                        CPUAccessFlags = CpuAccessFlags.Write,
                    }
                );
                _homepageMediaSrv = _device.CreateShaderResourceView(_homepageMediaTexture);
                _homepageMediaWidth = width;
                _homepageMediaHeight = height;
            }
            var mapped = _context!.Map(_homepageMediaTexture!, 0, MapMode.WriteDiscard, Vortice.Direct3D11.MapFlags.None);
            try
            {
                int rowBytes = width * 4;
                unsafe
                {
                    fixed (byte* source = pixels)
                    {
                        byte* targetRow = (byte*)mapped.DataPointer;
                        for (int y = 0; y < height; y++)
                            Buffer.MemoryCopy(source + y * rowBytes, targetRow + y * (int)mapped.RowPitch, rowBytes, rowBytes);
                    }
                }
            }
            finally
            {
                _context.Unmap(_homepageMediaTexture!, 0);
            }
            _homepageMediaVersion = version;
            _homepageMediaUploaded = true;
        }

        private void ReleaseHomepageMedia()
        {
            if (_homepageVideo != null)
            {
                _homepageVideo.Dispose();
                _homepageVideo = null;
                _homepageMediaSrv = null;
            }
            _homepageMedia?.Dispose();
            _homepageMedia = null;
            _homepageMediaSrv?.Dispose();
            _homepageMediaSrv = null;
            _homepageMediaTexture?.Dispose();
            _homepageMediaTexture = null;
            _homepageMediaWidth = 0;
            _homepageMediaHeight = 0;
            _homepageMediaVersion = 0;
            _homepageRepaintDue = true;
        }

        private void ReleaseHomepageResources()
        {
            if (
                _homepageVideo == null
                && _homepageMedia == null
                && _homepageMediaSrv == null
                && _homepageMediaTexture == null
                && _psHomeBackground == null
            )
                return;
            _context?.PSSetShaderResources(0, _nullSrvs);
            _context?.PSSetShader(null);
            ReleaseHomepageMedia();
            _psHomeBackground?.Dispose();
            _psHomeBackground = null;
            _homepageMediaPath = "";
            _homepageMediaResolvedPath = "";
            _homepageMediaRequestedPath = "";
            _homepageMediaProbeMs = 0;
        }

        private void SyncStages(bool aaOn, bool mbOn)
        {
            if (mbOn && !_mbAttached && Environment.TickCount64 >= _mbAttachRetryAt && MotionPreparation.Finished)
            {
                try
                {
                    _motionBlur.AttachExternal(_device!, _context!, _width, _height);
                    _mbAttached = true;
                }
                catch (Exception ex)
                {
                    App.Logger.WriteException("OverlayCompositor::AttachMotionBlur", ex);
                    _mbAttachRetryAt = Environment.TickCount64 + 10000;
                }
            }
            else if (!mbOn && _mbAttached)
            {
                _motionBlur.DisposeExternal();
                _mbAttached = false;
            }

            if (aaOn && !_aaAttached && Environment.TickCount64 >= _aaAttachRetryAt)
            {
                try
                {
                    _aa.AttachExternal(_device!, _context!, _width, _height);
                    _aaAttached = true;
                }
                catch (Exception ex)
                {
                    App.Logger.WriteException("OverlayCompositor::AttachAA", ex);
                    _aa.DisposeExternal();
                    _aaAttachRetryAt = Environment.TickCount64 + 10000;
                }
            }
            else if (!aaOn && _aaAttached)
            {
                _aa.DisposeExternal();
                _aaAttached = false;
            }
        }

        private void ApplyEffects(ID3D11ShaderResourceView frame, ID3D11RenderTargetView target)
        {
            if (_aaAttached)
            {
                try
                {
                    _aa.RenderInto(frame, _mbAttached ? Stage(0).Target : target, _width, _height);
                    if (!_mbAttached)
                        return;
                    frame = Stage(0).Read;
                }
                catch (Exception ex)
                {
                    App.Logger.WriteException("OverlayCompositor::AntiAliasingStage", ex);
                    _aa.DisposeExternal();
                    _aaAttached = false;
                    _aaAttachRetryAt = Environment.TickCount64 + 10000;
                }
            }
            if (_mbAttached)
            {
                try
                {
                    _motionBlur.RenderInto(frame, target, _width, _height, _captureSrcMs);
                    return;
                }
                catch (Exception ex)
                {
                    App.Logger.WriteException("OverlayCompositor::MotionBlurStage", ex);
                    _motionBlur.DisposeExternal();
                    _mbAttached = false;
                    _mbAttachRetryAt = Environment.TickCount64 + 10000;
                }
            }
            DrawBlit(_psPass!, target, frame);
        }

        private void RenderFrame(CancellationToken token)
        {
            bool inGame = OverlayHub.InGame;
            bool homepage = OverlayHub.HomepageBackgroundActive;
            bool frameGen = FrameGenSettings.Enabled && inGame;
            SyncStages(AntiAliasingSettings.MethodIndex > 0, MotionBlurSettings.StrengthIndex > 0 && inGame);
            SyncFrameGen(frameGen);
            SyncReadout(frameGen && App.Settings.Prop.FrameGenOverlayShow);
            LogChain();

            if (_timeline.Generating && _wgc != null)
            {
                Generate(token);
                return;
            }

            bool idle = frameGen && !_aaAttached && !_mbAttached && !homepage && _readout == null;
            if (idle)
                HideOutput();
            bool fresh = CaptureFrame(idle);
            if (!fresh)
            {
                if (HandleCaptureStall() || !TryHomepageIdlePresent())
                    WaitForCapture(_homepageMedia?.IsAnimated == true || _homepageVideo != null ? 4 : 20, token);
                return;
            }
            ClearCaptureStall();
            if (idle)
                return;

            _rawValid = true;
            if (homepage)
            {
                ID3D11ShaderResourceView frame = _raw!.Read;
                if (_aaAttached || _mbAttached)
                {
                    ApplyEffects(frame, Stage(1).Target);
                    frame = Stage(1).Read;
                }
                ComposeHomepage(_output!.Target, frame, UpdateHomepageMedia());
            }
            else
                ApplyEffects(_raw!.Read, _output!.Target);
            Present();
        }

        private void WaitForCapture(int timeoutMs, CancellationToken token)
        {
            if (_wgc != null)
                _wgc.FrameReady.WaitOne(timeoutMs);
            else if (_duplication == null)
                token.WaitHandle.WaitOne(timeoutMs);
        }

        private bool HandleCaptureStall()
        {
            long now = Environment.TickCount64;
            if (_lastFreshTick == 0)
                _lastFreshTick = now;
            if (_wgc == null || now - _lastFreshTick < 1500)
                return _stallHidden;
            if (!_stallHidden)
            {
                _stallHidden = true;
                App.Logger.WriteLine(
                    LOG_IDENT,
                    $"Window capture delivered no frame for {now - _lastFreshTick} ms, hiding the overlay so Roblox stays visible and rebuilding capture"
                );
                HideOutput();
            }
            if (_clock.Elapsed.TotalMilliseconds >= _captureRestartAllowedAtMs)
                RestartWindowCapture();
            return true;
        }

        private void ClearCaptureStall()
        {
            _lastFreshTick = Environment.TickCount64;
            if (!_stallHidden)
                return;
            _stallHidden = false;
            _homepageRepaintDue = true;
            App.Logger.WriteLine(LOG_IDENT, "Window capture is delivering frames again");
        }

        private void ComposeHomepage(ID3D11RenderTargetView target, ID3D11ShaderResourceView source, bool hasMedia)
        {
            float sourceAspect = hasMedia ? (float)_homepageMediaWidth / _homepageMediaHeight : 1f;
            float targetAspect = (float)_width / _height;
            float scaleX = sourceAspect > targetAspect ? targetAspect / sourceAspect : 1f;
            float scaleY = sourceAspect > targetAspect ? 1f : sourceAspect / targetAspect;
            bool gradientEnabled = !hasMedia && OverlaySettings.HomepageBackgroundMode == "Gradient";
            float angle = (float)(App.Settings.Prop.HomepageBackgroundOverlayGradientAngle * Math.PI / 180.0);
            float directionX = MathF.Cos(angle);
            float directionY = MathF.Sin(angle);
            Vector4 color = ReadHomepageBackgroundColor();
            color.W = hasMedia ? 1f : 0f;
            Vector4 gradientColor = ReadHomepageGradientColor();
            gradientColor.W = gradientEnabled ? 1f : 0f;
            HomepageBackgroundSourceKeys sourceKeys = HomepageBackgroundSourceKeys.ReadConfigured();
            _context!.UpdateSubresource(
                new OverlayParams
                {
                    Dims = gradientColor,
                    SrcRect = new Vector4(
                        hasMedia ? scaleX : directionX,
                        hasMedia ? scaleY : directionY,
                        hasMedia ? 1f / _homepageMediaWidth : 1f,
                        hasMedia ? 1f / _homepageMediaHeight : 1f
                    ),
                    Interp = color,
                    Extra = new Vector4(sourceKeys.AdjustedOriginal.Normalized, 0f),
                    Extra2 = new Vector4(sourceKeys.AdjustedSober.Normalized, 0f),
                },
                _cbuffer!
            );
            DrawHomepage(target, source, _homepageMediaSrv);
        }

        private void LogChain()
        {
            (bool, bool, bool) stages = (_aaAttached, _mbAttached, _timeline.Generating);
            if (stages == _loggedStages && _chain.Length > 0)
                return;
            _loggedStages = stages;
            _chain = string.Join(
                "+",
                new[] { _aaAttached ? "AA" : "", _mbAttached ? "MotionBlur" : "", _timeline.Generating ? "FrameGen" : "" }.Where(stage =>
                    stage.Length > 0
                )
            );
            if (_chain.Length == 0)
                _chain = "passthrough";
            App.Logger.WriteLine(LOG_IDENT, "Active chain: " + _chain);
        }

        private void DrawOverlay(ID3D11RenderTargetView target, ID3D11ShaderResourceView image, float x, float y, int width, int height)
        {
            _context!.OMSetBlendState(_hudBlend);
            _context.OMSetRenderTargets(target);
            _context.VSSetShader(_vs);
            _context.PSSetShader(_psOverlay);
            _context.PSSetSampler(0, _sampler);
            _context.IASetInputLayout(null);
            _context.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
            _context.RSSetViewport(new Viewport(x, y, width, height, 0, 1));
            _context.PSSetShaderResources(0, _nullSrvs);
            _context.PSSetShaderResource(0, image);
            _context.Draw(3, 0);
            _context.OMSetBlendState(null);
            _context.PSSetShaderResources(0, _nullSrvs);
        }

        private void DrawCrosshair(ID3D11RenderTargetView target)
        {
            if (!OverlayCrosshair.CanComposite())
                return;
            try
            {
                double nowMs = _clock.Elapsed.TotalMilliseconds;
                if (_crosshair.Srv == null || nowMs - _crosshairRefreshMs >= OverlayRefreshIntervalMs)
                {
                    _crosshairRefreshMs = nowMs;
                    _crosshair.Update(_context!);
                }
                if (_crosshair.Srv == null)
                    return;
                var layout = App.Settings.Prop.OverlayLayout;
                int offsetX = layout?.SafeCrosshairOffsetX ?? 0;
                int offsetY = layout?.SafeCrosshairOffsetY ?? 0;
                float x = Math.Clamp(
                    (_width - OverlayCrosshair.TexWidth) * 0.5f + offsetX,
                    0f,
                    Math.Max(0, _width - OverlayCrosshair.TexWidth)
                );
                float y = Math.Clamp(
                    (_height - OverlayCrosshair.TexHeight) * 0.5f + offsetY,
                    0f,
                    Math.Max(0, _height - OverlayCrosshair.TexHeight)
                );
                DrawOverlay(target, _crosshair.Srv, x, y, OverlayCrosshair.TexWidth, OverlayCrosshair.TexHeight);
            }
            catch (Exception ex)
            {
                App.Logger.WriteException("OverlayCompositor::DrawCrosshair", ex);
            }
        }

        private bool Present()
        {
            if (!FinishImage(_output!))
                return false;
            if (_onScreen != _output)
                WaitForGpu();
            ShowOutput(_output!);
            _presented++;
            return true;
        }

        private void WaitForGpu()
        {
            using ID3D11Query done = _device!.CreateQuery(new QueryDescription(QueryType.Event));
            _context!.End(done);
            _context.Flush();
            double limit = QpcMs + 100;
            while (!_context.GetData(done, AsyncGetDataFlags.DoNotFlush, out int _) && QpcMs < limit)
                Thread.Yield();
        }

        private bool FinishImage(OutputImage image)
        {
            DrawReadout(image.Target);
            DrawCrosshair(image.Target);
            SharpGen.Runtime.Result result = image.Chain.Present(0, PresentFlags.None);
            if (result == Vortice.DXGI.ResultCode.DeviceRemoved || result == Vortice.DXGI.ResultCode.DeviceReset)
            {
                App.Logger.WriteLine(LOG_IDENT, "Graphics device was lost, the session will restart");
                _deviceLost = true;
                return false;
            }
            return true;
        }

        private void ReloadSettingsIfChanged()
        {
            double nowSec = _clock.Elapsed.TotalSeconds;
            if (nowSec - _lastSettingsCheckSec < 2.0 || !_settingsCheck.IsCompleted)
                return;
            _lastSettingsCheckSec = nowSec;
            _settingsCheck = Task.Run(ReloadSettings);
        }

        private void ReloadSettings()
        {
            const string LOG_IDENT = "OverlayCompositor::ReloadSettings";
            try
            {
                string path = App.Settings.FileLocation;
                if (!File.Exists(path))
                    return;
                DateTime stamp = File.GetLastWriteTimeUtc(path);
                bool changed = _settingsFileTimeUtc != default && stamp != _settingsFileTimeUtc;
                _settingsFileTimeUtc = stamp;
                if (!changed)
                    return;
                App.Settings.Load();
                _homepageRepaintDue = true;
                App.Logger.WriteLine(LOG_IDENT, "Settings changed on disk, reloaded so overlay toggles apply live");
            }
            catch (Exception ex)
            {
                App.Logger.WriteLine(LOG_IDENT, "Could not check the settings file: " + ex.Message);
            }
        }

        private void LogStatsIfDue()
        {
            double now = _clock.Elapsed.TotalSeconds;
            double window = now - _lastStatsLog;
            if (window < 30.0)
                return;
            _lastStatsLog = now;
            double captured = (_captured - _capturedAtLastLog) / window;
            double presented = (_presented - _presentedAtLastLog) / window;
            double generated = (_generated - _generatedAtLastLog) / window;
            _capturedAtLastLog = _captured;
            _presentedAtLastLog = _presented;
            _generatedAtLastLog = _generated;
            string frameGen = _interpolator == null ? "" : $", {generated:0} fps of it generated, GPU share {_gpuShare * 100:0.0} percent";
            App.Logger.WriteLine(
                LOG_IDENT,
                $"chain [{_chain}], Roblox {captured:0} fps, presented {presented:0} fps on a {_refreshHz:0}Hz display{frameGen}"
            );
        }

        private void Cleanup()
        {
            try
            {
                _context?.ClearState();
                _aa.DisposeExternal();
                _motionBlur.DisposeExternal();
                ReleaseFrameGen();
                SyncReadout(false);
                ReleaseHomepageResources();
                _wgc?.Dispose();
                _duplication?.Dispose();
                ReleaseSizedResources();
                _crosshair.Dispose();
                _hudBlend?.Dispose();
                _cbuffer?.Dispose();
                _sampler?.Dispose();
                _psPass?.Dispose();
                _psCropSrgb?.Dispose();
                _psOverlay?.Dispose();
                _vs?.Dispose();
                _dcompVisual?.Dispose();
                _dcompTarget?.Dispose();
                _dcompDevice?.Dispose();
                _output?.Dispose();
                _factory?.Dispose();
                _context?.Flush();
                _context?.Dispose();
                _device?.Dispose();
            }
            catch (Exception ex)
            {
                App.Logger.WriteException("OverlayCompositor::Cleanup", ex);
            }
            try
            {
                if (_hwnd != IntPtr.Zero)
                    Interop.DestroyWindow(_hwnd);
                if (_classAtom != 0)
                    Interop.UnregisterClassW(new IntPtr(_classAtom), _hInstance);
            }
            catch { }
            CompositorPriority.SetGpu(false);
            _hwnd = IntPtr.Zero;
            OverlayHub.SetCompositorWindow(IntPtr.Zero);
            _classAtom = 0;
            OverlayHub.SetCompositorLive(false);
            App.Logger.WriteLine(LOG_IDENT, "Compositor session cleaned up");
        }
    }
}
