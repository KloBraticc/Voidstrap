using System.Windows;
using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;

namespace Voidstrap.UI.ViewModels.Installer;

public class MainWindowViewModel : NotifyPropertyChangedViewModel
{
    public MainWindowViewModel()
    {
        NextPageCommand = new RelayCommand(NextPage);
        BackPageCommand = new RelayCommand(BackPage);
        CloseWindowCommand = new RelayCommand(CloseWindow);
    }

    public string NextButtonText { get; private set; } = string.Empty;

    public bool NextButtonEnabled { get; private set; }

    public string StepHeading { get; private set; } = string.Empty;

    public Visibility CloseButtonVisibility { get; private set; } = Visibility.Visible;

    public Visibility BackButtonVisibility { get; private set; } = Visibility.Collapsed;

    public int ButtonWidth { get; } = Locale.CurrentCulture.Name.StartsWith("bg", StringComparison.Ordinal) ? 112 : 96;

    public ICommand NextPageCommand { get; }

    public ICommand BackPageCommand { get; }

    public ICommand CloseWindowCommand { get; }

    public event EventHandler? NextPageRequest;

    public event EventHandler? BackPageRequest;

    public event EventHandler? CloseWindowRequest;

    public void SetStep(string heading, bool canGoBack, bool lastStep)
    {
        StepHeading = heading;
        CloseButtonVisibility = lastStep ? Visibility.Collapsed : Visibility.Visible;
        BackButtonVisibility = canGoBack ? Visibility.Visible : Visibility.Collapsed;
        OnPropertyChanged(nameof(StepHeading));
        OnPropertyChanged(nameof(CloseButtonVisibility));
        OnPropertyChanged(nameof(BackButtonVisibility));
    }

    public void SetButtonEnabled(string type, bool state)
    {
        if (type != "next")
            return;
        NextButtonEnabled = state;
        OnPropertyChanged(nameof(NextButtonEnabled));
    }

    public void SetNextButtonText(string text)
    {
        NextButtonText = text;
        OnPropertyChanged(nameof(NextButtonText));
    }

    private void BackPage()
    {
        BackPageRequest?.Invoke(this, EventArgs.Empty);
    }

    private void NextPage()
    {
        NextPageRequest?.Invoke(this, EventArgs.Empty);
    }

    private void CloseWindow()
    {
        CloseWindowRequest?.Invoke(this, EventArgs.Empty);
    }
}
