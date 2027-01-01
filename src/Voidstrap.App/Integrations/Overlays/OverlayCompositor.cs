using System.Numerics;
using System.Runtime.InteropServices;
using Voidstrap.Integrations.AntiAliasing;
using Voidstrap.Integrations.FrameGeneration;
using Voidstrap.Integrations.FrameWarp;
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
        private const long CaptureStallMs = 1500;
        private const long CaptureReturnMs = 500;
        private const long CaptureKeptMs = 5000;
        private const int QuickReturnCheckMs = 50;
        private const int VisibilityCheckMs = 250;
        private const double ShortestRestartMs = 1000;
        private const double LongestRestartMs = 8000;
        private const int CoverEvery = 4;
        private const double CoverMs = 5000;
        private const double CaptureRetryMs = 2000;
        private const double WindowRetryMs = 250;
        private const int SteadyFrames = 10;
        private const double OverlayRefreshIntervalMs = 250.0;

        private Interop.WndProcDelegate? _wndProc;
        private IntPtr _hwnd;
        private ushort _classAtom;
        private IntPtr _hInstance;
        private bool _outputShown;
        private bool _displayChanged;
        private bool _contentShown;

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
        private bool _stallProbed;
        private bool _returning;
        private int _captureRestarts;
        private int _freshFrames;
        private long _hiddenSinceMs;
        private double _coverUntilMs;

        private ID3D11VertexShader? _vs;
        private ID3D11PixelShader? _psPass;
        private ID3D11PixelShader? _psCropSrgb;
        private ID3D11PixelShader? _psOverlay;
        private ID3D11SamplerState? _sampler;
        private ID3D11Buffer? _cbuffer;
        private ID3D11BlendState? _hudBlend;

        private HomepageBackgroundRenderer? _homepage;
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
        private Interop.RECT _margins;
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
        private long _late;
        private long _lateAtLastLog;
        private long _extraAtLastLog;
        private long _looks;
        private long _looksAtLastLog;
        private double _lastStatsLog;
        private string _chain = "";
        private (bool, bool, bool, bool) _loggedStages;

        private double _lastSettingsCheckSec;
        private DateTime _settingsFileTimeUtc;
        private Task _settingsCheck = Task.CompletedTask;

        [LibraryImport("user32.dll")]
        private static partial uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);

        private static double QpcMs => Stopwatch.GetTimestamp() * 1000.0 / Stopwatch.Frequency;

        private void UpdateThreadPriority()
        {
            int priority =
                _timeline.Generating || Warping ? CompositorPriority.TimeCritical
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
                if (!TryGetRobloxRect(out var rect, out _margins))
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
                    $"Compositor started. Anti Aliasing {AntiAliasingSettings.MethodNames[AntiAliasingSettings.MethodIndex]}, Motion Blur {MotionBlurSettings.Describe()}, Frame Generation {(FrameGenSettings.Unlimited ? "unlimited" : FrameGenSettings.Enabled ? "on" : "off")}, Frame Warp {(FrameWarpSettings.Enabled ? "on" : "off")}, display {_refreshHz:0}Hz"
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
                        ReleaseHomepage();

                    if (!OverlayHub.CompositorWanted)
                    {
                        HideOutput();
                        App.Logger.WriteLine(LOG_IDENT, "No overlay is needed right now, closing the compositor");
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
                App.Logger.WriteWarning(LOG_IDENT, "Adapter probe failed, using the default adapter: " + ex.Message);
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
                App.Logger.WriteWarning(LOG_IDENT, "Device creation on the display adapter failed: " + ex.Message);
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
                App.Logger.WriteWarning(LOG_IDENT, "Hardware device unavailable, using the software rasterizer: " + ex.Message);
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
                App.Logger.WriteWarning(LOG_IDENT, "Could not find the GPU Roblox renders on, using the display's GPU: " + ex.Message);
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
                App.Logger.WriteWarning(LOG_IDENT, "Graphics device thread protection is unavailable: " + ex.Message);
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
                App.Logger.WriteWarning(LOG_IDENT, "Compositor GPU priority is unavailable: " + ex.Message);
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

            if (!OpenCapture() && _robloxHwnd != IntPtr.Zero)
                App.Logger.WriteWarning(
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
                App.Logger.WriteWarning(LOG_IDENT, "Could not create desktop duplication, will retry while running");
        }

        private bool OpenCapture()
        {
            _wgc?.Dispose();
            _wgc =
                _robloxHwnd == IntPtr.Zero ? null
                : _feed == null ? RiShadeWgc.TryCreate(_device!, _robloxHwnd)
                : RiShadeWgc.TryCreate(_feed.Source, _robloxHwnd, WarpFeed.Buffers);
            _wgcHwnd = _wgc != null ? _robloxHwnd : IntPtr.Zero;
            return _wgc != null;
        }

        private void CloseCapture()
        {
            _wgc?.Dispose();
            _wgc = null;
            _wgcHwnd = IntPtr.Zero;
        }

        private void SetRecordingVisibility(bool visible)
        {
            if (_recordingVisible == visible || _hwnd == IntPtr.Zero)
                return;
            uint affinity = visible ? Interop.WDA_NONE : Interop.WDA_EXCLUDEFROMCAPTURE;
            if (!Interop.SetWindowDisplayAffinity(_hwnd, affinity))
            {
                App.Logger.WriteWarning(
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
            if (_readoutImage != null && (_readoutImage == image || _readoutImage == _onScreen))
            {
                _dcompVisual!.SetOffsetX(image == _readoutImage ? HudX : 0);
                _dcompVisual.SetOffsetY(image == _readoutImage ? HudY : 0);
            }
            RetireOutput(_onScreen);
            _onScreen = image;
            _contentShown = image != null;
            _dcompVisual!.SetContent(image?.Chain);
            _dcompDevice!.Commit();
        }

        private void ShowOutput(OutputImage image)
        {
            if (_onScreen != image)
                SetContent(image);
            RevealOutput();
            if (image != _readoutImage)
                HideWarp();
        }

        private void RevealOutput()
        {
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
            HideWarp();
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
            if (!OpenCapture())
            {
                App.Logger.WriteWarning(LOG_IDENT, "Window capture failed on the new window, falling back to desktop duplication");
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
            _windowCaptureRetryAtMs = nowMs + WindowRetryMs;
            ResolveRobloxHwnd();
            if (_robloxHwnd == IntPtr.Zero || !Interop.IsWindow(_robloxHwnd))
                return false;
            _windowCaptureRetryAtMs = nowMs + CaptureRetryMs;
            if (!OpenCapture())
                return false;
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

        private bool TryGetRobloxRect(out Interop.RECT rect, out Interop.RECT margins)
        {
            rect = margins = default;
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
            margins = CropToClient(ref rect);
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
            _nextVisibilityCheckMs = tick + VisibilityCheckMs;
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
                    ReturnToGame();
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
                if (_wgc != null)
                    RestFrameGen();
                else
                    ResetFrameGen();
                _rawValid = false;
                _hiddenSinceMs = tick;
            }
            bool quick = KeepCapture(tick);
            double now = _clock.Elapsed.TotalSeconds;
            if (now - _lastHwndResolve > 5.0)
            {
                _lastHwndResolve = now;
                _robloxHwnd = IntPtr.Zero;
                ResolveRobloxHwnd();
            }
            token.WaitHandle.WaitOne(quick ? QuickReturnCheckMs : VisibilityCheckMs);
            return false;
        }

        private void ReturnToGame()
        {
            _hiddenByFocus = false;
            _returning = true;
            _lastFreshTick = Environment.TickCount64;
            _stallHidden = false;
            _captureRestarts = 0;
            _freshFrames = 0;
            _captureRestartAllowedAtMs = 0;
            _homepageRepaintDue = true;
            RestartReadout();
            ResumeFrameGen();
            App.Logger.WriteLine(
                LOG_IDENT,
                $"Roblox is in the foreground again after {_lastFreshTick - _hiddenSinceMs} ms, the overlay is rendering{(_wgc != null ? " with the same window capture" : "")}"
            );
            _windowCaptureRetryAtMs = 0;
            RobloxLightingOverlay.RobloxWindow.Forget();
            ResolveRobloxHwnd();
            RebindCaptureIfWindowChanged();
            TryRestoreWindowCapture();
        }

        private bool KeepCapture(long tick)
        {
            if (_wgc == null)
                return false;
            if (_wgc.IsClosed || tick - _hiddenSinceMs >= CaptureKeptMs)
            {
                ResetFrameGen();
                CloseCapture();
                return false;
            }
            while (_wgc.TakeFrame() is CapturedFrame frame)
                frame.Dispose();
            return true;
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
            if (!TryGetRobloxRect(out var rect, out Interop.RECT margins))
                return;
            if (rect.Left <= -30000 || rect.Top <= -30000)
                return;
            int w = Math.Max(16, rect.Right - rect.Left);
            int h = Math.Max(16, rect.Bottom - rect.Top);
            if (rect.Left != _rectLeft || rect.Top != _rectTop || w != _width || h != _height)
                _nextFollowMs = tick + 16;
            if (rect.Left == _rectLeft && rect.Top == _rectTop && w == _width && h == _height)
            {
                _margins = margins;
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
            _margins = margins;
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
                App.Logger.WriteWarning(LOG_IDENT, "Could not read the display refresh rate, assuming 60Hz: " + ex.Message);
            }
            return 60.0;
        }

        private void RestartWindowCapture(bool probe)
        {
            double nowMs = _clock.Elapsed.TotalMilliseconds;
            _captureRestartAllowedAtMs = nowMs + (probe ? LongestRestartMs : Math.Min(ShortestRestartMs * (1 << Math.Min(_captureRestarts, 3)), LongestRestartMs));
            _captureRestarts = probe ? 0 : _captureRestarts + 1;
            _freshFrames = 0;
            _deviceLost |= _device!.DeviceRemovedReason.Failure;
            CloseCapture();
            RobloxLightingOverlay.RobloxWindow.Forget();
            ResolveRobloxHwnd();
            bool cover = _captureRestarts % CoverEvery == 2;
            if (cover)
                _coverUntilMs = nowMs + CoverMs;
            else if (_robloxHwnd != IntPtr.Zero && Interop.IsWindow(_robloxHwnd))
                OpenCapture();
            if (_wgc == null)
            {
                App.Logger.WriteLine(
                    LOG_IDENT,
                    cover
                        ? "Window capture still delivers nothing, screen capture covers Roblox for a moment so Windows hands out its frames again"
                        : "Window capture recovery failed, using screen capture until it can retry"
                );
                CreateDuplicationForRect(_rectLeft, _rectTop);
                _windowCaptureRetryAtMs = nowMs + CaptureRetryMs;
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
                App.Logger.WriteWarning(LOG_IDENT, "Screen capture stayed unstable, ending this compositor session");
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

        private bool CopyFrame(CapturedFrame frame, ID3D11Texture2D destination)
        {
            using ID3D11Texture2D? source = ReadFrame(frame);
            if (source == null)
                return false;
            int right = Math.Min(_margins.Left + _width, frame.Width), bottom = Math.Min(_margins.Top + _height, frame.Height);
            _context!.CopySubresourceRegion(destination, 0, 0, 0, 0, source, 0, new Box(_margins.Left, _margins.Top, 0, right, bottom, 1));
            _feed?.Keep(frame);
            return true;
        }

        private ID3D11Texture2D? ReadFrame(CapturedFrame frame)
        {
            if (_feed == null)
                return frame.Open();
            ID3D11Texture2D? source = _feed.Read(frame);
            if (source == null)
                OpenCapture();
            return source;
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
                while (true)
                {
                    using CapturedFrame? frame = _wgc!.TakeFrame();
                    if (frame == null || !measureOnly && !(_wgc.Fits(frame, _width, _height, _margins) && CopyFrame(frame, _raw.Texture)))
                        break;
                    fresh = true;
                    _captured++;
                    if (measureOnly)
                        _presented++;
                    _captureSrcMs = frame.CapturedMs;
                    ObserveFrame(frame.CapturedMs);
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

        private HomepageBackgroundRenderer Homepage => _homepage ??= new HomepageBackgroundRenderer(_device!, _context!);

        private bool TryHomepageIdlePresent()
        {
            if (!OverlayHub.HomepageBackgroundActive)
                return false;
            double now = _clock.Elapsed.TotalMilliseconds;
            if (now < _homepageIdleNextMs)
                return false;
            _homepageIdleNextMs = now + 1000.0 / Math.Max(30.0, _refreshHz);
            bool changed = Homepage.Update(_width, _height);
            if (!_rawValid || _raw == null || _output == null || !changed && !_homepageRepaintDue)
                return false;
            _homepageRepaintDue = false;
            Homepage.Render(_raw.Read, _output.Target, _width, _height);
            return Present();
        }

        private void ReleaseHomepage()
        {
            _homepage?.Dispose();
            _homepage = null;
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
            bool warp = FrameWarpSettings.Enabled && inGame && !homepage && !_warpFailed;
            bool frameGen = FrameGenSettings.Enabled && inGame;
            SyncStages(AntiAliasingSettings.MethodIndex > 0, MotionBlurSettings.StrengthIndex > 0 && inGame);
            SyncWarp(warp);
            SyncFrameGen(frameGen);
            SyncReadout(frameGen && App.Settings.Prop.FrameGenOverlayShow, warp && App.Settings.Prop.FrameWarpOverlayShow);
            LogChain();

            if (Warping || _warp != null && _wgc != null && _timeline.Generating)
            {
                Warp(token);
                return;
            }
            if (_timeline.Generating && _wgc != null)
            {
                Generate(token);
                return;
            }

            bool covering = _clock.Elapsed.TotalMilliseconds < _coverUntilMs;
            bool idle = (frameGen || warp) && !_aaAttached && !_mbAttached && !homepage && !covering && (_readout == null || _wgc != null);
            if (idle)
                ShowNative();
            bool fresh = CaptureFrame(idle);
            if (!fresh)
            {
                if (HandleCaptureStall() || !TryHomepageIdlePresent())
                    WaitForCapture(_homepage?.IsAnimated == true ? 4 : 20, token);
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
                Homepage.Update(_width, _height);
                Homepage.Render(frame, _output!.Target, _width, _height);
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
            if (_wgc == null || now - _lastFreshTick < (_returning ? CaptureReturnMs : CaptureStallMs))
                return _stallHidden;
            if (OverlayHub.HomepageBackgroundActive && !_stallProbed)
            {
                if (_clock.Elapsed.TotalMilliseconds >= _captureRestartAllowedAtMs)
                {
                    _stallProbed = true;
                    _lastFreshTick = now;
                    RestartWindowCapture(true);
                }
                return _stallHidden;
            }
            if (!_stallHidden)
            {
                _stallHidden = true;
                App.Logger.WriteWarning(
                    LOG_IDENT,
                    $"Window capture delivered no frame for {now - _lastFreshTick} ms, hiding the overlay so Roblox stays visible and rebuilding capture"
                );
                HideOutput();
            }
            if (_clock.Elapsed.TotalMilliseconds >= _captureRestartAllowedAtMs)
                RestartWindowCapture(false);
            return true;
        }

        private void ClearCaptureStall()
        {
            _lastFreshTick = Environment.TickCount64;
            _stallProbed = false;
            if (_wgc != null && ++_freshFrames >= SteadyFrames)
            {
                _returning = false;
                _captureRestarts = 0;
            }
            if (!_stallHidden)
                return;
            _stallHidden = false;
            _homepageRepaintDue = true;
            App.Logger.WriteLine(LOG_IDENT, "Window capture is delivering frames again");
        }

        private void LogChain()
        {
            (bool, bool, bool, bool) stages = (_aaAttached, _mbAttached, _timeline.Generating, _warp != null);
            if (stages == _loggedStages && _chain.Length > 0)
                return;
            _loggedStages = stages;
            _chain = string.Join(
                "+",
                new[]
                {
                    _aaAttached ? "AA" : "",
                    _mbAttached ? "MotionBlur" : "",
                    _timeline.Generating ? "FrameGen" : "",
                    _warp != null ? "FrameWarp" : "",
                }.Where(stage => stage.Length > 0)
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
            if (image == _output || _warp == null)
                DrawReadout(image.Target);
            DrawCrosshair(image.Target);
            SharpGen.Runtime.Result result = image.Chain.Present(0, PresentFlags.None);
            if (result == Vortice.DXGI.ResultCode.DeviceRemoved || result == Vortice.DXGI.ResultCode.DeviceReset)
            {
                App.Logger.WriteWarning(LOG_IDENT, "Graphics device was lost, the session will restart");
                _deviceLost = true;
                return false;
            }
            return true;
        }

        private void ReloadSettingsIfChanged()
        {
            double nowSec = _clock.Elapsed.TotalSeconds;
            if (nowSec - _lastSettingsCheckSec < 0.5 || !_settingsCheck.IsCompleted)
                return;
            _lastSettingsCheckSec = nowSec;
            _settingsCheck = Task.Run(ReloadSettings);
        }

        private void ReloadSettings()
        {
            const string LOG_IDENT = "OverlayCompositor::ReloadSettings";
            try
            {
                _look?.ReadSettings();
                string path = App.Settings.FileLocation;
                if (!File.Exists(path))
                    return;
                DateTime stamp = File.GetLastWriteTimeUtc(path);
                bool changed = _settingsFileTimeUtc != default && stamp != _settingsFileTimeUtc;
                _settingsFileTimeUtc = stamp;
                if (!changed)
                    return;
                App.Settings.RefreshFromDisk();
                _homepageRepaintDue = true;
            }
            catch (Exception ex)
            {
                App.Logger.WriteWarning(LOG_IDENT, "Could not check the settings file: " + ex.Message);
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
            double late = (_late - _lateAtLastLog) / window;
            double looks = (_looks - _looksAtLastLog) / window;
            double extra = (_extra - _extraAtLastLog) / window;
            _capturedAtLastLog = _captured;
            _presentedAtLastLog = _presented;
            _generatedAtLastLog = _generated;
            _lateAtLastLog = _late;
            _looksAtLastLog = _looks;
            _extraAtLastLog = _extra;
            string made = _interpolator == null ? "" : $", {generated:0} fps generated, {late:0} fps ready too late, GPU share {_gpuShare * 100:0.0} percent";
            if (_unlimited)
                made += $", unlimited shows {presented + extra:0} moments a second";
            if (_warp != null)
                made += $", camera checked {looks:0} times a second, GPU share {_warpShare * 100:0.0} percent";
            if (_warpReady)
                made += DescribeAccuracy();
            App.Logger.WriteLine(
                LOG_IDENT,
                $"chain [{_chain}], Roblox {captured:0} fps, presented {presented:0} fps on a {_refreshHz:0}Hz display{made}"
            );
        }

        private void Cleanup()
        {
            try
            {
                _context?.ClearState();
                _wgc?.Dispose();
                _wgc = null;
                _aa.DisposeExternal();
                _motionBlur.DisposeExternal();
                ReleaseFrameGen();
                ReleaseWarp();
                _slotTimer?.Dispose();
                SyncReadout(false, false);
                _readoutImage?.Dispose();
                _readoutImage = null;
                ReleaseHomepage();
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
