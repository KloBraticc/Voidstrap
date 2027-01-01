using System.Windows;
using Microsoft.Win32;
using Voidstrap.AppData;
using Voidstrap.RobloxInterfaces;
using CoreBootstrapper = Voidstrap.Bootstrapper;

namespace Voidstrap.UI.ViewModels.Settings.Clients;

public sealed class RobloxInstall : ManagedClient
{
    private const string VersionFolderPattern = "version-*";
    private const int ListedProblems = 8;
    private const int LoggedProblems = 40;

    private readonly IAppData _data;
    private readonly Func<string> _title;
    private readonly Func<string> _subtitle;
    private string _latestVersion = "";
    private string? _measuredInstall;

    internal RobloxInstall(
        DownloadsViewModel owner,
        IAppData data,
        LaunchMode launchMode,
        Func<string> title,
        Func<string> subtitle,
        string iconUri,
        string? posterUri,
        IReadOnlyList<ClientAddon> addons
    )
        : base(owner, launchMode, iconUri, posterUri)
    {
        _data = data;
        _title = title;
        _subtitle = subtitle;
        Addons = addons;
        Refresh();
    }

    public override string Title => _title();

    public override string Subtitle => _subtitle();

    public override IReadOnlyList<ClientAddon> Addons { get; }

    public bool IsVng => _data is RobloxPlayerData { UseVng: true };

    public override bool UpdateAvailable =>
        IsInstalled && _latestVersion.Length > 0 && !string.Equals(_latestVersion, VersionText, StringComparison.OrdinalIgnoreCase);

    public override bool CanVerify => true;

    public override bool CanChangeLocation => IsIdle;

    public override bool NeedsConsent => IsVng && !UseVng;

    public bool UseVng
    {
        get => App.Settings.Prop.UseVng;
        set
        {
            if (!IsVng || IsBusy || App.Settings.Prop.UseVng == value)
                return;
            if (!value || Frontend.ConfirmVng())
                SaveUseVng(value);
            OnPropertyChanged();
        }
    }

    private string ProcessName => Path.GetFileNameWithoutExtension(_data.ExecutableName);

    private bool HasExecutable => !string.IsNullOrEmpty(_data.State.VersionGuid) && File.Exists(_data.ExecutablePath);

    public override void Refresh()
    {
        IsInstalled = HasExecutable || (!IsBusy && AdoptExistingInstall());
        VersionText = IsInstalled ? _data.State.VersionGuid : "";
        LocationText = IsInstalled ? _data.Directory : _data.VersionsRoot;
        if (!IsInstalled)
        {
            SizeText = "";
            _measuredInstall = null;
        }
        else if (!IsBusy && _measuredInstall != LocationText + VersionText)
        {
            _measuredInstall = LocationText + VersionText;
            _ = MeasureAsync(LocationText);
        }
        NotifyAll();
    }

    public override async Task<bool> CheckForUpdateAsync()
    {
        const string LOG_IDENT = "RobloxInstall::CheckForUpdateAsync";

        if (!IsInstalled)
            return true;
        try
        {
            string channel = IsVng ? "production" : App.Settings.Prop.Channel;
            _latestVersion = (await Deployment.GetInfo(channel, binaryType: _data.BinaryType)).VersionGuid ?? "";
            NotifyAll();
            return true;
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning(LOG_IDENT, "The latest version of " + Title + " could not be checked: " + ex.Message);
            return false;
        }
    }

    protected override Task RunPrimaryAsync() => InstallAsync(reinstall: IsInstalled && !UpdateAvailable);

    private async Task<bool> InstallAsync(bool reinstall)
    {
        if (!IsClosed("installing or updating it"))
            return false;
        VerifyText = "";
        bool installed = await RunOperationAsync(
            Strings.Ui_Preparing,
            token => RunBootstrapperAsync(reinstall, token),
            message => $"{Title} could not be installed: {message}",
            canCancel: true
        );
        if (installed)
            await CheckForUpdateAsync();
        return installed;
    }

