using System;
using System.CodeDom.Compiler;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Forms;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Shell;
using System.Windows.Threading;
using Voidstrap.Extensions;
using Voidstrap.UI.Elements.Base;
using Voidstrap.UI.Elements.Bootstrapper.Base;
using Voidstrap.UI.Elements.Settings;
using Voidstrap.UI.ViewModels.Bootstrapper;
using Wpf.Ui.Appearance;

namespace Voidstrap.UI.Elements.Bootstrapper;

public partial class FluentDialog : WpfUiWindow, IBootstrapperDialog
{
    private readonly FluentDialogViewModel _viewModel;

    private bool _isClosing;

    private Window? _mainWindow;

    public Voidstrap.Bootstrapper? Bootstrapper { get; set; }

    public string? CustomBackgroundPath { get; set; }

    public string Message
    {
        get
        {
            return _viewModel.Message;
        }
        set
        {
            SetProperty(nameof(Message), value, delegate (string v)
            {
                _viewModel.Message = v;
            });
        }
    }

    public ProgressBarStyle ProgressStyle
    {
        get
        {
            if (!_viewModel.ProgressIndeterminate)
            {
                return ProgressBarStyle.Continuous;
            }
            return ProgressBarStyle.Marquee;
        }
        set
        {
            SetProperty("ProgressIndeterminate", value == ProgressBarStyle.Marquee, delegate (bool v)
            {
                _viewModel.ProgressIndeterminate = v;
            });
        }
    }

    public int ProgressMaximum
    {
        get
        {
            return _viewModel.ProgressMaximum;
        }
        set
        {
            SetProperty(nameof(ProgressMaximum), value, delegate (int v)
            {
                _viewModel.ProgressMaximum = v;
            });
        }
    }

    public int ProgressValue
    {
        get
        {
            return _viewModel.ProgressValue;
        }
        set
        {
            SetProperty(nameof(ProgressValue), value, delegate (int v)
            {
                _viewModel.ProgressValue = v;
            });
        }
    }

    public TaskbarItemProgressState TaskbarProgressState
    {
        get
        {
            return _viewModel.TaskbarProgressState;
        }
        set
        {
            SetProperty(nameof(TaskbarProgressState), value, delegate (TaskbarItemProgressState v)
            {
                _viewModel.TaskbarProgressState = v;
            });
        }
    }

    public double TaskbarProgressValue
    {
        get
        {
            return _viewModel.TaskbarProgressValue;
        }
        set
        {
            SetProperty(nameof(TaskbarProgressValue), value, delegate (double v)
            {
                _viewModel.TaskbarProgressValue = v;
            });
        }
    }

    public Action? CancelCallback { get; set; }

    public bool CancelEnabled
    {
        get
        {
            return _viewModel.CancelEnabled;
        }
        set
        {
            _viewModel.CancelEnabled = value;
            _viewModel.OnPropertyChanged(nameof(CancelEnabled));
            _viewModel.OnPropertyChanged("CancelButtonVisibility");
        }
    }

    private void ApplyScale()
    {
        double f = App.Settings.Prop.BootstrapperScale switch
        {
            Voidstrap.Enums.BootstrapperScale.Compact => 0.85,
            Voidstrap.Enums.BootstrapperScale.Large => 1.18,
            _ => 1.0
        };
        ContentScale.ScaleX = f;
        ContentScale.ScaleY = f;
        base.Width = 500.0 * f;
        base.Height = 280.0 * f;
    }

