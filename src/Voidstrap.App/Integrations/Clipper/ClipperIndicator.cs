using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Voidstrap.Integrations.Overlays;

namespace Voidstrap.Integrations.Clipper;

internal sealed class ClipperIndicator : IDisposable
{
    private const int SavedDurationMs = 3000;

    private static readonly RobloxOverlayPlacement[] Edges =
    [
        RobloxOverlayPlacement.TopStrip,
        RobloxOverlayPlacement.BottomStrip,
        RobloxOverlayPlacement.LeftStrip,
        RobloxOverlayPlacement.RightStrip,
    ];

    private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;

    private readonly DispatcherTimer _timer;

    private readonly List<ClipperOverlayWindow> _border = [];

    private readonly Ellipse _dot = new()
    {
        Width = 8,
        Height = 8,
        Margin = new Thickness(0, 0, 7, 0),
        VerticalAlignment = VerticalAlignment.Center,
    };

    private readonly TextBlock _label = Text(0xF2F4F4F6);

    private readonly TextBlock _detail = Text(0xCCE0E0E6);

    private readonly Border _badgePicture;

    private ClipperOverlayWindow? _badge;

    private long _savedUntil;

    private int _refreshPending;

    private bool _disposed;

    public ClipperIndicator()
    {
        _label.FontWeight = FontWeights.SemiBold;
        _detail.Margin = new Thickness(6, 0, 0, 0);
        StackPanel row = new() { Orientation = Orientation.Horizontal, Children = { _dot, _label, _detail } };
        _badgePicture = new Border
        {
            Background = ClipperColors.Create(0xDC18181C),
            BorderBrush = ClipperColors.Create(0x38FFFFFF),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(11, 5, 11, 5),
            Child = row,
        };
        _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += OnTick;
        ClipperService.StateChanged += OnStateChanged;
        ClipperService.ClipSaved += OnClipSaved;
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        ClipperService.StateChanged -= OnStateChanged;
        ClipperService.ClipSaved -= OnClipSaved;
        _timer.Stop();
        _timer.Tick -= OnTick;
        ShowBadge(false);
        ShowBorder(false);
        GC.SuppressFinalize(this);
    }

    private void OnTick(object? sender, EventArgs e) => Refresh();

    private void OnClipSaved(SavedClipInfo clip)
    {
        Interlocked.Exchange(ref _savedUntil, Environment.TickCount64 + SavedDurationMs);
        OnStateChanged();
    }

    private void OnStateChanged()
    {
        if (_dispatcher.HasShutdownStarted || Interlocked.Exchange(ref _refreshPending, 1) != 0)
            return;
        _dispatcher.BeginInvoke(DispatcherPriority.Background, Refresh);
    }

    private void Refresh()
    {
        Interlocked.Exchange(ref _refreshPending, 0);
        if (_disposed)
            return;
        AppSettings settings = App.Settings.Prop;
        ClipperStatus status = ClipperService.Status;
        bool saved = Environment.TickCount64 < Interlocked.Read(ref _savedUntil);
        bool recording = status.Recording != 0;
        bool active = recording || ClipperService.ClipMode && status.Phase == ClipperPhase.Running;
        bool badge = settings.ClipperShowIndicator && (active || saved);
        bool border = settings.ClipperRedBorder && active;
        if (badge)
            Describe(status, recording, saved);
        ShowBadge(badge);
        ShowBorder(border);
        _timer.IsEnabled = badge || border;
    }

    private void Describe(in ClipperStatus status, bool recording, bool saved)
    {
        (_dot.Fill, _label.Text, _detail.Text) =
            saved ? (ClipperColors.Ready, Strings.Ui_Clipper_BadgeSaved, "MP4")
            : recording ? (ClipperColors.Recording, Strings.Ui_Clipper_BadgeRec, SavedClipInfo.FormatTime(status.RecordedMs))
            : (ClipperColors.Buffering, Strings.Ui_Clipper_BadgeClip, $"{status.BufferedMs / 1000}s/{ClipperService.BufferSeconds}s");
    }

    private void ShowBadge(bool visible)
    {
        if (visible && _badge != null)
        {
            _badge.Refresh();
            return;
        }
        if (_badge != null)
        {
            _badge.Content = null;
            _badge.Close();
            _badge = null;
        }
        if (!visible)
            return;
        _badge = new ClipperOverlayWindow(
            "Voidstrap Clipper Badge",
            _badgePicture,
            RobloxOverlayPlacement.TopRight,
            static (area, scaleX, scaleY, width, _) =>
                (area.Left + area.Width - width - (int)Math.Round(16 * scaleX), area.Top + (int)Math.Round(42 * scaleY)),
            6
        );
    }

    private void ShowBorder(bool visible)
    {
        if (visible == (_border.Count != 0))
            return;
        foreach (ClipperOverlayWindow edge in _border)
            edge.Close();
        _border.Clear();
        if (!visible)
            return;
        foreach (RobloxOverlayPlacement edge in Edges)
        {
            Border line = new()
            {
                Background = ClipperColors.Create(0xEEFF2424),
                MinWidth = 3,
                MinHeight = 3,
            };
            _border.Add(new ClipperOverlayWindow("Voidstrap Clipper Border " + edge, line, edge));
        }
    }

    private static TextBlock Text(uint color) =>
        new()
        {
            FontSize = 11.5,
            Foreground = ClipperColors.Create(color),
            VerticalAlignment = VerticalAlignment.Center,
        };
}
