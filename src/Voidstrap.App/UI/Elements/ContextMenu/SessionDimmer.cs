using System;
using System.Windows.Input;
using System.Windows.Media;
using System.Runtime.InteropServices;
using Voidstrap.Integrations.AntiAliasing;
using Voidstrap.Integrations.Overlays;

namespace Voidstrap.UI.Elements.Overlay;

// A plain black Win32 window dimmed through its layered alpha. A WPF window cannot be used here: WPF keeps
// drawing a non transparent window fully opaque even when it is layered, which turned the whole game black,
// and a transparent WPF window re-uploads a game sized bitmap on every frame of the fade.
internal sealed partial class SessionDimmer : IDisposable
{
    private const string ClassName = "VoidstrapSessionDimmer";
    private const int BlackBrush = 4;
    private static readonly object _classLock = new();
    private static AntiAliasingInterop.WndProcDelegate? _wndProc;
    private static ushort _classAtom;
    private IntPtr _hwnd;
    private bool _visible;
    private byte _alpha;
    private bool _portableOpacityApplied;
    private System.Windows.Window? _portable;
    private SolidColorBrush? _linuxTint;
    private bool _catchesPointer;

    public event Action? Clicked;
    private Voidstrap.Platform.MacOS.MacOSWindowBackdrop? _macBackdrop;
    private int _blurWidth;
    private int _blurHeight;

    public bool IsVisible => _visible;

    public SessionDimmer()
    {
        if (PortableOverlay.Active)
        {
            if (Voidstrap.Utility.Platform.UsesLinuxHost && !Voidstrap.Platform.Linux.LinuxWindowInterop.HasActiveX11Compositor)
                return;
            _portable = new System.Windows.Window
            {
                Title = "Session dimmer",
                WindowStyle = System.Windows.WindowStyle.None,
                ResizeMode = System.Windows.ResizeMode.NoResize,
                Background = Voidstrap.Utility.Platform.IsMacOS ? System.Windows.Media.Brushes.Transparent : System.Windows.Media.Brushes.Black,
                Width = 1,
                Height = 1,
                Left = -32000,
                Top = -32000
            };
            if (Voidstrap.Utility.Platform.UsesLinuxHost)
            {
                _linuxTint = new SolidColorBrush(Color.FromArgb(0, 0, 0, 0));
                _portable.AllowsTransparency = true;
                _portable.Background = _linuxTint;
                _portable.MouseLeftButtonDown += OnPortableMouseDown;
            }
            _portable.SourceInitialized += OnPortableSourceInitialized;
            PortableOverlay.Prepare(_portable);
            PortableOverlay.MarkPassive(_portable);
            return;
        }
        IntPtr instance = AntiAliasingInterop.GetModuleHandleW(null);
        ushort atom = EnsureClass(instance);
        if (atom == 0)
            return;
        int exStyle = AntiAliasingInterop.WS_EX_LAYERED | AntiAliasingInterop.WS_EX_TRANSPARENT | AntiAliasingInterop.WS_EX_NOACTIVATE
            | AntiAliasingInterop.WS_EX_TOOLWINDOW | AntiAliasingInterop.WS_EX_TOPMOST;
        _hwnd = AntiAliasingInterop.CreateWindowExW(exStyle, new IntPtr(atom), "Session dimmer", AntiAliasingInterop.WS_POPUP,
            0, 0, 1, 1, IntPtr.Zero, IntPtr.Zero, instance, IntPtr.Zero);
        if (_hwnd == IntPtr.Zero)
        {
            App.Logger.WriteWarning("SessionDimmer", "The dimmer window could not be created, error " + Marshal.GetLastWin32Error());
            return;
        }
        AntiAliasingInterop.SetLayeredWindowAttributes(_hwnd, 0, 0, AntiAliasingInterop.LWA_ALPHA);
    }

