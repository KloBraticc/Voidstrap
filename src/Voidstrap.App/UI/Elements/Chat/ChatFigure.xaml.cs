using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Voidstrap.Integrations;
using Wpf.Ui.Common;

namespace Voidstrap.UI.Elements.Chat;

public partial class ChatFigure : UserControl
{
    private const double ColumnWidth = 128;

    private const double StageWidth = 260;

    private const double StageHeight = 232;

    private const double TurnedInwards = 24;

    private const double PictureShare = 0.64;

    private const double FloorShare = 0.05;

    private const double LongestEmote = 3.2;

    private static readonly TimeSpan TryAgainAfter = TimeSpan.FromSeconds(8);

    private static readonly TimeSpan LivelyFor = TimeSpan.FromSeconds(8);

    private static readonly CubicEase Settle = new() { EasingMode = EasingMode.EaseOut };

    public static readonly DependencyProperty UserIdProperty = DependencyProperty.Register(
        nameof(UserId),
        typeof(long),
        typeof(ChatFigure),
        new PropertyMetadata(0L, static (sender, _) => ((ChatFigure)sender).Change())
    );

    public static readonly DependencyProperty SizeShareProperty = DependencyProperty.Register(
        nameof(SizeShare),
        typeof(double),
        typeof(ChatFigure),
        new PropertyMetadata(1d, static (sender, _) => ((ChatFigure)sender).Fit())
    );

    private readonly DispatcherTimer _calmDown;

    private CancellationTokenSource? _load;

    private AvatarFigure? _figure;

    private BitmapSource? _picture;

    private bool _isAwake = true;

    public ChatFigure()
    {
        InitializeComponent();
        Stage.Turning = false;
        Stage.Shown += OnStageShown;
        Stage.Failed += OnStageFailed;
        _calmDown = new DispatcherTimer(DispatcherPriority.Background) { Interval = LivelyFor };
        _calmDown.Tick += OnCalmDown;
        Fit();
    }

    public long UserId
    {
        get => (long)GetValue(UserIdProperty);
        set => SetValue(UserIdProperty, value);
    }

    public double SizeShare
    {
        get => (double)GetValue(SizeShareProperty);
        set => SetValue(SizeShareProperty, value);
    }

    public bool FacesRight { get; set; }

    public bool IsAwake
    {
        get => _isAwake;
        set
        {
            _isAwake = value;
            Stir();
        }
    }

    public void Stir()
    {
        _calmDown.Stop();
        bool isLively = _isAwake && IsLoaded && IsVisible && _figure != null && !LinuxUiPerformance.ReducedMotion && !LowEndPc.Processor;
        Stage.Still = !isLively;
        if (isLively)
            _calmDown.Start();
    }

    private void OnCalmDown(object? sender, EventArgs e)
    {
        _calmDown.Stop();
        Stage.Still = true;
    }

    public void Rest()
    {
        StopLoading();
        _calmDown.Stop();
        Show(null, null);
    }

    public void Return()
    {
        if (_figure == null && _picture == null && _load == null)
            Change();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        Stage.Stance = FacesRight ? TurnedInwards : -TurnedInwards;
        Side.ScaleX = FacesRight ? -1 : 1;
        Stage.SetActive(IsVisible, true);
        Return();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        Stage.SetActive(false, true);
        Rest();
    }