    private async Task<bool> RunBootstrapperAsync(bool reinstall, CancellationToken token)
    {
        CoreBootstrapper bootstrapper = new(LaunchMode, _data is RobloxPlayerData player ? player.UseVng : null)
        {
            InstallOnly = true,
            ForceReinstall = reinstall,
            CancellationHandledByCaller = true,
        };
        _measuredInstall = null;
        CoreBootstrapper.DownloadProgressChanged += OnDownloadProgress;
        try
        {
            using CancellationTokenRegistration cancellation = token.Register(bootstrapper.Cancel);
            await Task.Run(bootstrapper.Run, CancellationToken.None);
        }
        finally
        {
            CoreBootstrapper.DownloadProgressChanged -= OnDownloadProgress;
        }
        token.ThrowIfCancellationRequested();
        if (!bootstrapper.InstallationSucceeded && !bootstrapper.LaunchRefused)
            Frontend.ShowMessageBox($"{Title} did not finish installing. Check the latest log for the reason.", MessageBoxImage.Warning);
        return bootstrapper.InstallationSucceeded;
    }

    private void OnDownloadProgress(DownloadProgressInfo info)
    {
        if (!string.Equals(info.BinaryType, _data.BinaryType, StringComparison.OrdinalIgnoreCase))
            return;
        string detail =
            $"{Utilities.FormatBytes(info.BytesDone)} / {Utilities.FormatBytes(info.TotalBytes)}, {Utilities.FormatBytes((long)info.SpeedBytesPerSec)}/s";
        string status = string.Format(Strings.Ui_DownloadingPercent, (int)Math.Round(info.Percent));
        Application.Current?.Dispatcher.BeginInvoke(() => ReportStatus(status, info.Percent, detail));
    }

    protected override async Task VerifyAsync()
    {
        if (await CheckFilesAsync() is { } outcome && OffersRepair(outcome) && await InstallAsync(reinstall: true))
            await CheckFilesAsync();
    }

    private async Task<InstallManifest.Result?> CheckFilesAsync()
    {
        if (!IsInstalled)
            return null;
        VerifyText = "";
        InstallManifest.Result? result = null;
        bool finished = await RunOperationAsync(
            Strings.Ui_Verifying,
            async token =>
            {
                string root = _data.Directory;
                HashSet<string> modified = ModifiedFiles();
                result = await Task.Run(() => CheckFiles(root, modified, token), token);
                return true;
            },
            message => $"{Title} could not be verified: {message}",
            canCancel: true
        );
        if (!finished || result == null)
            return null;
        VerifyText =
            result.ProblemCount > 0 ? string.Format(Strings.Ui_Downloads_VerifyProblems, result.ProblemCount)
            : result.HasChecksums ? Strings.Ui_Downloads_VerifyPassed
            : Strings.Ui_Downloads_VerifyNeedsReinstall;
        OnPropertyChanged(nameof(VerifyText));
        return result;
    }

    private InstallManifest.Result CheckFiles(string root, HashSet<string> modified, CancellationToken token)
    {
        try
        {
            return InstallManifest.Verify(root, InstallManifest.Read(root) ?? [], modified, OnVerifyProgress, token);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return new InstallManifest.Result(0, 0, [], [ex.Message], true);
        }
    }

    private HashSet<string> ModifiedFiles() =>
        new(
            (_data.State.ModManifest ?? []).Concat((_data.State.ManagedModManifest ?? []).Values.SelectMany(static files => files)),
            StringComparer.OrdinalIgnoreCase
        );

    private void OnVerifyProgress(int done, int total)
    {
        double percent = total == 0 ? 100 : done * 100.0 / total;
        string status = string.Format(Strings.Ui_VerifyingPercent, (int)Math.Round(percent));
        Application.Current?.Dispatcher.BeginInvoke(() => ReportStatus(status, percent, $"{done:N0} / {total:N0}"));
    }