    public FluentDialog(bool aero)
    {
        InitializeComponent();
        if (Voidstrap.Utility.Platform.IsWindows)
            Surface.MouseLeftButtonDown += OnSurfaceMouseLeftButtonDown;
        else
            Surface.Children.Insert(
                Surface.Children.IndexOf(GlassTint) + 1,
                new Wpf.Ui.Controls.TitleBar
                {
                    VerticalAlignment = VerticalAlignment.Top,
                    CanMaximize = false,
                    ShowClose = false,
                    ShowMaximize = false,
                    ShowMinimize = false,
                }
            );
        _viewModel = new FluentDialogViewModel(this, aero);
        base.DataContext = _viewModel;
        ApplyScale();
        _mainWindow = System.Windows.Application.Current.Windows.OfType<MainWindow>().FirstOrDefault();
        if (BootstrapperPreview.HidesSettings)
        {
            _mainWindow?.Hide();
        }
        AudioPlayerHelper.PlayStartupAudio();
        base.Title = App.Settings.Prop.BootstrapperTitle;
        base.Icon = Voidstrap.Extensions.IconEx.GetBootstrapperWindowIcon();
        if (aero)
        {
            if (Voidstrap.UI.LinuxGlassBackdrop.IsSupported)
            {
                base.AllowsTransparency = false;
                base.WindowBackdropType = Wpf.Ui.Appearance.BackgroundType.None;
                Voidstrap.UI.LinuxGlassBackdrop.Attach(this, BackgroundImage);
            }
            else
            {
                if (Voidstrap.Utility.Platform.IsWindows)
                {
                    base.AllowsTransparency = false;
                }
                Voidstrap.UI.WindowBackdrop.SetOverride(this, Voidstrap.Models.BackdropType.Aero, forceOpaque: false);
            }
            if (!Voidstrap.Utility.Platform.IsWindows)
            {
                GlassTint.Visibility = Visibility.Visible;
                base.LocationChanged += OnLocationChanged;
                base.SizeChanged += OnSizeChanged;
                base.Loaded += OnLoaded;
            }
        }
        else
        {
            base.WindowBackdropType = Voidstrap.UI.LinuxGlassBackdrop.IsSupported
                ? Wpf.Ui.Appearance.BackgroundType.None
                : Wpf.Ui.Appearance.BackgroundType.Mica;
            if (Voidstrap.Utility.Platform.IsWindows)
            {
                Voidstrap.UI.WindowBackdrop.SetOverride(this, null, forceOpaque: true);
            }
        }
        string? text = Directory.Exists(Paths.Media) ? Directory.GetFiles(Paths.Media, "bootstrapper_bg.*").FirstOrDefault() : null;
        if (text != null)
        {
            CustomBackgroundPath = text;
        }
        SetBackgroundImage();
        BackgroundEvents.BackgroundChanged += OnBackgroundEventsChanged;
        base.Closed += OnFluentDialogClosed;
        Voidstrap.UI.WindowSystemMenu.Disable(this);
    }

