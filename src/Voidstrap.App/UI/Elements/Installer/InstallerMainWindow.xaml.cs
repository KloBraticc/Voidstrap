using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Navigation;
using System.Windows.Shapes;
using Voidstrap.UI.Elements.Base;
using Voidstrap.UI.Elements.Dialogs;
using Voidstrap.UI.Elements.Installer.Pages;
using Voidstrap.UI.ViewModels.Installer;
using Wpf.Ui.Controls.Interfaces;
using Wpf.Ui.Mvvm.Contracts;

namespace Voidstrap.UI.Elements.Installer;

public partial class MainWindow : WpfUiWindow, INavigationWindow
{
    private const string CurrentStepBrushKey = "SystemAccentBrush";

    private const string OtherStepBrushKey = "TextFillColorDisabledBrush";

    internal readonly MainWindowViewModel _viewModel = new MainWindowViewModel();

    private readonly List<Type> _pages = CreatePages();

    private readonly DoubleAnimation _pageFadeIn = new(0, 1, TimeSpan.FromMilliseconds(140))
    {
        FillBehavior = FillBehavior.Stop,
        EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
    };

    private readonly DoubleAnimation _importFadeOut = new(0, TimeSpan.FromMilliseconds(120));

    private Type _currentPage = typeof(InstallPage);

    private DateTimeOffset _lastNavigation = DateTimeOffset.Now;

    private DependencyObject? _linuxTextContent;

    private Action<string>? _importChosen;

    private bool _navigating;

    private bool _fadePending;

    public Func<bool>? NextPageCallback;

    public Func<Task<bool>>? NextPageAsyncCallback;

    public Action? CancelCallback;

    public NextAction CloseAction;

    public bool Finished => _currentPage == _pages[^1];

    public MainWindow()
    {
        const string LOG_IDENT = "MainWindow::MainWindow";
        App.Logger.WriteLine(LOG_IDENT, "Initializing installer window");
        _viewModel.SetButtonEnabled("next", true);
        _viewModel.CloseWindowRequest += OnCloseWindowRequest;
        _viewModel.NextPageRequest += OnNextPageRequest;
        DataContext = _viewModel;
        InitializeComponent();
        NavigationSoundSuppressor.Attach(RootFrame);
        _importFadeOut.Completed += ImportFadeOut_Completed;
        Closing += MainWindow_Closing;
        Closed += MainWindow_Closed;
        if (Voidstrap.Utility.Platform.UsesPortableUi)
            RootFrame.SizeChanged += RootFrame_SizeChanged;
        BuildStepDots();
        ShowStep(_currentPage);
    }

    private static List<Type> CreatePages()
    {
        List<Type> pages = [typeof(InstallPage)];
        if (Voidstrap.Utility.Platform.IsWindows)
            pages.Add(typeof(PersonalizePage));
        pages.Add(typeof(CompletionPage));
        return pages;
    }

    private static string HeadingFor(Type pageType)
    {
        if (pageType == typeof(PersonalizePage))
            return Strings.Installer_Personalize_Title;
        if (pageType == typeof(CompletionPage))
            return Strings.Installer_Done_Title;
        return Strings.Installer_Install_Title;
    }

    private void BuildStepDots()
    {
        StepDots.Children.Clear();
        for (int i = 0; i < _pages.Count; i++)
        {
            StepDots.Children.Add(new Ellipse
            {
                Width = 8,
                Height = 8,
                Margin = new Thickness(i == 0 ? 0 : 6, 0, 0, 0),
            });
        }
    }

    private void ShowStep(Type pageType)
    {
        int index = Math.Max(0, _pages.IndexOf(pageType));
        bool lastStep = index == _pages.Count - 1;
        _viewModel.SetStep(HeadingFor(pageType), lastStep);
        _viewModel.SetNextButtonText(lastStep ? Strings.Common_Close : Strings.Common_Navigation_Next);
        for (int i = 0; i < StepDots.Children.Count; i++)
        {
            if (StepDots.Children[i] is Ellipse dot)
                dot.SetResourceReference(Shape.FillProperty, i == index ? CurrentStepBrushKey : OtherStepBrushKey);
        }
    }