    private bool OffersRepair(InstallManifest.Result result)
    {
        const string LOG_IDENT = "RobloxInstall::OffersRepair";

        if (result.ProblemCount > 0)
        {
            List<string> problems = [.. result.Missing.Select(path => "Missing: " + path), .. result.Damaged.Select(path => "Damaged: " + path)];
            App.Logger.WriteWarning(LOG_IDENT, $"{Title} has {problems.Count} problems: " + string.Join("; ", problems.Take(LoggedProblems)));
            string listed = string.Join("\n", problems.Take(ListedProblems).Select(problem => "  " + problem));
            if (problems.Count > ListedProblems)
                listed += $"\n  and {problems.Count - ListedProblems:N0} more";
            string heading = problems.Count == 1 ? "1 problem" : $"{problems.Count:N0} problems";
            return Ask(
                $"{Title} has {heading}:\n\n{listed}\n\nRepair it now? Voidstrap reinstalls {Title} and checks it again.",
                MessageBoxImage.Warning
            );
        }
        if (result.HasChecksums)
            return false;
        return Ask(
            result.Checked + result.Skipped == 0
                ? $"{Title} was installed before Voidstrap recorded installs, so there is nothing to check its files against yet.\n\nRepair it now? Voidstrap reinstalls {Title} and records every file so future checks are complete."
                : $"All {result.Checked:N0} files of {Title} are present, but this install only recorded file names, so their contents could not be checked.\n\nRepair it now to record full checksums?"
        );
    }

    protected override async Task UninstallAsync()
    {
        if (!IsInstalled || !IsClosed("removing it"))
            return;
        string message = SizeText.Length > 0
            ? $"Remove {Title}? This deletes {SizeText} of installed files. You can reinstall it any time."
            : $"Remove {Title}? You can reinstall it any time.";
        if (IsVng)
            message += "\n\n" + Strings.Vng_UninstallWarning;
        if (!Ask(message))
            return;
        VerifyText = "";
        await RunOperationAsync(
            Strings.Ui_Removing,
            async _ =>
            {
                string folder = InstalledFolder();
                await Task.Run(() => Filesystem.DeleteDirectoryRobust(folder), CancellationToken.None);
                _data.State.VersionGuid = string.Empty;
                _data.State.PackageHashes?.Clear();
                _data.State.Size = 0;
                App.State.Save();
                if (IsVng && UseVng)
                    SaveUseVng(false);
                return true;
            },
            message => $"Could not fully remove {Title}. {message}\n\nIf it keeps failing, run Voidstrap as administrator."
        );
    }

