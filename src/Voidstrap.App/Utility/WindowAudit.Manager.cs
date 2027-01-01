using System.Reflection;
using System.Windows;
using Voidstrap.AppData;
using Voidstrap.UI.Elements.Settings.Pages;
using Voidstrap.UI.ViewModels.Settings;
using Voidstrap.UI.ViewModels.Settings.Clients;

namespace Voidstrap.Utility;

internal static partial class WindowAudit
{
    private sealed class ProbeClient : ManagedClient
    {
        private bool _updateAvailable;

        public ProbeClient(DownloadsViewModel owner)
            : base(owner, LaunchMode.Player, "pack://application:,,,/Resources/RobloxPlayerIcon.png", App.ManagerPlayerPosterUri) { }

        public override string Title => "Roblox Player";

        public override string Subtitle => Strings.Ui_Downloads_PlayerSubtitle;

        public override bool UpdateAvailable => _updateAvailable;

        public override bool CanVerify => true;

        public override bool CanChangeLocation => IsIdle;

        public override void Refresh() => NotifyAll();

        public void Show(bool installed, bool updateAvailable)
        {
            IsInstalled = installed;
            _updateAvailable = updateAvailable;
            VersionText = installed ? "version-0123456789abcdef" : "";
            SizeText = installed ? "612.4 MB" : "";
            LocationText = @"C:\Games\Voidstrap\Versions";
            Refresh();
        }

        public Task<bool> HoldAsync() =>
            RunOperationAsync(
                Strings.Ui_Preparing,
                async token =>
                {
                    ReportStatus(string.Format(Strings.Ui_DownloadingPercent, 42), 42, "257 MB / 612 MB, 24 MB/s");
                    await Task.Delay(Timeout.Infinite, token);
                    return true;
                },
                static message => message,
                canCancel: true
            );
    }

    private sealed class ProbeAppData(string root) : CommonAppData, IAppData
    {
        public string ProductName => "Roblox";

        public override string BinaryType => "WindowsPlayer";

        public string RegistryName => "RobloxPlayer";

        public override string ExecutableName => "VoidstrapAuditProbe.exe";

        public override string VersionsRoot => root;

        public override AppState State { get; } = new();
    }

    private static void AuditManagerPage()
    {
        if (!Voidstrap.Utility.Platform.IsWindows)
            return;
        string? captures = Environment.GetEnvironmentVariable("VOIDSTRAP_AUDIT_CAPTURE_DIR");
        using StringWriter errors = new();
        using TextWriterTraceListener listener = new(errors);
        TraceSource bindings = PresentationTraceSources.DataBindingSource;
        SourceLevels previousLevel = bindings.Switch.Level;
        Window? window = null;
        bindings.Switch.Level = SourceLevels.Error;
        bindings.Listeners.Add(listener);
        try
        {
            DownloadsPage page = new();
            DownloadsViewModel manager = (DownloadsViewModel)page.DataContext;
            window = new Window
            {
                Title = "Manager probe",
                Width = 1060,
                Height = 620,
                Content = page,
                ShowInTaskbar = false,
            };
            window.SetResourceReference(System.Windows.Controls.Control.BackgroundProperty, "ApplicationBackgroundBrush");
            window.Show();
            Pump(1200);

            List<string> trimmed = [];
            System.Windows.Controls.TextBlock label = (System.Windows.Controls.TextBlock)page.FindName("PrimaryLabel");

            void Capture(string name)
            {
                Pump(400);
                FrameworkElement presenter = (FrameworkElement)System.Windows.Media.VisualTreeHelper.GetParent(label);
                if (label.IsVisible && presenter.ActualWidth < label.ActualWidth - 1)
                    trimmed.Add(name);
                if (!string.IsNullOrWhiteSpace(captures))
                    CaptureScreen(window, Path.Combine(captures, "Manager-" + name + ".png"));
            }

            foreach (ManagedClient client in manager.Clients)
            {
                manager.SelectedClient = client;
                Capture(client.GetType().Name + client.LaunchMode + (client is RobloxInstall { IsVng: true } ? "Vng" : ""));
            }

            ProbeClient probe = new(manager);
            _ = probe.LoadPosterAsync();
            probe.Show(installed: false, updateAvailable: false);
            manager.SelectedClient = probe;
            Capture("NotInstalled");
            probe.Show(installed: true, updateAvailable: true);
            Capture("UpdateAvailable");
            Task<bool> operation = probe.HoldAsync();
            Capture("Busy");
            probe.CancelCommand.Execute(null);
            PumpUntil(() => operation.IsCompleted, 3000);
            probe.Show(installed: true, updateAvailable: false);
            Capture("Finished");
            manager.SelectedClient = manager.Clients[^1];
            Capture("Unavailable");
            manager.SelectedClient = manager.Clients[0];
            Capture("Selected");
            window.Width = 820;
            window.Height = 470;
            Capture("Small");

            listener.Flush();
            Emit(
                errors.GetStringBuilder().Length == 0 && trimmed.Count == 0
                    ? "manager page audit: PASS, every client and state binds cleanly and shows its full button text"
                    : "manager page audit: FAIL, trimmed button text in " + trimmed.Count + " states " + string.Join(", ", trimmed) + " " + errors
            );
        }
        finally
        {
            window?.Close();
            bindings.Listeners.Remove(listener);
            bindings.Switch.Level = previousLevel;
            Pump(80);
        }
    }

