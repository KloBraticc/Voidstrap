using System;
using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace Voidstrap.Utility;

internal static class MediaContentFilter
{
    private const int MaxIconBytes = 1024 * 1024;
    private const int MaxIconPixels = 1024;
    private const string ModelHash = "e9350e576608afe4b57a089ffeb0ebafa1389cdcea4882dd61df28c45f1c24d2";
    private const string ModelRoot =
        "https://huggingface.co/KanariKanaru/nsfw-image-detection-384-onnx/resolve/8edc47eedf74b30fd379673bc202fe3b754b1538/";
    private const string OnnxRuntimeUrl =
        "https://api.nuget.org/v3-flatcontainer/microsoft.ml.onnxruntime.directml/1.24.4/microsoft.ml.onnxruntime.directml.1.24.4.nupkg";
    private const string OnnxRuntimeHash = "e7eedec6a6f26dc39dc948276a75ef6d2bee3fff944d874ceed0bbd3b97bff40";
    private const string PortableOnnxRuntimeUrl =
        "https://api.nuget.org/v3-flatcontainer/microsoft.ml.onnxruntime/1.24.4/microsoft.ml.onnxruntime.1.24.4.nupkg";
    private const string IntelMacOnnxRuntimeUrl =
        "https://api.nuget.org/v3-flatcontainer/microsoft.ml.onnxruntime/1.23.2/microsoft.ml.onnxruntime.1.23.2.nupkg";
    private static readonly HttpClient Http = VpnHttpClient.Create(TimeSpan.FromMinutes(3));
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static InferenceSession? _session;
    private static DateTime _retryAfter;
    private static bool _resolverRegistered;
    private static int _prewarmRunning;

    internal static bool IsReady => _session != null;

    internal static void EnsurePrewarmed()
    {
        if (_session != null || string.IsNullOrEmpty(Paths.Cache) || OnnxRuntimeAsset() == null)
            return;
        string folder = Path.Combine(Paths.Cache, "MediaFilter");
        string onnxDll = Path.Combine(folder, OnnxLibraryName);
        string rishadeDll = Path.Combine(Paths.LocalAppData, "RiShade", "onnxruntime.dll");
        string modelPath = Path.Combine(folder, "content.onnx");
        if ((File.Exists(onnxDll) || (Platform.IsWindows && File.Exists(rishadeDll))) && File.Exists(modelPath))
            return;
        if (Interlocked.Exchange(ref _prewarmRunning, 1) != 0)
            return;
        _ = Task.Run(async () =>
        {
            try
            {
                await Gate.WaitAsync().ConfigureAwait(false);
                try
                {
                    if (_session == null && DateTime.UtcNow >= _retryAfter)
                        await EnsureAssetsAsync().ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _retryAfter = DateTime.UtcNow.AddSeconds(15);
                    App.Logger?.WriteWarning("MediaContentFilter", "Background content checker setup failed: " + ex.GetType().Name);
                }
                finally
                {
                    Gate.Release();
                }
            }
            finally
            {
                Interlocked.Exchange(ref _prewarmRunning, 0);
            }
        });
    }

    internal static async Task<BitmapSource?> LoadCheckedIconAsync(string path)
    {
        try
        {
            if (new FileInfo(path).Length > MaxIconBytes)
                return null;
            return await LoadCheckedIconAsync(await File.ReadAllBytesAsync(path).ConfigureAwait(false)).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            App.Logger?.WriteWarning("MediaContentFilter", "The mod icon was hidden: " + ex.GetType().Name);
            return null;
        }
    }

