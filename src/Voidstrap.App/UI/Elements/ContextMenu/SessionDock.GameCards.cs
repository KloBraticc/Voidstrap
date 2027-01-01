using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Voidstrap.Integrations;
using Voidstrap.Integrations.Overlays;
using Voidstrap.UI.Elements.Dialogs;

namespace Voidstrap.UI.Elements.Overlay;

public partial class SessionDock
{
    private const int DeckCardLimit = 8;
    private const double DockSizeMultiplier = 1.32;
    private const double CardPictureRadius = 13;
    private const double TwoLines = 2.7;
    private readonly List<ExperienceCard> _experienceCards = new();
    private readonly ServerMatchmaker? _gameMatchmaker;
    private CancellationTokenSource? _deckRequest;
    private long _deckPlaceId;
    private double _deckScale = 1;
    private double _commandDepth;
    private bool _launchingDeckGame;
    private bool _deckOpening;
    private bool _deckShown;
    private bool _threadAlert;
    private DispatcherTimer? _cardTimer;
    private long _transitionStart;
    private Button? _deckHighlight;
    private Point? _deckPointer;
    private FluentMessageBox? _deckJoinDialog;

    private readonly record struct CardChange(double Width, double Height, double X, double Y);

    private sealed class ExperienceCard(Button button, Border artwork, StackPanel labels, TextBlock caption, TextBlock title, bool isCurrent)
    {
        public Button Button { get; } = button;
        public Border Artwork { get; } = artwork;
        public Image? ArtworkImage { get; set; }
        public ImageSource? Picture { get; set; }
        public StackPanel Labels { get; } = labels;
        public TextBlock Caption { get; } = caption;
        public TextBlock Title { get; } = title;
        public bool IsCurrent { get; } = isCurrent;
        public ScaleTransform Scale { get; } = new();
        public TranslateTransform Offset { get; } = new();
        public TranslateTransform Entrance { get; } = new();
        public Spring Away { get; } = new(1);
        public CardChange Change { get; set; }
        public double StartWeight { get; set; }
        public double Weight { get; set; }
        public bool HasCover { get; set; }
    }

    internal static double PanelReserve => ActiveInstance is { _commandDepth: > 0 } dock ? dock._commandDepth + PopoutGap : 104;

    private static int DockDepth(RobloxWindowRect bounds) => CurrentSide == OverlayDockSide.None ? bounds.Height : bounds.Width;

    private void ArrangeDeck(OverlayDockSide side, bool top)
    {
        bool vertical = side != OverlayDockSide.None;
        bool commandsFirst = vertical ? side == OverlayDockSide.Left : top;
        GridLength cardsLength = new(1, GridUnitType.Star);
        DockRoot.RowDefinitions.Clear();
        DockRoot.ColumnDefinitions.Clear();
        Grid.SetColumn(DockCommands, vertical && !commandsFirst ? 1 : 0);
        Grid.SetColumn(DeckHost, vertical && commandsFirst ? 1 : 0);
        Grid.SetRow(DockCommands, !vertical && !commandsFirst ? 1 : 0);
        Grid.SetRow(DeckHost, !vertical && commandsFirst ? 1 : 0);
        if (vertical)
        {
            DockRoot.ColumnDefinitions.Add(new ColumnDefinition { Width = commandsFirst ? GridLength.Auto : cardsLength });
            DockRoot.ColumnDefinitions.Add(new ColumnDefinition { Width = commandsFirst ? cardsLength : GridLength.Auto });
        }
        else
        {
            DockRoot.RowDefinitions.Add(new RowDefinition { Height = commandsFirst ? GridLength.Auto : cardsLength });
            DockRoot.RowDefinitions.Add(new RowDefinition { Height = commandsFirst ? cardsLength : GridLength.Auto });
        }

        Vector direction = DockEdgeDirection;
        DockEdgeFade.StartPoint = new Point(0.5 + direction.X / 2, 0.5 + direction.Y / 2);
        DockEdgeFade.EndPoint = new Point(0.5 - direction.X / 2, 0.5 - direction.Y / 2);
        DeckHost.Margin = side switch
        {
            OverlayDockSide.Left => new Thickness(8, 12, 0, 12),
            OverlayDockSide.Right => new Thickness(0, 12, 8, 12),
            _ => top ? new Thickness(16, 8, 16, 0) : new Thickness(16, 0, 16, 8)
        };
        DeckCards.Orientation = vertical ? Orientation.Vertical : Orientation.Horizontal;
        DeckCards.HorizontalAlignment = vertical
            ? (commandsFirst ? HorizontalAlignment.Left : HorizontalAlignment.Right)
            : HorizontalAlignment.Center;
        DeckCards.VerticalAlignment = vertical
            ? VerticalAlignment.Center
            : (commandsFirst ? VerticalAlignment.Top : VerticalAlignment.Bottom);
        DeckScroll.HorizontalScrollBarVisibility = vertical ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Hidden;
        DeckScroll.VerticalScrollBarVisibility = vertical ? ScrollBarVisibility.Hidden : ScrollBarVisibility.Disabled;
        DeckScroll.PanningMode = vertical ? PanningMode.VerticalOnly : PanningMode.HorizontalOnly;
        DeckScroll.ScrollToHome();
    }

