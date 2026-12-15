using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using Voidstrap.UI.ViewModels;

namespace Voidstrap.UI.Elements.GameClient;

public partial class GameClientWindow
{
    private const double StepSlideDistance = 44.0;

    private static readonly Duration StepDuration = new(TimeSpan.FromMilliseconds(320));

    private static readonly string[] TourTextKeys =
    [
        nameof(Strings.GameClient_Tour_Play),
        nameof(Strings.GameClient_Tour_Tabs),
        nameof(Strings.GameClient_Tour_Profile),
        nameof(Strings.GameClient_Tour_Settings),
    ];

    private FrameworkElement[] _steps = [];
    private int _stepIndex;
    private bool _onboardingOpen;
    private bool _syncingOnboarding;
    private int _tourIndex = -1;

    private void StartGuides()
    {
        if (_closed)
            return;
        if (!App.State.Prop.GameClientOnboardingCompleted)
        {
            OpenOnboarding();
            return;
        }
        if (!App.State.Prop.GameClientTourCompleted)
        {
            StartTour();
            return;
        }
        ShowNativeHintIfNeeded();
    }

    private void StopGuides()
    {
        _onboardingOpen = false;
        _tourIndex = -1;
        foreach (FrameworkElement step in _steps)
        {
            step.BeginAnimation(OpacityProperty, null);
            step.RenderTransform = Transform.Identity;
        }
    }

    private void OpenOnboarding()
    {
        const string LOG_IDENT = "GameClientWindow::OpenOnboarding";
        App.Logger.WriteLine(LOG_IDENT, "Showing the Game Client onboarding");
        _steps = [StepWelcome, StepLanguage, StepMotion, StepLook, StepDone];
        OnboardingDots.Children.Clear();
        for (int index = 0; index < _steps.Length; index++)
            OnboardingDots.Children.Add(new Ellipse { Width = 8, Height = 8, Margin = new Thickness(4, 0, 4, 0) });
        SyncOnboardingControls();
        _onboardingOpen = true;
        _stepIndex = 0;
        foreach (FrameworkElement step in _steps)
            step.Visibility = Visibility.Collapsed;
        StepWelcome.Visibility = Visibility.Visible;
        UpdateOnboardingChrome();
        OnboardingLayer.Visibility = Visibility.Visible;
        OnboardingNext.Focus();
    }

    private void SyncOnboardingControls()
    {
        _syncingOnboarding = true;
        try
        {
            List<LanguageOption> languages = LanguageOption.CreateAll().Where(option => option.Id != LanguageOption.AutoTranslateId).ToList();
            LanguageCombo.ItemsSource = languages;
            string current = App.Settings.Prop.AutoTranslate ? Locale.DefaultLocale : App.Settings.Prop.Locale;
            LanguageCombo.SelectedItem = languages.FirstOrDefault(option => option.Id == current) ?? languages.FirstOrDefault();
            OnboardingReducedMotion.IsChecked = App.Settings.Prop.GameClientReducedMotion;
            ScaleSlider.Value = Math.Clamp(App.Settings.Prop.GameClientScale, 0.8, 1.25);
            UpdateLookChoices();
        }
        finally
        {
            _syncingOnboarding = false;
        }
    }

    private void UpdateLookChoices()
    {
        bool light = App.Settings.Prop.Theme2.GetFinal() == Theme.Light;
        ThemeDarkButton.Tag = light ? null : "Active";
        ThemeLightButton.Tag = light ? "Active" : null;
        bool solid = App.Settings.Prop.GameClientCardStyle == GameClientCardStyle.Solid;
        StyleGlassButton.Tag = solid ? null : "Active";
        StyleSolidButton.Tag = solid ? "Active" : null;
        ScaleValueText.Text = ScaleSlider.Value.ToString("P0", Locale.CurrentCulture);
    }

    private void UpdateOnboardingChrome()
    {
        bool last = _stepIndex == _steps.Length - 1;
        OnboardingBack.Visibility = _stepIndex == 0 ? Visibility.Collapsed : Visibility.Visible;
        OnboardingSkip.Visibility = last ? Visibility.Collapsed : Visibility.Visible;
        OnboardingNext.SetBinding(
            ContentProperty,
            new System.Windows.Data.Binding(last ? $"[{nameof(Strings.Ui_Home_DoneEditingLayout)}]" : $"[{nameof(Strings.Common_Navigation_Next)}]")
            {
                Source = LocalizedStrings.Instance,
                Mode = System.Windows.Data.BindingMode.OneWay,
            }
        );
        for (int index = 0; index < OnboardingDots.Children.Count; index++)
        {
            if (OnboardingDots.Children[index] is Ellipse dot)
            {
                dot.SetResourceReference(Shape.FillProperty, index == _stepIndex ? "GcAccentBrush" : "GcBorderBrush");
                dot.Width = index == _stepIndex ? 20 : 8;
            }
        }
    }