    private void OnSurfaceMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed)
            DragMove();
    }

    private void OnDetailVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is true)
            FadeUp(DetailText, _titleShownAt - Environment.TickCount64);
    }

    private const int FadeUpMs = 300;

    private long _titleShownAt;

    internal void ShowJoining(string message)
    {
        (string oldTitle, string oldDetails) = SplitStatus(Message);
        (string title, string details) = SplitStatus(message);
        if (title != oldTitle)
        {
            _titleShownAt = Environment.TickCount64 + FadeUpMs;
            FadeUp(StatusText);
        }
        Message = message;
        if (details.Length > 0 && oldDetails.Length > 0 && details != oldDetails)
            FadeUp(DetailText, _titleShownAt - Environment.TickCount64);
    }

    private static (string Title, string Details) SplitStatus(string? message)
    {
        string[] lines = (message ?? "").Split('\n', 2);
        return (lines[0], lines.Length > 1 ? lines[1] : "");
    }

    private static void FadeUp(TextBlock text, long delayMs = 0)
    {
        TimeSpan delay = TimeSpan.FromMilliseconds(Math.Max(0, delayMs));
        TranslateTransform shift = new(0, 8);
        text.RenderTransform = shift;
        text.BeginAnimation(OpacityProperty, CreateFade(0, 1, delay));
        shift.BeginAnimation(TranslateTransform.YProperty, CreateFade(8, 0, delay));
    }

    private static DoubleAnimationUsingKeyFrames CreateFade(double from, double to, TimeSpan delay)
    {
        DoubleAnimationUsingKeyFrames fade = new();
        fade.KeyFrames.Add(new DiscreteDoubleKeyFrame(from, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        fade.KeyFrames.Add(new DiscreteDoubleKeyFrame(from, KeyTime.FromTimeSpan(delay)));
        fade.KeyFrames.Add(
            new EasingDoubleKeyFrame(to, KeyTime.FromTimeSpan(delay + TimeSpan.FromMilliseconds(FadeUpMs)), new CubicEase { EasingMode = EasingMode.EaseOut })
        );
        return fade;
    }

    private void OnBackgroundEventsChanged(string? path)
    {
        ((DispatcherObject)this).Dispatcher.BeginInvoke((Action)delegate
        {
            _ = ChangeBackgroundAsync(path);
        });
    }

    private void OnFluentDialogClosed(object? sender, EventArgs e)
    {
        BackgroundEvents.BackgroundChanged -= OnBackgroundEventsChanged;
        base.Closed -= OnFluentDialogClosed;
        DetailText.IsVisibleChanged -= OnDetailVisibleChanged;
        Surface.MouseLeftButtonDown -= OnSurfaceMouseLeftButtonDown;
        base.LocationChanged -= OnLocationChanged;
        base.SizeChanged -= OnSizeChanged;
        base.Loaded -= OnLoaded;
        Voidstrap.UI.WindowBackdrop.ClearOverride(this);
        BackgroundManager.Cancel(BackgroundImage);
        _mainWindow = System.Windows.Application.Current.Windows.OfType<MainWindow>().FirstOrDefault();
        if (BootstrapperPreview.HidesSettings)
        {
            _mainWindow?.Show();
        }
        AudioPlayerHelper.StopAudio();
    }

    private void OnLocationChanged(object? sender, EventArgs e)
    {
        UpdateGlassParallax();
    }

    private void OnSizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateGlassParallax();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        UpdateGlassParallax();
    }

    private void UpdateGlassParallax()
    {
        //IL_000a: Unknown result type (might be due to invalid IL or missing references)
        //IL_000f: Unknown result type (might be due to invalid IL or missing references)
        if (GlassTintTransform == null)
        {
            return;
        }
        try
        {
            Rect workArea = Voidstrap.Utility.ScreenMetrics.WorkArea;
            double num = base.Left + base.Width / 2.0;
            double num2 = base.Top + base.Height / 2.0;
            double num3 = workArea.Left + workArea.Width / 2.0;
            double num4 = workArea.Top + workArea.Height / 2.0;
            GlassTintTransform.X = Math.Clamp((num3 - num) * 1.0, -280.0, 280.0);
            GlassTintTransform.Y = Math.Clamp((num4 - num2) * 1.0, -280.0, 280.0);
        }
        catch
        {
        }
    }

    private void SetBackgroundImage()
    {
        _ = BackgroundManager.SetBackgroundAsync(BackgroundImage, CustomBackgroundPath);
    }

    public async Task ChangeBackgroundAsync(string? newPath)
    {
        CustomBackgroundPath = newPath;
        await BackgroundManager.SetBackgroundAsync(BackgroundImage, CustomBackgroundPath);
    }

    private void UiWindow_Closing(object sender, CancelEventArgs e)
    {
        if (!_isClosing && !BootstrapperPreview.IsActive)
        {
            try { CancelCallback?.Invoke(); } catch { }
            Bootstrapper?.Cancel();
            e.Cancel = true;
        }
    }

    public void ShowBootstrapper()
    {
        this.ShowOwnedDialog();
    }

    public void CloseBootstrapper()
    {
        _isClosing = true;
        ((DispatcherObject)this).Dispatcher.InvokeAsync((Action)base.Close, (DispatcherPriority)4);
    }

    public void ShowSuccess(string message, Action? callback = null)
    {
        BaseFunctions.ShowSuccess(message, callback);
    }

    private void SetProperty<T>(string propertyName, T value, Action<T> setter)
    {
        setter(value);
        _viewModel.OnPropertyChanged(propertyName);
    }
}
