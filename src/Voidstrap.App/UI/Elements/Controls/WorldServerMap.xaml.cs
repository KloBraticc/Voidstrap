using System.Collections;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Voidstrap.Core.Search;
using Datacenter = Voidstrap.UI.ViewModels.Settings.BehaviourViewModel.DatacenterItem;

namespace Voidstrap.UI.Elements.Controls;

// Picks a datacenter on a world map. Drag to move it, scroll to zoom, point at a pin for details and click it to choose.
// WorldMapPainter draws the picture, this class decides which part of the world is shown and what the pins look like.
public partial class WorldServerMap : Border
{
    // 1 shows the whole world
    private const float MaxZoom = 48f;

    private const float SearchZoom = 5f;

    private const float WheelStep = 1.3f;

    private const float ButtonStep = 1.6f;

    // How much of the way to the new zoom is covered with every frame
    private const float ZoomGlide = 0.25f;

    private const float PinRadius = 6f;

    private const float RingRadius = 11f;

    private const float BorderLine = 0.9f;

    private const int FastPing = 70;

    private const int MediumPing = 140;

    private const int ShownAddresses = 4;

    public static readonly DependencyProperty DatacentersProperty = DependencyProperty.Register(
        nameof(Datacenters),
        typeof(IEnumerable),
        typeof(WorldServerMap),
        new PropertyMetadata(null, static (map, _) => ((WorldServerMap)map).ReadPins())
    );

    public static readonly DependencyProperty SelectedKeyProperty = DependencyProperty.Register(
        nameof(SelectedKey),
        typeof(string),
        typeof(WorldServerMap),
        new FrameworkPropertyMetadata("", FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, static (map, _) => ((WorldServerMap)map).Refresh())
    );

    private readonly WorldMapPainter _painter = new();

    private WriteableBitmap? _picture;

    private INotifyCollectionChanged? _source;

    private List<Datacenter> _pins = [];

    private Datacenter? _hovered;

    private Vector2 _center = WorldMapPainter.MapSize / 2f;

    private float _zoom = 1f;

    private float _zoomGoal = 1f;

    // The point of the screen that stays where it is while the map zooms
    private Vector2 _zoomPoint;

    // The place on the map that sticks to the mouse while it is dragged
    private Vector2? _held;

    public WorldServerMap()
    {
        InitializeComponent();
        Loaded += (_, _) => ReadPins();
        Unloaded += (_, _) => ReadPins();
    }

    public IEnumerable? Datacenters
    {
        get => (IEnumerable?)GetValue(DatacentersProperty);
        set => SetValue(DatacentersProperty, value);
    }

    public string SelectedKey
    {
        get => (string)GetValue(SelectedKeyProperty);
        set => SetValue(SelectedKeyProperty, value);
    }

    private Datacenter? Selected => _pins.Find(pin => string.Equals(pin.Key, SelectedKey, StringComparison.OrdinalIgnoreCase));

    private Vector2 Middle => new((float)ActualWidth / 2f, (float)ActualHeight / 2f);

    // How large one unit of the map is on the screen
    private float Scale => Math.Min((float)ActualWidth / WorldMapPainter.MapSize.X, (float)ActualHeight / WorldMapPainter.MapSize.Y) * _zoom;

    private static Vector2 Place(Datacenter pin) => WorldMapPainter.Project(pin.Lat, pin.Lon);

    private Vector2 ToScreen(Vector2 place) => (place - _center) * Scale + Middle;

    private Vector2 ToMap(Vector2 point) => (point - Middle) / Scale + _center;

    private Vector2 Pointer()
    {
        Point point = Mouse.GetPosition(this);
        return new Vector2((float)point.X, (float)point.Y);
    }

    // Moves the map until this place on it is at this point of the screen, as far as the edge of the world allows
    private void Show(Vector2 place, Vector2 point)
    {
        if (ActualWidth <= 0.0 || ActualHeight <= 0.0)
            return;
        _center += place - ToMap(point);
        Vector2 margin = Vector2.Min(Middle / Scale, WorldMapPainter.MapSize / 2f);
        _center = Vector2.Clamp(_center, margin, WorldMapPainter.MapSize - margin);
        Hover();
        Refresh();
    }