    private void ShowStep(int index)
    {
        if (index < 0 || index >= _steps.Length || index == _stepIndex)
            return;
        int direction = index > _stepIndex ? 1 : -1;
        FrameworkElement outgoing = _steps[_stepIndex];
        FrameworkElement incoming = _steps[index];
        _stepIndex = index;
        UpdateOnboardingChrome();
        if (ReducedMotion)
        {
            outgoing.Visibility = Visibility.Collapsed;
            incoming.BeginAnimation(OpacityProperty, null);
            incoming.Opacity = 1;
            incoming.RenderTransform = Transform.Identity;
            incoming.Visibility = Visibility.Visible;
            return;
        }
        CubicEase ease = new() { EasingMode = EasingMode.EaseOut };
        TranslateTransform outgoingShift = new();
        outgoing.RenderTransform = outgoingShift;
        DoubleAnimation outgoingFade = new(1.0, 0.0, StepDuration) { EasingFunction = ease };
        outgoingFade.Completed += OutgoingStep_Completed;
        outgoing.Tag = "Leaving";
        outgoing.BeginAnimation(OpacityProperty, outgoingFade);
        outgoingShift.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(0.0, -StepSlideDistance * direction, StepDuration) { EasingFunction = ease });
        TranslateTransform incomingShift = new(StepSlideDistance * direction, 0);
        incoming.Tag = null;
        incoming.RenderTransform = incomingShift;
        incoming.Opacity = 0;
        incoming.Visibility = Visibility.Visible;
        incoming.BeginAnimation(OpacityProperty, new DoubleAnimation(0.0, 1.0, StepDuration) { EasingFunction = ease });
        incomingShift.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(StepSlideDistance * direction, 0.0, StepDuration) { EasingFunction = ease });
    }

    private void OutgoingStep_Completed(object? sender, EventArgs e)
    {
        foreach (FrameworkElement step in _steps)
        {
            if (Equals(step.Tag, "Leaving") && !ReferenceEquals(step, _steps[_stepIndex]))
            {
                step.Tag = null;
                step.BeginAnimation(OpacityProperty, null);
                step.Opacity = 1;
                step.RenderTransform = Transform.Identity;
                step.Visibility = Visibility.Collapsed;
            }
        }
    }

    private void OnboardingNext_Click(object sender, RoutedEventArgs e)
    {
        if (_stepIndex >= _steps.Length - 1)
            CompleteOnboarding();
        else
            ShowStep(_stepIndex + 1);
    }

    private void OnboardingBack_Click(object sender, RoutedEventArgs e) => ShowStep(_stepIndex - 1);

    private void OnboardingSkip_Click(object sender, RoutedEventArgs e) => CompleteOnboarding();

    private void CompleteOnboarding()
    {
        if (!_onboardingOpen)
            return;
        _onboardingOpen = false;
        OnboardingLayer.Visibility = Visibility.Collapsed;
        App.State.Prop.GameClientOnboardingCompleted = true;
        App.State.SaveDeferred();
        App.Settings.SaveDeferred();
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(StartGuides));
    }

    private void LanguageCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingOnboarding || LanguageCombo.SelectedItem is not LanguageOption option)
            return;
        if (!App.Settings.Prop.AutoTranslate && App.Settings.Prop.Locale == option.Id)
            return;
        App.Settings.Prop.AutoTranslate = false;
        App.Settings.Prop.Locale = option.Id;
        App.Settings.Save();
        Locale.Set(option.Id);
    }

    private void OnboardingReducedMotion_Changed(object sender, RoutedEventArgs e)
    {
        if (_syncingOnboarding)
            return;
        SetReducedMotion(OnboardingReducedMotion.IsChecked == true);
    }

    private void ThemeDark_Click(object sender, RoutedEventArgs e) => SetTheme(Theme.Dark);

    private void ThemeLight_Click(object sender, RoutedEventArgs e) => SetTheme(Theme.Light);

    private void SetTheme(Theme theme)
    {
        if (App.Settings.Prop.Theme2 == theme)
            return;
        App.Settings.Prop.Theme2 = theme;
        App.Settings.SaveDeferred();
        foreach (Voidstrap.UI.Elements.Base.WpfUiWindow window in Application.Current.Windows.OfType<Voidstrap.UI.Elements.Base.WpfUiWindow>().ToArray())
            window.ApplyTheme();
        ApplyPalette();
        UpdateLookChoices();
    }

    private void StyleGlass_Click(object sender, RoutedEventArgs e) => SetCardStyle(GameClientCardStyle.Glass);

    private void StyleSolid_Click(object sender, RoutedEventArgs e) => SetCardStyle(GameClientCardStyle.Solid);

    private void SetCardStyle(GameClientCardStyle style)
    {
        App.Settings.Prop.GameClientCardStyle = style;
        App.Settings.SaveDeferred();
        ApplyPalette();
        UpdateLookChoices();
    }

    private void ScaleSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (ScaleValueText == null)
            return;
        ScaleValueText.Text = e.NewValue.ToString("P0", Locale.CurrentCulture);
        if (_syncingOnboarding)
            return;
        App.Settings.Prop.GameClientScale = Math.Round(e.NewValue, 2);
        ApplyScale();
    }

    private void StartTour()
    {
        const string LOG_IDENT = "GameClientWindow::StartTour";
        App.Logger.WriteLine(LOG_IDENT, "Starting the Game Client tour");
        ShowTab(_tabButtons[0]);
        _tourIndex = 0;
        TourLayer.Visibility = Visibility.Visible;
        RefreshTourText();
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(PositionTour));
        TourNext.Focus();
    }

    private FrameworkElement? TourTarget => _tourIndex switch
    {
        0 => PlayCard,
        1 => TabsScroll,
        2 => ProfileButton,
        3 => SettingsButton,
        _ => null,
    };

    private void RefreshTourText()
    {
        if (_tourIndex < 0 || _tourIndex >= TourTextKeys.Length)
            return;
        TourStepText.Text = string.Format(Locale.CurrentCulture, Strings.GameClient_Tour_Step, _tourIndex + 1, TourTextKeys.Length);
        TourText.Text = LocalizedStrings.Instance[TourTextKeys[_tourIndex]];
        TourNext.Content = _tourIndex == TourTextKeys.Length - 1 ? Strings.Ui_Home_DoneEditingLayout : Strings.Common_Navigation_Next;
    }

    private void PositionTour()
    {
        if (_closed || TourTarget is not { } target || !target.IsVisible || target.ActualWidth <= 0)
            return;
        Point origin = target.TranslatePoint(new Point(), TourCanvas);
        Point corner = target.TranslatePoint(new Point(target.ActualWidth, target.ActualHeight), TourCanvas);
        double left = Math.Min(origin.X, corner.X) - 6;
        double top = Math.Min(origin.Y, corner.Y) - 6;
        double width = Math.Abs(corner.X - origin.X) + 12;
        double height = Math.Abs(corner.Y - origin.Y) + 12;
        Canvas.SetLeft(TourHighlight, left);
        Canvas.SetTop(TourHighlight, top);
        TourHighlight.Width = width;
        TourHighlight.Height = height;
        TourTip.UpdateLayout();
        double tipWidth = TourTip.ActualWidth > 0 ? TourTip.ActualWidth : TourTip.Width;
        double tipHeight = TourTip.ActualHeight;
        double canvasWidth = TourCanvas.ActualWidth;
        double canvasHeight = TourCanvas.ActualHeight;
        double tipTop = top + height + 10;
        if (tipTop + tipHeight > canvasHeight - 8)
            tipTop = Math.Max(8, top - tipHeight - 10);
        double tipLeft = Math.Clamp(left + width / 2 - tipWidth / 2, 8, Math.Max(8, canvasWidth - tipWidth - 8));
        Canvas.SetLeft(TourTip, tipLeft);
        Canvas.SetTop(TourTip, tipTop);
        if (!ReducedMotion)
            TourTip.BeginAnimation(OpacityProperty, new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(110)));
    }

    private void TourNext_Click(object sender, RoutedEventArgs e)
    {
        if (_tourIndex >= TourTextKeys.Length - 1)
        {
            CompleteTour();
            return;
        }
        _tourIndex++;
        RefreshTourText();
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(PositionTour));
    }

    private void TourSkip_Click(object sender, RoutedEventArgs e) => CompleteTour();

    private void CompleteTour()
    {
        _tourIndex = -1;
        TourLayer.Visibility = Visibility.Collapsed;
        App.State.Prop.GameClientTourCompleted = true;
        App.State.SaveDeferred();
        ShowNativeHintIfNeeded();
    }

    private void ShowNativeHintIfNeeded()
    {
        NativeHintCard.Visibility = App.State.Prop.GameClientNativeHintDismissed ? Visibility.Collapsed : Visibility.Visible;
    }

    private void NativeHintKeep_Click(object sender, RoutedEventArgs e)
    {
        App.State.Prop.GameClientNativeHintDismissed = true;
        App.State.SaveDeferred();
        NativeHintCard.Visibility = Visibility.Collapsed;
    }

    private void NativeHintUseNative_Click(object sender, RoutedEventArgs e)
    {
        App.State.Prop.GameClientNativeHintDismissed = true;
        App.State.SaveDeferred();
        LauncherUi.SwitchTo(LauncherUiMode.Native);
    }
}
