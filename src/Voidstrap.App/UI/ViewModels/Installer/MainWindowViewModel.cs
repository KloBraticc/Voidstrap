using System.Windows;
using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;

namespace Voidstrap.UI.ViewModels.Installer;

public class MainWindowViewModel : NotifyPropertyChangedViewModel
{
    public MainWindowViewModel()
    {
        NextPageCommand = new RelayCommand(NextPage);
        CloseWindowCommand = new RelayCommand(CloseWindow);
    }

    public string NextButtonText { get; private set; } = string.Empty;

    public bool NextButtonEnabled { get; private set; }

    public string StepHeading { get; private set; } = string.Empty;

    public Visibility CloseButtonVisibility { get; private set; } = Visibility.Visible;

    public int ButtonWidth { get; } = Locale.CurrentCulture.Name.StartsWith("bg", StringComparison.Ordinal) ? 112 : 96;

    public ICommand NextPageCommand { get; }

    public ICommand CloseWindowCommand { get; }

    public event EventHandler? NextPageRequest;

    public event EventHandler? CloseWindowRequest;

    public void SetStep(string heading, bool lastStep)
    {
        StepHeading = heading;
        CloseButtonVisibility = lastStep ? Visibility.Collapsed : Visibility.Visible;
        OnPropertyChanged(nameof(StepHeading));
        OnPropertyChanged(nameof(CloseButtonVisibility));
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

    private void NextPage()
    {
        NextPageRequest?.Invoke(this, EventArgs.Empty);
    }

    private void CloseWindow()
    {
        CloseWindowRequest?.Invoke(this, EventArgs.Empty);
    }
}