    private void Zoom(float factor, Vector2 point)
    {
        _zoomGoal = Math.Clamp(_zoomGoal * factor, 1f, MaxZoom);
        _zoomPoint = point;
        CompositionTarget.Rendering -= Glide;
        CompositionTarget.Rendering += Glide;
    }

    private void Glide(object? sender, EventArgs e)
    {
        float step = _zoomGoal / _zoom;
        if (MathF.Abs(step - 1f) < 0.005f)
            CompositionTarget.Rendering -= Glide;
        else
            step = MathF.Pow(step, ZoomGlide);
        Vector2 place = ToMap(_zoomPoint);
        _zoom *= step;
        Show(place, _zoomPoint);
    }

    private void Find(Datacenter? pin)
    {
        if (pin == null)
            return;
        _zoom = _zoomGoal = Math.Max(_zoomGoal, SearchZoom);
        Show(Place(pin), Middle);
    }

    private void Choose(Datacenter? pin)
    {
        if (pin is { IsAllowed: true })
            SelectedKey = pin.Key;
    }

    // Follows the datacenters while the map is open
    private void ReadPins()
    {
        if (_source != null)
            _source.CollectionChanged -= OnDatacentersChanged;
        foreach (Datacenter pin in _pins)
            pin.PropertyChanged -= OnPinChanged;
        _source = IsLoaded ? Datacenters as INotifyCollectionChanged : null;
        _pins = IsLoaded && Datacenters != null ? Datacenters.OfType<Datacenter>().ToList() : [];
        _hovered = null;
        if (_source != null)
            _source.CollectionChanged += OnDatacentersChanged;
        foreach (Datacenter pin in _pins)
            pin.PropertyChanged += OnPinChanged;
        Refresh();
    }

    private void OnDatacentersChanged(object? sender, NotifyCollectionChangedEventArgs e) => ReadPins();

    private void OnPinChanged(object? sender, PropertyChangedEventArgs e) => Refresh();

    // Draws the map again with the next frame, however often it is called before that
    private void Refresh()
    {
        Datacenter? selected = Selected;
        if (selected != null)
            SelectedLabelText.Text = selected.Location + ", " + selected.PingDisplay;
        PlaceBeside(SelectedLabel, selected == _hovered ? null : selected);
        if (_hovered != null)
        {
            HoverTitle.Text = _hovered.Location;
            HoverDetails.Text = Details(_hovered);
        }
        PlaceBeside(HoverCard, _hovered);
        InvalidateVisual();
    }

    private static string Details(Datacenter pin)
    {
        string details = pin.DistanceDisplay.Length > 0 ? pin.PingDisplay + ", " + pin.DistanceDisplay : pin.PingDisplay;
        string[] addresses = pin.ServerIps.Split(", ");
        return details
            + (pin.IsAllowed ? "" : ", " + Strings.Ui_Misc2_Blocked)
            + "\n"
            + string.Join(", ", addresses.Take(ShownAddresses))
            + (addresses.Length > ShownAddresses ? " +" + (addresses.Length - ShownAddresses) : "");
    }

    private void PlaceBeside(Border label, Datacenter? pin)
    {
        Vector2 at = pin == null ? default : ToScreen(Place(pin));
        bool visible = pin != null && at.X >= 0f && at.Y >= 0f && at.X <= ActualWidth && at.Y <= ActualHeight;
        label.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        if (!visible)
            return;
        label.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        Size size = label.DesiredSize;
        double gap = RingRadius + 2.0;
        Canvas.SetLeft(label, at.X + gap + size.Width <= ActualWidth ? at.X + gap : Math.Max(0.0, at.X - gap - size.Width));
        Canvas.SetTop(label, Math.Clamp(at.Y - size.Height / 2.0, 0.0, Math.Max(0.0, ActualHeight - size.Height)));
    }

