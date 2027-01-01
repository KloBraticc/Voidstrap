using System.Windows;
using Voidstrap.Integrations;
using Voidstrap.UI.Elements.Base;

namespace Voidstrap.UI.Elements.Dialogs;

public partial class QuickSignInDialog : WpfUiWindow
{
    private const int MaxFailedChecks = 5;

    private static readonly TimeSpan CheckInterval = TimeSpan.FromSeconds(2);

    private static readonly TimeSpan GiveUpAfter = TimeSpan.FromMinutes(20);

    private readonly CancellationTokenSource _cts = new();

    private readonly CancellationToken _token;

    private RobloxQuickSignIn? _signIn;

    private string? _cookie;

    private QuickSignInDialog()
    {
        _token = _cts.Token;
        InitializeComponent();
        Loaded += OnDialogLoaded;
        Closed += OnDialogClosed;
    }

    public static string? Prompt(Window? owner)
    {
        QuickSignInDialog dialog = new();
        if (owner != null)
            dialog.Owner = owner;
        return dialog.ShowOwnedDialog() == true ? dialog._cookie : null;
    }

    private async void OnDialogLoaded(object sender, RoutedEventArgs e) => await SignInAsync();

    private async void Retry_Click(object sender, RoutedEventArgs e) => await SignInAsync();

    private async Task SignInAsync()
    {
        const string LOG_IDENT = "QuickSignInDialog::SignInAsync";
        ShowProgress(Strings.Accounts_QuickSignIn_Waiting);
        try
        {
            long started = Stopwatch.GetTimestamp();
            while (Stopwatch.GetElapsedTime(started) < GiveUpAfter)
            {
                await ShowNewCodeAsync();
                QuickSignInState state = await WaitAsync();
                if (state == QuickSignInState.Expired)
                    continue;
                RobloxQuickSignIn? signIn = _signIn;
                _signIn = null;
                if (state == QuickSignInState.Cancelled)
                {
                    ShowProblem(Strings.Accounts_QuickSignIn_Cancelled);
                    return;
                }
                StatusText.Text = Strings.Accounts_SignIn_Verifying;
                _cookie = signIn == null ? null : await signIn.FinishAsync(_token);
                if (_cookie == null)
                    ShowProblem(Strings.Ui_Friends_Failed);
                else
                    DialogResult = true;
                return;
            }
            ShowProblem(Strings.Ui_Shortcuts_RequestTimedOut);
        }
        catch (OperationCanceledException) when (_token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            App.Logger.WriteWarning(LOG_IDENT, "Quick sign in stopped: " + ex.Message);
            ShowProblem(Strings.Ui_Friends_Failed);
        }
    }

    private async Task ShowNewCodeAsync()
    {
        _signIn = await RobloxQuickSignIn.StartAsync(_token);
        CodeText.Text = _signIn.Code;
        CopyButton.IsEnabled = true;
        CodePicture.Source = await _signIn.ReadPictureAsync(_token) is { } picture ? SafeImaging.FromBytes(picture) : null;
    }

    private async Task<QuickSignInState> WaitAsync()
    {
        int failures = 0;
        while (true)
        {
            await Task.Delay(CheckInterval, _token);
            RobloxQuickSignIn.Progress progress;
            try
            {
                progress = await _signIn!.CheckAsync(_token);
                failures = 0;
            }
            catch (Exception ex) when (!_token.IsCancellationRequested && ++failures < MaxFailedChecks)
            {
                App.Logger.WriteWarning("QuickSignInDialog::WaitAsync", "A check failed, trying again: " + ex.Message);
                continue;
            }
            if (progress.State is not (QuickSignInState.Waiting or QuickSignInState.Found))
                return progress.State;
            StatusText.Text = progress.State == QuickSignInState.Found
                ? string.Format(Strings.Accounts_QuickSignIn_Found, progress.AccountName)
                : Strings.Accounts_QuickSignIn_Waiting;
        }
    }

    private void ShowProgress(string text)
    {
        StatusText.Text = text;
        Spinner.Visibility = Visibility.Visible;
        RetryButton.Visibility = Visibility.Collapsed;
        CopyButton.Visibility = Visibility.Visible;
    }

    private void ShowProblem(string text)
    {
        StatusText.Text = text;
        CodeText.Text = "......";
        CodePicture.Source = null;
        CopyButton.IsEnabled = false;
        Spinner.Visibility = Visibility.Collapsed;
        CopyButton.Visibility = Visibility.Collapsed;
        RetryButton.Visibility = Visibility.Visible;
    }

    private void Copy_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (_signIn != null)
                ClipboardService.SetText(_signIn.Code);
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning("QuickSignInDialog::Copy_Click", "The code could not be copied: " + ex.Message);
        }
    }

    private void OnDialogClosed(object? sender, EventArgs e)
    {
        Loaded -= OnDialogLoaded;
        Closed -= OnDialogClosed;
        _cts.Cancel();
        _cts.Dispose();
        if (_signIn is { } unused)
            _ = unused.CancelAsync();
    }
}