    private bool FitDeckAndCommands(bool sideways, bool orientationChanged)
    {
        OverlayLayoutSettings layout = App.Settings.Prop.OverlayLayout ?? new OverlayLayoutSettings();
        RobloxWindowRect bounds = RobloxWindowTracker.Current;
        DpiScale dpi = VisualTreeHelper.GetDpi(this);
        _availableWidth = bounds.Valid ? DockExtent(bounds) : 0;
        _availableDepth = bounds.Valid ? DockDepth(bounds) : 0;
        double along = _availableWidth > 0
            ? _availableWidth / (PortableOverlay.Active ? 1 : sideways ? dpi.DpiScaleY : dpi.DpiScaleX)
            : 1060;
        double across = _availableDepth > 0
            ? _availableDepth / (PortableOverlay.Active ? 1 : sideways ? dpi.DpiScaleX : dpi.DpiScaleY)
            : 600;
        double inset = Math.Min(layout.SafeDockEdgeSpacing, across * 0.12);
        double limit = Math.Min(across, Math.Max(118, across * 0.60));
        double cardDepth = sideways ? 202 : 222;
        const double cardClearance = 18;
        double scale = Math.Min(layout.SafeDockScale * DockSizeMultiplier, Math.Max(0.04, (limit - inset - cardClearance) / (DockHeight + cardDepth)));
        double deckScale = scale * AppSettings.ClampSessionDockGameCardSize(App.Settings.Prop.SessionDockGameCardSize) / 100;
        bool resizeCards = orientationChanged || _deckScale != deckScale;
        _deckScale = deckScale;
        _commandDepth = DockHeight * scale + inset;
        Pill.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double sideMargin = Math.Min(12, along * 0.08);
        double usable = Math.Max(1, along - sideMargin * 2);
        double measured = PillLength(sideways) / PillScale * scale;
        double commandLength = Math.Max(1, Math.Min(measured, Math.Min(usable, MaxDockWidth * scale)));
        SetPillScale(measured > commandLength ? scale * commandLength / measured : scale);
        double lead = sideMargin + (usable - commandLength) * (layout.SafeDockHorizontal / 100);
        DockCommands.Height = sideways ? commandLength : double.NaN;
        DockCommands.Width = sideways ? double.NaN : commandLength;
        DockCommands.Margin = sideways ? new Thickness(0, lead, 0, 0) : new Thickness(lead, 0, 0, 0);
        DockRoot.Margin = VisualSide switch
        {
            OverlayDockSide.Left => new Thickness(inset, 0, 0, 0),
            OverlayDockSide.Right => new Thickness(0, 0, inset, 0),
            _ => _appliedTopEdge ? new Thickness(0, inset, 0, 0) : new Thickness(0, 0, 0, inset)
        };
        if (resizeCards)
        {
            FinishCardTransition();
            EndHover();
            foreach (ExperienceCard card in _experienceCards)
                SizeExperienceCard(card, sideways);
        }
        double deckDepth = App.Settings.Prop.SessionDockGameCards ? cardDepth * deckScale + cardClearance : 0;
        double depth = Math.Min(across, Math.Ceiling(DockHeight * scale + inset + deckDepth));
        double width = sideways ? depth : along;
        double height = sideways ? along : depth;
        bool changed = Math.Abs(Width - width) > 0.1 || Math.Abs(Height - height) > 0.1;
        SetCurrentValue(WidthProperty, width);
        SetCurrentValue(HeightProperty, height);
        return changed;
    }

    private void SetDeckGame(ActivityData game, string name, ImageSource? icon)
    {
        if (!App.Settings.Prop.SessionDockGameCards || game.PlaceId <= 0)
            return;
        if (_deckPlaceId == game.PlaceId && _experienceCards.Count > 0)
        {
            ExperienceCard current = _experienceCards[0];
            SetText(current.Title, name);
            AutomationProperties.SetName(current.Button, name);
            if (icon != null && !current.HasCover && !ReferenceEquals(current.Picture, icon))
                UpdateExperienceCardImage(current, icon, false);
            return;
        }

        _deckRequest?.Cancel();
        _deckPlaceId = game.PlaceId;
        ClearExperienceCards();
        DeckScroll.ScrollToHome();
        GameLaunchStatus.Visibility = Visibility.Collapsed;
        ExperienceCard featured = AddExperienceCard(name, 0, true);
        if (icon != null)
            UpdateExperienceCardImage(featured, icon, false);
        CancellationTokenSource request = CancellationTokenSource.CreateLinkedTokenSource(_lifetimeToken);
        _deckRequest = request;
        _ = PortableOverlay.RunAsync(this, () => LoadDeckAsync(game, featured, request));
    }