    private void OnCloseWindowRequest(object? sender, EventArgs e)
    {
        CloseWindow();
    }

    private async void OnNextPageRequest(object? sender, EventArgs e)
    {
        const string LOG_IDENT = "MainWindow::OnNextPageRequest";
        if (_navigating || (DateTimeOffset.Now - _lastNavigation).TotalMilliseconds < 500.0)
            return;
        try
        {
            await NextPageAsync();
            _lastNavigation = DateTimeOffset.Now;
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            App.Logger.WriteException(LOG_IDENT, ex);
        }
    }

    private async Task NextPageAsync()
    {
        _navigating = true;
        _viewModel.SetButtonEnabled("next", false);
        try
        {
            bool proceed = NextPageAsyncCallback is not null
                ? await NextPageAsyncCallback()
                : NextPageCallback?.Invoke() ?? true;
            if (!proceed)
                return;
            _viewModel.SetButtonEnabled("next", true);
            int index = _pages.IndexOf(_currentPage);
            if (index >= _pages.Count - 1)
            {
                CloseWindow();
                return;
            }
            Navigate(_pages[index + 1]);
        }
        catch
        {
            _viewModel.SetButtonEnabled("next", true);
            throw;
        }
        finally
        {
            _navigating = false;
        }
    }

    private void MainWindow_Closing(object? sender, CancelEventArgs e)
    {
        if (App.LaunchSettings.WindowAuditFlag.Active)
            return;
        if (!Finished && Frontend.ShowMessageBox(Strings.Installer_ShouldCancel, MessageBoxImage.Exclamation, MessageBoxButton.YesNo) != MessageBoxResult.Yes)
        {
            e.Cancel = true;
            return;
        }
        CancelCallback?.Invoke();
    }

    private void MainWindow_Closed(object? sender, EventArgs e)
    {
        NavigationSoundSuppressor.Detach(RootFrame);
        _fadePending = false;
        RootFrame.BeginAnimation(OpacityProperty, null);
        _importFadeOut.Completed -= ImportFadeOut_Completed;
        ReleaseImport();
        Closing -= MainWindow_Closing;
        Closed -= MainWindow_Closed;
        _viewModel.CloseWindowRequest -= OnCloseWindowRequest;
        _viewModel.NextPageRequest -= OnNextPageRequest;
        RootFrame.Navigated -= RootFrame_Navigated;
        RootFrame.SizeChanged -= RootFrame_SizeChanged;
        ImportOverlay.MouseLeftButtonDown -= ImportOverlay_MouseLeftButtonDown;
        _linuxTextContent = null;
        RootFrame.Content = null;
        NextPageCallback = null;
        NextPageAsyncCallback = null;
        CancelCallback = null;
        DataContext = null;
    }

    public void SetNextButtonText(string text)
    {
        _viewModel.SetNextButtonText(text);
    }

    public void SetButtonEnabled(string type, bool state)
    {
        _viewModel.SetButtonEnabled(type, state);
    }

    public bool IsCurrentPage(object page) => page.GetType() == _currentPage;

    public Frame GetFrame()
    {
        return RootFrame;
    }

    public INavigation GetNavigation()
    {
        return RootNavigation;
    }

    public bool Navigate(Type pageType)
    {
        if (pageType == _currentPage && RootFrame.Content?.GetType() == pageType)
            return false;
        _fadePending = IsLoaded && pageType != _currentPage;
        _currentPage = pageType;
        NextPageCallback = null;
        NextPageAsyncCallback = null;
        CancelCallback = null;
        ShowStep(pageType);
        bool navigated = RootNavigation.Navigate(pageType);
        if (!navigated)
            _fadePending = false;
        return navigated;
    }