    private string InstalledFolder()
    {
        string folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(_data.Directory));
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(_data.VersionsRoot));
        if (!HasExecutable || string.Equals(folder, root, StringComparison.OrdinalIgnoreCase))
            throw new IOException("The install folder could not be found.");
        return folder;
    }

    protected override async Task ChangeLocationAsync()
    {
        if (!IsClosed("changing its install location"))
            return;
        OpenFolderDialog dialog = new() { Title = string.Format(Strings.Ui_ChooseInstallFolder, Title), Multiselect = false };
        if (dialog.ShowDialog() != true || string.IsNullOrWhiteSpace(dialog.FolderName))
            return;
        string source = Path.TrimEndingDirectorySeparator(Path.GetFullPath(_data.VersionsRoot));
        string target = Path.GetFullPath(Path.Combine(dialog.FolderName, LocationFolderName));
        if (string.Equals(target, source, StringComparison.OrdinalIgnoreCase) || InstallFolders(source).Any(folder => Contains(folder, target)))
        {
            Frontend.ShowMessageBox($"{Title} is already installed at that location.", MessageBoxImage.Asterisk);
            return;
        }
        if (
            !Ask(
                $"{Title} will be installed at:\n{target}\n\nOnly {Title} moves, Voidstrap and the other Roblox app stay where they are. Continue?"
            )
        )
            return;
        await RunOperationAsync(
            Strings.Ui_Moving,
            async _ =>
            {
                await Task.Run(() => MoveInstalls(source, target), CancellationToken.None);
                SaveLocation(target);
                return true;
            },
            message => $"Could not move {Title}: {message}"
        );
    }

    private string LocationFolderName => IsVng ? "RobloxVng" : LaunchMode == LaunchMode.Studio ? "RobloxStudio" : "RobloxPlayer";

    private void SaveLocation(string location)
    {
        if (IsVng)
            App.Settings.Prop.VngInstallLocation = location;
        else if (LaunchMode == LaunchMode.Studio)
            App.Settings.Prop.StudioInstallLocation = location;
        else
            App.Settings.Prop.PlayerInstallLocation = location;
        App.Settings.Save();
    }

    private static void SaveUseVng(bool value)
    {
        App.Settings.Prop.UseVng = value;
        App.Settings.Save();
        WindowsRegistry.RegisterPlayer();
    }

    private void MoveInstalls(string source, string target)
    {
        const string LOG_IDENT = "RobloxInstall::MoveInstalls";

        Directory.CreateDirectory(target);
        List<(string From, string To)> moved = [];
        try
        {
            foreach (string folder in InstallFolders(source))
            {
                string destination = Path.Combine(target, Path.GetFileName(folder));
                Filesystem.MoveDirectory(folder, destination);
                moved.Add((folder, destination));
            }
        }
        catch
        {
            foreach ((string from, string to) in moved)
            {
                try
                {
                    Filesystem.MoveDirectory(to, from);
                }
                catch (Exception ex)
                {
                    App.Logger.WriteWarning(LOG_IDENT, "Could not move " + to + " back: " + ex.Message);
                }
            }
            throw;
        }
    }

    private List<string> InstallFolders(string root)
    {
        if (!Directory.Exists(root))
            return [];
        return
        [
            .. Directory
                .GetDirectories(root, VersionFolderPattern)
                .Append(Path.Combine(root, _data.BinaryType))
                .Where(folder => File.Exists(Path.Combine(folder, _data.ExecutableName))),
        ];
    }

    private static bool Contains(string folder, string path) =>
        path.StartsWith(Path.GetFullPath(folder) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    private bool AdoptExistingInstall()
    {
        const string LOG_IDENT = "RobloxInstall::AdoptExistingInstall";

        try
        {
            string? version = InstallFolders(_data.VersionsRoot)
                .Where(static folder => CommonAppData.IsVersionGuidValid(Path.GetFileName(folder)))
                .OrderByDescending(Directory.GetLastWriteTimeUtc)
                .Select(Path.GetFileName)
                .FirstOrDefault();
            if (version == null)
                return false;
            _data.State.VersionGuid = version;
            App.State.Save();
            App.Logger.WriteLine(LOG_IDENT, $"Adopted an existing {Title} install ({version})");
            return HasExecutable;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            App.Logger.WriteWarning(LOG_IDENT, $"Could not look for an existing {Title} install: {ex.Message}");
            return false;
        }
    }

    private async Task MeasureAsync(string folder)
    {
        string size = await Task.Run(() => Utilities.FormatBytes(SizeOnDisk(folder)));
        if (folder != LocationText || !IsInstalled)
            return;
        SizeText = size;
        OnPropertyChanged(nameof(SizeText));
    }

    private static long SizeOnDisk(string folder)
    {
        const string LOG_IDENT = "RobloxInstall::SizeOnDisk";

        long total = 0;
        try
        {
            foreach (FileInfo file in new DirectoryInfo(folder).EnumerateFiles("*", SearchOption.AllDirectories))
                total += RobloxInstallCompression.SizeOnDisk(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            App.Logger.WriteWarning(LOG_IDENT, "The size of " + folder + " could not be measured fully: " + ex.Message);
        }
        return total;
    }

    private bool IsClosed(string action)
    {
        if (!ProcessScan.Any(ProcessName))
            return true;
        Frontend.ShowMessageBox($"Close {Title} before {action}.", MessageBoxImage.Warning);
        return false;
    }
}