    private static ushort EnsureClass(IntPtr instance)
    {
        lock (_classLock)
        {
            if (_classAtom != 0)
                return _classAtom;
            _wndProc = (hwnd, message, wParam, lParam) => AntiAliasingInterop.DefWindowProcW(hwnd, message, wParam, lParam);
            IntPtr name = Marshal.StringToHGlobalUni(ClassName);
            try
            {
                AntiAliasingInterop.WNDCLASSEXW wc = new()
                {
                    cbSize = (uint)Marshal.SizeOf<AntiAliasingInterop.WNDCLASSEXW>(),
                    lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProc),
                    hInstance = instance,
                    hbrBackground = GetStockObject(BlackBrush),
                    lpszClassName = name
                };
                _classAtom = AntiAliasingInterop.RegisterClassExW(ref wc);
                if (_classAtom == 0)
                    App.Logger.WriteWarning("SessionDimmer", "The dimmer window class could not be registered, error " + Marshal.GetLastWin32Error());
                return _classAtom;
            }
            finally
            {
                Marshal.FreeHGlobal(name);
            }
        }
    }

    private void OnPortableSourceInitialized(object? sender, EventArgs e)
    {
        if (_portable == null)
            return;
        nint handle = PortableOverlay.Handle(_portable);
        if (Voidstrap.Utility.Platform.UsesLinuxHost)
        {
            Voidstrap.Platform.Linux.LinuxWindowInterop.TrySetClickThrough(handle);
        }
        else
        {
            Voidstrap.Platform.MacOS.MacOSOverlayWindow.Configure(handle, true, Voidstrap.Platform.MacOS.MacOSOverlayWindow.DimmerWindowLevel);
            try
            {
                _macBackdrop = new Voidstrap.Platform.MacOS.MacOSWindowBackdrop(handle);
                _macBackdrop.Apply(11, App.Settings.Prop.Theme2.GetFinal() != Voidstrap.Enums.Theme.Light);
            }
            catch (Exception ex)
            {
                _macBackdrop?.Dispose();
                _macBackdrop = null;
                _portable.Background = System.Windows.Media.Brushes.Black;
                App.Logger.WriteWarning("SessionDimmer", "The blur backdrop could not be enabled: " + ex.Message);
            }
        }
        _portableOpacityApplied = false;
        SetOpacity(_alpha / 255d);
    }

    public void SetOpacity(double opacity)
    {
        byte alpha = (byte)Math.Round(Math.Clamp(opacity, 0, 1) * 255);
        if (_portable != null)
        {
            if (_portableOpacityApplied && alpha == _alpha)
                return;
            _alpha = alpha;
            if (_linuxTint != null)
            {
                _linuxTint.Color = Color.FromArgb(alpha, 0, 0, 0);
                _portableOpacityApplied = true;
                return;
            }
            nint handle = PortableOverlay.Handle(_portable);
            if (handle == 0)
                return;
            if (Voidstrap.Utility.Platform.UsesLinuxHost)
                _portableOpacityApplied = Voidstrap.Integrations.Overlays.LinuxGameOverlay.SetWindowOpacity(handle, alpha / 255d);
            else
            {
                Voidstrap.Platform.MacOS.MacOSOverlayWindow.SetOpacity(handle, alpha / 255d);
                _portableOpacityApplied = true;
            }
            return;
        }
        if (_hwnd == IntPtr.Zero || alpha == _alpha)
            return;
        _alpha = alpha;
        AntiAliasingInterop.SetLayeredWindowAttributes(_hwnd, 0, alpha, AntiAliasingInterop.LWA_ALPHA);
    }

    private void OnPortableMouseDown(object sender, MouseButtonEventArgs e) => Clicked?.Invoke();

    public void SetCatchesPointer(bool catches)
    {
        if (_linuxTint == null || _portable == null || catches == _catchesPointer)
            return;
        _catchesPointer = catches;
        if (_visible)
            ApplyPointerMode(PortableOverlay.Handle(_portable));
    }

    private void ApplyPointerMode(nint handle)
    {
        if (_catchesPointer)
            Voidstrap.Platform.Linux.LinuxWindowInterop.TryResetInputShape(handle);
        else
            Voidstrap.Platform.Linux.LinuxWindowInterop.TrySetClickThrough(handle);
    }

    public void Show(RobloxWindowRect bounds)
    {
        if (_portable != null && bounds.Valid)
        {
            PortableOverlay.Place(_portable, bounds.Left, bounds.Top, bounds.Width, bounds.Height);
            nint handle = PortableOverlay.Handle(_portable);
            if (Voidstrap.Utility.Platform.UsesLinuxHost)
            {
                ApplyPointerMode(handle);
                SetPortableBlur(bounds.Width, bounds.Height);
            }
            else
                Voidstrap.Platform.MacOS.MacOSOverlayWindow.Configure(handle, true, Voidstrap.Platform.MacOS.MacOSOverlayWindow.DimmerWindowLevel);
            _visible = true;
            return;
        }
        if (_hwnd == IntPtr.Zero || !bounds.Valid)
            return;
        AntiAliasingInterop.SetWindowPos(_hwnd, AntiAliasingInterop.HWND_TOPMOST, bounds.Left, bounds.Top, bounds.Width, bounds.Height,
            AntiAliasingInterop.SWP_NOACTIVATE | AntiAliasingInterop.SWP_SHOWWINDOW);
        _visible = true;
    }

    public void Place(RobloxWindowRect bounds)
    {
        if (_portable != null && _visible && bounds.Valid)
        {
            PortableOverlay.Place(_portable, bounds.Left, bounds.Top, bounds.Width, bounds.Height, false, false);
            if (Voidstrap.Utility.Platform.UsesLinuxHost)
                SetPortableBlur(bounds.Width, bounds.Height);
            return;
        }
        if (_hwnd == IntPtr.Zero || !_visible || !bounds.Valid)
            return;
        AntiAliasingInterop.SetWindowPos(_hwnd, IntPtr.Zero, bounds.Left, bounds.Top, bounds.Width, bounds.Height,
            AntiAliasingInterop.SWP_NOACTIVATE | AntiAliasingInterop.SWP_NOZORDER);
    }

    public void Hide()
    {
        if (_portable != null)
        {
            _portable.Hide();
            _visible = false;
            return;
        }
        if (_hwnd == IntPtr.Zero || !_visible)
            return;
        AntiAliasingInterop.ShowWindow(_hwnd, AntiAliasingInterop.SW_HIDE);
        _visible = false;
    }

    public void Dispose()
    {
        if (_portable != null)
        {
            _portable.SourceInitialized -= OnPortableSourceInitialized;
            _portable.MouseLeftButtonDown -= OnPortableMouseDown;
            _macBackdrop?.Dispose();
            _macBackdrop = null;
            PortableOverlay.Release(_portable);
            _portable.Close();
            _portable = null;
        }
        if (_hwnd != IntPtr.Zero)
            AntiAliasingInterop.DestroyWindow(_hwnd);
        _hwnd = IntPtr.Zero;
        _visible = false;
        GC.SuppressFinalize(this);
    }

    private void SetPortableBlur(int width, int height)
    {
        if (_portable == null || (width == _blurWidth && height == _blurHeight))
            return;
        if (!Voidstrap.Platform.Linux.LinuxWindowInterop.TrySetWindowBlur(PortableOverlay.Handle(_portable), width, height))
            return;
        _blurWidth = width;
        _blurHeight = height;
    }

    [LibraryImport("gdi32.dll")]
    private static partial IntPtr GetStockObject(int index);
}