    internal void RefreshGameCardSettings()
    {
        if (_closed)
            return;

        if (!App.Settings.Prop.SessionDockGameCards)
        {
            SetDeckVisibility(false, false);
            _deckRequest?.Cancel();
            _deckPlaceId = 0;
            ClearExperienceCards();
        }

        RefreshLayoutLive();
        if (App.Settings.Prop.SessionDockGameCards && _experienceCards.Count == 0 && _data is { } game)
            SetDeckGame(game, GameTitle.Text, GamePicture.Source);
        RefreshDeckVisibility();
    }

    private void ClearExperienceCards()
    {
        _cardTimer?.Stop();
        _deckHighlight = null;
        _deckPointer = null;
        foreach (ExperienceCard card in _experienceCards)
        {
            card.Button.Click -= ExperienceCard_Click;
            card.Button.MouseEnter -= ExperienceCard_MouseEnter;
            card.Button.MouseLeave -= ExperienceCard_MouseLeave;
            card.Button.IsKeyboardFocusWithinChanged -= ExperienceCardFocusChanged;
        }
        DeckCards.Children.Clear();
        _experienceCards.Clear();
    }

    private async Task LoadDeckAsync(ActivityData current, ExperienceCard featured, CancellationTokenSource request)
    {
        const string LOG_IDENT = "SessionDock::LoadDeckAsync";
        CancellationToken token = request.Token;
        try
        {
            List<ActivityData> recent = await SessionGameBrowser.LoadRecentEntriesAsync(_activity, DeckCardLimit * 2, token);
            try
            {
                await UniverseDetails.FetchForEntriesAsync(recent.Prepend(current), token);
            }
            catch (Exception ex) when (!token.IsCancellationRequested)
            {
                App.Logger.WriteWarning(LOG_IDENT, "Could not refresh recent game details: " + ex.Message);
            }
            token.ThrowIfCancellationRequested();
            if (ReferenceEquals(_data, current) && current.UniverseDetails?.Data?.Name is { Length: > 0 } currentName)
            {
                SetText(featured.Title, currentName);
                AutomationProperties.SetName(featured.Button, currentName);
            }
            List<(ActivityData Game, ExperienceCard Card)> cards = [(current, featured)];
            foreach (ActivityData game in SelectRecentCardGames(current, recent))
            {
                long placeId = game.UniverseDetails?.Data?.RootPlaceId is > 0 and long root ? root : game.PlaceId;
                cards.Add((game, AddExperienceCard(game.GameName, placeId, false)));
            }

            await LoadExperienceCardCoversAsync(cards, token);
            await LoadExperienceCardIconsAsync(cards.Where(static item => !item.Card.HasCover).ToList(), token);
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning(LOG_IDENT, "Could not load the game cards: " + ex.Message);
        }
        finally
        {
            if (ReferenceEquals(_deckRequest, request))
                _deckRequest = null;
            request.Dispose();
        }
    }

    private static long GetUniverseId(ActivityData game) => game.UniverseDetails?.Data?.Id is > 0 and long id ? id : game.UniverseId;

    private static IEnumerable<ActivityData> SelectRecentCardGames(ActivityData current, IEnumerable<ActivityData> recent)
    {
        HashSet<long> universes = new() { GetUniverseId(current) };
        return recent.Where(game => game.PlaceId > 0 && game.PlaceId != current.PlaceId)
            .Where(game => GetUniverseId(game) is long universe && (universe <= 0 || universes.Add(universe)))
            .Take(DeckCardLimit - 1);
    }

