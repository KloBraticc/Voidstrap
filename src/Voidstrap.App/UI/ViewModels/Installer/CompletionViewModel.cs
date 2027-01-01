using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Voidstrap.UI.ViewModels.Installer;

public class CompletionViewModel : ObservableObject, IDisposable
{
    private bool _disposed;

    public ICommand LaunchSettingsCommand { get; }

    public ICommand LaunchRobloxCommand { get; }

    public event EventHandler<NextAction>? CloseWindowRequest;

    public CompletionViewModel()
    {
        LaunchSettingsCommand = new RelayCommand(delegate
        {
            if (RestartInto("-settings"))
                return;
            this.CloseWindowRequest?.Invoke(this, NextAction.LaunchSettings);
        });
        LaunchRobloxCommand = new RelayCommand(delegate
        {
            if (RestartInto("-player"))
                return;
            this.CloseWindowRequest?.Invoke(this, NextAction.LaunchRoblox);
        });
    }

    private static bool RestartInto(string flags)
    {
        const string LOG_IDENT = "CompletionViewModel::RestartInto";

        try
        {
            App.State.Save();
            App.Settings.Save();
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning(LOG_IDENT, "Could not flush settings before restarting: " + ex.Message);
        }

        string executable = "";
        try
        {
            executable = Paths.Application ?? "";
        }
        catch
        {
        }

        if (executable.Length == 0 || !System.IO.File.Exists(executable))
        {
            App.Logger.WriteLine(LOG_IDENT, "No installed executable to restart, using the in process path");
            return false;
        }

        try
        {
            System.Diagnostics.ProcessStartInfo startInfo = new()
            {
                FileName = executable,
                UseShellExecute = !Voidstrap.Utility.Platform.UsesLinuxHost,
                WorkingDirectory = System.IO.Path.GetDirectoryName(executable) ?? ""
            };
            if (Voidstrap.Utility.Platform.UsesLinuxHost)
            {
                string? setsid = Voidstrap.Utility.Platform.IsFreeBSD ? null : new Voidstrap.Core.SystemProcessService().FindExecutable("setsid");
                if (!string.IsNullOrWhiteSpace(setsid))
                {
                    startInfo.FileName = setsid;
                    startInfo.CreateNoWindow = true;
                    startInfo.ArgumentList.Add("--fork");
                    startInfo.ArgumentList.Add(executable);
                }
                startInfo.ArgumentList.Add(flags);
            }
            else
            {
                startInfo.Arguments = flags;
            }

            using System.Diagnostics.Process? successor = System.Diagnostics.Process.Start(startInfo);
            if (successor == null)
            {
                throw new InvalidOperationException("The installed Voidstrap executable did not start");
            }
            App.Logger.WriteLine(LOG_IDENT, "Restarting Voidstrap with " + flags);
            App.Terminate();
            return true;
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning(LOG_IDENT, "Could not restart Voidstrap: " + ex.Message);
            return false;
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        CloseWindowRequest = null;
        GC.SuppressFinalize(this);
    }
}
