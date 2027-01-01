using System.Windows;
using System.Windows.Media;
using CommunityToolkit.Mvvm.Input;
using Wpf.Ui.Common;
using RelayCommand = CommunityToolkit.Mvvm.Input.RelayCommand;

namespace Voidstrap.UI.ViewModels.Settings.Clients;

public abstract class ManagedClient : NotifyPropertyChangedViewModel
{
    private const int PosterDecodeWidth = 1280;

    private readonly Lazy<ImageSource?> _icon;
    private readonly string? _posterUri;
    private CancellationTokenSource? _operation;
    private bool _canCancel;
    private string _operationStatus = "";

    private protected ManagedClient(DownloadsViewModel owner, LaunchMode launchMode, string iconUri, string? posterUri = null)
    {
        Owner = owner;
        LaunchMode = launchMode;
        _icon = new(() => AppImage.LoadSync(iconUri));
        _posterUri = posterUri;
        PrimaryCommand = new(RunPrimaryAsync);
        UninstallCommand = new(UninstallAsync);
        VerifyCommand = new(VerifyAsync);
        ChangeLocationCommand = new(ChangeLocationAsync);
        OpenFolderCommand = new(OpenFolder);
        CancelCommand = new(Cancel);
    }

    protected DownloadsViewModel Owner { get; }

    public LaunchMode LaunchMode { get; }

    public AsyncRelayCommand PrimaryCommand { get; }

    public AsyncRelayCommand UninstallCommand { get; }

    public AsyncRelayCommand VerifyCommand { get; }

    public AsyncRelayCommand ChangeLocationCommand { get; }

    public RelayCommand OpenFolderCommand { get; }

    public RelayCommand CancelCommand { get; }

    public abstract string Title { get; }

    public abstract string Subtitle { get; }

    public virtual string TagText => "";

    public ImageSource? Icon => _icon.Value;

    public ImageSource? Poster { get; private set; }

    public bool HasPoster => _posterUri != null;

    public virtual IReadOnlyList<ClientAddon> Addons => [];

    public bool IsInstalled { get; protected set; }

    public bool IsBusy { get; private set; }

    public bool IsIdle => !IsBusy;

    public virtual bool UpdateAvailable => false;

    public virtual ClientState State =>
        IsBusy ? ClientState.Busy
        : !IsInstalled ? ClientState.NotInstalled
        : UpdateAvailable ? ClientState.UpdateAvailable
        : ClientState.Ready;

    public string StatusText =>
        State switch
        {
            ClientState.Busy => _operationStatus,
            ClientState.NotInstalled => Strings.Ui_NotInstalled,
            ClientState.UpdateAvailable => Strings.Ui_UpdateAvailable,
            ClientState.ComingSoon => Strings.Ui_Smoothie_ComingSoon,
            _ => Strings.Ui_UpToDate,
        };

    public string VersionText { get; protected set; } = "";

    public string SizeText { get; protected set; } = "";

    public string LocationText { get; protected set; } = "";

    public string VerifyText { get; protected set; } = "";

    public double Progress { get; private set; }

    public string ProgressDetail { get; private set; } = "";

    public bool IsIndeterminate => IsBusy && Progress <= 0;

    public bool CanCancel => IsBusy && _canCancel;

    public virtual bool CanLaunch => true;

    public virtual bool NeedsConsent => false;

    public virtual bool CanManage => true;

    public virtual bool CanVerify => false;

    public virtual bool CanChangeLocation => false;

    public virtual string PrimaryText =>
        !IsInstalled ? Strings.Common_Navigation_Install
        : UpdateAvailable ? Strings.Ui_UpdateButton
        : Strings.Ui_Downloads_Reinstall;

    public virtual SymbolRegular PrimaryIcon =>
        IsInstalled && !UpdateAvailable ? SymbolRegular.ArrowClockwise24 : SymbolRegular.ArrowDownload24;

    public bool IsPrimaryEmphasized => !IsInstalled || UpdateAvailable;

    public abstract void Refresh();

    public virtual Task<bool> CheckForUpdateAsync() => Task.FromResult(true);

    protected virtual Task RunPrimaryAsync() => Task.CompletedTask;

    protected virtual Task UninstallAsync() => Task.CompletedTask;

    protected virtual Task VerifyAsync() => Task.CompletedTask;

    protected virtual Task ChangeLocationAsync() => Task.CompletedTask;

    internal void WarmIcon() => _ = _icon.Value;

    internal async Task LoadPosterAsync()
    {
        if (_posterUri == null || Poster != null)
            return;
        Poster = await AppImage.LoadAsync(_posterUri, PosterDecodeWidth);
        OnPropertyChanged(nameof(Poster));
    }

    protected void NotifyAll() => OnPropertyChanged(string.Empty);

    protected void ReportStatus(string status, double progress = 0, string detail = "")
    {
        if (!IsBusy)
            return;
        _operationStatus = status;
        Progress = progress;
        ProgressDetail = detail;
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(Progress));
        OnPropertyChanged(nameof(ProgressDetail));
        OnPropertyChanged(nameof(IsIndeterminate));
    }

    protected async Task<bool> RunOperationAsync(
        string status,
        Func<CancellationToken, Task<bool>> operation,
        Func<string, string> describeFailure,
        bool canCancel = false,
        bool exclusive = true
    )
    {
        const string LOG_IDENT = "ManagedClient::RunOperationAsync";

        if (IsBusy)
            return false;
        if (exclusive && !Owner.TryBeginOperation())
        {
            Frontend.ShowMessageBox("Wait for the current operation to finish.", MessageBoxImage.Warning);
            return false;
        }
        using CancellationTokenSource cancellation = new();
        _operation = cancellation;
        _canCancel = canCancel;
        _operationStatus = status;
        IsBusy = true;
        NotifyAll();
        try
        {
            return await operation(cancellation.Token);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            App.Logger.WriteLine(LOG_IDENT, Title + " was canceled while it was in this step: " + status);
            return false;
        }
        catch (Exception ex)
        {
            App.Logger.WriteException(LOG_IDENT, ex);
            Frontend.ShowMessageBox(describeFailure(ex.Message), MessageBoxImage.Error);
            return false;
        }
        finally
        {
            _operation = null;
            IsBusy = false;
            Progress = 0;
            ProgressDetail = "";
            if (exclusive)
                Owner.EndOperation();
            Refresh();
        }
    }

    protected static bool Ask(string message, MessageBoxImage icon = MessageBoxImage.Question) =>
        Frontend.ShowMessageBox(message, icon, MessageBoxButton.YesNo, MessageBoxResult.No) == MessageBoxResult.Yes;

    private void OpenFolder()
    {
        if (!PlatformShell.TryOpenFolder(LocationText))
            Frontend.ShowMessageBox("Could not open the folder: " + LocationText, MessageBoxImage.Error);
    }

    private void Cancel()
    {
        if (_canCancel)
            _operation?.Cancel();
    }
}