    private ExperienceCard AddExperienceCard(string name, long placeId, bool featured)
    {
        Thickness inset = new(1);
        CornerRadius radius = new(CardPictureRadius);
        Border artwork = new() { Margin = inset, CornerRadius = radius, Background = (Brush)FindResource("GameCardBase") };
        Border shade = new() { Margin = inset, CornerRadius = radius, Background = (Brush)FindResource("GameCardShade") };
        StackPanel labels = new() { VerticalAlignment = VerticalAlignment.Bottom };
        TextBlock caption = new()
        {
            Foreground = new SolidColorBrush(Color.FromRgb(218, 226, 244)),
            FontSize = 12,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        BindDeckText(caption, TextBlock.TextProperty,
            featured ? nameof(Strings.Ui_Misc2_NowPlaying) : nameof(Strings.ContextMenu_GameBrowser_Continue));
        labels.Children.Add(caption);
        TextBlock title = new()
        {
            Text = name,
            Foreground = Brushes.White,
            FontWeight = FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        labels.Children.Add(title);
        Grid content = new();
        content.Children.Add(artwork);
        content.Children.Add(shade);
        content.Children.Add(labels);

        Button button = new()
        {
            Style = (Style)FindResource("ExperienceCardButton"),
            Content = content,
            Tag = placeId,
            ToolTip = name
        };
        if (featured)
            BindDeckText(button, ToolTipProperty, nameof(Strings.Ui_Nav_News));
        AutomationProperties.SetName(button, name);
        button.Click += ExperienceCard_Click;
        button.MouseEnter += ExperienceCard_MouseEnter;
        if (Voidstrap.Utility.Platform.UsesLinuxHost)
        {
            ToolTipService.SetBetweenShowDelay(button, 0);
            ToolTipService.SetInitialShowDelay(button, 350);
        }
        else
        {
            button.MouseLeave += ExperienceCard_MouseLeave;
        }
        button.IsKeyboardFocusWithinChanged += ExperienceCardFocusChanged;
        ExperienceCard card = new(button, artwork, labels, caption, title, featured);
        if (Voidstrap.Utility.Platform.UsesPortableUi)
            artwork.SizeChanged += (_, e) => UpdateArtworkImage(artwork, e.NewSize);
        button.RenderTransform = new TransformGroup { Children = { card.Scale, card.Offset, card.Entrance } };
        _experienceCards.Add(card);
        SizeExperienceCard(card, VisualSide != OverlayDockSide.None);
        DeckCards.Children.Add(button);
        if (_deckShown && !DockReducedMotion && !Voidstrap.Utility.Platform.UsesLinuxHost)
        {
            SendCard(card, true, _experienceCards.Count(static other => other.Away.IsMoving) * CardDelay);
            RunMotion();
        }
        else
        {
            card.Away.Jump(_deckShown ? 0 : 1);
            PlaceCard(card);
        }
        return card;
    }

    private static void BindDeckText(FrameworkElement element, DependencyProperty property, string key) =>
        element.SetBinding(property, new Binding($"[{key}]") { Source = LocalizedStrings.Instance, Mode = BindingMode.OneWay });

    private static async Task LoadExperienceCardIconsAsync(List<(ActivityData Game, ExperienceCard Card)> cards, CancellationToken token)
    {
        const string LOG_IDENT = "SessionDock::LoadExperienceCardIconsAsync";
        await Task.WhenAll(cards.Select(item => LoadExperienceCardImageAsync(item.Card, item.Game.UniverseDetails?.Thumbnail?.ImageUrl, false, token)));
        var missing = cards.Where(static item => item.Card.Picture == null && GetUniverseId(item.Game) > 0).ToList();
        if (missing.Count == 0)
            return;
        try
        {
            Dictionary<long, string> icons = await UniverseDetails.FetchIconUrlsAsync(missing.Select(item => GetUniverseId(item.Game)), token);
            await Task.WhenAll(missing.Select(item => LoadExperienceCardImageAsync(item.Card, icons.GetValueOrDefault(GetUniverseId(item.Game)), false, token)));
        }
        catch (Exception ex) when (!token.IsCancellationRequested)
        {
            App.Logger.WriteWarning(LOG_IDENT, "Could not refresh game icons: " + ex.Message);
        }
    }

    private static async Task LoadExperienceCardCoversAsync(List<(ActivityData Game, ExperienceCard Card)> cards, CancellationToken token)
    {
        const string LOG_IDENT = "SessionDock::LoadExperienceCardCoversAsync";
        try
        {
            Dictionary<long, string> artwork = await UniverseDetails.FetchArtworkUrlsAsync(cards.Select(item => GetUniverseId(item.Game)), token);
            await Task.WhenAll(cards.Select(item => LoadExperienceCardImageAsync(item.Card, artwork.GetValueOrDefault(GetUniverseId(item.Game)), true, token)));
        }
        catch (Exception ex) when (!token.IsCancellationRequested)
        {
            App.Logger.WriteWarning(LOG_IDENT, "Could not load game covers: " + ex.Message);
        }
    }

    private static async Task LoadExperienceCardImageAsync(ExperienceCard card, string? url, bool cover, CancellationToken token)
    {
        if (!cover && card.Picture != null)
            return;
        BitmapSource? image = await LoadDockArtworkAsync(url, cover ? 600 : 128, token);
        token.ThrowIfCancellationRequested();
        if (image != null)
            UpdateExperienceCardImage(card, image, cover);
    }

    private static Task<BitmapSource?> LoadDockArtworkAsync(string? url, int decodeWidth, CancellationToken token) =>
        Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) && uri.Scheme == Uri.UriSchemeHttps
            ? DynamicRenderSystem.LoadWebImageAsync(uri.AbsoluteUri, decodeWidth).WaitAsync(token)
            : Task.FromResult<BitmapSource?>(null);

    private static void UpdateExperienceCardImage(ExperienceCard card, ImageSource image, bool cover)
    {
        if (!cover && card.HasCover)
            return;
        card.HasCover = cover;
        card.Picture = image;
        if (!Voidstrap.Utility.Platform.UsesPortableUi)
        {
            card.Artwork.Background = new ImageBrush(image) { Stretch = Stretch.UniformToFill };
            return;
        }
        card.Artwork.Tag = image;
        card.ArtworkImage = CreateArtworkImage(
            PrepareArtworkImage(image, card.Artwork.ActualWidth, card.Artwork.ActualHeight),
            card.Artwork.ActualWidth,
            card.Artwork.ActualHeight);
        card.Artwork.Child = card.ArtworkImage;
    }

    private static Image CreateArtworkImage(ImageSource source, double width, double height)
    {
        return new Image
        {
            Source = source,
            Width = width,
            Height = height,
            Stretch = Stretch.UniformToFill,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            IsHitTestVisible = false,
        };
    }

    private static void UpdateArtworkImage(Border artwork, Size size)
    {
        if (artwork.Child is not Image image)
            return;
        image.Width = size.Width;
        image.Height = size.Height;
        if (artwork.Tag is ImageSource source)
            image.Source = PrepareArtworkImage(source, size.Width, size.Height);
    }

    private static ImageSource PrepareArtworkImage(ImageSource source, double width, double height)
    {
        if (source is not BitmapSource bitmap || bitmap.Format != PixelFormats.Bgra32
            || bitmap.PixelWidth <= 0 || bitmap.PixelHeight <= 0 || width <= 0 || height <= 0)
            return source;

        int targetWidth = Math.Clamp((int)Math.Ceiling(width), 1, 2048);
        int targetHeight = Math.Clamp((int)Math.Ceiling(height), 1, 2048);
        int sourceWidth = bitmap.PixelWidth;
        int sourceHeight = bitmap.PixelHeight;
        byte[] sourcePixels = new byte[checked(sourceWidth * sourceHeight * 4)];
        bitmap.CopyPixels(sourcePixels, sourceWidth * 4, 0);
        byte[] targetPixels = new byte[checked(targetWidth * targetHeight * 4)];
        double scale = Math.Max((double)targetWidth / sourceWidth, (double)targetHeight / sourceHeight);
        double cropX = (sourceWidth - targetWidth / scale) / 2;
        double cropY = (sourceHeight - targetHeight / scale) / 2;
        double radius = Math.Min(CardPictureRadius, Math.Min(targetWidth, targetHeight) / 2d);
        for (int y = 0; y < targetHeight; y++)
        {
            double sourceY = Math.Clamp(cropY + (y + 0.5) / scale - 0.5, 0, sourceHeight - 1);
            int top = (int)sourceY;
            int bottom = Math.Min(top + 1, sourceHeight - 1);
            double vertical = sourceY - top;
            double dy = y + 0.5 < radius ? radius - (y + 0.5)
                : y + 0.5 > targetHeight - radius ? y + 0.5 - (targetHeight - radius) : 0;
            for (int x = 0; x < targetWidth; x++)
            {
                double sourceX = Math.Clamp(cropX + (x + 0.5) / scale - 0.5, 0, sourceWidth - 1);
                int left = (int)sourceX;
                int right = Math.Min(left + 1, sourceWidth - 1);
                double horizontal = sourceX - left;
                double dx = x + 0.5 < radius ? radius - (x + 0.5)
                    : x + 0.5 > targetWidth - radius ? x + 0.5 - (targetWidth - radius) : 0;
                double coverage = Math.Clamp(radius + 0.5 - Math.Sqrt(dx * dx + dy * dy), 0, 1);
                int output = (y * targetWidth + x) * 4;
                int topLeft = (top * sourceWidth + left) * 4;
                int topRight = (top * sourceWidth + right) * 4;
                int bottomLeft = (bottom * sourceWidth + left) * 4;
                int bottomRight = (bottom * sourceWidth + right) * 4;
                for (int channel = 0; channel < 4; channel++)
                {
                    double upper = sourcePixels[topLeft + channel] * (1 - horizontal) + sourcePixels[topRight + channel] * horizontal;
                    double lower = sourcePixels[bottomLeft + channel] * (1 - horizontal) + sourcePixels[bottomRight + channel] * horizontal;
                    double value = upper * (1 - vertical) + lower * vertical;
                    targetPixels[output + channel] = (byte)Math.Clamp((int)Math.Round(value * (channel == 3 ? coverage : 1)), 0, 255);
                }
            }
        }

        BitmapSource rounded = BitmapSource.Create(targetWidth, targetHeight, 96, 96, PixelFormats.Bgra32, null, targetPixels, targetWidth * 4);
        rounded.Freeze();
        return rounded;
    }

    private static bool IsExpanded(ExperienceCard card, Button? highlight) =>
        highlight == null ? card.IsCurrent : ReferenceEquals(card.Button, highlight);

    private Size CardSize(bool sideways, double expansion) =>
        new(_deckScale * (sideways ? 166 + 36 * expansion : 158 + 62 * expansion),
            _deckScale * (sideways ? 120 + 38 * expansion : 178 + 44 * expansion));

    private void SizeExperienceCard(ExperienceCard card, bool sideways)
    {
        bool expanded = IsExpanded(card, _deckHighlight);
        Size size = CardSize(sideways, expanded ? 1 : 0);
        double fontSize = Math.Max(9, _deckScale * (expanded ? 22 : 16));
        card.Title.MaxHeight = Math.Ceiling(fontSize * TwoLines);
        card.Button.Width = size.Width;
        card.Button.Height = size.Height;
        card.Title.FontSize = fontSize;
        double contentScale = Math.Min(1, _deckScale);
        double padding = 12 * contentScale;
        card.Caption.FontSize = Math.Max(8, padding);
        card.Caption.Visibility = expanded || card.IsCurrent ? Visibility.Visible : Visibility.Collapsed;
        card.Labels.Margin = new Thickness(padding, 0, padding, padding);
        card.Button.Margin = sideways
            ? new Thickness(3, 5 * contentScale, 3, 5 * contentScale)
            : new Thickness(6 * contentScale, 0, 6 * contentScale, 0);
        card.Button.HorizontalAlignment = VisualSide == OverlayDockSide.Right ? HorizontalAlignment.Right : HorizontalAlignment.Left;
        card.Button.VerticalAlignment = _appliedTopEdge ? VerticalAlignment.Top : VerticalAlignment.Bottom;
    }

    private void IntroduceGameCards()
    {
        GameLaunchStatus.Visibility = Visibility.Collapsed;
        DeckScroll.ScrollToHome();
        RefreshDeckVisibility();
    }

    private bool HasOpeningPanel()
    {
        if (_popoutOnSettle || _panels.Values.Any(panel => panel.IsRequested))
            return true;
        return !_pinnedRestored && App.State.Prop.SessionPanels?.Any(entry =>
            entry.Value is { Pinned: true }
            && PanelActions.TryGetValue(entry.Key, out string? action) && IsDockActionAvailable(action)) == true;
    }

    private void OnDeckWindowVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e) => RefreshDeckVisibility();

