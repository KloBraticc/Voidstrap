using System.Runtime.InteropServices;
using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Markup;
using Voidstrap.Enums;
using Voidstrap.Extensions;
using Voidstrap.UI;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;
using Wpf.Ui.Mvvm.Contracts;
using Wpf.Ui.Mvvm.Services;

namespace Voidstrap.UI.Elements.Base;

public abstract partial class WpfUiWindow : UiWindow, IDisposable
{
    private static readonly ThemeService _themeService = new ThemeService();

    private static readonly HashSet<string> SharedStyleDictionaries = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "Default.xaml",
        "RinUI.xaml",
        "FastFlags.xaml",
        "AnimationsDisabled.xaml"
    };

    private static readonly Dictionary<Voidstrap.Enums.Theme, ResourceDictionary> _builtInThemeCache = new Dictionary<Voidstrap.Enums.Theme, ResourceDictionary>();

    private static Voidstrap.Enums.Theme? _activeTheme;

    private static ResourceDictionary? _activeThemeDict;

    private static ResourceDictionary? _customThemeCache;

    private static (DateTime Written, long Length)? _customThemeStamp;

    private bool _disposed;

    static WpfUiWindow()
    {
        ToolTipService.InitialShowDelayProperty.OverrideMetadata(typeof(DependencyObject), new FrameworkPropertyMetadata(400));
        ToolTipService.BetweenShowDelayProperty.OverrideMetadata(typeof(DependencyObject), new FrameworkPropertyMetadata(80));
        ToolTipService.ShowDurationProperty.OverrideMetadata(typeof(DependencyObject), new FrameworkPropertyMetadata(12000));
    }

    protected WpfUiWindow()
    {
        LinuxUiPerformance.WindowConstructed(this);
        LinuxWebImageSource.AttachWindow(this);
        Voidstrap.UI.AppFont.Apply(this);
        Voidstrap.UI.RoundedWindowChrome.Prepare(this);
        Voidstrap.UI.LinuxWindowMode.Attach(this);
        ApplyTheme();
    }

    public void ApplyTheme()
    {
        EnsureThemeDictionary();
        if (IsLoaded)
            WindowBackdrop.RefreshTheme(this);
    }

    internal static void EnsureThemeDictionary()
    {
        if (Application.Current == null)
            return;
        try
        {
            Voidstrap.Enums.Theme final = App.Settings.Prop.Theme2.GetFinal();
            bool themeChanged = _activeTheme != final;
            if (themeChanged)
            {
                ThemeType theme = final != Voidstrap.Enums.Theme.Light ? ThemeType.Dark : ThemeType.Light;
                try
                {
                    _themeService.SetTheme(theme);
                }
                catch (Exception ex)
                {
                    App.Logger?.WriteWarning("WpfUiWindow::EnsureThemeDictionary", "Wpf.Ui theme service failed: " + ex.Message);
                }
                Voidstrap.Utility.SystemAccent.ApplyResources();
            }
            ResourceDictionary? resourceDictionary = final == Voidstrap.Enums.Theme.Custom ? GetCustomThemeDict() : null;
            resourceDictionary ??= LoadBuiltInThemeDict(final);
            if (resourceDictionary == null)
                return;
            if (!ReferenceEquals(resourceDictionary, _activeThemeDict) || !Application.Current.Resources.MergedDictionaries.Contains(resourceDictionary))
                ReplaceThemeDictionary(resourceDictionary);
            _activeTheme = final;
            if (Voidstrap.Utility.Platform.IsWindows)
                InflateThemeValues(Application.Current.Resources);
        }
        catch (Exception ex)
        {
            App.Logger?.WriteWarning("WpfUiWindow::EnsureThemeDictionary", "The theme could not be applied: " + ex.Message);
        }
    }

    internal static void InvalidateCustomTheme()
    {
        _customThemeCache = null;
        _customThemeStamp = null;
    }

    private static ResourceDictionary? GetCustomThemeDict()
    {
        (DateTime, long) stamp;
        try
        {
            System.IO.FileInfo file = new System.IO.FileInfo(Paths.CustomThemeXaml);
            stamp = file.Exists ? (file.LastWriteTimeUtc, file.Length) : (DateTime.MinValue, -1);
        }
        catch (Exception)
        {
            stamp = (DateTime.MinValue, -1);
        }
        if (_customThemeCache != null && _customThemeStamp == stamp)
            return _customThemeCache;
        ResourceDictionary? loaded = LoadCustomThemeDict();
        if (loaded != null)
        {
            _customThemeCache = loaded;
            _customThemeStamp = stamp;
        }
        return loaded;
    }

    private static ResourceDictionary? LoadCustomThemeDict()
    {
        try
        {
            return Voidstrap.Utility.CustomTheme.LoadForApp();
        }
        catch (Exception ex)
        {
            App.Logger?.WriteWarning("WpfUiWindow::LoadCustomThemeDict", "Custom theme failed, falling back: " + ex.Message);
            return null;
        }
    }

    private static ResourceDictionary? LoadBuiltInThemeDict(Voidstrap.Enums.Theme theme)
    {
        if (_builtInThemeCache.TryGetValue(theme, out ResourceDictionary? cached))
        {
            return cached;
        }
        string text = Enum.GetName(theme) ?? "Dark";
        ResourceDictionary? loaded = TryLoadStyleDictionary(text);
        if (loaded == null && !string.Equals(text, "Dark", StringComparison.OrdinalIgnoreCase))
        {
            loaded = TryLoadStyleDictionary("Dark");
        }
        if (loaded != null)
        {
            _builtInThemeCache[theme] = loaded;
        }
        return loaded;
    }

    private static ResourceDictionary? TryLoadStyleDictionary(string name)
    {
        try
        {
            return new ResourceDictionary
            {
                Source = new Uri("pack://application:,,,/UI/Style/" + name + ".xaml", UriKind.Absolute)
            };
        }
        catch (Exception ex)
        {
            App.Logger?.WriteWarning("WpfUiWindow::TryLoadStyleDictionary", "Failed to load " + name + ".xaml: " + ex.Message);
            return null;
        }
    }

    private static void ReplaceThemeDictionary(ResourceDictionary newDict)
    {
        if (Application.Current == null)
        {
            return;
        }
        Collection<ResourceDictionary> mergedDictionaries = Application.Current.Resources.MergedDictionaries;
        int insertAt = -1;
        if (_activeThemeDict != null && !ReferenceEquals(_activeThemeDict, newDict))
        {
            insertAt = mergedDictionaries.IndexOf(_activeThemeDict);
            if (insertAt >= 0)
                mergedDictionaries.RemoveAt(insertAt);
        }
        for (int num = mergedDictionaries.Count - 1; num >= 0; num--)
        {
            string? text = mergedDictionaries[num].Source?.ToString();
            if (text == null || !text.Contains("/UI/Style/", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            if (ReferenceEquals(mergedDictionaries[num], newDict))
            {
                continue;
            }
            int slash = text.LastIndexOf('/');
            string fileName = slash >= 0 ? text.Substring(slash + 1) : text;
            if (!SharedStyleDictionaries.Contains(fileName))
            {
                mergedDictionaries.RemoveAt(num);
                if (insertAt > num)
                    insertAt--;
            }
        }
        if (!mergedDictionaries.Contains(newDict))
        {
            if (insertAt >= 0 && insertAt <= mergedDictionaries.Count)
                mergedDictionaries.Insert(insertAt, newDict);
            else
                mergedDictionaries.Add(newDict);
        }
        _activeThemeDict = newDict;
        RefreshDerivedBrushes(mergedDictionaries);
    }

    private static readonly Uri DerivedBrushDictionary = new Uri("pack://application:,,,/UI/Style/RinUI.xaml", UriKind.Absolute);

    private static void RefreshDerivedBrushes(Collection<ResourceDictionary> mergedDictionaries)
    {
        for (int index = 0; index < mergedDictionaries.Count; index++)
        {
            string? source = mergedDictionaries[index].Source?.OriginalString;
            if (source == null || !source.EndsWith("UI/Style/RinUI.xaml", StringComparison.OrdinalIgnoreCase))
                continue;
            try
            {
                mergedDictionaries[index] = new ResourceDictionary { Source = DerivedBrushDictionary };
            }
            catch (Exception ex)
            {
                App.Logger?.WriteWarning("WpfUiWindow::RefreshDerivedBrushes", "The shared brushes could not be refreshed: " + ex.Message);
            }
            return;
        }
    }

    private static readonly HashSet<string> StyleOnlyDictionaries = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "Default.xaml",
        "FastFlags.xaml",
        "AnimationsDisabled.xaml"
    };

    private static void InflateThemeValues(ResourceDictionary resources)
    {
        const string LOG_IDENT = "WpfUiWindow::InflateThemeValues";
        int failed = 0;
        foreach (ResourceDictionary dictionary in resources.MergedDictionaries)
            failed += InflateThemeValuesIn(dictionary);
        if (failed > 0)
            App.Logger?.WriteWarning(LOG_IDENT, failed + " theme resources could not be created ahead of use");
    }

    private static int InflateThemeValuesIn(ResourceDictionary dictionary)
    {
        int failed = 0;
        if (HoldsThemeValues(dictionary))
        {
            object[] keys = new object[dictionary.Count];
            dictionary.Keys.CopyTo(keys, 0);
            foreach (object key in keys)
            {
                if (key is Type)
                    continue;
                try
                {
                    _ = dictionary[key];
                }
                catch (Exception)
                {
                    failed++;
                }
            }
        }
        foreach (ResourceDictionary merged in dictionary.MergedDictionaries)
            failed += InflateThemeValuesIn(merged);
        return failed;
    }

    private static bool HoldsThemeValues(ResourceDictionary dictionary)
    {
        string? source = dictionary.Source?.OriginalString;
        if (source == null)
            return false;
        if (source.Contains("/Styles/Theme/", StringComparison.OrdinalIgnoreCase) || source.Contains("/Styles/Assets/", StringComparison.OrdinalIgnoreCase))
            return true;
        int marker = source.IndexOf("/UI/Style/", StringComparison.OrdinalIgnoreCase);
        return marker >= 0 && !StyleOnlyDictionaries.Contains(source.Substring(marker + "/UI/Style/".Length));
    }

    [LibraryImport("gdi32.dll")]
    private static partial IntPtr CreateRoundRectRgn(int x1, int y1, int x2, int y2, int cx, int cy);

    [LibraryImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DeleteObject(IntPtr hObject);

    [LibraryImport("user32.dll")]
    private static partial int SetWindowRgn(IntPtr hWnd, IntPtr hRgn, [MarshalAs(UnmanagedType.Bool)] bool bRedraw);

    [LibraryImport("user32.dll")]
    private static partial IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

    [LibraryImport("user32.dll", EntryPoint = "GetMonitorInfoA")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetMonitorInfo(IntPtr hMonitor, ref NativeMonitorInfo lpmi);

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private partial struct NativePoint
    {
        public int X;

        public int Y;
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private partial struct NativeRect
    {
        public int Left;

        public int Top;

        public int Right;

        public int Bottom;
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private partial struct NativeMonitorInfo
    {
        public int Size;

        public NativeRect Monitor;

        public NativeRect Work;

        public int Flags;
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private partial struct NativeMinMaxInfo
    {
        public NativePoint Reserved;

        public NativePoint MaxSize;

        public NativePoint MaxPosition;

        public NativePoint MinTrackSize;

        public NativePoint MaxTrackSize;
    }

    private const int WmGetMinMaxInfo = 36;

    private const int WmWindowPosChanging = 0x0046;

    private const uint SwpNoSize = 0x0001;

    private const uint SwpNoMove = 0x0002;

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsZoomed(IntPtr hWnd);

    [LibraryImport("user32.dll")]
    private static partial IntPtr MonitorFromRect(ref NativeRect rect, uint flags);

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private partial struct NativeWindowPos
    {
        public IntPtr Hwnd;

        public IntPtr InsertAfter;

        public int X;

        public int Y;

        public int Width;

        public int Height;

        public uint Flags;
    }

    private HwndSource? _hwndSource;

    private IntPtr _taskbarHandle;

    private static readonly bool IsWindows11OrNewer = Voidstrap.Utility.Platform.IsWindows && OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000);

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        SetCurrentValue(BorderBrushProperty, System.Windows.Media.Brushes.Transparent);
        SetCurrentValue(BorderThicknessProperty, new Thickness(0));
        if (Icon == null)
        {
            try
            {
                Icon = Voidstrap.Utility.Platform.UsesLinuxHost
                    ? Voidstrap.Utility.SafeImaging.FromUri(new Uri("pack://application:,,,/Voidstrap.png", UriKind.Absolute))
                    : System.Windows.Media.Imaging.BitmapFrame.Create(new Uri("pack://application:,,,/Voidstrap.ico", UriKind.Absolute));
            }
            catch (Exception ex)
            {
                App.Logger?.WriteWarning("WpfUiWindow::OnSourceInitialized", "Failed to set window icon: " + ex.Message);
            }
        }
        Voidstrap.UI.LiveLanguageRefresher.ApplyBrandImage(this, IconProperty);
        if (PresentationSource.FromVisual(this) is HwndSource hwndSource)
        {
            _taskbarHandle = hwndSource.Handle;
            TaskbarIdentity.Apply(_taskbarHandle);
            if (ResizeMode == ResizeMode.CanResize || ResizeMode == ResizeMode.CanResizeWithGrip)
            {
                _hwndSource = hwndSource;
                hwndSource.AddHook(WindowProc);
            }
        }
        FitMinimumSizeToScreen();
        ApplyRoundedCorners();
        Voidstrap.UI.WindowBackdrop.Apply(this);
    }

    private void FitMinimumSizeToScreen()
    {
        if (ResizeMode != ResizeMode.CanResize && ResizeMode != ResizeMode.CanResizeWithGrip)
            return;
        Rect work = ResolveOwnWorkArea();
        if (work.Width <= 0 || work.Height <= 0)
            return;
        if (MinWidth > work.Width)
            MinWidth = work.Width;
        if (MinHeight > work.Height)
            MinHeight = work.Height;
        if (!double.IsNaN(Width) && Width > work.Width)
            Width = work.Width;
        if (!double.IsNaN(Height) && Height > work.Height)
            Height = work.Height;
    }

    private Rect ResolveOwnWorkArea()
    {
        if (Voidstrap.Utility.Platform.IsWindows && _hwndSource != null)
        {
            IntPtr monitor = MonitorFromWindow(_hwndSource.Handle, 2u);
            NativeMonitorInfo info = default(NativeMonitorInfo);
            info.Size = System.Runtime.InteropServices.Marshal.SizeOf<NativeMonitorInfo>();
            if (monitor != IntPtr.Zero && GetMonitorInfo(monitor, ref info) && _hwndSource.CompositionTarget is { } target)
            {
                System.Windows.Media.Matrix fromDevice = target.TransformFromDevice;
                Point topLeft = fromDevice.Transform(new Point(info.Work.Left, info.Work.Top));
                Point bottomRight = fromDevice.Transform(new Point(info.Work.Right, info.Work.Bottom));
                return new Rect(topLeft, bottomRight);
            }
        }
        return Voidstrap.Utility.ScreenMetrics.WorkArea;
    }

    protected override void OnActivated(EventArgs e)
    {
        base.OnActivated(e);
        Voidstrap.Utility.MemoryManager.SetActive();
    }

    protected override void OnDeactivated(EventArgs e)
    {
        base.OnDeactivated(e);
        Voidstrap.Utility.MemoryManager.SetBackground();
    }

    private void ApplyRoundedCorners()
    {
        try
        {
            if (IsWindows11OrNewer)
            {
                Wpf.Ui.Interop.UnsafeNativeMethods.ApplyWindowCornerPreference(this, Voidstrap.UI.CornerStyle.WindowPreference);
                return;
            }
            if (AllowsTransparency)
            {
                return;
            }
            ApplyWin10RoundRegion();
            SizeChanged += OnRoundRegionSizeChanged;
            StateChanged += OnRoundRegionStateChanged;
            DpiChanged += OnRoundRegionDpiChanged;
            IsVisibleChanged += OnRoundRegionVisibilityChanged;
        }
        catch
        {
        }
    }

    public void RefreshCornerStyle()
    {
        if (IsWindows11OrNewer)
        {
            Wpf.Ui.Interop.UnsafeNativeMethods.ApplyWindowCornerPreference(this, Voidstrap.UI.CornerStyle.WindowPreference);
            return;
        }
        if (!AllowsTransparency)
        {
            ApplyWin10RoundRegion();
        }
    }

    private void ApplyWin10RoundRegion()
    {
        if (!Voidstrap.Utility.Platform.IsWindows)
        {
            return;
        }
        if (PresentationSource.FromVisual(this) is not HwndSource hwndSource)
        {
            return;
        }
        IntPtr handle = hwndSource.Handle;
        if (handle == IntPtr.Zero)
        {
            return;
        }
        if (Voidstrap.UI.WindowBackdrop.HasBackdrop(this))
        {
            hwndSource.CompositionTarget.BackgroundColor = System.Windows.Media.Colors.Transparent;
        }
        else
        {
            System.Windows.Media.Color surface = Voidstrap.UI.WindowBackdrop.CreateSurfaceColor();
            surface.A = byte.MaxValue;
            hwndSource.CompositionTarget.BackgroundColor = surface;
        }
        double radius = Voidstrap.UI.CornerStyle.WindowRadius(16.0);
        if (base.WindowState == System.Windows.WindowState.Maximized || radius <= 0.0)
        {
            _ = SetWindowRgn(handle, IntPtr.Zero, bRedraw: true);
            return;
        }
        System.Windows.Media.Matrix m = hwndSource.CompositionTarget.TransformToDevice;
        int w = (int)Math.Ceiling(base.ActualWidth * m.M11);
        int h = (int)Math.Ceiling(base.ActualHeight * m.M22);
        if (w > 0 && h > 0)
        {
            int r = Math.Max(2, (int)Math.Round(radius * m.M11));
            IntPtr rgn = CreateRoundRectRgn(0, 0, w + 1, h + 1, r, r);
            if (rgn != IntPtr.Zero)
            {
                if (SetWindowRgn(handle, rgn, bRedraw: true) == 0)
                {
                    DeleteObject(rgn);
                }
            }
        }
    }

    private void OnRoundRegionDpiChanged(object? sender, DpiChangedEventArgs e)
    {
        try
        {
            ApplyWin10RoundRegion();
        }
        catch
        {
        }
    }

    private void OnRoundRegionVisibilityChanged(object? sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is not true)
        {
            return;
        }
        try
        {
            ApplyWin10RoundRegion();
        }
        catch
        {
        }
    }

    private void OnRoundRegionSizeChanged(object sender, SizeChangedEventArgs e)
    {
        try
        {
            ApplyWin10RoundRegion();
        }
        catch
        {
        }
    }

    private void OnRoundRegionStateChanged(object? sender, EventArgs e)
    {
        try
        {
            ApplyWin10RoundRegion();
        }
        catch
        {
        }
    }

    private IntPtr WindowProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmWindowPosChanging && Voidstrap.Utility.Platform.IsWindows && IsZoomed(hwnd))
        {
            NativeWindowPos position = System.Runtime.InteropServices.Marshal.PtrToStructure<NativeWindowPos>(lParam);
            if ((position.Flags & SwpNoSize) == 0)
            {
                NativeRect proposed = new NativeRect { Left = position.X, Top = position.Y, Right = position.X + position.Width, Bottom = position.Y + position.Height };
                IntPtr monitor = MonitorFromRect(ref proposed, 2u);
                NativeMonitorInfo info = default(NativeMonitorInfo);
                info.Size = System.Runtime.InteropServices.Marshal.SizeOf<NativeMonitorInfo>();
                if (monitor != IntPtr.Zero && GetMonitorInfo(monitor, ref info))
                {
                    position.X = info.Work.Left;
                    position.Y = info.Work.Top;
                    position.Width = info.Work.Right - info.Work.Left;
                    position.Height = info.Work.Bottom - info.Work.Top;
                    position.Flags &= ~SwpNoMove;
                    System.Runtime.InteropServices.Marshal.StructureToPtr(position, lParam, fDeleteOld: false);
                }
            }
            return IntPtr.Zero;
        }
        if (msg == WmGetMinMaxInfo && Voidstrap.Utility.Platform.IsWindows)
        {
            IntPtr monitor = MonitorFromWindow(hwnd, 2u);
            if (monitor != IntPtr.Zero)
            {
                NativeMonitorInfo mi = default(NativeMonitorInfo);
                mi.Size = System.Runtime.InteropServices.Marshal.SizeOf<NativeMonitorInfo>();
                if (GetMonitorInfo(monitor, ref mi))
                {
                    NativeMinMaxInfo mmi = System.Runtime.InteropServices.Marshal.PtrToStructure<NativeMinMaxInfo>(lParam);
                    mmi.MaxPosition.X = mi.Work.Left - mi.Monitor.Left;
                    mmi.MaxPosition.Y = mi.Work.Top - mi.Monitor.Top;
                    mmi.MaxSize.X = mi.Work.Right - mi.Work.Left;
                    mmi.MaxSize.Y = mi.Work.Bottom - mi.Work.Top;
                    double minW = MinWidth > 0 ? MinWidth : 800.0;
                    double minH = MinHeight > 0 ? MinHeight : 500.0;
                    System.Windows.Media.Matrix matrix = _hwndSource?.CompositionTarget?.TransformToDevice ?? System.Windows.Media.Matrix.Identity;
                    mmi.MinTrackSize.X = Math.Min((int)Math.Ceiling(minW * matrix.M11), mmi.MaxSize.X);
                    mmi.MinTrackSize.Y = Math.Min((int)Math.Ceiling(minH * matrix.M22), mmi.MaxSize.Y);
                    System.Runtime.InteropServices.Marshal.StructureToPtr(mmi, lParam, fDeleteOld: false);
                    handled = true;
                }
            }
        }
        return IntPtr.Zero;
    }

    protected override void OnClosed(EventArgs e)
    {
        SizeChanged -= OnRoundRegionSizeChanged;
        StateChanged -= OnRoundRegionStateChanged;
        DpiChanged -= OnRoundRegionDpiChanged;
        IsVisibleChanged -= OnRoundRegionVisibilityChanged;
        if (_hwndSource != null)
        {
            _hwndSource.RemoveHook(WindowProc);
            _hwndSource = null;
        }
        TaskbarIdentity.Clear(_taskbarHandle);
        _taskbarHandle = IntPtr.Zero;
        Dispose();
        base.OnClosed(e);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        SizeChanged -= OnRoundRegionSizeChanged;
        StateChanged -= OnRoundRegionStateChanged;
        DpiChanged -= OnRoundRegionDpiChanged;
        IsVisibleChanged -= OnRoundRegionVisibilityChanged;
        if (_hwndSource != null)
        {
            _hwndSource.RemoveHook(WindowProc);
            _hwndSource = null;
        }
        GC.SuppressFinalize(this);
    }
}
