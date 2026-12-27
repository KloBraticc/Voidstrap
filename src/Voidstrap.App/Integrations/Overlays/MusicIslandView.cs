using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using Voidstrap.Enums;
using Voidstrap.Integrations;
using Voidstrap.Models.Persistable;
using Voidstrap.Resources;

namespace Voidstrap.Integrations.Overlays;

internal sealed class MusicIslandView : UserControl
{
    private const double AssemblyGap = 9;
    private const double PillWidth = 372;
    private const double HoverPillWidth = 384;
    private const double HoverHeight = 48;
    private const double ButtonSlotWidth = 50;
    private const double AssemblyWidth = HoverPillWidth + AssemblyGap + ButtonSlotWidth;
    private const double CompactHeight = 44;
    private const double ExpandedRadius = 26;
    private const double CompactCover = 30;
    private const double ExpandedCover = 42;
    private const double MusicButtonSize = 44;
    private const double ControlButtonSize = 30;
    private const double FeedbackBarWidth = 56;

    private static readonly double[] MeterEnvelope = [0.5, 1, 0.7, 0.4, 0.6, 0.35];

    private readonly Grid _fit = new();
    private readonly Grid _assembly = new();
    private readonly Grid _pillHost = new();
    private readonly Grid _pillFrame = new();
    private readonly PathGeometry _pillClip = new();
    private readonly Border _pillBackdrop = new();
    private readonly Border _pillOutline = new();
    private readonly Grid _content = new();
    private readonly StackPanel _layout = new();
    private readonly Grid _mainRow = new();
    private readonly Grid _rightIndicators = new() { HorizontalAlignment = HorizontalAlignment.Right };
    private readonly Grid _feedbackPanel = new();
    private readonly StackPanel _expandedPanel = new();
    private readonly Border _coverFrame = new();
    private readonly Grid _coverGrid = new();
    private readonly TextBlock _coverPlaceholder = new();
    private readonly Image _cover = new();
    private readonly StackPanel _metadata = new() { Orientation = Orientation.Vertical, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _title = new();
    private readonly TextBlock _artist = new();
    private readonly StackPanel _meter = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
    private readonly Rectangle[] _meterBars = new Rectangle[MeterEnvelope.Length];
    private readonly Grid _progressPanel = new();
    private readonly TextBlock _elapsed = new();
    private readonly TextBlock _remaining = new();
    private readonly Slider _progressSlider = new();
    private readonly Grid _controlsPanel = new() { HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Center };
    private readonly StackPanel _transportPanel = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _previousButton = new();
    private readonly Button _toggleButton = new();
    private readonly Button _nextButton = new();
    private readonly StackPanel _volumePanel = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _muteButton = new();
    private readonly Slider _volumeSlider = new();
    private readonly TextBlock _toggleGlyph = new() { Text = "\uE768" };
    private readonly TextBlock _muteGlyph = new();
    private readonly Grid _musicButtonHost = new();
    private readonly Border _musicButtonBackdrop = new();
    private readonly Button _musicButton = new();
    private readonly TextBlock _musicGlyph = new();
    private readonly Grid _titleRow = new();
    private readonly Button _queueButton = new();
    private readonly TextBlock _queueIcon = new() { Text = "\uE8FD", FontFamily = new System.Windows.Media.FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 12 };
    private readonly Border _queuePanel = new();
    private readonly TextBlock _queueHeading = new();
    private readonly StackPanel _queueContent = new();
    private readonly Button _volumeButton = new();
    private readonly TextBlock _volumeGlyph = new();
    private readonly TextBlock _volumePercent = new();
    private readonly FeedbackDisplay _feedback;
    private readonly DispatcherTimer _volumeDebounce = new(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(110) };
    private readonly Style _controlButtonStyle;
    private readonly Style _musicButtonStyle;

    private MusicIslandSettings _settings = new();
    private MusicPlaybackSnapshot? _track;
    private MusicFeedback? _feedbackState;
    private bool _interactive;
    private bool _expanded;
    private bool _musicAvailable;
    private bool _meterPlaying;
    private bool _updatingProgress;
    private bool _updatingVolume;
    private long _shellAnimationVersion;
    private bool _seeking;
    private bool _volumeHeld;
    private bool _envelopeTopAligned = true;
    private string? _coverTitle;
    private bool _constrained;
    private bool _hovered;
    private double _pillWidth = PillWidth;
    private double _hoverWidth = HoverPillWidth;
    private bool _queueOpen;
    private bool _volumeOpen;
    private bool _queueLoading;
    private bool _queueUnavailable;
    private IReadOnlyList<MusicQueueEntry> _queueEntries = Array.Empty<MusicQueueEntry>();
    private CancellationTokenSource? _queueArtworkCancellation;
    private int _queueRenderVersion;
    internal long QueueRenderCount { get; private set; }
    internal long QueueArtworkRequestCount { get; private set; }
    internal long ShellGeometryResetCount { get; private set; }

    public event Action<MusicCommand, double?>? CommandRequested;

    public event Action? OpenMusicRequested;

    public event Action? LayoutRequested;

    public event Action? QueueRequested;

    public event Action? ShellAnimationCompleted;

    public event Action? InputBoundsChanged;

    public bool HasFeedback => _feedbackState != null;

    public bool IsExpanded => _expanded;

    public bool IsQueueOpen => _queueOpen;

    public bool IsVolumeOpen => _volumeOpen;

    public bool IsNotchStyle => _settings.Style == MusicIslandStyle.Notch;

    public double PillCornerRadius =>
        GetCornerRadius(_pillFrame.ActualWidth, _pillFrame.ActualHeight) * (_settings.Scale / 100.0 * 0.95);

    public double MinimumLayoutWidth =>
        (MusicIslandSettings.MinWidth + HoverPillWidth - PillWidth + AssemblyGap + ButtonSlotWidth)
        * (_settings.Scale / 100.0 * 0.95);

    public double DesiredShellHeight => _pillHost.DesiredSize.Height;

    public double DisplayedShellHeight => _pillHost.ActualHeight > 1 ? _pillHost.ActualHeight : (_hovered ? HoverHeight : CompactHeight);

    public double TargetCompactShellHeight => _hovered ? HoverHeight : CompactHeight;

    public MusicIslandView()
    {
        Focusable = false;
        _controlButtonStyle = CreateButtonStyle(ControlButtonSize, ControlButtonSize / 2);
        _musicButtonStyle = CreateButtonStyle(MusicButtonSize, MusicButtonSize / 2);
        _feedback = CreateFeedbackDisplay();

        _pillBackdrop.SetResourceReference(Border.BackgroundProperty, "SolidBackgroundFillColorBaseBrush");
        _pillOutline.SetResourceReference(Border.BorderBrushProperty, "SurfaceStrokeColorDefaultBrush");
        _pillOutline.BorderThickness = new Thickness(1);
        _pillOutline.Margin = new Thickness(0.5);
        _pillOutline.IsHitTestVisible = false;
        _pillFrame.Clip = _pillClip;
        _pillFrame.SizeChanged += (_, _) => UpdateGeometry();
        _pillFrame.Children.Add(_pillBackdrop);
        _pillFrame.Children.Add(_pillOutline);
        _pillFrame.Children.Add(_content);
        _pillHost.Children.Add(_pillFrame);
        _pillHost.Width = PillWidth;
        _pillHost.HorizontalAlignment = HorizontalAlignment.Center;
        _pillHost.VerticalAlignment = VerticalAlignment.Top;
        _fit.Children.Add(_assembly);
        Content = _fit;

        _assembly.Width = AssemblyWidth;
        _assembly.MinHeight = HoverHeight;
        _assembly.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(HoverPillWidth) });
        _assembly.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(AssemblyGap) });
        _assembly.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(ButtonSlotWidth) });
        _assembly.Children.Add(_pillHost);
        BuildMusicButton();
        _assembly.Children.Add(_musicButtonHost);

        _content.Children.Add(_layout);
        _layout.Children.Add(_mainRow);
        BuildCover();
        BuildMetadata();
        BuildMeter();
        _mainRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _mainRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _mainRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _rightIndicators.Children.Add(_meter);
        _rightIndicators.Children.Add(_queueButton);
        _mainRow.Children.Add(_coverFrame);
        _mainRow.Children.Add(_metadata);
        Grid.SetColumn(_metadata, 1);
        _mainRow.Children.Add(_rightIndicators);
        Grid.SetColumn(_rightIndicators, 2);
        _feedbackPanel.Children.Add(_feedback.Root);
        _feedbackPanel.Height = CompactHeight - 10;
        _layout.Children.Add(_feedbackPanel);
        BuildProgress();
        BuildControls();
        _queuePanel.Margin = new Thickness(0, 8, 0, 0);
        _queuePanel.Padding = new Thickness(9, 6, 9, 6);
        _queuePanel.CornerRadius = new CornerRadius(10);
        _queuePanel.SetResourceReference(Border.BackgroundProperty, "SubtleFillColorSecondaryBrush");
        _queuePanel.Child = _queueContent;
        _queuePanel.Visibility = Visibility.Collapsed;
        _queueHeading.Text = Resource("Ui.MusicIsland.UpNext", "Up next");
        _queueHeading.FontSize = 11.5;
        _queueHeading.FontWeight = FontWeights.SemiBold;
        _queueHeading.Margin = new Thickness(0, 8, 0, 2);
        _queueHeading.SetResourceReference(TextBlock.ForegroundProperty, "SystemAccentColorPrimaryBrush");
        _queueHeading.Visibility = Visibility.Collapsed;
        _expandedPanel.Children.Add(_progressPanel);
        _expandedPanel.Children.Add(_queuePanel);
        _expandedPanel.Children.Add(_queueHeading);
        _expandedPanel.Children.Add(_controlsPanel);
        _expandedPanel.Children.Add(_volumePanel);
        _layout.Children.Add(_expandedPanel);

        _volumeDebounce.Tick += OnVolumeDebounceTick;
        Render();
    }

    public void ApplySettings(MusicIslandSettings settings, bool interactive, bool musicAvailable)
    {
        _settings = settings.Copy();
        _settings.Normalize();
        _pillWidth = _settings.Width;
        _hoverWidth = _pillWidth + 12;
        _assembly.Width = _hoverWidth + AssemblyGap + ButtonSlotWidth;
        _interactive = interactive;
        _musicAvailable = musicAvailable;
        IsHitTestVisible = interactive;

        double scale = _settings.Scale / 100.0 * 0.95;
        _fit.LayoutTransform = new ScaleTransform(scale, scale);
        _fit.Margin = new Thickness(0);
        _pillBackdrop.Opacity = _settings.Opacity / 100.0;
        _musicButtonBackdrop.Opacity = _settings.Opacity / 100.0;
        _pillOutline.Visibility = _settings.Border ? Visibility.Visible : Visibility.Collapsed;
        _musicButtonBackdrop.BorderThickness = new Thickness(_settings.Border ? 1 : 0);
        _musicButtonBackdrop.BorderBrush = _settings.Border ? FindBrush("SurfaceStrokeColorDefaultBrush", Brushes.Transparent) : Brushes.Transparent;
        UpdateStepLabels();
        Render();
    }

    public bool SetTrack(MusicPlaybackSnapshot? track)
    {
        MusicPlaybackSnapshot? previous = _track;
        _track = track;
        if (track == null)
        {
            _coverTitle = null;
            _cover.Source = null;
            _meterPlaying = false;
            return false;
        }
        _title.Text = track.Title;
        _artist.Text = track.Artist;
        if (_coverTitle != track.Title)
        {
            _coverTitle = track.Title;
            _cover.Source = null;
        }
        if (track.Cover != null && _cover.Source == null)
        {
            try
            {
                _cover.Source = SpotifyCovers.Decode(track.Cover, 128);
            }
            catch (Exception)
            {
                _cover.Source = null;
            }
        }
        _coverPlaceholder.Visibility = _cover.Source == null ? Visibility.Visible : Visibility.Collapsed;
        SetMeterPlaying(track.Playing);
        UpdateVolumeControl(track);
        bool semanticChanged = previous == null
            || previous.Title != track.Title
            || previous.Artist != track.Artist
            || !ReferenceEquals(previous.Cover, track.Cover)
            || previous.Playing != track.Playing
            || previous.Volume != track.Volume
            || previous.Muted != track.Muted
            || previous.CanControl != track.CanControl
            || previous.CanSeek != track.CanSeek
            || previous.CanGoNext != track.CanGoNext
            || previous.CanGoPrevious != track.CanGoPrevious
            || previous.CanSetVolume != track.CanSetVolume
            || previous.CanToggleMute != track.CanToggleMute;
        if (semanticChanged)
            Render();
        RefreshClock();
        return semanticChanged;
    }

    public void SetExpanded(bool expanded)
    {
        if (_expanded == expanded)
            return;
        _expanded = expanded;
        if (!expanded)
        {
            _queueOpen = false;
            _volumeOpen = false;
            _queueArtworkCancellation?.Cancel();
        }
        Render();
        RefreshClock();
    }

    public void SetEnvelopeTopAligned(bool topAligned)
    {
        _envelopeTopAligned = topAligned;
        VerticalAlignment alignment = topAligned ? VerticalAlignment.Top : VerticalAlignment.Bottom;
        if (_pillHost.VerticalAlignment != alignment)
            _pillHost.VerticalAlignment = alignment;
        UpdateMusicButtonAlignment();
    }

    public void PrepareExpandedLayoutMeasure()
    {
        if (!_expanded)
            return;
        Interlocked.Increment(ref _shellAnimationVersion);
        _pillHost.BeginAnimation(HeightProperty, null);
        _pillHost.Height = double.NaN;
    }

    public void SetMusicAvailable(bool available)
    {
        if (_musicAvailable == available)
            return;
        _musicAvailable = available;
        RenderButtons();
        UpdateAssemblyLayout();
        UpdateGeometry();
    }

    public void SetFeedback(MusicFeedback? feedback)
    {
        _feedbackState = feedback;
        RenderFeedback();
        RenderVisibility();
        UpdateGeometry();
    }

    public void SetConstrained(bool constrained)
    {
        if (_constrained == constrained)
            return;
        _constrained = constrained;
        Render();
    }

    public void RefreshClock()
    {
        if (_track == null)
            return;
        TimeSpan duration = _track.Duration;
        TimeSpan position = _track.PositionNow;
        _elapsed.Text = FormatTime(position);
        TimeSpan remaining = duration > TimeSpan.Zero ? duration - position : TimeSpan.Zero;
        _remaining.Text = duration > TimeSpan.Zero ? "-" + FormatTime(remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero) : string.Empty;
        _progressSlider.ToolTip = _track.CanSeek
            ? Resource("Ui.MusicIsland.Progress", "Playback progress") + " " + FormatTime(position) + " / " + FormatTime(duration)
            : UnavailableText();
        if (!_seeking && !_updatingProgress)
        {
            _updatingProgress = true;
            _progressSlider.Value = duration > TimeSpan.Zero ? Math.Clamp(position.TotalMilliseconds / duration.TotalMilliseconds, 0, 1) : 0;
            _updatingProgress = false;
        }
    }

    public void RefreshFromState() => RefreshClock();

    private void BuildCover()
    {
        _coverFrame.CornerRadius = new CornerRadius(9);
        _coverFrame.ClipToBounds = true;
        _coverFrame.SetResourceReference(Border.BackgroundProperty, "SubtleFillColorSecondaryBrush");
        _coverFrame.Child = _coverGrid;
        _coverPlaceholder.Text = "\uEC4F";
        _coverPlaceholder.FontFamily = new System.Windows.Media.FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");
        _coverPlaceholder.HorizontalAlignment = HorizontalAlignment.Center;
        _coverPlaceholder.VerticalAlignment = VerticalAlignment.Center;
        _coverPlaceholder.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
        _cover.Stretch = Stretch.UniformToFill;
        RenderOptions.SetBitmapScalingMode(_cover, BitmapScalingMode.HighQuality);
        _coverGrid.Children.Add(_coverPlaceholder);
        _coverGrid.Children.Add(_cover);
    }

    private void BuildMetadata()
    {
        _metadata.Margin = new Thickness(10, 0, 0, 0);
        _title.FontWeight = FontWeights.SemiBold;
        _title.TextTrimming = TextTrimming.CharacterEllipsis;
        _title.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
        _artist.Margin = new Thickness(0, 1, 0, 0);
        _artist.TextTrimming = TextTrimming.CharacterEllipsis;
        _artist.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        _titleRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _titleRow.Children.Add(_title);
        _queueButton.Style = _controlButtonStyle;
        _queueButton.Content = _queueIcon;
        _queueIcon.HorizontalAlignment = HorizontalAlignment.Center;
        _queueIcon.VerticalAlignment = VerticalAlignment.Center;
        _queueIcon.IsHitTestVisible = false;
        _queueIcon.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
        _queueButton.Margin = new Thickness(0);
        _queueButton.HorizontalAlignment = HorizontalAlignment.Right;
        _queueButton.VerticalAlignment = VerticalAlignment.Top;
        _queueButton.Click += (_, _) => ToggleQueue();
        _metadata.Children.Add(_titleRow);
        _metadata.Children.Add(_artist);
    }

    private void BuildMeter()
    {
        _meter.Height = 18;
        _meter.Margin = new Thickness(8, 0, 0, 0);
        SolidColorBrush brush = new(Color.FromRgb(0x32, 0xD7, 0x4B));
        brush.Freeze();
        for (int i = 0; i < MeterEnvelope.Length; i++)
        {
            Rectangle bar = new()
            {
                Width = 2,
                Height = 14,
                RadiusX = 1,
                RadiusY = 1,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(i == 0 ? 0 : 1.5, 0, 0, 0),
                Fill = brush,
                RenderTransformOrigin = new Point(0.5, 0.5),
                RenderTransform = new ScaleTransform(1, 1),
            };
            _meter.Children.Add(bar);
            _meterBars[i] = bar;
        }
    }

    private void BuildProgress()
    {
        _progressPanel.Margin = new Thickness(0, 10, 0, 0);
        _progressPanel.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _progressPanel.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _progressPanel.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _elapsed.FontSize = 10.5;
        _elapsed.VerticalAlignment = VerticalAlignment.Center;
        _elapsed.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        _elapsed.Typography.NumeralAlignment = FontNumeralAlignment.Tabular;
        _remaining.FontSize = 10.5;
        _remaining.VerticalAlignment = VerticalAlignment.Center;
        _remaining.HorizontalAlignment = HorizontalAlignment.Right;
        _remaining.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        _remaining.Typography.NumeralAlignment = FontNumeralAlignment.Tabular;
        _progressSlider.Minimum = 0;
        _progressSlider.Maximum = 1;
        _progressSlider.SmallChange = 0.01;
        _progressSlider.LargeChange = 0.1;
        _progressSlider.Margin = new Thickness(8, 0, 8, 0);
        _progressSlider.VerticalAlignment = VerticalAlignment.Center;
        _progressSlider.Focusable = true;
        _progressSlider.PreviewMouseLeftButtonDown += OnProgressMouseDown;
        _progressSlider.PreviewMouseLeftButtonUp += OnProgressMouseUp;
        _progressSlider.ValueChanged += OnProgressValueChanged;
        _progressSlider.AddHandler(Thumb.DragCompletedEvent, new DragCompletedEventHandler(OnProgressDragCompleted));
        _progressPanel.Children.Add(_elapsed);
        _progressPanel.Children.Add(_progressSlider);
        Grid.SetColumn(_progressSlider, 1);
        _progressPanel.Children.Add(_remaining);
        Grid.SetColumn(_remaining, 2);
    }

    private void BuildControls()
    {
        _controlsPanel.Margin = new Thickness(0, 9, 0, 0);
        _controlsPanel.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _controlsPanel.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _controlsPanel.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        ConfigureButton(_previousButton, "\uE892", MusicCommand.Previous, 14);
        ConfigureButton(_nextButton, "\uE893", MusicCommand.Next, 14);
        _toggleButton.Style = _controlButtonStyle;
        _toggleButton.Click += OnCommandClick;
        _toggleButton.Tag = MusicCommand.PlayPause;
        _toggleButton.Content = _toggleGlyph;
        _toggleGlyph.FontFamily = new System.Windows.Media.FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");
        _toggleGlyph.FontSize = 18;
        _toggleGlyph.HorizontalAlignment = HorizontalAlignment.Center;
        _toggleGlyph.VerticalAlignment = VerticalAlignment.Center;
        _toggleGlyph.TextAlignment = TextAlignment.Center;
        _toggleGlyph.IsHitTestVisible = false;
        _toggleGlyph.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
        _muteButton.Style = _controlButtonStyle;
        _muteButton.Click += OnCommandClick;
        _muteButton.Tag = MusicCommand.Mute;
        _muteButton.Content = _muteGlyph;
        _muteGlyph.FontFamily = new System.Windows.Media.FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");
        _muteGlyph.FontSize = 14;
        _muteGlyph.HorizontalAlignment = HorizontalAlignment.Center;
        _muteGlyph.VerticalAlignment = VerticalAlignment.Center;
        _muteGlyph.IsHitTestVisible = false;
        _muteGlyph.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");

        _transportPanel.Children.Add(_previousButton);
        _transportPanel.Children.Add(_toggleButton);
        _transportPanel.Children.Add(_nextButton);
        _controlsPanel.Children.Add(_transportPanel);
        Grid.SetColumn(_transportPanel, 1);
        _volumeButton.Style = _controlButtonStyle;
        _volumeButton.Margin = new Thickness(0);
        _volumeButton.HorizontalAlignment = HorizontalAlignment.Right;
        _volumeButton.Content = _volumeGlyph;
        _volumeGlyph.FontFamily = new System.Windows.Media.FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");
        _volumeGlyph.FontSize = 14;
        _volumeGlyph.HorizontalAlignment = HorizontalAlignment.Center;
        _volumeGlyph.VerticalAlignment = VerticalAlignment.Center;
        _volumeGlyph.IsHitTestVisible = false;
        _volumeGlyph.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
        _volumeButton.Click += (_, _) => ToggleVolume();
        _volumeButton.PreviewMouseWheel += OnVolumeButtonWheel;
        _controlsPanel.Children.Add(_volumeButton);
        Grid.SetColumn(_volumeButton, 2);

        _volumePanel.Margin = new Thickness(0, 8, 0, 0);
        _volumePanel.HorizontalAlignment = HorizontalAlignment.Center;
        _volumeSlider.Width = 170;
        _volumeSlider.Minimum = 0;
        _volumeSlider.Maximum = 1;
        _volumeSlider.SmallChange = 0.05;
        _volumeSlider.LargeChange = 0.1;
        _volumeSlider.Margin = new Thickness(4, 0, 0, 0);
        _volumeSlider.VerticalAlignment = VerticalAlignment.Center;
        _volumeSlider.Focusable = true;
        _volumeSlider.ValueChanged += OnVolumeValueChanged;
        _volumeSlider.PreviewMouseLeftButtonDown += OnVolumeMouseDown;
        _volumeSlider.PreviewMouseLeftButtonUp += OnVolumeMouseUp;
        _volumeSlider.AddHandler(Thumb.DragCompletedEvent, new DragCompletedEventHandler(OnVolumeDragCompleted));
        _volumePanel.Children.Add(_muteButton);
        _volumePanel.Children.Add(_volumeSlider);
        _volumePercent.FontSize = 11;
        _volumePercent.Width = 34;
        _volumePercent.Margin = new Thickness(6, 0, 0, 0);
        _volumePercent.VerticalAlignment = VerticalAlignment.Center;
        _volumePercent.TextAlignment = TextAlignment.Right;
        _volumePercent.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        _volumePanel.Children.Add(_volumePercent);
        _volumePanel.Visibility = Visibility.Collapsed;
    }

    private void BuildMusicButton()
    {
        _musicButtonHost.Width = MusicButtonSize;
        _musicButtonHost.Height = MusicButtonSize;
        _musicButtonHost.VerticalAlignment = VerticalAlignment.Center;
        _musicButtonHost.HorizontalAlignment = HorizontalAlignment.Center;
        _musicButtonHost.Margin = new Thickness(0);
        _musicButtonBackdrop.CornerRadius = new CornerRadius(MusicButtonSize / 2);
        _musicButtonBackdrop.SetResourceReference(Border.BackgroundProperty, "SolidBackgroundFillColorBaseBrush");
        _musicButton.Style = _musicButtonStyle;
        _musicButton.Click += (_, _) => OpenMusicRequested?.Invoke();
        _musicButton.Content = _musicGlyph;
        _musicGlyph.Text = "\uE8D6";
        _musicGlyph.FontFamily = new System.Windows.Media.FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");
        _musicGlyph.FontSize = 15;
        _musicGlyph.HorizontalAlignment = HorizontalAlignment.Center;
        _musicGlyph.VerticalAlignment = VerticalAlignment.Center;
        _musicGlyph.IsHitTestVisible = false;
        _musicGlyph.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
        _musicButtonHost.Children.Add(_musicButtonBackdrop);
        _musicButtonHost.Children.Add(_musicButton);
        _musicButtonHost.SizeChanged += (_, _) => InputBoundsChanged?.Invoke();
    }

    private void ConfigureButton(Button button, string glyph, MusicCommand command, double fontSize)
    {
        button.Style = _controlButtonStyle;
        button.Content = CreateGlyph(glyph, fontSize);
        button.Tag = command;
        button.Click += OnCommandClick;
    }

    private void UpdateStepLabels()
    {
        AutomationProperties.SetName(_volumeSlider, Resource("Ui.MusicIsland.Volume", "Volume"));
        AutomationProperties.SetName(_progressSlider, Resource("Ui.MusicIsland.Progress", "Playback progress"));
        AutomationProperties.SetName(_previousButton, Resource("SessionKeybindings.PreviousTrack", "Previous track"));
        AutomationProperties.SetName(_nextButton, Resource("SessionKeybindings.NextTrack", "Next track"));
        AutomationProperties.SetName(_muteButton, Resource("Ui.MusicIsland.Mute", "Mute"));
        AutomationProperties.SetName(_musicButton, Resource("Ui.MusicIsland.OpenMusic", "Open music"));
        AutomationProperties.SetName(_volumeButton, Resource("Ui.MusicIsland.Volume", "Volume"));
        AutomationProperties.SetName(_queueButton, Resource("Ui.MusicIsland.UpNext", "Up next"));
        ToolTipService.SetShowOnDisabled(_previousButton, true);
        ToolTipService.SetShowOnDisabled(_nextButton, true);
        ToolTipService.SetShowOnDisabled(_toggleButton, true);
        ToolTipService.SetShowOnDisabled(_muteButton, true);
        ToolTipService.SetShowOnDisabled(_volumeSlider, true);
        ToolTipService.SetShowOnDisabled(_progressSlider, true);
        ToolTipService.SetShowOnDisabled(_musicButton, true);
        ToolTipService.SetShowOnDisabled(_volumeButton, true);
    }

    private void Render()
    {
        bool expanded = _expanded;
        bool showFeedback = _feedbackState != null && !expanded;
        _mainRow.Visibility = showFeedback ? Visibility.Collapsed : Visibility.Visible;
        _feedbackPanel.Visibility = showFeedback ? Visibility.Visible : Visibility.Collapsed;
        _expandedPanel.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
        _expandedPanel.IsHitTestVisible = expanded;
        _pillHost.VerticalAlignment = _envelopeTopAligned ? VerticalAlignment.Top : VerticalAlignment.Bottom;
        _metadata.HorizontalAlignment = expanded ? HorizontalAlignment.Stretch : HorizontalAlignment.Center;
        _title.TextAlignment = expanded ? TextAlignment.Left : TextAlignment.Center;
        _artist.TextAlignment = expanded ? TextAlignment.Left : TextAlignment.Center;
        _title.HorizontalAlignment = expanded ? HorizontalAlignment.Left : HorizontalAlignment.Center;
        _artist.HorizontalAlignment = expanded ? HorizontalAlignment.Left : HorizontalAlignment.Center;
        _title.FontSize = expanded ? 15.5 : 13;
        _artist.FontSize = expanded ? 12.5 : 11.5;
        _title.MaxWidth = expanded ? 190 : 190;
        _artist.MaxWidth = expanded ? 220 : 190;
        _titleRow.Visibility = showFeedback ? Visibility.Collapsed : Visibility.Visible;
        _metadata.Margin = expanded ? new Thickness(11, 0, 8, 0) : new Thickness(9, 0, 6, 0);
        _title.Margin = new Thickness(0);
        _artist.Margin = new Thickness(0, 1, 0, 0);
        _coverFrame.Width = expanded ? ExpandedCover : CompactCover;
        _coverFrame.Height = expanded ? ExpandedCover : CompactCover;
        _coverFrame.CornerRadius = new CornerRadius(expanded ? 12 : 9);
        _coverFrame.Clip = new RectangleGeometry(new Rect(0, 0, expanded ? ExpandedCover : CompactCover, expanded ? ExpandedCover : CompactCover), expanded ? 12 : 9, expanded ? 12 : 9);
        _coverPlaceholder.FontSize = expanded ? 20 : 14;
        _content.Margin = expanded ? new Thickness(14, 12, 14, 12) : new Thickness(7, 5, 9, 5);
        _content.Width = expanded ? double.NaN : _pillWidth - 16;
        _content.Height = expanded ? double.NaN : CompactHeight - 10;
        _content.HorizontalAlignment = expanded ? HorizontalAlignment.Stretch : HorizontalAlignment.Center;
        _content.VerticalAlignment = expanded ? VerticalAlignment.Stretch : VerticalAlignment.Center;
        _content.MinWidth = 0;
        _content.MinHeight = expanded ? 0 : CompactHeight - 10;
        _mainRow.MinHeight = expanded ? ExpandedCover + 9 : 0;
        _meter.Margin = expanded ? new Thickness(8, 0, 0, 0) : new Thickness(7, 0, 0, 0);
        _meter.VerticalAlignment = expanded ? VerticalAlignment.Bottom : VerticalAlignment.Center;
        _queueButton.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
        _queueButton.VerticalAlignment = expanded ? VerticalAlignment.Top : VerticalAlignment.Center;
        _queuePanel.Visibility = expanded && _queueOpen ? Visibility.Visible : Visibility.Collapsed;
        _queueHeading.Visibility = expanded && _queueOpen ? Visibility.Visible : Visibility.Collapsed;
        _controlsPanel.Margin = new Thickness(0, _queueOpen ? 0 : 9, 0, 0);
        _volumePanel.Visibility = expanded && _volumeOpen && _settings.ShowVolume ? Visibility.Visible : Visibility.Collapsed;
        _volumeButton.Visibility = _settings.ShowVolume ? Visibility.Visible : Visibility.Collapsed;
        _queueIcon.SetResourceReference(TextBlock.ForegroundProperty, _queueOpen ? "SystemAccentColorPrimaryBrush" : "TextFillColorPrimaryBrush");
        _elapsed.Visibility = Visibility.Collapsed;
        _remaining.Visibility = Visibility.Collapsed;
        RenderTrackVisibility();
        RenderButtons();
        RenderFeedback();
        RenderTimeLayout();
        ApplyShellGeometry(false);
        UpdateAssemblyLayout();
        UpdateGeometry();
        _layout.InvalidateMeasure();
        _content.InvalidateMeasure();
        _pillFrame.InvalidateMeasure();
        InvalidateMeasure();
    }

    private void ApplyShellGeometry(bool animate)
    {
        ShellGeometryResetCount++;
        Interlocked.Increment(ref _shellAnimationVersion);
        _pillHost.BeginAnimation(WidthProperty, null);
        _pillHost.BeginAnimation(HeightProperty, null);
        double targetWidth = _expanded || _hovered ? _hoverWidth : _pillWidth;
        if (_expanded)
        {
            _pillHost.Width = targetWidth;
            _pillHost.Height = double.NaN;
            return;
        }
        double targetHeight = _hovered ? HoverHeight : CompactHeight;
        _pillHost.Width = targetWidth;
        _pillHost.Height = targetHeight;
        if (!animate || !IsVisible || !SystemParameters.ClientAreaAnimation)
            return;
        DoubleAnimation width = new(_pillHost.ActualWidth, targetWidth, TimeSpan.FromMilliseconds(190))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        };
        DoubleAnimation height = new(_pillHost.ActualHeight, targetHeight, TimeSpan.FromMilliseconds(190))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        };
        _pillHost.BeginAnimation(WidthProperty, width, HandoffBehavior.SnapshotAndReplace);
        _pillHost.BeginAnimation(HeightProperty, height, HandoffBehavior.SnapshotAndReplace);
    }

    public void SetHovered(bool hovered)
    {
        if (_hovered == hovered)
            return;
        _hovered = hovered;
        if (!_expanded)
            ApplyShellGeometry(true);
    }

    public void AnimateShellHeight(double from, double target, bool animate)
    {
        long version = Interlocked.Increment(ref _shellAnimationVersion);
        _pillHost.BeginAnimation(HeightProperty, null);
        _pillHost.Height = target;
        if (!animate || !IsVisible || !SystemParameters.ClientAreaAnimation)
        {
            ShellAnimationCompleted?.Invoke();
            return;
        }
        DoubleAnimation animation = new(from, target, TimeSpan.FromMilliseconds(220))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            FillBehavior = FillBehavior.HoldEnd,
        };
        animation.Completed += (_, _) =>
        {
            if (version != Interlocked.Read(ref _shellAnimationVersion))
                return;
            _pillHost.BeginAnimation(HeightProperty, null);
            _pillHost.Height = target;
            ShellAnimationCompleted?.Invoke();
        };
        _pillHost.BeginAnimation(HeightProperty, animation, HandoffBehavior.SnapshotAndReplace);
    }

    private void RenderTrackVisibility()
    {
        bool showFeedback = _feedbackState != null && !_expanded;
        _artist.Visibility = _settings.ShowArtist && !_constrained && !string.IsNullOrWhiteSpace(_artist.Text) ? Visibility.Visible : Visibility.Collapsed;
        _coverFrame.Visibility = _settings.ShowArtwork && !_constrained ? Visibility.Visible : Visibility.Collapsed;
        _meter.Visibility = _settings.ShowMeter && !_constrained && (!showFeedback) ? Visibility.Visible : Visibility.Collapsed;
    }

    private void RenderButtons()
    {
        MusicPlaybackSnapshot? track = _track;
        bool canPrevious = track?.CanGoPrevious == true;
        bool canNext = track?.CanGoNext == true;
        bool canControl = track?.CanControl == true;
        bool canSeek = track?.CanSeek == true;
        bool canVolume = track?.CanSetVolume == true;
        bool canMute = track?.CanToggleMute == true;
        bool interactive = _interactive && _expanded;
        int percent = (int)Math.Round((track?.Volume ?? 0) * 100);

        ApplyButtonState(_previousButton, interactive && canPrevious, Resource("SessionKeybindings.PreviousTrack", "Previous track"), canPrevious);
        ApplyButtonState(_nextButton, interactive && canNext, Resource("SessionKeybindings.NextTrack", "Next track"), canNext);
        ApplyButtonState(_toggleButton, interactive && canControl, track?.Playing == true ? Resource("Ui.MusicIsland.Pause", "Pause") : Resource("Ui.MusicIsland.Play", "Play"), canControl);
        string muteText = track?.Muted == true
            ? Resource("Ui.MusicIsland.Unmute", "Unmute")
            : Resource("Ui.MusicIsland.Mute", "Mute") + " " + percent.ToString(CultureInfo.CurrentUICulture) + "%";
        ApplyButtonState(_muteButton, interactive && canMute, muteText, canMute);
        _toggleGlyph.Text = track?.Playing == true ? "\uE769" : "\uE768";
        _muteGlyph.Text = track?.Muted == true ? "\uE74F" : "\uE767";
        _volumeGlyph.Text = track?.Muted == true ? "\uE74F" : "\uE767";
        _volumePercent.Text = percent.ToString(CultureInfo.CurrentUICulture) + "%";
        string volumeText = Resource("Ui.MusicIsland.Volume", "Volume") + " " + percent.ToString(CultureInfo.CurrentUICulture) + "%" + (track?.Muted == true ? " (" + Resource("Ui.MusicIsland.Muted", "Muted") + ")" : string.Empty);
        ApplyButtonState(_volumeButton, interactive && canVolume, volumeText, canVolume);
        _queueButton.IsEnabled = interactive;
        _queueButton.ToolTip = Resource("Ui.MusicIsland.UpNext", "Up next");
        _progressSlider.IsEnabled = _interactive && _expanded && _settings.ShowProgress && canSeek;
        _volumeSlider.IsEnabled = _interactive && _expanded && canVolume;
        _volumeSlider.ToolTip = canVolume ? volumeText : UnavailableText();
        bool showMusic = _interactive && _settings.ShowMusicButton && _musicAvailable;
        _musicButton.IsEnabled = showMusic;
        _musicButton.ToolTip = _musicAvailable ? Resource("Ui.MusicIsland.OpenMusic", "Open music") : UnavailableText();
    }

    private void ApplyButtonState(Button button, bool enabled, string tip, bool capable)
    {
        button.IsEnabled = enabled;
        button.ToolTip = !capable ? UnavailableText() : tip;
    }

    private void RenderTimeLayout()
    {
        MusicIslandTimeDisplay display = _settings.TimeDisplay;
        bool elapsed = display is MusicIslandTimeDisplay.Elapsed or MusicIslandTimeDisplay.Both;
        bool remaining = display is MusicIslandTimeDisplay.Remaining or MusicIslandTimeDisplay.Both;
        _elapsed.Visibility = elapsed ? Visibility.Visible : Visibility.Collapsed;
        _remaining.Visibility = remaining ? Visibility.Visible : Visibility.Collapsed;
        _progressPanel.ColumnDefinitions[0].Width = elapsed ? GridLength.Auto : new GridLength(0);
        _progressPanel.ColumnDefinitions[2].Width = remaining ? GridLength.Auto : new GridLength(0);
        _progressPanel.Visibility = _settings.ShowProgress || elapsed || remaining ? Visibility.Visible : Visibility.Collapsed;
        _progressSlider.Visibility = _settings.ShowProgress ? Visibility.Visible : Visibility.Collapsed;
        _progressSlider.Margin = new Thickness(elapsed ? 8 : 0, 0, remaining ? 8 : 0, 0);
    }

    private void RenderFeedback()
    {
        if (_feedbackState != null && !_expanded)
            ApplyFeedback(_feedbackState, _track);
    }

    private void RenderVisibility()
    {
        bool showFeedback = _feedbackState != null && !_expanded;
        _mainRow.Visibility = showFeedback ? Visibility.Collapsed : Visibility.Visible;
        _feedbackPanel.Visibility = showFeedback ? Visibility.Visible : Visibility.Collapsed;
        _meter.Visibility = _settings.ShowMeter && !_expanded && !_constrained && _feedbackState == null ? Visibility.Visible : Visibility.Collapsed;
    }

    public void ReloadQueue()
    {
        if (!_queueOpen)
            return;
        _queueLoading = true;
        _queueUnavailable = false;
        _queueEntries = Array.Empty<MusicQueueEntry>();
        RenderQueue();
        QueueRequested?.Invoke();
    }

    public void SetQueue(IReadOnlyList<MusicQueueEntry>? entries)
    {
        if (!_queueOpen)
            return;
        _queueLoading = false;
        _queueUnavailable = entries == null;
        _queueEntries = entries ?? Array.Empty<MusicQueueEntry>();
        RenderQueue();
        LayoutRequested?.Invoke();
    }

    public void CloseVolume()
    {
        if (!_volumeOpen)
            return;
        _volumeOpen = false;
        _volumePanel.Visibility = Visibility.Collapsed;
        _volumePanel.InvalidateMeasure();
        _expandedPanel.InvalidateMeasure();
        _content.InvalidateMeasure();
        InvalidateMeasure();
        LayoutRequested?.Invoke();
    }

    public bool IsVolumeTarget(DependencyObject? source)
    {
        while (source != null)
        {
            if (ReferenceEquals(source, _volumePanel) || ReferenceEquals(source, _volumeButton))
                return true;
            source = source is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(source) : LogicalTreeHelper.GetParent(source);
        }
        return false;
    }

    public bool IsPillSurfaceTarget(DependencyObject? source)
    {
        while (source != null)
        {
            if (ReferenceEquals(source, _pillHost))
                return true;
            source = source is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(source) : LogicalTreeHelper.GetParent(source);
        }
        return false;
    }

    public Rect[] GetVisibleInputBounds()
    {
        List<Rect> bounds = [];
        try
        {
            if (_pillHost.ActualWidth > 0.5 && _pillHost.ActualHeight > 0.5 && _pillHost.IsVisible)
                bounds.Add(_pillHost.TransformToAncestor(this).TransformBounds(new Rect(0, 0, _pillHost.ActualWidth, _pillHost.ActualHeight)));
            if (_musicButtonHost.IsVisible && _musicButtonHost.ActualWidth > 0.5 && _musicButtonHost.ActualHeight > 0.5)
                bounds.Add(_musicButtonHost.TransformToAncestor(this).TransformBounds(new Rect(0, 0, _musicButtonHost.ActualWidth, _musicButtonHost.ActualHeight)));
        }
        catch (InvalidOperationException) { }
        return bounds.ToArray();
    }

    private void ToggleQueue()
    {
        if (!_interactive || !_expanded)
            return;
        _queueOpen = !_queueOpen;
        _queueLoading = _queueOpen;
        _queueUnavailable = false;
        _queueEntries = Array.Empty<MusicQueueEntry>();
        _queuePanel.Visibility = _queueOpen ? Visibility.Visible : Visibility.Collapsed;
        RenderQueue();
        _queuePanel.InvalidateMeasure();
        _expandedPanel.InvalidateMeasure();
        _content.InvalidateMeasure();
        InvalidateMeasure();
        LayoutRequested?.Invoke();
        if (_queueOpen)
            QueueRequested?.Invoke();
    }

    private void ToggleVolume()
    {
        if (!_interactive || !_expanded || !_settings.ShowVolume)
            return;
        _volumeOpen = !_volumeOpen;
        _volumePanel.Visibility = _volumeOpen ? Visibility.Visible : Visibility.Collapsed;
        _volumePanel.InvalidateMeasure();
        _expandedPanel.InvalidateMeasure();
        _content.InvalidateMeasure();
        InvalidateMeasure();
        LayoutRequested?.Invoke();
    }

    private void OnVolumeButtonWheel(object sender, MouseWheelEventArgs e)
    {
        if (!_interactive || !_expanded || !_settings.ShowVolume || _track?.CanSetVolume != true)
            return;
        e.Handled = true;
        if (!_volumeOpen)
            ToggleVolume();
        CommandRequested?.Invoke(e.Delta > 0 ? MusicCommand.VolumeUp : MusicCommand.VolumeDown, null);
    }

    private void RenderQueue()
    {
        QueueRenderCount++;
        _queueContent.Children.Clear();
        _queueArtworkCancellation?.Cancel();
        _queueArtworkCancellation?.Dispose();
        _queueArtworkCancellation = null;
        if (!_queueOpen)
            return;
        _queueArtworkCancellation = new CancellationTokenSource();
        CancellationToken cancellation = _queueArtworkCancellation.Token;
        int version = ++_queueRenderVersion;
        if (_queueLoading)
        {
            AddQueueMessage(Resource("Ui.MusicIsland.QueueLoading", "Loading up next..."), true);
            return;
        }
        if (_queueUnavailable)
        {
            AddQueueMessage(Resource("Ui.MusicIsland.QueueUnavailable", "Up next is unavailable for this player."), true);
            return;
        }
        if (_queueEntries.Count == 0)
        {
            AddQueueMessage(Resource("Ui.MusicIsland.QueueEmpty", "Nothing else is queued."), true);
            return;
        }
        foreach (MusicQueueEntry entry in _queueEntries.Take(5))
        {
            Grid row = new() { Margin = new Thickness(0, 3, 0, 3) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Border frame = new() { Width = 28, Height = 28, CornerRadius = new CornerRadius(7), Background = FindBrush("SubtleFillColorSecondaryBrush", Brushes.Transparent), ClipToBounds = true, Margin = new Thickness(0, 0, 9, 0) };
            Grid artGrid = new()
            {
                Clip = new RectangleGeometry(new Rect(0, 0, 28, 28), 7, 7),
            };
            TextBlock placeholder = CreateGlyph("\uEC4F", 12);
            placeholder.Width = 28;
            placeholder.Height = 28;
            Image image = new() { Width = 28, Height = 28, Stretch = Stretch.UniformToFill };
            RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
            artGrid.Children.Add(placeholder);
            artGrid.Children.Add(image);
            frame.Child = artGrid;
            row.Children.Add(frame);
            StackPanel text = new() { Orientation = Orientation.Vertical, VerticalAlignment = VerticalAlignment.Center };
            TextBlock title = new()
            {
                Text = entry.Title,
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = 300,
            };
            title.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
            TextBlock artist = new()
            {
                Text = entry.Artist,
                FontSize = 10.5,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = 300,
            };
            artist.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
            text.Children.Add(title);
            if (!string.IsNullOrWhiteSpace(entry.Artist))
                text.Children.Add(artist);
            row.Children.Add(text);
            Grid.SetColumn(text, 1);
            _queueContent.Children.Add(row);
            if (!string.IsNullOrWhiteSpace(entry.Artwork))
            {
                QueueArtworkRequestCount++;
                _ = LoadQueueArtworkAsync(image, placeholder, entry.Artwork, version, cancellation);
            }
        }
    }

    private async Task LoadQueueArtworkAsync(Image image, TextBlock placeholder, string url, int version, CancellationToken cancellation)
    {
        try
        {
            byte[]? bytes = await SpotifyCovers.ReadAsync(url).ConfigureAwait(false);
            cancellation.ThrowIfCancellationRequested();
            if (bytes == null)
                return;
            BitmapSource? bitmap = SpotifyCovers.Decode(bytes, 64);
            if (bitmap == null)
                return;
            await Dispatcher.InvokeAsync(() =>
            {
                if (cancellation.IsCancellationRequested || version != _queueRenderVersion || !_queueOpen)
                    return;
                image.Source = bitmap;
                placeholder.Visibility = Visibility.Collapsed;
            });
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            App.Logger.WriteLine("MusicIslandView", "Queue artwork could not be loaded: " + ex.GetType().Name);
        }
    }

    private void AddQueueMessage(string text, bool secondary)
    {
        TextBlock message = new()
        {
            Text = text,
            FontSize = 11.5,
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = 300,
        };
        message.SetResourceReference(TextBlock.ForegroundProperty, secondary ? "TextFillColorSecondaryBrush" : "TextFillColorPrimaryBrush");
        _queueContent.Children.Add(message);
    }

    private void UpdateAssemblyLayout()
    {
        bool showButton = _expanded && _interactive && _settings.ShowMusicButton;
        _musicButtonHost.Visibility = showButton ? Visibility.Visible : Visibility.Collapsed;
        _musicButtonHost.IsHitTestVisible = showButton;
        _assembly.ColumnDefinitions[1].Width = new GridLength(AssemblyGap);
        bool left = _settings.ButtonSide == MusicIslandButtonSide.Left;
        _assembly.ColumnDefinitions[0].Width = new GridLength(left ? ButtonSlotWidth : _hoverWidth);
        _assembly.ColumnDefinitions[2].Width = new GridLength(left ? _hoverWidth : ButtonSlotWidth);
        Grid.SetColumn(_musicButtonHost, left ? 0 : 2);
        Grid.SetColumn(_pillHost, left ? 2 : 0);
        UpdateMusicButtonAlignment();
        InputBoundsChanged?.Invoke();
    }

    private void UpdateMusicButtonAlignment()
    {
        double offset = Math.Max(0, (_pillHost.ActualHeight - MusicButtonSize) / 2);
        if (_envelopeTopAligned)
        {
            _musicButtonHost.VerticalAlignment = VerticalAlignment.Top;
            _musicButtonHost.Margin = new Thickness(0, offset, 0, 0);
        }
        else
        {
            _musicButtonHost.VerticalAlignment = VerticalAlignment.Bottom;
            _musicButtonHost.Margin = new Thickness(0, 0, 0, offset);
        }
    }

    private void UpdateGeometry()
    {
        double width = _pillFrame.ActualWidth;
        double height = _pillFrame.ActualHeight;
        if (width <= 0 || height <= 0)
            return;
        bool notch = _settings.Style == MusicIslandStyle.Notch;
        double radius = GetCornerRadius(width, height);
        double topLeft = notch ? 0 : radius;
        double topRight = notch ? 0 : radius;
        double bottomRight = radius;
        double bottomLeft = notch ? radius : radius;
        _pillClip.Figures.Clear();
        _pillClip.Figures.Add(CreateCornerFigure(width, height, topLeft, topRight, bottomRight, bottomLeft));
        CornerRadius pillRadius = new(topLeft, topRight, bottomRight, bottomLeft);
        _pillBackdrop.CornerRadius = pillRadius;
        _pillOutline.CornerRadius = pillRadius;
        UpdateMusicButtonAlignment();
        InputBoundsChanged?.Invoke();
    }

    private double GetCornerRadius(double width, double height)
    {
        double maximum = Math.Max(0, Math.Min(width, height) / 2);
        double requested = _settings.Style == MusicIslandStyle.Notch
            ? (_expanded ? 12 : 9)
            : (_expanded ? ExpandedRadius : height / 2);
        return Math.Min(requested, maximum);
    }

    private static PathFigure CreateCornerFigure(double width, double height, double topLeft, double topRight, double bottomRight, double bottomLeft)
    {
        PathFigure figure = new() { StartPoint = new Point(topLeft, 0), IsClosed = true, IsFilled = true };
        figure.Segments.Add(new LineSegment(new Point(width - topRight, 0), true));
        if (topRight > 0)
            figure.Segments.Add(new ArcSegment(new Point(width, topRight), new Size(topRight, topRight), 0, false, SweepDirection.Clockwise, true));
        figure.Segments.Add(new LineSegment(new Point(width, height - bottomRight), true));
        if (bottomRight > 0)
            figure.Segments.Add(new ArcSegment(new Point(width - bottomRight, height), new Size(bottomRight, bottomRight), 0, false, SweepDirection.Clockwise, true));
        figure.Segments.Add(new LineSegment(new Point(bottomLeft, height), true));
        if (bottomLeft > 0)
            figure.Segments.Add(new ArcSegment(new Point(0, height - bottomLeft), new Size(bottomLeft, bottomLeft), 0, false, SweepDirection.Clockwise, true));
        figure.Segments.Add(new LineSegment(new Point(0, topLeft), true));
        if (topLeft > 0)
            figure.Segments.Add(new ArcSegment(new Point(topLeft, 0), new Size(topLeft, topLeft), 0, false, SweepDirection.Clockwise, true));
        return figure;
    }

    private void ApplyFeedback(MusicFeedback feedback, MusicPlaybackSnapshot? track)
    {
        bool failed = feedback.Status is MusicCommandStatus.Unavailable or MusicCommandStatus.Failed;
        bool volumeCommand = feedback.Command is MusicCommand.VolumeUp or MusicCommand.VolumeDown or MusicCommand.SetVolume or MusicCommand.Mute;
        double level = feedback.Level ?? track?.Volume ?? 1;
        bool muted = feedback.Muted ?? track?.Muted ?? false;
        bool showBar = volumeCommand && !failed;
        string icon;
        string label;
        string detail = string.Empty;

        if (failed)
        {
            icon = "\uE711";
            label = UnavailableText();
            showBar = false;
        }
        else
        {
            switch (feedback.Command)
            {
                case MusicCommand.Previous:
                    icon = "\uE892";
                    label = feedback.Status == MusicCommandStatus.Pending
                        ? Resource("Ui.MusicIsland.FeedbackPreviousPending", "Going to the previous track")
                        : Resource("Ui.MusicIsland.FeedbackPrevious", "Previous track");
                    break;
                case MusicCommand.Next:
                    icon = "\uE893";
                    label = feedback.Status == MusicCommandStatus.Pending
                        ? Resource("Ui.MusicIsland.FeedbackNextPending", "Going to the next track")
                        : Resource("Ui.MusicIsland.FeedbackNext", "Next track");
                    break;
                case MusicCommand.PlayPause:
                    bool playing = track?.Playing == true;
                    icon = playing ? "\uE769" : "\uE768";
                    label = playing ? Resource("Ui.MusicIsland.FeedbackPlay", "Playing") : Resource("Ui.MusicIsland.FeedbackPause", "Paused");
                    break;
                case MusicCommand.SeekBackward:
                    icon = "\uE892";
                    label = string.Format(CultureInfo.CurrentUICulture, Resource("Ui.MusicIsland.FeedbackSeekBack", "Seeked back {0} seconds"), _settings.SeekStep);
                    detail = feedback.Position is TimeSpan backPosition ? FormatTime(backPosition) : string.Empty;
                    break;
                case MusicCommand.SeekForward:
                    icon = "\uE893";
                    label = string.Format(CultureInfo.CurrentUICulture, Resource("Ui.MusicIsland.FeedbackSeekForward", "Seeked forward {0} seconds"), _settings.SeekStep);
                    detail = feedback.Position is TimeSpan forwardPosition ? FormatTime(forwardPosition) : string.Empty;
                    break;
                case MusicCommand.Mute:
                    icon = muted ? "\uE74F" : "\uE767";
                    label = muted
                        ? Resource("Ui.MusicIsland.Muted", "Muted")
                        : string.Format(CultureInfo.CurrentUICulture, Resource("Ui.MusicIsland.FeedbackVolume", "Volume {0}%"), (int)Math.Round(level * 100));
                    break;
                default:
                    icon = muted || level <= 0.001 ? "\uE74F" : "\uE767";
                    label = feedback.AtLimit
                        ? Resource("Ui.MusicIsland.FeedbackAtLimit", "Volume is at its limit")
                        : string.Format(CultureInfo.CurrentUICulture, Resource("Ui.MusicIsland.FeedbackVolume", "Volume {0}%"), (int)Math.Round(level * 100));
                    detail = feedback.AtLimit ? ((int)Math.Round(level * 100)).ToString(CultureInfo.CurrentUICulture) + "%" : string.Empty;
                    break;
            }
        }

        _feedback.Icon.Text = icon;
        _feedback.Label.Text = label;
        _feedback.Detail.Text = detail;
        _feedback.Detail.Visibility = detail.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        _feedback.BarHost.Visibility = showBar ? Visibility.Visible : Visibility.Collapsed;
        if (showBar)
            _feedback.BarFill.Width = Math.Max(1, FeedbackBarWidth * Math.Clamp(level, 0, 1));
        string announcement = detail.Length > 0 ? label + " " + detail : label;
        _feedback.Label.SetValue(AutomationProperties.NameProperty, announcement);
        AutomationProperties.SetLiveSetting(_feedback.Label, AutomationLiveSetting.Polite);
    }

    private FeedbackDisplay CreateFeedbackDisplay()
    {
        FeedbackDisplay display = new();
        display.Root = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        display.Icon = CreateGlyph("\uE767", 14);
        display.Icon.Width = 18;
        display.Label.FontSize = 14;
        display.Label.FontWeight = FontWeights.SemiBold;
        display.Label.VerticalAlignment = VerticalAlignment.Center;
        display.Label.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
        display.Detail.FontSize = 12.5;
        display.Detail.Margin = new Thickness(6, 0, 0, 0);
        display.Detail.VerticalAlignment = VerticalAlignment.Center;
        display.Detail.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        display.BarHost = new Border { Width = FeedbackBarWidth, Height = 4, CornerRadius = new CornerRadius(2), Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, ClipToBounds = true };
        display.BarHost.SetResourceReference(Border.BackgroundProperty, "ControlStrongStrokeColorDisabledBrush");
        display.BarFill = new Border { Height = 4, CornerRadius = new CornerRadius(2), HorizontalAlignment = HorizontalAlignment.Left, Width = FeedbackBarWidth };
        display.BarFill.SetResourceReference(Border.BackgroundProperty, "SystemAccentColorSecondaryBrush");
        display.BarHost.Child = display.BarFill;
        display.Root.Children.Add(display.Icon);
        display.Root.Children.Add(display.Label);
        display.Root.Children.Add(display.Detail);
        display.Root.Children.Add(display.BarHost);
        display.Root.Visibility = Visibility.Visible;
        return display;
    }

    private TextBlock CreateGlyph(string glyph, double size)
    {
        TextBlock text = new()
        {
            Text = glyph,
            FontFamily = new System.Windows.Media.FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
            FontSize = size,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
        };
        text.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
        return text;
    }

    private static Style CreateTextButtonStyle()
    {
        Brush primary = FindBrush("TextFillColorPrimaryBrush", SystemColors.ControlTextBrush);
        Brush hoverBrush = FindBrush("SubtleFillColorSecondaryBrush", new SolidColorBrush(Color.FromArgb(24, 255, 255, 255)));
        Style style = new(typeof(Button));
        style.Setters.Add(new Setter(FrameworkElement.HeightProperty, 22d));
        style.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(8, 0, 8, 0)));
        style.Setters.Add(new Setter(Control.BackgroundProperty, Brushes.Transparent));
        style.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(0)));
        style.Setters.Add(new Setter(Control.ForegroundProperty, primary));
        style.Setters.Add(new Setter(Control.FontSizeProperty, 11d));
        style.Setters.Add(new Setter(Control.CursorProperty, Cursors.Hand));
        style.Setters.Add(new Setter(Control.FocusVisualStyleProperty, null));
        ControlTemplate template = new(typeof(Button));
        FrameworkElementFactory border = new(typeof(Border), "Chrome");
        border.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(11));
        border.SetValue(Border.PaddingProperty, new TemplateBindingExtension(Control.PaddingProperty));
        FrameworkElementFactory presenter = new(typeof(ContentPresenter));
        presenter.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        presenter.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        border.AppendChild(presenter);
        template.VisualTree = border;
        style.Setters.Add(new Setter(Control.TemplateProperty, template));
        Trigger hover = new() { Property = UIElement.IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(Control.BackgroundProperty, hoverBrush));
        style.Triggers.Add(hover);
        Trigger disabled = new() { Property = UIElement.IsEnabledProperty, Value = false };
        disabled.Setters.Add(new Setter(UIElement.OpacityProperty, 0.4));
        style.Triggers.Add(disabled);
        return style;
    }

    private static Style CreateButtonStyle(double size, double radius)
    {
        Brush primary = FindBrush("TextFillColorPrimaryBrush", SystemColors.ControlTextBrush);
        Brush hoverBrush = FindBrush("SubtleFillColorSecondaryBrush", new SolidColorBrush(Color.FromArgb(24, 255, 255, 255)));
        Brush pressedBrush = FindBrush("SubtleFillColorTertiaryBrush", new SolidColorBrush(Color.FromArgb(40, 255, 255, 255)));
        Brush accentBrush = FindBrush("SystemAccentColorPrimaryBrush", SystemColors.HighlightBrush);
        Style style = new(typeof(Button));
        style.Setters.Add(new Setter(FrameworkElement.WidthProperty, size));
        style.Setters.Add(new Setter(FrameworkElement.HeightProperty, size));
        style.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(0)));
        style.Setters.Add(new Setter(Control.BackgroundProperty, Brushes.Transparent));
        style.Setters.Add(new Setter(Control.BorderBrushProperty, Brushes.Transparent));
        style.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(1)));
        style.Setters.Add(new Setter(Control.CursorProperty, Cursors.Hand));
        style.Setters.Add(new Setter(Control.ForegroundProperty, primary));
        style.Setters.Add(new Setter(Control.FocusVisualStyleProperty, null));
        ControlTemplate template = new(typeof(Button));
        FrameworkElementFactory border = new(typeof(Border), "Chrome");
        border.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
        border.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(Control.BorderBrushProperty));
        border.SetValue(Border.BorderThicknessProperty, new TemplateBindingExtension(Control.BorderThicknessProperty));
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(radius));
        FrameworkElementFactory presenter = new(typeof(ContentPresenter));
        presenter.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        presenter.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        border.AppendChild(presenter);
        template.VisualTree = border;
        style.Setters.Add(new Setter(Control.TemplateProperty, template));
        Trigger hover = new() { Property = UIElement.IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(Control.BackgroundProperty, hoverBrush));
        style.Triggers.Add(hover);
        Trigger pressed = new() { Property = ButtonBase.IsPressedProperty, Value = true };
        pressed.Setters.Add(new Setter(Control.BackgroundProperty, pressedBrush));
        style.Triggers.Add(pressed);
        Trigger focus = new() { Property = UIElement.IsKeyboardFocusedProperty, Value = true };
        focus.Setters.Add(new Setter(Control.BorderBrushProperty, accentBrush));
        style.Triggers.Add(focus);
        Trigger disabled = new() { Property = UIElement.IsEnabledProperty, Value = false };
        disabled.Setters.Add(new Setter(UIElement.OpacityProperty, 0.34));
        disabled.Setters.Add(new Setter(Control.CursorProperty, Cursors.Arrow));
        style.Triggers.Add(disabled);
        return style;
    }

    private void OnCommandClick(object sender, RoutedEventArgs e)
    {
        if (!_interactive || sender is not Button { Tag: MusicCommand command })
            return;
        CommandRequested?.Invoke(command, null);
    }

    private void OnProgressMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (_progressSlider.IsEnabled)
            _seeking = true;
    }

    private void OnProgressMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_seeking)
            return;
        _seeking = false;
        SendSeek();
    }

    private void OnProgressValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_updatingProgress || _seeking || !_progressSlider.IsEnabled)
            return;
        if (Mouse.LeftButton == MouseButtonState.Released)
            SendSeek();
    }

    private void SendSeek()
    {
        if (_track == null || _track.Duration <= TimeSpan.Zero || !_progressSlider.IsEnabled)
            return;
        double seconds = Math.Clamp(_progressSlider.Value, 0, 1) * _track.Duration.TotalSeconds;
        CommandRequested?.Invoke(MusicCommand.SeekTo, seconds);
    }

    private void OnProgressDragCompleted(object sender, DragCompletedEventArgs e)
    {
        if (!_seeking)
            return;
        _seeking = false;
        SendSeek();
    }

    private void OnVolumeValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_updatingVolume || !_volumeSlider.IsEnabled)
            return;
        _volumeDebounce.Stop();
        _volumeDebounce.Start();
    }

    private void OnVolumeDebounceTick(object? sender, EventArgs e)
    {
        _volumeDebounce.Stop();
        if (!_interactive || _track?.CanSetVolume != true || _volumeHeld)
            return;
        CommandRequested?.Invoke(MusicCommand.SetVolume, Math.Clamp(_volumeSlider.Value, 0, 1));
    }

    private void OnVolumeMouseDown(object sender, MouseButtonEventArgs e) => _volumeHeld = true;

    private void OnVolumeMouseUp(object sender, MouseButtonEventArgs e)
    {
        _volumeHeld = false;
        _volumeDebounce.Stop();
        _volumeDebounce.Start();
    }

    private void OnVolumeDragCompleted(object sender, DragCompletedEventArgs e)
    {
        _volumeHeld = false;
        _volumeDebounce.Stop();
        _volumeDebounce.Start();
    }

    private void UpdateVolumeControl(MusicPlaybackSnapshot track)
    {
        if (_volumeHeld || _volumeDebounce.IsEnabled)
            return;
        _updatingVolume = true;
        _volumeSlider.Value = Math.Clamp(track.Volume, 0, 1);
        _updatingVolume = false;
    }

    private void SetMeterPlaying(bool playing)
    {
        if (_meterPlaying == playing)
            return;
        _meterPlaying = playing;
        for (int i = 0; i < _meterBars.Length; i++)
        {
            ScaleTransform scale = (ScaleTransform)_meterBars[i].RenderTransform;
            if (playing)
            {
                DoubleAnimation bounce = new(MeterEnvelope[i] * 0.32, MeterEnvelope[i], TimeSpan.FromMilliseconds(310 + i * 37))
                {
                    AutoReverse = true,
                    RepeatBehavior = RepeatBehavior.Forever,
                };
                scale.BeginAnimation(ScaleTransform.ScaleYProperty, bounce, HandoffBehavior.SnapshotAndReplace);
            }
            else
            {
                scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
                scale.ScaleY = MeterEnvelope[i] * 0.55;
            }
        }
    }

    private static string FormatTime(TimeSpan time)
    {
        if (time < TimeSpan.Zero)
            time = TimeSpan.Zero;
        return time.TotalHours >= 1
            ? ((int)time.TotalHours).ToString(CultureInfo.InvariantCulture) + ":" + time.Minutes.ToString("00", CultureInfo.InvariantCulture) + ":" + time.Seconds.ToString("00", CultureInfo.InvariantCulture)
            : ((int)time.TotalMinutes).ToString(CultureInfo.InvariantCulture) + ":" + time.Seconds.ToString("00", CultureInfo.InvariantCulture);
    }

    private static string UnavailableText() => Resource("Ui.MusicIsland.FeedbackUnavailable", "This player cannot do that");

    private static string Resource(string key, string fallback) => Strings.ResourceManager.GetString(key, CultureInfo.CurrentUICulture) ?? fallback;

    private static Brush FindBrush(string key, Brush fallback) => Application.Current?.TryFindResource(key) as Brush ?? fallback;

    private sealed class FeedbackDisplay
    {
        public StackPanel Root = null!;
        public TextBlock Icon = null!;
        public TextBlock Label = new();
        public TextBlock Detail = new();
        public Border BarHost = null!;
        public Border BarFill = null!;
    }
}
