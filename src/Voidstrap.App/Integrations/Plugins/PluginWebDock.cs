using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Voidstrap.UI.Elements.Settings;
using Wpf.Ui.Common;

namespace Voidstrap.Integrations.Plugins;

internal static class PluginWebDock
{
    internal sealed record Request(string Mod, string Title, double Width, Func<Action, FrameworkElement> CreateSurface);

    public const double DefaultWidth = 320;

    public const double MinWidth = 240;

    public const double MaxWidth = 700;

    private const double MaxShare = 0.45;

    private const double Gap = 6;

    private const double HeaderHeight = 32;

    private static readonly object Gate = new();

    private static readonly Dictionary<FrameworkElement, Thickness> Margins = [];

    private static string? _owner;

    private static Request? _request;

    private static MainWindow? _window;

    private static Border? _panel;

    private static FrameworkElement? _surface;

    public static bool IsOpen(string mod)
    {
        lock (Gate)
            return _owner == mod;
    }

    public static string? Open(Request request)
    {
        lock (Gate)
        {
            if (_owner != null && _owner != request.Mod)
                return "the mod " + _owner + " already uses the docked panel";
            _owner = request.Mod;
        }
        Application.Current?.Dispatcher.BeginInvoke(new Action(() => Show(request)));
        return null;
    }

    public static void Close(string mod)
    {
        lock (Gate)
        {
            if (_owner != mod)
                return;
            _owner = null;
        }
        Application.Current?.Dispatcher.BeginInvoke(new Action(() => Remove(mod)));
    }

    public static void Attach(MainWindow window)
    {
        if (_request != null && _panel == null)
            Dock(window, _request);
    }

    public static void Detach(MainWindow window)
    {
        if (ReferenceEquals(_window, window))
            Undock();
    }

    private static void Show(Request request)
    {
        if (!IsOpen(request.Mod))
            return;
        Undock();
        _request = request;
        if (Application.Current?.Windows.OfType<MainWindow>().FirstOrDefault(window => window.IsLoaded) is { } window)
            Dock(window, request);
    }

    private static void Remove(string mod)
    {
        if (_request?.Mod != mod)
            return;
        Undock();
        _request = null;
    }

    private static void Dock(MainWindow window, Request request)
    {
        const string LOG_IDENT = "PluginWebDock::Dock";
        try
        {
            _surface = request.CreateSurface(() => Close(request.Mod));
        }
        catch (Exception ex)
        {
            PluginHost.Problem(request.Mod, "the docked page could not start: " + ex.Message);
            Close(request.Mod);
            return;
        }
        _window = window;
        Grid layout = new();
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(HeaderHeight) });
        layout.RowDefinitions.Add(new RowDefinition());
        layout.Children.Add(BuildHeader(request));
        Grid.SetRow(_surface, 1);
        layout.Children.Add(_surface);
        _panel = new Border
        {
            Child = layout,
            HorizontalAlignment = HorizontalAlignment.Right,
            BorderThickness = new Thickness(1, 1, 0, 0),
        };
        _panel.SetResourceReference(Border.BackgroundProperty, "LayerFillColorDefaultBrush");
        _panel.SetResourceReference(Border.BorderBrushProperty, "ControlElevationBorderBrush");
        Grid.SetRow(_panel, Grid.GetRow(window.RootGrid));
        foreach (FrameworkElement element in new FrameworkElement[] { window.PageSurface, window.RestartNotificationCard, window.DownloadCard, window.LaunchTargetInstallCard })
            Margins[element] = element.Margin;
        window.WindowRoot.Children.Add(_panel);
        window.WindowRoot.SizeChanged += OnRootSizeChanged;
        foreach (FrameworkElement overlay in OverlaysOf(window))
        {
            overlay.IsVisibleChanged += OnOverlayChanged;
            overlay.IsHitTestVisibleChanged += OnOverlayChanged;
        }
        UpdateSurfaceVisibility();
        Arrange();
        App.Logger.WriteLine(LOG_IDENT, request.Mod + ": docked a web page, " + Math.Round(_panel.Width) + " wide");
    }

    private static Grid BuildHeader(Request request)
    {
        TextBlock title = new()
        {
            Text = request.Title,
            ToolTip = request.Mod,
            Margin = new Thickness(12, 0, 40, 0),
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        title.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
        Wpf.Ui.Controls.Button close = new()
        {
            Icon = SymbolRegular.Dismiss24,
            FontSize = 14,
            Appearance = ControlAppearance.Transparent,
            Width = 30,
            Height = 26,
            Padding = new Thickness(0),
            Margin = new Thickness(0, 0, 3, 0),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            Tag = request.Mod,
        };
        Binding label = new("[" + nameof(Strings.Common_Close) + "]") { Source = LocalizedStrings.Instance, Mode = BindingMode.OneWay };
        close.SetBinding(FrameworkElement.ToolTipProperty, label);
        close.SetBinding(System.Windows.Automation.AutomationProperties.NameProperty, label);
        close.Click += OnCloseClick;
        Grid header = new();
        header.Children.Add(title);
        header.Children.Add(close);
        return header;
    }

    private static void OnCloseClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string mod })
            Close(mod);
    }

    private static void OnRootSizeChanged(object sender, SizeChangedEventArgs e) => Arrange();

    private static FrameworkElement[] OverlaysOf(MainWindow window) => [window.IntroOverlay, window.SpotifyOverlay, window.LaunchTargetOverlay];

    private static void OnOverlayChanged(object sender, DependencyPropertyChangedEventArgs e) => UpdateSurfaceVisibility();

    private static void UpdateSurfaceVisibility()
    {
        if (_window != null && _surface != null)
            _surface.Visibility = OverlaysOf(_window).Any(overlay => overlay.Visibility == Visibility.Visible && overlay.IsHitTestVisible) ? Visibility.Hidden : Visibility.Visible;
    }

    private static void Arrange()
    {
        if (_window == null || _panel == null || _request == null)
            return;
        double available = _window.WindowRoot.ActualWidth;
        double width = available > 0 ? Math.Max(MinWidth, Math.Min(_request.Width, available * MaxShare)) : _request.Width;
        _panel.Width = width;
        foreach (KeyValuePair<FrameworkElement, Thickness> entry in Margins)
            entry.Key.Margin = new Thickness(entry.Value.Left, entry.Value.Top, entry.Value.Right + width + Gap, entry.Value.Bottom);
    }

    private static void Undock()
    {
        if (_window != null)
        {
            _window.WindowRoot.SizeChanged -= OnRootSizeChanged;
            foreach (FrameworkElement overlay in OverlaysOf(_window))
            {
                overlay.IsVisibleChanged -= OnOverlayChanged;
                overlay.IsHitTestVisibleChanged -= OnOverlayChanged;
            }
            _window.WindowRoot.Children.Remove(_panel);
        }
        foreach (KeyValuePair<FrameworkElement, Thickness> entry in Margins)
            entry.Key.Margin = entry.Value;
        Margins.Clear();
        (_surface as IDisposable)?.Dispose();
        _surface = null;
        _panel = null;
        _window = null;
    }
}