    internal static Task<BitmapSource?> LoadCheckedIconAsync(byte[] bytes, bool verifiedLibraryIcon = false) =>
        Task.Run(async () =>
        {
            try
            {
                if (bytes.Length > MaxIconBytes)
                    return null;
                BitmapSource? shown;
                if (Platform.IsWindows)
                {
                    using MemoryStream stream = new(bytes, false);
                    BitmapDecoder decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.IgnoreImageCache, BitmapCacheOption.OnLoad);
                    BitmapFrame[] frames = decoder.Frames.ToArray();
                    if (frames.Length == 0 || frames.Length > 64)
                        return null;
                    BitmapFrame best = frames.OrderByDescending(frame => frame.PixelWidth).First();
                    best.Freeze();
                    shown = best;
                }
                else
                {
                    shown = SafeImaging.FromBytes(bytes);
                    if (shown == null)
                        return null;
                    if (!shown.IsFrozen && shown.CanFreeze)
                        shown.Freeze();
                }
                if (shown.PixelWidth <= 0 || shown.PixelHeight <= 0 || shown.PixelWidth > MaxIconPixels || shown.PixelHeight > MaxIconPixels)
                    return null;
                string approval = ApprovalPath(bytes);
                if (verifiedLibraryIcon)
                {
                    if (!File.Exists(approval))
                        RememberApproval(approval);
                }
                else if (!File.Exists(approval))
                {
                    if (!await IsAllowedAsync(shown).ConfigureAwait(false))
                        return null;
                    RememberApproval(approval);
                }
                return shown;
            }
            catch (Exception ex)
            {
                App.Logger?.WriteWarning("MediaContentFilter", "The mod icon was hidden: " + ex.GetType().Name);
                return null;
            }
        });

    internal static bool TryIsApprovedCached(byte[] bytes, int frameWidth = 0, int frameHeight = 0)
    {
        try
        {
            if (string.IsNullOrEmpty(Paths.Cache))
                return false;
            return File.Exists(ApprovalPath(bytes, frameWidth, frameHeight));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    internal static void RememberApproval(byte[] bytes, int frameWidth = 0, int frameHeight = 0)
    {
        if (string.IsNullOrEmpty(Paths.Cache))
            return;
        RememberApproval(ApprovalPath(bytes, frameWidth, frameHeight));
    }

    private static string ApprovalPath(byte[] bytes, int frameWidth = 0, int frameHeight = 0)
    {
        byte[] hash;
        if (frameWidth == 0 && frameHeight == 0)
        {
            hash = SHA256.HashData(bytes);
        }
        else
        {
            using IncrementalHash incremental = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            incremental.AppendData(bytes);
            incremental.AppendData(Encoding.UTF8.GetBytes("\0" + frameWidth + "\0" + frameHeight));
            hash = incremental.GetHashAndReset();
        }
        return Path.Combine(Paths.Cache, "MediaFilter", "Approved-" + ModelHash[..12], Convert.ToHexString(hash));
    }

    private static void RememberApproval(string path)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, []);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            App.Logger?.WriteWarning("MediaContentFilter", "The icon check result could not be saved: " + ex.GetType().Name);
        }
    }

    internal static Task<bool> IsAllowedAsync(BitmapSource source)
    {
        BitmapSource converted =
            source.Format == PixelFormats.Bgra32 ? source : new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
        byte[] pixels = new byte[checked(converted.PixelWidth * converted.PixelHeight * 4)];
        converted.CopyPixels(pixels, converted.PixelWidth * 4, 0);
        return IsAllowedAsync(new Raster(converted.PixelWidth, converted.PixelHeight, pixels));
    }

    internal static async Task<bool> IsAllowedAsync(Raster raster)
    {
        await Gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_session == null)
            {
                if (DateTime.UtcNow < _retryAfter)
                    return false;
                await InitializeAsync().ConfigureAwait(false);
            }
            if (!CheckRaster(raster))
                return false;
            if (raster.Width > 384 || raster.Height > 384)
                for (int y = 0; y < raster.Height; y += 384)
                    for (int x = 0; x < raster.Width; x += 384)
                        if (!CheckRaster(raster.Crop(x, y, Math.Min(384, raster.Width - x), Math.Min(384, raster.Height - y))))
                            return false;
            return true;
        }
        catch (Exception ex)
        {
            _retryAfter = DateTime.UtcNow.AddMinutes(1);
            App.Logger?.WriteWarning("MediaContentFilter", "Media was hidden because local content checking failed: " + ex.GetType().Name);
            return false;
        }
        finally
        {
            Gate.Release();
        }
    }

    private static bool Check(Raster raster, byte background)
    {
        DenseTensor<float> input = new([1, 3, 384, 384]);
        for (int y = 0; y < 384; y++)
            for (int x = 0; x < 384; x++)
            {
                int offset = (y * 384 + x) * 4;
                float alpha = raster.Pixels[offset + 3] / 255f;
                for (int channel = 0; channel < 3; channel++)
                    input[0, channel, y, x] = (raster.Pixels[offset + 2 - channel] * alpha + background * (1 - alpha)) / 127.5f - 1;
            }
        using IDisposableReadOnlyCollection<DisposableNamedOnnxValue> output = _session!.Run([
            NamedOnnxValue.CreateFromTensor("input", input),
        ]);
        float[] logits = output.Single(value => value.Name == "logits").AsEnumerable<float>().ToArray();
        return logits.Length == 2
            && float.IsFinite(logits[0])
            && float.IsFinite(logits[1])
            && 1 / (1 + Math.Exp((double)logits[1] - logits[0])) < RejectScore;
    }

    private const double RejectScore = 0.60;

    private static bool CheckRaster(Raster raster)
    {
        Raster resized = raster.Resize(384, 384);
        bool transparent = false;
        for (int i = 3; i < resized.Pixels.Length; i += 4)
            transparent |= resized.Pixels[i] != 255;
        return Check(resized, 255) && (!transparent || Check(resized, 0));
    }

    private static async Task<string> EnsureAssetsAsync()
    {
        string folder = Path.Combine(Paths.Cache, "MediaFilter");
        Directory.CreateDirectory(folder);
        string onnxDll = Path.Combine(folder, OnnxLibraryName);
        string rishadeDll = Path.Combine(Paths.LocalAppData, "RiShade", "onnxruntime.dll");
        if (!File.Exists(onnxDll) && !(Platform.IsWindows && File.Exists(rishadeDll)))
            await DownloadOnnxRuntimeAsync(onnxDll).ConfigureAwait(false);
        string path = Path.Combine(folder, "content.onnx");
        if (
            !File.Exists(path)
            || new FileInfo(path).Length > 32 * 1024 * 1024
            || !MatchesHash(await File.ReadAllBytesAsync(path).ConfigureAwait(false), ModelHash)
        )
            await DownloadAsync("model.onnx", path, ModelHash).ConfigureAwait(false);
        await EnsureNoticeAsync(folder, "LICENSE-APACHE-2.0.txt", "b4123048cb9e96f48ec9ab9e0ec5fe34b6c5a2eb648e88550cc7a630763134c3")
            .ConfigureAwait(false);
        await EnsureNoticeAsync(folder, "MODEL_NOTICES.md", "265c7254d699ce034c215fb1c10d0e45a2b7fd5572b4f0786cff8af3bc1fc908")
            .ConfigureAwait(false);
        return path;
    }

    private static async Task InitializeAsync()
    {
        RegisterResolver();
        string path = await EnsureAssetsAsync().ConfigureAwait(false);
        using SessionOptions options = new() { IntraOpNumThreads = 2, InterOpNumThreads = 1 };
        _session = new InferenceSession(path, options);
    }

    private static string OnnxLibraryName =>
        Platform.IsWindows ? "onnxruntime.dll"
        : Platform.IsMacOS ? "libonnxruntime.dylib"
        : "libonnxruntime.so";

    private static (string Url, string Entry, string Hash)? OnnxRuntimeAsset()
    {
        if (Platform.IsWindows)
            return (OnnxRuntimeUrl, "runtimes/win-x64/native/onnxruntime.dll", OnnxRuntimeHash);
        if (Platform.IsFreeBSD || RuntimeInformation.RuntimeIdentifier.Contains("musl", StringComparison.OrdinalIgnoreCase))
            return null;
        return (Platform.IsMacOS, RuntimeInformation.ProcessArchitecture) switch
        {
            (true, Architecture.Arm64) => (
                PortableOnnxRuntimeUrl,
                "runtimes/osx-arm64/native/libonnxruntime.dylib",
                "0db33e160224e480c17932799d1dfaea59853b8e722b57bf61932c87e03586f0"
            ),
            (true, Architecture.X64) => (
                IntelMacOnnxRuntimeUrl,
                "runtimes/osx-x64/native/libonnxruntime.dylib",
                "8c9c78de65ea3786f987c0d980e9c1b13a3a5fbc6b3e2965ba05b450e6e4c054"
            ),
            (false, Architecture.X64) => (
                PortableOnnxRuntimeUrl,
                "runtimes/linux-x64/native/libonnxruntime.so",
                "d132535d051344ff5c64c9c200004150559049a81ed330eb4422c1962fb6b7e4"
            ),
            (false, Architecture.Arm64) => (
                PortableOnnxRuntimeUrl,
                "runtimes/linux-arm64/native/libonnxruntime.so",
                "52b2a0e75e79468404284fec38ad5ee1a7a996232274f5e1b84f3e793fb07554"
            ),
            _ => null,
        };
    }

    private static void RegisterResolver()
    {
        if (Interlocked.Exchange(ref _resolverRegistered, true))
            return;
        if (Platform.IsWindows)
        {
            string local = Path.Combine(Paths.Cache, "MediaFilter", OnnxLibraryName);
            string rishade = Path.Combine(Paths.LocalAppData, "RiShade", "onnxruntime.dll");
            if (!(File.Exists(local) && NativeLibrary.TryLoad(local, out _)) && File.Exists(rishade))
                NativeLibrary.TryLoad(rishade, out _);
            return;
        }
        try
        {
            NativeLibrary.SetDllImportResolver(
                typeof(InferenceSession).Assembly,
                (name, assembly, path) =>
                {
                    if (name.Equals("onnxruntime", StringComparison.OrdinalIgnoreCase))
                    {
                        string local = Path.Combine(Paths.Cache, "MediaFilter", OnnxLibraryName);
                        if (File.Exists(local) && NativeLibrary.TryLoad(local, out IntPtr handle))
                            return handle;
                    }
                    return IntPtr.Zero;
                }
            );
        }
        catch { }
    }

    private static async Task DownloadOnnxRuntimeAsync(string target)
    {
        if (OnnxRuntimeAsset() is not { } asset)
            return;
        if (await TryDownloadZipEntryRangeAsync(asset.Url, asset.Entry, asset.Hash, target).ConfigureAwait(false))
            return;
        string tempZip = target + ".zip.tmp";
        string tempDll = target + ".tmp";
        try
        {
            using (
                HttpResponseMessage response = await Http.GetAsync(asset.Url, HttpCompletionOption.ResponseHeadersRead)
                    .ConfigureAwait(false)
            )
            {
                response.EnsureSuccessStatusCode();
                await using FileStream fs = new(tempZip, FileMode.Create, FileAccess.Write, FileShare.None);
                await response.Content.CopyToAsync(fs).ConfigureAwait(false);
            }
            using ZipArchive zip = ZipFile.OpenRead(tempZip);
            ZipArchiveEntry? entry = zip.GetEntry(asset.Entry);
            if (entry != null)
            {
                entry.ExtractToFile(tempDll, true);
                byte[] bytes = await File.ReadAllBytesAsync(tempDll).ConfigureAwait(false);
                if (MatchesHash(bytes, asset.Hash))
                    File.Move(tempDll, target, true);
                else if (File.Exists(tempDll))
                    File.Delete(tempDll);
            }
        }
        catch (Exception ex)
        {
            App.Logger?.WriteWarning("MediaContentFilter", "The local content checker runtime could not be downloaded: " + ex.GetType().Name);
        }
        finally
        {
            if (File.Exists(tempZip))
                File.Delete(tempZip);
            if (File.Exists(tempDll))
                File.Delete(tempDll);
        }
    }

    private static async Task<bool> TryDownloadZipEntryRangeAsync(string url, string entryName, string expectedHash, string target)
    {
        string tempDll = target + ".tmp";
        try
        {
            using HttpRequestMessage headRequest = new(HttpMethod.Head, url);
            using HttpResponseMessage headResponse = await Http.SendAsync(headRequest, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
            if (!headResponse.IsSuccessStatusCode || headResponse.Content.Headers.ContentLength is not long totalLength || totalLength < 22)
                return false;

            long tailStart = Math.Max(0, totalLength - 65557);
            byte[]? tail = await GetRangeAsync(url, tailStart, totalLength - 1).ConfigureAwait(false);
            if (tail == null || tail.Length < 22)
                return false;

            int eocd = -1;
            for (int i = tail.Length - 22; i >= 0; i--)
            {
                if (tail[i] == 0x50 && tail[i + 1] == 0x4b && tail[i + 2] == 0x05 && tail[i + 3] == 0x06)
                {
                    eocd = i;
                    break;
                }
            }
            if (eocd < 0)
                return false;

            uint cdSize = BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(eocd + 12, 4));
            uint cdOffset = BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(eocd + 16, 4));
            if (cdSize == 0 || cdSize == uint.MaxValue || cdOffset == uint.MaxValue || (long)cdOffset + cdSize > totalLength)
                return false;

            byte[]? centralDirectory = await GetRangeAsync(url, cdOffset, (long)cdOffset + cdSize - 1).ConfigureAwait(false);
            if (centralDirectory == null || centralDirectory.Length != cdSize)
                return false;

            int pos = 0;
            while (pos + 46 <= centralDirectory.Length)
            {
                if (
                    centralDirectory[pos] != 0x50
                    || centralDirectory[pos + 1] != 0x4b
                    || centralDirectory[pos + 2] != 0x01
                    || centralDirectory[pos + 3] != 0x02
                )
                    break;
                ushort method = BinaryPrimitives.ReadUInt16LittleEndian(centralDirectory.AsSpan(pos + 10, 2));
                uint compressedSize = BinaryPrimitives.ReadUInt32LittleEndian(centralDirectory.AsSpan(pos + 20, 4));
                uint uncompressedSize = BinaryPrimitives.ReadUInt32LittleEndian(centralDirectory.AsSpan(pos + 24, 4));
                ushort nameLength = BinaryPrimitives.ReadUInt16LittleEndian(centralDirectory.AsSpan(pos + 28, 2));
                ushort extraLength = BinaryPrimitives.ReadUInt16LittleEndian(centralDirectory.AsSpan(pos + 30, 2));
                ushort commentLength = BinaryPrimitives.ReadUInt16LittleEndian(centralDirectory.AsSpan(pos + 32, 2));
                uint localOffset = BinaryPrimitives.ReadUInt32LittleEndian(centralDirectory.AsSpan(pos + 42, 4));
                if (pos + 46 + nameLength > centralDirectory.Length)
                    break;
                string name = Encoding.UTF8.GetString(centralDirectory, pos + 46, nameLength);
                pos += 46 + nameLength + extraLength + commentLength;
                if (!string.Equals(name, entryName, StringComparison.Ordinal))
                    continue;
                if (
                    method is not (0 or 8)
                    || compressedSize == 0
                    || compressedSize == uint.MaxValue
                    || uncompressedSize == uint.MaxValue
                    || localOffset == uint.MaxValue
                    || uncompressedSize > 96 * 1024 * 1024
                )
                    return false;

                long headerEnd = Math.Min(totalLength - 1, (long)localOffset + 29);
                byte[]? localHeader = await GetRangeAsync(url, localOffset, headerEnd).ConfigureAwait(false);
                if (
                    localHeader == null
                    || localHeader.Length < 30
                    || localHeader[0] != 0x50
                    || localHeader[1] != 0x4b
                    || localHeader[2] != 0x03
                    || localHeader[3] != 0x04
                )
                    return false;
                ushort localNameLength = BinaryPrimitives.ReadUInt16LittleEndian(localHeader.AsSpan(26, 2));
                ushort localExtraLength = BinaryPrimitives.ReadUInt16LittleEndian(localHeader.AsSpan(28, 2));
                long dataOffset = (long)localOffset + 30 + localNameLength + localExtraLength;
                if (dataOffset + compressedSize > totalLength)
                    return false;

                byte[]? compressed = await GetRangeAsync(url, dataOffset, dataOffset + compressedSize - 1).ConfigureAwait(false);
                if (compressed == null || compressed.Length != compressedSize)
                    return false;

                byte[] extracted;
                if (method == 0)
                {
                    extracted = compressed;
                }
                else
                {
                    using MemoryStream input = new(compressed, false);
                    using DeflateStream deflate = new(input, CompressionMode.Decompress);
                    using MemoryStream output = new((int)uncompressedSize);
                    await deflate.CopyToAsync(output).ConfigureAwait(false);
                    extracted = output.ToArray();
                }

                if (extracted.Length != uncompressedSize || !MatchesHash(extracted, expectedHash))
                    return false;

                await File.WriteAllBytesAsync(tempDll, extracted).ConfigureAwait(false);
                File.Move(tempDll, target, true);
                return true;
            }
            return false;
        }
        catch (Exception ex)
        {
            App.Logger?.WriteWarning("MediaContentFilter", "Range download fallback triggered: " + ex.GetType().Name);
            return false;
        }
        finally
        {
            if (File.Exists(tempDll))
                File.Delete(tempDll);
        }
    }

    private static async Task<byte[]?> GetRangeAsync(string url, long from, long to)
    {
        using HttpRequestMessage request = new(HttpMethod.Get, url);
        request.Headers.Range = new RangeHeaderValue(from, to);
        using HttpResponseMessage response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
        if (response.StatusCode != HttpStatusCode.PartialContent)
            return null;
        return await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
    }

    private static async Task EnsureNoticeAsync(string folder, string name, string hash)
    {
        string path = Path.Combine(folder, name);
        if (
            !File.Exists(path)
            || new FileInfo(path).Length > 1024 * 1024
            || !MatchesHash(await File.ReadAllBytesAsync(path).ConfigureAwait(false), hash)
        )
            await DownloadAsync(name, path, hash).ConfigureAwait(false);
    }

    internal static bool MatchesHash(byte[] bytes, string expected) =>
        Convert.ToHexString(SHA256.HashData(bytes)).Equals(expected, StringComparison.OrdinalIgnoreCase);

    private static async Task DownloadAsync(string name, string path, string hash)
    {
        using HttpResponseMessage response = await Http.GetAsync(ModelRoot + name, HttpCompletionOption.ResponseHeadersRead)
            .ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        using Stream stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
        using MemoryStream bytes = new();
        byte[] buffer = new byte[81920];
        int count;
        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(60));
        while ((count = await stream.ReadAsync(buffer, deadline.Token).ConfigureAwait(false)) != 0)
        {
            if (bytes.Length + count > 32 * 1024 * 1024)
                throw new InvalidDataException("The content checker download exceeds its size limit");
            bytes.Write(buffer, 0, count);
        }
        byte[] data = bytes.ToArray();
        if (!MatchesHash(data, hash))
            throw new InvalidDataException("The content checker checksum does not match");
        string temporary = path + ".tmp";
        try
        {
            await File.WriteAllBytesAsync(temporary, data).ConfigureAwait(false);
            File.Move(temporary, path, true);
        }
        finally
        {
            if (File.Exists(temporary))
                File.Delete(temporary);
        }
    }
}