    protected override void OnRender(DrawingContext drawing)
    {
        base.OnRender(drawing);
        DpiScale dpi = VisualTreeHelper.GetDpi(this);
        int width = (int)Math.Round(ActualWidth * dpi.DpiScaleX);
        int height = (int)Math.Round(ActualHeight * dpi.DpiScaleY);
        if (width <= 0 || height <= 0)
            return;
        float detail = (float)dpi.DpiScaleX;
        _painter.DrawWorld(width, height, _center, Scale * detail, BorderLine * detail, ColorOf(TryFindResource("ControlStrongFillColorDefaultBrush")));
        Datacenter? selected = Selected;
        foreach (Datacenter pin in _pins.OrderBy(pin => pin == selected ? 2 : pin.IsAllowed ? 1 : 0))
            DrawPin(pin, pin == selected, detail);

        if (_picture == null || _picture.PixelWidth != width || _picture.PixelHeight != height)
            _picture = new WriteableBitmap(width, height, 96.0, 96.0, PixelFormats.Pbgra32, null);
        _picture.WritePixels(new Int32Rect(0, 0, width, height), _painter.Pixels, width * 4, 0);
        drawing.DrawImage(_picture, new Rect(RenderSize));
    }

    private void DrawPin(Datacenter pin, bool selected, float detail)
    {
        Vector2 at = ToScreen(Place(pin)) * detail;
        float opacity = pin.IsAllowed ? 1f : 0.45f;
        if (selected)
            _painter.DrawDot(at, RingRadius * detail, ColorOf(SelectedLabel.Background), 1f, (RingRadius - 2f) * detail);
        _painter.DrawDot(at, PinRadius * detail, ColorOf(Background), opacity);
        _painter.DrawDot(at, (PinRadius - 1.5f) * detail, ColorOf(FillOf(pin)), opacity);
    }

    private object? FillOf(Datacenter pin) =>
        !pin.IsAllowed ? BlockedDot.Fill
        : pin.PingMs < 0 ? TryFindResource("TextFillColorSecondaryBrush")
        : pin.PingMs < FastPing ? FastDot.Fill
        : pin.PingMs < MediumPing ? MediumDot.Fill
        : SlowDot.Fill;

    private static Color ColorOf(object? brush) => brush is SolidColorBrush solid ? solid.Color : Colors.Gray;

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        Show(_center, Middle);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (e.OriginalSource != this)
            return;
        Focus();
        e.Handled = true;
        if (PinAt(Pointer()) is { } pin)
            Choose(pin);
        else if (CaptureMouse())
            _held = ToMap(Pointer());
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_held is { } place)
            Show(place, Pointer());
        else
            Hover();
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        Hover();
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        ReleaseMouseCapture();
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        _held = null;
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        // With the whole world in view there is nothing left to zoom out of, so the wheel scrolls the page instead
        if (_zoomGoal <= 1f && e.Delta < 0)
            return;
        Zoom(MathF.Pow(WheelStep, e.Delta / 120f), Pointer());
        e.Handled = true;
    }

    private Datacenter? PinAt(Vector2 point)
    {
        Datacenter? nearest = _pins.MinBy(pin => Vector2.Distance(ToScreen(Place(pin)), point));
        return nearest != null && Vector2.Distance(ToScreen(Place(nearest)), point) <= RingRadius ? nearest : null;
    }

    // Finds the pin under the pointer, which also changes when the map moves below it
    private void Hover()
    {
        Datacenter? pin = _held == null && IsMouseDirectlyOver ? PinAt(Pointer()) : null;
        if (pin == _hovered)
            return;
        _hovered = pin;
        Cursor = pin is { IsAllowed: true } ? Cursors.Hand : null;
        Refresh();
    }

    private Datacenter? Search() =>
        string.IsNullOrWhiteSpace(SearchBox.Text) ? null : SearchFilter.Apply(_pins, SearchBox.Text, static pin => [pin.Location]).FirstOrDefault();

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e) => Find(Search());

    private void SearchBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
            return;
        Choose(Search());
        e.Handled = true;
    }

    private void GoToSelected_Click(object sender, RoutedEventArgs e) => Find(Selected);

    private void ZoomIn_Click(object sender, RoutedEventArgs e) => Zoom(ButtonStep, Middle);

    private void ZoomOut_Click(object sender, RoutedEventArgs e) => Zoom(1f / ButtonStep, Middle);
}