    private void OnVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        Stage.SetActive(IsLoaded && IsVisible, true);
        Stir();
    }

    private void StopLoading()
    {
        _load?.Cancel();
        _load = null;
    }

    private void Change()
    {
        StopLoading();
        Show(null, null);
        long userId = UserId;
        if (userId <= 0 || !IsLoaded)
            return;
        if (AvatarFigures.Find(userId) is { } figure)
            Show(figure, null);
        _ = PortableOverlay.RunAsync(this, () => LoadAsync(userId));
    }

    private async Task LoadAsync(long userId)
    {
        const string LOG_IDENT = "ChatFigure::LoadAsync";
        using CancellationTokenSource load = new();
        _load = load;
        try
        {
            AvatarFigure? figure = await AvatarFigures.LoadAsync(userId, load.Token);
            if (figure != null)
            {
                if (figure != _figure && !load.IsCancellationRequested)
                    Show(figure, null);
                return;
            }
            BitmapSource? picture = await AvatarCutouts.LoadAsync(userId, load.Token);
            if (picture == null)
            {
                await Task.Delay(TryAgainAfter, load.Token);
                picture = await AvatarCutouts.LoadAsync(userId, load.Token);
            }
            if (picture != null && !load.IsCancellationRequested)
                Show(null, picture);
        }
        catch (OperationCanceledException) when (load.IsCancellationRequested) { }
        catch (Exception ex)
        {
            App.Logger.WriteWarning(LOG_IDENT, "An avatar could not be shown: " + ex.Message);
        }
        finally
        {
            if (_load == load)
                _load = null;
        }
    }

    private void Show(AvatarFigure? figure, BitmapSource? picture)
    {
        bool arrives = _figure == null && _picture == null;
        _figure = figure;
        _picture = picture;
        Flat.Source = picture;
        Flat.Visibility = picture == null ? Visibility.Collapsed : Visibility.Visible;
        Stage.Visibility = figure == null ? Visibility.Hidden : Visibility.Visible;
        Stage.Show(figure?.Scene);
        Fit();
        if (figure == null && picture == null)
            Body.Opacity = 0;
        else if (picture != null || !arrives)
            Arrive();
        Stir();
    }

    private void OnStageShown(object? sender, EventArgs e) => Arrive();

    private void OnStageFailed(object? sender, string message)
    {
        const string LOG_IDENT = "ChatFigure::OnStageFailed";
        App.Logger.WriteWarning(LOG_IDENT, "An avatar could not be drawn: " + message);
        Show(null, AvatarCutouts.Find(UserId));
    }

    private void Arrive()
    {
        bool arrives = Body.Opacity == 0;
        Body.Opacity = 1;
        if (!arrives || LinuxUiPerformance.ReducedMotion)
            return;
        Place.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(FacesRight ? -28 : 28, 0, TimeSpan.FromMilliseconds(260)) { EasingFunction = Settle, FillBehavior = FillBehavior.Stop });
        Body.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180)) { FillBehavior = FillBehavior.Stop });
    }

    private void Fit()
    {
        double share = SizeShare;
        Width = ColumnWidth * share;
        Stage.Width = StageWidth * share;
        Stage.Height = Height = StageHeight * share;
        Stage.Margin = Overhang(Stage.Width, 0);
        if (_picture == null)
            return;
        double fit = share * Math.Min(PictureShare, Math.Min(StageHeight / _picture.Height, StageWidth / _picture.Width));
        Flat.Width = _picture.Width * fit;
        Flat.Height = _picture.Height * fit;
        Flat.Margin = Overhang(Flat.Width, FloorShare);
    }

    private Thickness Overhang(double width, double floor)
    {
        double side = Math.Min(0, (Width - width) / 2);
        return new Thickness(side, 0, side, StageHeight * SizeShare * floor);
    }

    public void React(ChatMood mood)
    {
        if (!IsVisible || _figure == null && _picture == null || LinuxUiPerformance.ReducedMotion)
            return;
        Stir();
        Squash.BeginAnimation(ScaleTransform.ScaleYProperty, CreateBounce());
        ShowMark(mood);
        if (_figure is { } figure)
            _ = PortableOverlay.RunAsync(this, () => PlayAsync(figure, mood));
    }

    private async Task PlayAsync(AvatarFigure figure, ChatMood mood)
    {
        if (await AvatarFigures.LoadEmoteAsync(mood, figure.IsClassic) is { } emote && figure == _figure)
            Stage.Play(emote, LongestEmote);
    }

    private static DoubleAnimationUsingKeyFrames CreateBounce()
    {
        DoubleAnimationUsingKeyFrames bounce = new() { Duration = TimeSpan.FromMilliseconds(360), FillBehavior = FillBehavior.Stop };
        bounce.KeyFrames.Add(new EasingDoubleKeyFrame(0.96, KeyTime.FromPercent(0.25), Settle));
        bounce.KeyFrames.Add(new EasingDoubleKeyFrame(1.03, KeyTime.FromPercent(0.6), Settle));
        bounce.KeyFrames.Add(new EasingDoubleKeyFrame(1, KeyTime.FromPercent(1), Settle));
        return bounce;
    }

    private void ShowMark(ChatMood mood)
    {
        SymbolRegular? symbol = mood switch
        {
            ChatMood.Wave => SymbolRegular.HandWave24,
            ChatMood.Laugh => SymbolRegular.EmojiLaugh24,
            ChatMood.Love => SymbolRegular.Heart24,
            ChatMood.Cheer => SymbolRegular.Sparkle24,
            ChatMood.Dance => SymbolRegular.MusicNote224,
            _ => null,
        };
        if (symbol == null)
            return;
        Mark.Symbol = symbol.Value;
        DoubleAnimationUsingKeyFrames fade = new() { Duration = TimeSpan.FromMilliseconds(1600), FillBehavior = FillBehavior.Stop };
        fade.KeyFrames.Add(new DiscreteDoubleKeyFrame(0, KeyTime.FromPercent(0)));
        fade.KeyFrames.Add(new LinearDoubleKeyFrame(1, KeyTime.FromPercent(0.12)));
        fade.KeyFrames.Add(new DiscreteDoubleKeyFrame(1, KeyTime.FromPercent(0.7)));
        fade.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromPercent(1)));
        Mark.BeginAnimation(OpacityProperty, fade);
        MarkPlace.BeginAnimation(
            TranslateTransform.YProperty,
            new DoubleAnimation(14, -6, TimeSpan.FromMilliseconds(1600)) { EasingFunction = Settle, FillBehavior = FillBehavior.Stop }
        );
    }
}
