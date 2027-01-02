using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;
using Voidstrap;
using Voidstrap.Platform.Linux;

namespace Voidstrap.Extensions;

public static class GithubUpdater
{
    private const long MaxUpdateBytes = 536870912L;

    private static readonly HttpClient http = CreateClient();

    private static HttpClient CreateClient()
    {
        HttpClient client = Voidstrap.Utility.VpnHttpClient.Create(TimeSpan.FromMinutes(10));
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "Voidstrap-Updater");
        return client;
    }

    public static async Task<string?> GetLatestVersionTagAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (Voidstrap.Utility.Platform.UsesLinuxHost)
                return await GetLatestLinuxVersionTagAsync(cancellationToken).ConfigureAwait(false);
            if (OperatingSystem.IsMacOS())
                return await GetLatestMacVersionTagAsync(cancellationToken).ConfigureAwait(false);
            var releases = await Voidstrap.Utility.GitHubCache.GetJsonWithFallbackAsync<List<Voidstrap.Models.APIs.GitHub.GithubRelease>>(
                App.ProjectReleaseListApi,
                App.ProjectFallbackReleaseListApi,
                TimeSpan.Zero,
                cancellationToken
            );
            cancellationToken.ThrowIfCancellationRequested();
            if (releases != null)
            {
                Version? newestVersion = null;
                string? newestTag = null;
                foreach (var release in releases)
                {
                    if (
                        release == null
                        || release.Draft
                        || (release.Prerelease && !App.AllowPreReleaseUpdates)
                        || string.IsNullOrEmpty(release.TagName)
                        || !Version.TryParse(release.TagName.TrimStart('v', 'V'), out Version? version)
                        || (newestVersion != null && version <= newestVersion)
                        || FindWindowsAsset(release) == null
                    )
                        continue;
                    newestVersion = version;
                    newestTag = release.TagName;
                }
                if (newestTag != null)
                    return newestTag;
                App.Logger.WriteLine("GitHubUpdater", "No release has a Windows build yet");
                return "v" + (typeof(GithubUpdater).Assembly.GetName().Version?.ToString() ?? "0.0.0.0");
            }

            string? response = await Voidstrap.Utility.GitHubCache.GetStringWithFallbackAsync(
                App.ProjectReleaseApi,
                App.ProjectFallbackReleaseApi,
                TimeSpan.Zero,
                cancellationToken
            );
            cancellationToken.ThrowIfCancellationRequested();
            if (response == null)
                return null;
            using var doc = JsonDocument.Parse(response);
            return doc.RootElement.GetProperty("tag_name").GetString();
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning("GitHubUpdater", $"Failed to get latest release tag: {ex}");
            return null;
        }
    }

    public static async Task<bool> DownloadAndInstallUpdate(string tag, CancellationToken cancellationToken = default)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var releases = await Voidstrap.Utility.GitHubCache.GetJsonWithFallbackAsync<List<Voidstrap.Models.APIs.GitHub.GithubRelease>>(
                App.ProjectReleaseListApi,
                App.ProjectFallbackReleaseListApi,
                TimeSpan.Zero,
                cancellationToken
            );
            cancellationToken.ThrowIfCancellationRequested();
            var release = releases?.FirstOrDefault(candidate =>
                candidate != null && !candidate.Draft && string.Equals(candidate.TagName, tag, StringComparison.OrdinalIgnoreCase)
            );
            if (release == null)
            {
                string? response = await Voidstrap.Utility.GitHubCache.GetStringWithFallbackAsync(
                    App.ProjectReleaseApi,
                    App.ProjectFallbackReleaseApi,
                    TimeSpan.Zero,
                    cancellationToken
                );
                cancellationToken.ThrowIfCancellationRequested();
                if (response == null)
                    return false;
                using var doc = JsonDocument.Parse(response);
                string latestTag = doc.RootElement.GetProperty("tag_name").GetString() ?? "";
                if (!string.Equals(latestTag, tag, StringComparison.OrdinalIgnoreCase))
                {
                    App.Logger.WriteLine("GitHubUpdater", "No release matches the tag " + tag);
                    return false;
                }
                release = new Voidstrap.Models.APIs.GitHub.GithubRelease
                {
                    TagName = latestTag,
                    Assets = System.Text.Json.JsonSerializer.Deserialize<System.Collections.Generic.List<GithubReleaseAsset>>(
                        doc.RootElement.GetProperty("assets").GetRawText()
                    ),
                };
            }

            if (release.Prerelease && !App.AllowPreReleaseUpdates)
            {
                App.Logger.WriteLine("GitHubUpdater", "Refusing to install prerelease " + tag + " because prerelease updates are off");
                return false;
            }

            if (Voidstrap.Utility.Platform.UsesLinuxHost)
                return await InstallLinuxReleaseAsync(release, tag, cancellationToken).ConfigureAwait(false);
            if (OperatingSystem.IsMacOS())
                return await InstallMacReleaseAsync(release, tag, cancellationToken).ConfigureAwait(false);

            GithubReleaseAsset? windowsAsset = FindWindowsAsset(release);
            if (windowsAsset != null)
                return await UpdateExe(
                    windowsAsset.BrowserDownloadUrl,
                    windowsAsset.Name,
                    windowsAsset.Digest ?? "",
                    tag,
                    cancellationToken
                );

            App.Logger.WriteWarning("GitHubUpdater", "No valid Voidstrap executable asset found.");
            return false;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning("GitHubUpdater", $"Update failed: {ex}");
            return false;
        }
    }

    private static bool IsInstallableAsset(GithubReleaseAsset asset)
    {
        string digest = asset.Digest ?? "";
        return string.Equals(asset.State, "uploaded", StringComparison.OrdinalIgnoreCase)
            && digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase)
            && digest.Length == 71
            && Voidstrap.Utility.Http.IsGitHubReleaseUrl(asset.BrowserDownloadUrl, App.UpdateRepository);
    }

    private static string? GetLinuxAssetName(string tag, LinuxInstallationKind kind)
    {
        try
        {
            return kind switch
            {
                LinuxInstallationKind.AppImage => LinuxBundleInstaller.GetAppImageAssetName(tag),
                LinuxInstallationKind.PortableBundle => LinuxBundleInstaller.GetAssetName(
                    tag,
                    LinuxBundleInstaller.GetCurrentRuntimeIdentifier()
                ),
                LinuxInstallationKind.Flatpak => LinuxBundleInstaller.GetFlatpakAssetName(tag),
                LinuxInstallationKind.Debian => LinuxBundleInstaller.GetDebianAssetName(tag),
                LinuxInstallationKind.Rpm => LinuxBundleInstaller.GetRpmAssetName(tag),
                LinuxInstallationKind.Arch => LinuxBundleInstaller.GetArchAssetName(tag),
                _ => null,
            };
        }
        catch (Exception ex) when (ex is ArgumentException or PlatformNotSupportedException)
        {
            return null;
        }
    }

    private static GithubReleaseAsset? FindLinuxAsset(Voidstrap.Models.APIs.GitHub.GithubRelease release, LinuxInstallationKind kind)
    {
        string? expected = GetLinuxAssetName(release.TagName ?? "", kind);
        if (expected is null)
            return null;
        GithubReleaseAsset? asset = FindNamedLinuxAsset(release, expected);
        if (asset == null && kind == LinuxInstallationKind.Arch)
            asset = FindNamedLinuxAsset(release, LinuxInstallationUpdates.ArchRecipeAssetName);
        return asset;
    }

    private static GithubReleaseAsset? FindNamedLinuxAsset(Voidstrap.Models.APIs.GitHub.GithubRelease release, string name)
    {
        return release.Assets?.FirstOrDefault(asset =>
            asset != null && string.Equals(asset.Name, name, StringComparison.Ordinal) && IsInstallableAsset(asset)
        );
    }

    private static readonly string[] MacArchives = [".zip", ".tar.gz"];

    private static string MacAssetName =>
        "Voidstrap-"
        + (
            System.Runtime.InteropServices.RuntimeInformation.OSArchitecture == System.Runtime.InteropServices.Architecture.Arm64
                ? "osx-arm64"
                : "osx-x64"
        );

    private static string? CurrentMacBundle()
    {
        string executable = Environment.ProcessPath ?? "";
        int index = executable.IndexOf(".app/Contents/MacOS/", StringComparison.Ordinal);
        return index < 0 ? null : executable[..(index + 4)];
    }

    private static GithubReleaseAsset? FindWindowsAsset(Voidstrap.Models.APIs.GitHub.GithubRelease release)
    {
        return release.Assets?.FirstOrDefault(asset =>
            asset != null && string.Equals(asset.Name, App.WindowsReleaseAssetName, StringComparison.OrdinalIgnoreCase) && IsInstallableAsset(asset)
        );
    }

    private static GithubReleaseAsset? FindMacAsset(Voidstrap.Models.APIs.GitHub.GithubRelease release)
    {
        return MacArchives
            .Select(extension =>
                release.Assets?.FirstOrDefault(asset =>
                    asset != null && string.Equals(asset.Name, MacAssetName + extension, StringComparison.Ordinal) && IsInstallableAsset(asset)
                )
            )
            .FirstOrDefault(asset => asset != null);
    }

    private static async Task<string?> GetLatestMacVersionTagAsync(CancellationToken cancellationToken)
    {
        var releases = await Voidstrap
            .Utility.GitHubCache.GetJsonWithFallbackAsync<List<Voidstrap.Models.APIs.GitHub.GithubRelease>>(
                App.ProjectReleaseListApi,
                App.ProjectFallbackReleaseListApi,
                TimeSpan.Zero,
                cancellationToken
            )
            .ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        if (releases == null)
            return null;
        Version? newest = null;
        string? newestTag = null;
        foreach (var release in releases)
        {
            if (
                release == null
                || release.Draft
                || (release.Prerelease && !App.AllowPreReleaseUpdates)
                || string.IsNullOrEmpty(release.TagName)
            )
                continue;
            if (!Version.TryParse(release.TagName.TrimStart('v', 'V'), out Version? version) || (newest != null && version <= newest))
                continue;
            if (FindMacAsset(release) == null)
                continue;
            newest = version;
            newestTag = release.TagName;
        }
        if (newestTag != null)
            return newestTag;
        App.Logger.WriteLine("GitHubUpdater", "No release has a macOS build for this Mac yet");
        return "v" + (typeof(GithubUpdater).Assembly.GetName().Version?.ToString() ?? "0.0.0.0");
    }

    private static async Task<bool> InstallMacReleaseAsync(
        Voidstrap.Models.APIs.GitHub.GithubRelease release,
        string tag,
        CancellationToken cancellationToken
    )
    {
        GithubReleaseAsset? asset = FindMacAsset(release);
        string? bundle = CurrentMacBundle();
        if (asset == null || bundle == null)
        {
            App.Logger.WriteWarning(
                "GitHubUpdater",
                asset == null
                    ? "The release " + tag + " has no macOS build for this Mac"
                    : "Voidstrap is not running from an app bundle, so the update was skipped"
            );
            return false;
        }
        string parent = Path.GetDirectoryName(bundle)!;
        string probe = Path.Combine(parent, ".voidstrap-update-" + Guid.NewGuid().ToString("N"));
        try
        {
            File.WriteAllBytes(probe, []);
            File.Delete(probe);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            App.Logger.WriteWarning("GitHubUpdater", "The folder holding Voidstrap is not writable, so the update was skipped: " + parent);
            return false;
        }

        using Voidstrap.Utility.InterProcessLock updateLock = new("AutoUpdater", TimeSpan.FromSeconds(5));
        if (!updateLock.IsAcquired)
            throw new IOException("Another update is already in progress");
        string tempDirectory = Path.Combine(Path.GetTempPath(), "Voidstrap_Update_" + Guid.NewGuid().ToString("N"));
        string staging = Path.Combine(parent, "." + Path.GetFileName(bundle) + ".update-" + Guid.NewGuid().ToString("N"));
        string backup = Path.Combine(parent, "." + Path.GetFileName(bundle) + ".old-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDirectory);
        try
        {
            string archive = Path.Combine(tempDirectory, asset.Name);
            await DownloadToFileAsync(asset.BrowserDownloadUrl, archive, asset.Digest ?? "", cancellationToken).ConfigureAwait(false);
            string extracted = Path.Combine(tempDirectory, "extracted");
            Directory.CreateDirectory(extracted);
            if (archive.EndsWith(".zip", StringComparison.Ordinal))
                await RunMacToolAsync("/usr/bin/ditto", ["-x", "-k", archive, extracted], cancellationToken).ConfigureAwait(false);
            else
                await RunMacToolAsync("/usr/bin/tar", ["-xzf", archive, "-C", extracted], cancellationToken).ConfigureAwait(false);
            string? fresh = Directory.GetDirectories(extracted, "*.app").FirstOrDefault();
            if (fresh == null || !File.Exists(Path.Combine(fresh, "Contents", "MacOS", Path.GetFileName(Paths.Process))))
            {
                App.Logger.WriteWarning("GitHubUpdater", "The downloaded macOS build did not contain Voidstrap");
                return false;
            }
            await RunMacToolAsync("/usr/bin/ditto", [fresh, staging], cancellationToken).ConfigureAwait(false);
            LoadBundledAssemblies();
            Directory.Move(bundle, backup);
            try
            {
                Directory.Move(staging, bundle);
            }
            catch
            {
                Directory.Move(backup, bundle);
                throw;
            }
            TryDeleteDirectory(backup);
            App.Logger.WriteLine("GitHubUpdater", "Installed " + tag + " into " + bundle);
            Voidstrap.Utility.AppNotifications.RecordInfo(
                "upgrade:" + tag.TrimStart('v', 'V'),
                "Voidstrap updated",
                "Voidstrap was updated to version " + tag.TrimStart('v', 'V') + "."
            );
            return true;
        }
        finally
        {
            TryDeleteDirectory(staging);
            TryDeleteDirectory(tempDirectory);
        }
    }

    private static async Task RunMacToolAsync(string fileName, IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        System.Diagnostics.ProcessStartInfo info = new(fileName)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
        };
        foreach (string argument in arguments)
            info.ArgumentList.Add(argument);
        using System.Diagnostics.Process process =
            System.Diagnostics.Process.Start(info) ?? throw new IOException(Path.GetFileName(fileName) + " could not start");
        Task<string> error = process.StandardError.ReadToEndAsync(cancellationToken);
        await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        if (process.ExitCode != 0)
            throw new IOException(Path.GetFileName(fileName) + " failed: " + (await error.ConfigureAwait(false)).Trim());
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, true);
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning("GitHubUpdater", "Temporary update cleanup failed: " + ex.Message);
        }
    }

    private static Task<LinuxInstallationInfo> DetectLinuxInstallationAsync(CancellationToken cancellationToken)
    {
        return LinuxInstallationUpdates.DetectAsync(new Voidstrap.Core.SystemProcessService(), Paths.Process, cancellationToken);
    }

    private static async Task<string?> GetLatestLinuxVersionTagAsync(CancellationToken cancellationToken)
    {
        LinuxInstallationInfo installation = await DetectLinuxInstallationAsync(cancellationToken).ConfigureAwait(false);
        var releases = await Voidstrap
            .Utility.GitHubCache.GetJsonWithFallbackAsync<List<Voidstrap.Models.APIs.GitHub.GithubRelease>>(
                App.ProjectReleaseListApi,
                App.ProjectFallbackReleaseListApi,
                TimeSpan.Zero,
                cancellationToken
            )
            .ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        if (releases == null)
            return null;

        Version? newest = null;
        string? newestTag = null;
        foreach (var release in releases)
        {
            if (
                release == null
                || release.Draft
                || (release.Prerelease && !App.AllowPreReleaseUpdates)
                || string.IsNullOrEmpty(release.TagName)
            )
                continue;
            if (!Version.TryParse(release.TagName.TrimStart('v', 'V'), out Version? version) || (newest != null && version <= newest))
                continue;
            if (FindLinuxAsset(release, installation.Kind) == null)
                continue;
            newest = version;
            newestTag = release.TagName;
        }

        if (newestTag != null)
            return newestTag;
        App.Logger.WriteLine("GitHubUpdater", "No release has a " + installation.Kind + " build for this computer yet");
        return "v" + (typeof(GithubUpdater).Assembly.GetName().Version?.ToString() ?? "0.0.0.0");
    }

    private static async Task<bool> InstallLinuxReleaseAsync(
        Voidstrap.Models.APIs.GitHub.GithubRelease release,
        string tag,
        CancellationToken cancellationToken
    )
    {
        LinuxInstallationInfo installation = await DetectLinuxInstallationAsync(cancellationToken).ConfigureAwait(false);
        GithubReleaseAsset? asset = FindLinuxAsset(release, installation.Kind);
        if (asset == null)
        {
            App.Logger.WriteLine("GitHubUpdater", "The release " + tag + " has no " + installation.Kind + " build for this computer");
            return false;
        }
        if (
            installation.Kind is LinuxInstallationKind.AppImage or LinuxInstallationKind.PortableBundle
            && !LinuxBundleInstaller.CanUpdateInPlace(installation.ExecutablePath)
        )
        {
            App.Logger.WriteWarning(
                "GitHubUpdater",
                "The folder holding Voidstrap is not writable, so the update was skipped: " + installation.ExecutablePath
            );
            return false;
        }

        string digest = asset.Digest ?? "";
        return installation.Kind switch
        {
            LinuxInstallationKind.AppImage => await UpdateLinuxAppImage(
                    asset.BrowserDownloadUrl,
                    asset.Name,
                    digest,
                    installation.ExecutablePath,
                    cancellationToken
                )
                .ConfigureAwait(false),
            LinuxInstallationKind.PortableBundle => await UpdateLinuxBundle(
                    asset.BrowserDownloadUrl,
                    asset.Name,
                    digest,
                    installation.ExecutablePath,
                    cancellationToken
                )
                .ConfigureAwait(false),
            LinuxInstallationKind.Arch when string.Equals(asset.Name, LinuxInstallationUpdates.ArchRecipeAssetName, StringComparison.Ordinal) => await UpdateLinuxArch(
                    asset.BrowserDownloadUrl,
                    asset.Name,
                    digest,
                    installation,
                    tag,
                    cancellationToken
                )
                .ConfigureAwait(false),
            _ => await UpdateLinuxPackage(asset.BrowserDownloadUrl, asset.Name, digest, installation, tag, cancellationToken)
                .ConfigureAwait(false),
        };
    }

    private static async Task<bool> FinishLinuxPackageUpdateAsync(
        Voidstrap.Platform.OperationResult result,
        LinuxInstallationInfo installation,
        string tag,
        CancellationToken cancellationToken
    )
    {
        if (!result.Succeeded && result.Failure?.Code == LinuxInstallationUpdates.RestartRequiredCode)
        {
            App.State.Prop.StagedLinuxUpdateTag = tag;
            App.State.Save();
            App.Logger.WriteWarning(
                "GitHubUpdater",
                "The " + installation.Kind + " update to " + tag + " is staged, restart the computer to finish installing it"
            );
            return false;
        }
        if (!result.Succeeded)
        {
            if (result.Failure?.Code == LinuxInstallationUpdates.AuthorizationCancelledCode)
            {
                App.State.Prop.DeclinedLinuxUpdateTag = tag;
                App.State.Save();
            }
            App.Logger.WriteWarning(
                "GitHubUpdater",
                "The " + installation.Kind + " update could not be installed: " + (result.Failure?.Message ?? "Unknown package error")
            );
            return false;
        }
        if (
            !await LinuxInstallationUpdates
                .HasExpectedVersionAsync(new Voidstrap.Core.SystemProcessService(), installation, tag, cancellationToken)
                .ConfigureAwait(false)
        )
        {
            App.Logger.WriteWarning(
                "GitHubUpdater",
                "The package manager finished but " + installation.PackageName + " is still older than " + tag
            );
            return false;
        }
        App.Logger.WriteLine("GitHubUpdater", "The " + installation.Kind + " package update to " + tag + " completed");
        return true;
    }

    private static async Task<bool> UpdateLinuxArch(
        string url,
        string name,
        string digest,
        LinuxInstallationInfo installation,
        string tag,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        using Voidstrap.Utility.InterProcessLock updateLock = new("AutoUpdater", TimeSpan.FromSeconds(5));
        if (!updateLock.IsAcquired)
            throw new IOException("Another update is already in progress");

        string temporaryDirectory = Path.Combine(Path.GetTempPath(), "Voidstrap_Update_" + Guid.NewGuid().ToString("N"));
        string recipeDirectory = Path.Combine(temporaryDirectory, "recipe");
        Directory.CreateDirectory(recipeDirectory);
        try
        {
            string archivePath = Path.Combine(temporaryDirectory, name);
            await DownloadToFileAsync(url, archivePath, digest, cancellationToken).ConfigureAwait(false);
            await ExtractArchRecipeAsync(archivePath, recipeDirectory, cancellationToken).ConfigureAwait(false);
            Voidstrap.Platform.OperationResult result = await LinuxInstallationUpdates
                .InstallArchRecipeAsync(new Voidstrap.Core.SystemProcessService(), recipeDirectory, cancellationToken)
                .ConfigureAwait(false);
            return await FinishLinuxPackageUpdateAsync(result, installation, tag, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            try
            {
                if (Directory.Exists(temporaryDirectory))
                    Directory.Delete(temporaryDirectory, true);
            }
            catch (Exception ex)
            {
                App.Logger.WriteWarning("GitHubUpdater", "Temporary update cleanup failed: " + ex.Message);
            }
        }
    }

    private static async Task ExtractArchRecipeAsync(string archivePath, string recipeDirectory, CancellationToken cancellationToken)
    {
        bool hasRecipe = false;
        await using FileStream archive = new(archivePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        await using System.IO.Compression.GZipStream gzip = new(archive, System.IO.Compression.CompressionMode.Decompress);
        using System.Formats.Tar.TarReader reader = new(gzip);
        while (await reader.GetNextEntryAsync(false, cancellationToken).ConfigureAwait(false) is System.Formats.Tar.TarEntry entry)
        {
            string entryName = entry.Name.StartsWith("./", StringComparison.Ordinal) ? entry.Name[2..] : entry.Name;
            if (
                entryName is not ("PKGBUILD" or ".SRCINFO")
                || entry.EntryType is not (System.Formats.Tar.TarEntryType.RegularFile or System.Formats.Tar.TarEntryType.V7RegularFile)
                || entry.Length > 1048576
            )
                continue;
            await entry.ExtractToFileAsync(Path.Combine(recipeDirectory, entryName), true, cancellationToken).ConfigureAwait(false);
            hasRecipe |= entryName == "PKGBUILD";
        }
        if (!hasRecipe)
            throw new InvalidDataException("The Arch package recipe is missing from the release");
    }

    private static async Task<bool> UpdateLinuxPackage(
        string url,
        string name,
        string digest,
        LinuxInstallationInfo installation,
        string tag,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        using Voidstrap.Utility.InterProcessLock updateLock = new("AutoUpdater", TimeSpan.FromSeconds(5));
        if (!updateLock.IsAcquired)
            throw new IOException("Another update is already in progress");

        string temporaryParent = installation.Kind == LinuxInstallationKind.Flatpak ? ResolveFlatpakUpdateDirectory() : Path.GetTempPath();
        string temporaryDirectory = Path.Combine(temporaryParent, "Voidstrap_Update_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temporaryDirectory);
        try
        {
            string packagePath = Path.Combine(temporaryDirectory, name);
            await DownloadToFileAsync(url, packagePath, digest, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            Voidstrap.Platform.OperationResult result = await LinuxInstallationUpdates
                .InstallPackageAsync(new Voidstrap.Core.SystemProcessService(), installation, packagePath, cancellationToken)
                .ConfigureAwait(false);
            return await FinishLinuxPackageUpdateAsync(result, installation, tag, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            try
            {
                if (Directory.Exists(temporaryDirectory))
                    Directory.Delete(temporaryDirectory, true);
            }
            catch (Exception ex)
            {
                App.Logger.WriteWarning("GitHubUpdater", "Temporary update cleanup failed: " + ex.Message);
            }
        }
    }

    private static string ResolveFlatpakUpdateDirectory()
    {
        string directory = Paths.Cache;
        if (string.IsNullOrWhiteSpace(directory) || !Path.IsPathRooted(directory))
        {
            string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            directory = Path.Combine(profile, ".var", "app", LinuxInstallationUpdates.ApplicationId, "cache", "Voidstrap", "Updates");
        }
        Directory.CreateDirectory(directory);
        return directory;
    }

    private static async Task<bool> UpdateLinuxBundle(
        string url,
        string name,
        string digest,
        string currentExecutable,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        using Voidstrap.Utility.InterProcessLock updateLock = new("AutoUpdater", TimeSpan.FromSeconds(5));
        if (!updateLock.IsAcquired)
            throw new IOException("Another update is already in progress");
        cancellationToken.ThrowIfCancellationRequested();

        string tempDirectory = Path.Combine(Path.GetTempPath(), "Voidstrap_Update_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDirectory);
        try
        {
            string archivePath = Path.Combine(tempDirectory, name);
            await DownloadToFileAsync(url, archivePath, digest, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            await LinuxBundleInstaller.InstallAsync(archivePath, currentExecutable, cancellationToken);
            return true;
        }
        finally
        {
            try
            {
                if (Directory.Exists(tempDirectory))
                    Directory.Delete(tempDirectory, true);
            }
            catch (Exception ex)
            {
                App.Logger.WriteWarning("GitHubUpdater", "Temporary update cleanup failed: " + ex.Message);
            }
        }
    }

    private static async Task<bool> UpdateLinuxAppImage(
        string url,
        string name,
        string digest,
        string currentAppImagePath,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        using Voidstrap.Utility.InterProcessLock updateLock = new("AutoUpdater", TimeSpan.FromSeconds(5));
        if (!updateLock.IsAcquired)
            throw new IOException("Another update is already in progress");

        string tempDirectory = Path.Combine(Path.GetTempPath(), "Voidstrap_Update_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDirectory);
        try
        {
            string imagePath = Path.Combine(tempDirectory, name);
            await DownloadToFileAsync(url, imagePath, digest, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            await LinuxBundleInstaller.InstallAppImageAsync(imagePath, currentAppImagePath, cancellationToken);
            return true;
        }
        finally
        {
            try
            {
                if (Directory.Exists(tempDirectory))
                    Directory.Delete(tempDirectory, true);
            }
            catch (Exception ex)
            {
                App.Logger.WriteWarning("GitHubUpdater", "Temporary update cleanup failed: " + ex.Message);
            }
        }
    }

    private static async Task<bool> UpdateExe(string url, string name, string digest, string tag, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using Voidstrap.Utility.InterProcessLock updateLock = new("AutoUpdater", TimeSpan.FromSeconds(5));
        if (!updateLock.IsAcquired)
            throw new IOException("Another update is already in progress");
        cancellationToken.ThrowIfCancellationRequested();
        string tempDir = Path.Combine(Path.GetTempPath(), "Voidstrap_Update");
        Directory.CreateDirectory(tempDir);

        string exePath = Path.Combine(tempDir, name);
        await DownloadToFileAsync(url, exePath, digest, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();

        string currentExe = Paths.Process!;
        string backupExe = currentExe + ".old";
        string replacementExe = currentExe + ".update";
        if (File.Exists(backupExe))
        {
            try
            {
                File.Delete(backupExe);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                backupExe = currentExe + "." + Guid.NewGuid().ToString("N") + ".old";
                App.Logger.WriteWarning(
                    "GitHubUpdater",
                    "The previous backup is still in use, keeping this one as " + Path.GetFileName(backupExe)
                );
            }
        }
        File.Copy(exePath, replacementExe, true);
        LoadBundledAssemblies();
        File.Replace(replacementExe, currentExe, backupExe, true);
        UpdateInstalledMetadata(tag);

        return true;
    }

    internal static bool IsLoadingLibraries { get; private set; }

    private static void LoadBundledAssemblies()
    {
        System.Reflection.Assembly? entry = System.Reflection.Assembly.GetEntryAssembly();
        if (entry == null)
            return;
        HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);
        Queue<System.Reflection.Assembly> pending = new();
        pending.Enqueue(entry);
        int loaded = 0;
        IsLoadingLibraries = true;
        while (pending.Count > 0)
        {
            System.Reflection.Assembly assembly = pending.Dequeue();
            foreach (System.Reflection.AssemblyName reference in assembly.GetReferencedAssemblies())
            {
                if (reference.Name == null || !seen.Add(reference.Name))
                    continue;
                try
                {
                    pending.Enqueue(System.Reflection.Assembly.Load(reference));
                    loaded++;
                }
                catch (Exception ex) when (ex is FileNotFoundException or FileLoadException or BadImageFormatException) { }
            }
        }
        IsLoadingLibraries = false;
        App.Logger.WriteLine(
            "GitHubUpdater",
            "Loaded " + loaded + " libraries before replacing the running file, so shutting down after the update cannot fail"
        );
    }

    private static void UpdateInstalledMetadata(string tag)
    {
        if (!Voidstrap.Utility.Platform.SupportsRegistry)
            return;
        try
        {
            string? installedRoot = Voidstrap.Utility.InstallRecord.Read();
            if (
                string.IsNullOrWhiteSpace(installedRoot)
                || !string.Equals(Path.GetFullPath(installedRoot), Path.GetFullPath(Paths.Base), StringComparison.OrdinalIgnoreCase)
            )
                return;
            string version = tag.Trim().TrimStart('v', 'V');
            if (version.Length == 0 || version.Length > 64 || version.Any(char.IsControl))
                return;
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(
                "Software\\Microsoft\\Windows\\CurrentVersion\\Uninstall\\Voidstrap",
                true
            );
            key?.SetValueSafe("DisplayVersion", version);
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning("GitHubUpdater", "Installed version metadata update failed: " + ex.Message);
        }
    }

    private static async Task DownloadToFileAsync(string url, string path, string digest, CancellationToken token)
    {
        if (!digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) || digest.Length != 71)
            throw new CryptographicException("The update has no valid SHA256 digest");
        await Voidstrap
            .Utility.ResilientDownload.DownloadAsync(http, [url], path, MaxUpdateBytes, digest, token: token)
            .ConfigureAwait(false);
    }
}