    private void UpdateSpeed()
    {
        bool active = !_closed
            && (_opened || _drawingAhead || IsVisible || _panels.Values.Any(static panel => panel.IsRequested && panel.IsVisible));
        MemoryManager.SetOverlayActive(SpeedName, active);
        SetThreadAlert(!active && !_closed);
    }

    private void SetThreadAlert(bool alert)
    {
        if (_threadAlert == alert || !Voidstrap.Utility.Platform.IsWindows)
            return;
        _threadAlert = alert;
        CompositorPriority.SetThread(alert ? CompositorPriority.Highest : CompositorPriority.Normal);
    }

    private void OnDockVisibleChanged(object sender, DependencyPropertyChangedEventArgs e) => UpdateSpeed();

    private void RefreshDeckVisibility()
    {
        UpdateSpeed();
        if (_closed)
            return;
        bool covered = _screenDragDimOverride || _launchingDeckGame || PopoutOpen
            || _panels.Values.Any(panel => panel.IsRequested && panel.IsVisible)
            || (_deckOpening && HasOpeningPanel());
        SetDeckVisibility(App.Settings.Prop.SessionDockGameCards && _opened && IsVisible && !covered, true);
        RefreshMusicPlayer();
    }

    private void SetDeckVisibility(bool visible, bool animate)
    {
        if (_deckShown == visible && animate)
            return;
        _deckShown = visible;
        if (!visible)
        {
            FinishCardTransition();
            GameLaunchStatus.Visibility = Visibility.Collapsed;
            _deckPointer = null;
        }
        else
        {
            if (_experienceCards.TrueForAll(static card => card.Away.Value >= 1))
                SelectDeckHighlight(null, false);
            DeckScroll.Visibility = Visibility.Visible;
        }
        DeckScroll.IsHitTestVisible = visible;
        if (!animate || DockReducedMotion || Voidstrap.Utility.Platform.UsesLinuxHost)
        {
            foreach (ExperienceCard card in _experienceCards)
            {
                card.Away.Jump(visible ? 0 : 1);
                PlaceCard(card);
            }
            if (!visible)
                DeckScroll.Visibility = Visibility.Collapsed;
            return;
        }
        CheckRenderer();
        double delay = visible && !_slowRenderer ? CardDelay : 0;
        for (int index = 0; index < _experienceCards.Count; index++)
            SendCard(_experienceCards[index], visible, index * delay);
        RunMotion();
    }