    private static void AuditManagerOperations()
    {
        DownloadsViewModel manager = new();
        ProbeClient probe = new(manager);
        probe.Show(installed: true, updateAvailable: false);

        Task<bool> operation = probe.HoldAsync();
        bool started = probe is { State: ClientState.Busy, CanCancel: true, Progress: 42 };
        bool blocked = !manager.TryBeginOperation();
        probe.CancelCommand.Execute(null);
        bool finished = PumpUntil(() => operation.IsCompleted, 3000) && !operation.Result;
        bool reset = probe is { State: ClientState.Ready, CanCancel: false, Progress: 0, ProgressDetail: "" };
        bool released = manager.TryBeginOperation();
        if (released)
            manager.EndOperation();
        Emit(
            started && blocked && finished && reset && released
                ? "manager operations audit: PASS, a canceled operation resets the client and lets the next one start"
                : $"manager operations audit: FAIL, started {started}, blocked {blocked}, finished {finished}, reset {reset}, released {released}"
        );
    }

    private static void AuditLaunchTargetChoice()
    {
        DownloadsViewModel manager = new();
        if (manager.Vng is not { } vng)
            return;
        bool previous = App.Settings.Prop.UseVng;
        try
        {
            ManagedClient player = manager.Clients[0];
            App.Settings.Prop.UseVng = true;
            bool showsVng = manager.FindLaunchTarget("", LaunchMode.Player) == vng;
            bool keepsStudio = manager.FindLaunchTarget("", LaunchMode.Studio) is { LaunchMode: LaunchMode.Studio };
            bool switchedBack = manager.TryUseForLaunches(player) && !App.Settings.Prop.UseVng && manager.FindLaunchTarget("", LaunchMode.Player) == player;
            bool asksFirst = vng.NeedsConsent && !manager.TryUseForLaunches(vng) && !App.Settings.Prop.UseVng;
            Emit(
                showsVng && keepsStudio && switchedBack && asksFirst
                    ? "launch target audit: PASS, VNG follows the picker and never turns on without consent"
                    : $"launch target audit: FAIL, shows VNG {showsVng}, keeps Studio {keepsStudio}, switched back {switchedBack}, asks first {asksFirst}"
            );
        }
        finally
        {
            App.Settings.Prop.UseVng = previous;
            App.Settings.Save();
        }
    }

    private static void AuditManagerFolders()
    {
        const string version = "version-0123456789abcdef";
        string root = Path.Combine(Path.GetTempPath(), "Voidstrap", "ManagerAudit", Guid.NewGuid().ToString("N"));
        string source = Path.Combine(root, "Versions");
        string target = Path.Combine(root, "Moved", "RobloxPlayer");
        try
        {
            ProbeAppData data = new(source);
            RobloxInstall install = new(new DownloadsViewModel(), data, LaunchMode.Player, static () => "Probe", static () => "", "", null, []);
            string other = Path.Combine(source, "version-fedcba9876543210");
            Directory.CreateDirectory(other);
            File.WriteAllText(Path.Combine(other, "RobloxStudioBeta.exe"), "");

            bool refused = false;
            try
            {
                Call(install, "InstalledFolder");
            }
            catch (TargetInvocationException ex) when (ex.InnerException is IOException)
            {
                refused = true;
            }

            string content = Path.Combine(source, version, "content");
            Directory.CreateDirectory(content);
            File.WriteAllText(Path.Combine(source, version, data.ExecutableName), "");
            File.WriteAllText(Path.Combine(content, "probe.txt"), "probe");
            data.State.VersionGuid = version;
            install.Refresh();
            bool found = install.IsInstalled && Equals(Call(install, "InstalledFolder"), Path.Combine(source, version));

            Call(install, "MoveInstalls", source, target);
            bool moved =
                File.Exists(Path.Combine(target, version, "content", "probe.txt"))
                && !Directory.Exists(Path.Combine(source, version))
                && Directory.Exists(other);
            Emit(
                refused && found && moved
                    ? "manager folders audit: PASS, only the folder of the selected client is removed or moved"
                    : $"manager folders audit: FAIL, refused {refused}, found {found}, moved {moved}"
            );
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, true);
        }
    }

    private static object? Call(object target, string method, params object[] arguments) =>
        target.GetType().GetMethod(method, BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(target, arguments);
}