    public void SetPageService(IPageService pageService)
    {
        RootNavigation.PageService = pageService;
    }

    public void ShowWindow()
    {
        Show();
    }

    public void CloseWindow()
    {
        Close();
    }

    public void ShowBootstrapperImport(Action<string> chosen)
    {
        ReleaseImport();
        _importChosen = chosen;
        BootstrapperImportDialog view = new();
        view.CloseRequested += Import_CloseRequested;
        view.SourceChosen += Import_SourceChosen;
        ImportHost.Content = view;
        ImportOverlay.BeginAnimation(OpacityProperty, null);
        ImportOverlay.IsHitTestVisible = true;
        ImportOverlay.Visibility = Visibility.Visible;
        if (MotionReduced)
        {
            ImportOverlay.Opacity = 1;
            return;
        }
        Play(ImportOverlay, OpacityProperty, 0, 1, 160);
        Play(ImportPanelScale, ScaleTransform.ScaleXProperty, 0.96, 1, 220);
        Play(ImportPanelScale, ScaleTransform.ScaleYProperty, 0.96, 1, 220);
    }

    private void Import_CloseRequested(object? sender, EventArgs e)
    {
        CloseImport();
    }

    private void Import_SourceChosen(object? sender, string source)
    {
        Action<string>? chosen = _importChosen;
        _importChosen = null;
        CloseImport();
        chosen?.Invoke(source);
    }

    private void ImportOverlay_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (ReferenceEquals(e.OriginalSource, ImportOverlay))
            CloseImport();
    }

    private void CloseImport()
    {
        if (ImportOverlay.Visibility != Visibility.Visible)
            return;
        _importChosen = null;
        ImportOverlay.IsHitTestVisible = false;
        if (MotionReduced)
        {
            FinishImportClose();
            return;
        }
        ImportOverlay.BeginAnimation(OpacityProperty, _importFadeOut);
    }

    private void ImportFadeOut_Completed(object? sender, EventArgs e)
    {
        if (!ImportOverlay.IsHitTestVisible)
            FinishImportClose();
    }

    private void FinishImportClose()
    {
        ImportOverlay.BeginAnimation(OpacityProperty, null);
        ImportOverlay.Opacity = 1;
        ImportOverlay.Visibility = Visibility.Collapsed;
        ImportOverlay.IsHitTestVisible = true;
        ReleaseImport();
    }

    private void ReleaseImport()
    {
        _importChosen = null;
        if (ImportHost.Content is not BootstrapperImportDialog view)
            return;
        view.CloseRequested -= Import_CloseRequested;
        view.SourceChosen -= Import_SourceChosen;
        view.Release();
        ImportHost.Content = null;
    }

    private static void Play(IAnimatable target, DependencyProperty property, double from, double to, int milliseconds)
    {
        DoubleAnimation animation = new(from, to, TimeSpan.FromMilliseconds(milliseconds))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        };
        target.BeginAnimation(property, animation);
    }

    private static bool MotionReduced =>
        !SystemParameters.ClientAreaAnimation
        || (Voidstrap.Utility.Platform.UsesLinuxHost && LinuxUiPerformance.ReducedMotion);

    private void RootFrame_Navigated(object sender, NavigationEventArgs e)
    {
        bool fade = _fadePending;
        _fadePending = false;
        if (fade && !MotionReduced)
            RootFrame.BeginAnimation(OpacityProperty, _pageFadeIn);
        if (Voidstrap.Utility.Platform.UsesPortableUi && e.Content is DependencyObject content)
        {
            _linuxTextContent = content;
            LinuxTextGuard.AttachOwner(content, this);
        }
    }

    private void RootFrame_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.WidthChanged && _linuxTextContent != null)
            LinuxTextGuard.CorrectOwner(_linuxTextContent, this);
    }
}