    private void SendCard(ExperienceCard card, bool visible, double delay)
    {
        if (visible && card.Away.Value > AlmostHidden)
            card.Away.Jump(AlmostHidden);
        card.Away.Move(visible ? 0 : 1, visible ? OpenSpeed : CloseSpeed, Overshoot, delay);
        PlaceCard(card);
    }

    private void DeckScroll_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_deckShown)
            return;
        Point position = e.GetPosition(DeckScroll);
        if (_deckPointer == position)
            return;
        _deckPointer = position;
        Button? hovered = _experienceCards.FirstOrDefault(card => card.Button.IsMouseOver)?.Button
            ?? _experienceCards.FirstOrDefault(card => IsPointerOverCard(card.Button, e))?.Button;
        if (hovered == null && _deckHighlight != null && Voidstrap.Utility.Platform.UsesLinuxHost && IsBetweenCards(e))
            return;
        SelectDeckHighlight(hovered ?? FocusedDeckCard());
    }

    private bool IsBetweenCards(MouseEventArgs e)
    {
        bool vertical = DeckCards.Orientation == Orientation.Vertical;
        bool pastCard = false;
        foreach (ExperienceCard card in _experienceCards)
        {
            Button button = card.Button;
            Point local = e.GetPosition(button);
            double across = vertical ? local.X : local.Y;
            if (across < 0 || across > (vertical ? button.ActualWidth : button.ActualHeight))
                continue;
            double along = vertical ? local.Y : local.X;
            if (along < 0)
                return pastCard;
            pastCard = along > (vertical ? button.ActualHeight : button.ActualWidth);
        }
        return false;
    }

    private void ExperienceCard_MouseEnter(object sender, MouseEventArgs e)
    {
        if (_deckShown && sender is Button button)
            SelectDeckHighlight(button);
    }

    private void ExperienceCard_MouseLeave(object sender, MouseEventArgs e)
    {
        if (!_deckShown)
            return;
        Button? hovered = _experienceCards.FirstOrDefault(card => card.Button.IsMouseOver)?.Button
            ?? _experienceCards.FirstOrDefault(card => IsPointerOverCard(card.Button, e))?.Button;
        if (hovered is not null)
        {
            SelectDeckHighlight(hovered);
            return;
        }
        if (!DeckScroll.IsMouseOver)
            SelectDeckHighlight(FocusedDeckCard());
    }

    private static bool IsPointerOverCard(Button button, MouseEventArgs e)
    {
        if (!button.IsVisible || button.ActualWidth <= 0 || button.ActualHeight <= 0)
            return false;
        Point local = e.GetPosition(button);
        return local.X >= 0 && local.Y >= 0 && local.X <= button.ActualWidth && local.Y <= button.ActualHeight;
    }

    private void DeckScroll_MouseLeave(object sender, MouseEventArgs e)
    {
        _deckPointer = null;
        if (_deckShown)
            SelectDeckHighlight(FocusedDeckCard());
    }

    private Button? FocusedDeckCard() =>
        _experienceCards.FirstOrDefault(card => card.Button.IsKeyboardFocusWithin)?.Button;

    private void ExperienceCardFocusChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (!_deckShown)
            return;
        if ((bool)e.NewValue)
            SelectDeckHighlight((Button)sender);
        else if (!DeckScroll.IsMouseOver && !DeckScroll.IsKeyboardFocusWithin)
            SelectDeckHighlight(null);
    }

    private void SelectDeckHighlight(Button? highlight, bool animate = true)
    {
        Button? current = _experienceCards.FirstOrDefault(card => card.IsCurrent)?.Button;
        Button? previous = _deckHighlight ?? current;
        Button? next = highlight ?? current;
        _deckHighlight = highlight;
        if (ReferenceEquals(previous, next))
            return;

        if (Voidstrap.Utility.Platform.UsesLinuxHost)
        {
            if (!animate || DockReducedMotion || !DeckScroll.IsVisible)
            {
                SettleCardSizes();
                return;
            }
            if (_cardTimer == null)
            {
                _cardTimer = new DispatcherTimer(DispatcherPriority.Render, Dispatcher) { Interval = TimeSpan.FromMilliseconds(16) };
                _cardTimer.Tick += OnCardFrame;
            }
            _transitionStart = Environment.TickCount64 - 10;
            if (!_cardTimer.IsEnabled)
            {
                foreach (ExperienceCard card in _experienceCards)
                    card.StartWeight = ReferenceEquals(card.Button, previous) ? 1 : 0;
                _cardTimer.Start();
                OnCardFrame(null, EventArgs.Empty);
            }
            else
            {
                foreach (ExperienceCard card in _experienceCards)
                    card.StartWeight = card.Weight;
            }
            return;
        }

        Rect[]? before = animate && !DockReducedMotion && DeckScroll.IsVisible
            ? _experienceCards.Select(DeckCardBounds).ToArray()
            : null;
        EndHover();
        foreach (ExperienceCard card in _experienceCards)
            if (ReferenceEquals(card.Button, previous) || ReferenceEquals(card.Button, next))
                SizeExperienceCard(card, VisualSide != OverlayDockSide.None);
        if (before == null)
            return;

        DeckCards.UpdateLayout();
        for (int index = 0; index < _experienceCards.Count; index++)
            _experienceCards[index].Change = MeasureChange(before[index], DeckCardBounds(_experienceCards[index]));
        _hoverLeft.Jump(1);
        _hoverLeft.Move(0, HoverSpeed, Overshoot);
        PlaceHover();
        RunMotion();
    }

    private void EndHover()
    {
        _hoverLeft.Jump(0);
        PlaceHover();
    }

    private void OnCardFrame(object? sender, EventArgs e)
    {
        double remaining = 1 - (Environment.TickCount64 - _transitionStart) / 90.0;
        if (remaining <= 0 || _closed || !_deckShown)
            FinishCardTransition();
        else
            SetCardFrame(remaining * remaining);
    }

    private void FinishCardTransition()
    {
        if (_cardTimer?.IsEnabled == true)
            SettleCardSizes();
    }

    private void SettleCardSizes()
    {
        _cardTimer?.Stop();
        bool sideways = VisualSide != OverlayDockSide.None;
        foreach (ExperienceCard card in _experienceCards)
        {
            card.Weight = IsExpanded(card, _deckHighlight) ? 1 : 0;
            if (card.Button.Width != CardSize(sideways, card.Weight).Width)
                SizeExperienceCard(card, sideways);
            card.Scale.ScaleX = card.Scale.ScaleY = 1;
            card.Offset.X = card.Offset.Y = 0;
        }
    }

    private void SetCardFrame(double remaining)
    {
        bool sideways = VisualSide != OverlayDockSide.None;
        double shift = 0;
        foreach (ExperienceCard card in _experienceCards)
        {
            double target = IsExpanded(card, _deckHighlight) ? 1 : 0;
            card.Weight = target + (card.StartWeight - target) * remaining;
            Size size = CardSize(sideways, card.Weight);
            double dw = size.Width - card.Button.Width;
            double dh = size.Height - card.Button.Height;
            card.Scale.ScaleX = size.Width / card.Button.Width;
            card.Scale.ScaleY = size.Height / card.Button.Height;
            card.Offset.X = sideways ? VisualSide == OverlayDockSide.Right ? -dw : 0 : shift;
            card.Offset.Y = sideways ? shift : _appliedTopEdge ? 0 : -dh;
            shift += sideways ? dh : dw;
        }
    }

    private Rect DeckCardBounds(ExperienceCard card)
    {
        Rect bounds = card.Button.TransformToAncestor(DeckCards).TransformBounds(new Rect(card.Button.RenderSize));
        bounds.Offset(-card.Entrance.X, -card.Entrance.Y);
        return bounds;
    }

    private static CardChange MeasureChange(Rect before, Rect after) =>
        before.Width <= 0 || before.Height <= 0 || after.Width <= 0 || after.Height <= 0
            ? default
            : new CardChange(before.Width / after.Width - 1, before.Height / after.Height - 1, before.X - after.X, before.Y - after.Y);

    private void DeckScroll_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (VisualSide != OverlayDockSide.None || DeckScroll.ScrollableWidth <= 0)
            return;
        DeckScroll.ScrollToHorizontalOffset(DeckScroll.HorizontalOffset - e.Delta * 1.35);
        e.Handled = true;
    }

    private void DockBackdrop_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        HidePopout();
        OnDimmerClicked();
    }

    private void ExperienceCard_Click(object sender, RoutedEventArgs e)
    {
        if (!_opened || !_deckShown || _closed || sender is not Button { Tag: long placeId })
            return;
        if (placeId == 0)
            OpenAction(HubKey);
        else if (!_launchingDeckGame)
            _ = PortableOverlay.RunAsync(this, () => LaunchDeckGameAsync(placeId));
    }

    private async Task LaunchDeckGameAsync(long placeId)
    {
        const string LOG_IDENT = "SessionDock::LaunchDeckGameAsync";
        _launchingDeckGame = true;
        long currentPlace = _deckPlaceId;
        GameLaunchStatus.Visibility = Visibility.Collapsed;
        RefreshDeckVisibility();
        bool? launched = null;
        try
        {
            if (!ConfirmDeckGameJoin() || !_opened || _closed || currentPlace != _deckPlaceId)
                return;
            launched = await SessionGameBrowser.LaunchExperienceAsync(_activity, _gameMatchmaker, placeId);
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning(LOG_IDENT, "The selected game could not be opened: " + ex.Message);
            launched = false;
        }
        finally
        {
            _launchingDeckGame = false;
            if (launched == true && _opened && !_closed)
                CloseDock();
            else
            {
                RefreshDeckVisibility();
                if (launched == false && _deckShown)
                    GameLaunchStatus.Visibility = Visibility.Visible;
                else if (launched == false && _opened && !_closed)
                    ShowDockDialog(Strings.ContextMenu_GameBrowser_Failed, MessageBoxImage.Error, MessageBoxButton.OK);
            }
        }
    }

    private bool ConfirmDeckGameJoin() =>
        ShowDockDialog(Strings.ContextMenu_GameBrowser_ConfirmJoin, MessageBoxImage.Question, MessageBoxButton.YesNo) == MessageBoxResult.Yes;

    private MessageBoxResult ShowDockDialog(string message, MessageBoxImage image, MessageBoxButton buttons)
    {
        FluentMessageBox dialog = new(message, image, buttons)
        {
            Owner = this,
            Topmost = true,
            ShowInTaskbar = false,
            Result = MessageBoxResult.No
        };
        dialog.ButtonTwo.IsCancel = true;
        _deckJoinDialog = dialog;
        RefreshMusicPlayer();
        IntPtr handle = IntPtr.Zero;

        void RegisterDialog(object? sender, EventArgs e)
        {
            if (PortableOverlay.Active)
                PortableOverlay.Handle(dialog);
            else
            {
                handle = new WindowInteropHelper(dialog).Handle;
                OverlayDiagnostics.RegisterOverlayHandle(handle);
            }
        }

        dialog.SourceInitialized += RegisterDialog;
        dialog.Activated += RegisterDialog;
        try
        {
            dialog.ShowOwnedDialog();
            return dialog.Result;
        }
        finally
        {
            dialog.SourceInitialized -= RegisterDialog;
            dialog.Activated -= RegisterDialog;
            if (PortableOverlay.Active)
                PortableOverlay.Release(dialog);
            else
                OverlayDiagnostics.UnregisterOverlayHandle(handle);
            _deckJoinDialog = null;
            RefreshMusicPlayer();
        }
    }
}
