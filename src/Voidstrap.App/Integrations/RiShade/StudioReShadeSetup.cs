using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace Voidstrap.Integrations.RiShade
{
    internal static class StudioReShadeSetup
    {
        private const string LogIdent = "StudioReShade";
        private const string ReShadeSetupUrl = "https://reshade.me/downloads/ReShade_Setup_6.8.0_Addon.exe";
        private const string ReShadeSetupSha256 = "AFE4C8F13048306307983B8B3D41D5BF00A86820440B0E57DEA10950E1176445";
        private const string ShadersUrl = "https://github.com/crosire/reshade-shaders/archive/refs/heads/slim.zip";
        private const long MaxDownloadBytes = 512L * 1024 * 1024;
        private const int SetupTimeoutMs = 120_000;
        private static readonly SemaphoreSlim SetupGate = new(1, 1);

        public static string RootDir => Path.Combine(Paths.Extensions, "StudioReShade");

        public static string RuntimePath => Path.Combine(RootDir, "dxgi.dll");

        public static string ShadersDir => Path.Combine(RootDir, "reshade-shaders");

        private static string RuntimeMarkerPath => Path.Combine(RootDir, ".runtime");

        private static bool IsRuntimeCurrent
        {
            get
            {
                try
                {
                    return File.Exists(RuntimePath)
                        && File.Exists(RuntimeMarkerPath)
                        && File.ReadAllText(RuntimeMarkerPath).Trim().Equals(ReShadeSetupSha256, StringComparison.OrdinalIgnoreCase);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    return false;
                }
            }
        }

        private static bool ShadersInstalled => File.Exists(Path.Combine(ShadersDir, "Shaders", "ReShade.fxh"));

        public static async Task EnsureSetupAsync()
        {
            const string LOG_IDENT = "StudioReShadeSetup::EnsureSetupAsync";
            if (!Voidstrap.Utility.Platform.IsWindows)
                return;

            await SetupGate.WaitAsync();
            try
            {
                Directory.CreateDirectory(RootDir);
                if (!IsRuntimeCurrent)
                {
                    try
                    {
                        await ProvisionRuntimeAsync();
                    }
                    catch (Exception) when (File.Exists(RuntimePath))
                    {
                        App.Logger.WriteWarning(LOG_IDENT, "The ReShade runtime update could not be applied yet, the installed runtime stays in use");
                    }
                }
                if (!ShadersInstalled)
                    await InstallShadersAsync();
            }
            catch (Exception ex)
            {
                App.Logger.WriteException(LOG_IDENT, ex);
            }
            finally
            {
                SetupGate.Release();
            }
        }

        private static async Task DownloadAsync(string url, string expectedHost, string destinationPath)
        {
            using HttpResponseMessage response = await App.HttpClient.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
            response.EnsureSuccessStatusCode();
            Uri? finalUri = response.RequestMessage?.RequestUri;
            if (
                finalUri is null
                || finalUri.Scheme != Uri.UriSchemeHttps
                || !("." + finalUri.Host).EndsWith("." + expectedHost, StringComparison.OrdinalIgnoreCase)
            )
                throw new InvalidDataException("The download did not come from the official HTTPS host");
            if (response.Content.Headers.ContentLength is long length && (length <= 0 || length > MaxDownloadBytes))
                throw new InvalidDataException("The download has an invalid size");

            await using Stream source = await response.Content.ReadAsStreamAsync();
            await using var destination = new FileStream(destinationPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true);
            byte[] buffer = new byte[81920];
            long downloaded = 0;
            int read;
            while ((read = await source.ReadAsync(buffer)) > 0)
            {
                downloaded += read;
                if (downloaded > MaxDownloadBytes)
                    throw new InvalidDataException("The download exceeded the size limit");
                await destination.WriteAsync(buffer.AsMemory(0, read));
            }
        }

        private static async Task ProvisionRuntimeAsync()
        {
            const string LOG_IDENT = "StudioReShadeSetup::ProvisionRuntimeAsync";
            string stagingDir = Path.Combine(Path.GetTempPath(), "Voidstrap-StudioReShade-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(stagingDir);
            try
            {
                App.Logger.WriteLine(LOG_IDENT, "Downloading the pinned ReShade runtime");
                string setupExe = Path.Combine(stagingDir, "ReShade-Setup.exe");
                await DownloadAsync(ReShadeSetupUrl, "reshade.me", setupExe);

                await using (var setupFile = new FileStream(setupExe, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    byte[] setupHash = await SHA256.HashDataAsync(setupFile);
                    if (!Convert.ToHexString(setupHash).Equals(ReShadeSetupSha256, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("The ReShade setup download failed its pinned SHA 256 check");
                }

                string appExe = Environment.ProcessPath ?? throw new InvalidOperationException("Voidstrap's executable path is unavailable");
                string targetExe = Path.Combine(stagingDir, "StudioReShadeTarget.exe");
                File.Copy(appExe, targetExe);

                var psi = new ProcessStartInfo
                {
                    FileName = setupExe,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WorkingDirectory = stagingDir,
                };
                psi.ArgumentList.Add("--headless");
                psi.ArgumentList.Add("--api");
                psi.ArgumentList.Add("dxgi");
                psi.ArgumentList.Add(targetExe);

                using (Process proc = Process.Start(psi) ?? throw new InvalidOperationException("ReShade setup could not be started"))
                {
                    using var timeout = new CancellationTokenSource(SetupTimeoutMs);
                    try
                    {
                        await proc.WaitForExitAsync(timeout.Token);
                    }
                    catch (OperationCanceledException)
                    {
                        try
                        {
                            proc.Kill(true);
                        }
                        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
                        throw new TimeoutException("ReShade setup did not finish in time");
                    }
                    if (proc.ExitCode != 0)
                        throw new InvalidOperationException($"ReShade setup failed with code {proc.ExitCode}");
                }

                string stagedRuntime = Path.Combine(stagingDir, "dxgi.dll");
                if (!File.Exists(stagedRuntime))
                    throw new InvalidDataException("ReShade setup did not produce the runtime");

                string replacementPath = RuntimePath + ".new";
                File.Copy(stagedRuntime, replacementPath, true);
                File.Move(replacementPath, RuntimePath, true);
                File.WriteAllText(RuntimeMarkerPath, ReShadeSetupSha256);
                App.Logger.WriteLine(LOG_IDENT, "ReShade runtime installed");
            }
            catch (Exception ex)
            {
                App.Logger.WriteException(LOG_IDENT, ex);
                throw;
            }
            finally
            {
                try
                {
                    Directory.Delete(stagingDir, true);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }

        private static async Task InstallShadersAsync()
        {
            const string LOG_IDENT = "StudioReShadeSetup::InstallShadersAsync";
            string stagingDir = Path.Combine(Path.GetTempPath(), "Voidstrap-StudioShaders-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(stagingDir);
            try
            {
                App.Logger.WriteLine(LOG_IDENT, "Downloading the standard ReShade shaders");
                string zipPath = Path.Combine(stagingDir, "shaders.zip");
                await DownloadAsync(ShadersUrl, "github.com", zipPath);
                string root = Path.GetFullPath(ShadersDir) + Path.DirectorySeparatorChar;
                using ZipArchive archive = ZipFile.OpenRead(zipPath);
                foreach (ZipArchiveEntry entry in archive.Entries)
                {
                    if (entry.Name.Length == 0)
                        continue;
                    int slash = entry.FullName.IndexOf('/');
                    if (slash < 0)
                        continue;
                    string relative = entry.FullName[(slash + 1)..];
                    if (!relative.StartsWith("Shaders/", StringComparison.Ordinal) && !relative.StartsWith("Textures/", StringComparison.Ordinal))
                        continue;
                    string destination = Path.GetFullPath(Path.Combine(ShadersDir, relative));
                    if (!destination.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                        continue;
                    Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                    entry.ExtractToFile(destination, true);
                }
                App.Logger.WriteLine(LOG_IDENT, "Standard ReShade shaders installed");
            }
            catch (Exception ex)
            {
                App.Logger.WriteException(LOG_IDENT, ex);
            }
            finally
            {
                try
                {
                    Directory.Delete(stagingDir, true);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
    }
}
