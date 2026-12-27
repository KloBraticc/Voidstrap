using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Voidstrap.Platform;

namespace Voidstrap.Platform.Linux;

public sealed record SoberApkAssetIndexPaths(
	string SoberDataDirectory,
	string CacheFile)
{
	public string PackagesDirectory => Path.Combine(SoberDataDirectory, "packages");

	public string ActivePackageFile => Path.Combine(SoberDataDirectory, "assets", "base.apk");

	public static SoberApkAssetIndexPaths CreateDefault()
	{
		string home = Environment.GetEnvironmentVariable("HOME") ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
		if (string.IsNullOrWhiteSpace(home) || !Path.IsPathRooted(home))
			throw new DirectoryNotFoundException("The user home directory is unavailable");

		string cacheHome = Environment.GetEnvironmentVariable("XDG_CACHE_HOME") ?? Path.Combine(home, ".cache");
		if (!Path.IsPathRooted(cacheHome))
			cacheHome = Path.Combine(home, ".cache");

		return new SoberApkAssetIndexPaths(
			Path.Combine(home, ".var", "app", "org.vinegarhq.Sober", "data", "sober"),
			Path.Combine(cacheHome, "voidstrap", "sober.apk.assets.json"));
	}

	public static SoberApkAssetIndexPaths CreateForMocktail(bool flatpak)
	{
		string home = Environment.GetEnvironmentVariable("HOME") ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
		if (string.IsNullOrWhiteSpace(home) || !Path.IsPathRooted(home))
			throw new DirectoryNotFoundException("The user home directory is unavailable");

		string cacheHome = Environment.GetEnvironmentVariable("XDG_CACHE_HOME") ?? Path.Combine(home, ".cache");
		if (!Path.IsPathRooted(cacheHome))
			cacheHome = Path.Combine(home, ".cache");

		return new SoberApkAssetIndexPaths(
			LinuxMocktailRuntimeProvider.MocktailDataRoot(flatpak),
			Path.Combine(cacheHome, "voidstrap", flatpak ? "mocktail.flatpak.apk.assets.json" : "mocktail.native.apk.assets.json"));
	}
}

public sealed class SoberApkAssetIndex
{
	private const string PlatformContentRoot = "PlatformContent/";
	private const string AndroidPlatformRoot = "android";
	private const int MinimumSharedTailSegments = 3;
	private static readonly string[][] InterchangeableExtensions =
	[
		[".dds", ".ktx", ".tex", ".png"],
		[".ogg", ".mp3", ".wav"]
	];

	private readonly Dictionary<string, string> _canonicalPaths;
	private readonly Dictionary<string, List<string>> _byFileName;
	private readonly Dictionary<string, string> _directories;
	private readonly List<string> _platformSegments;

	internal SoberApkAssetIndex(string packageFile, string packageSha256, IEnumerable<string> canonicalPaths)
	{
		PackageFile = packageFile;
		PackageSha256 = packageSha256;
		_canonicalPaths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
		_byFileName = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
		_directories = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
		HashSet<string> platformSegments = new(StringComparer.OrdinalIgnoreCase);
		foreach (string path in canonicalPaths)
		{
			OperationResult<string> normalized = Normalize(path);
			if (!normalized.Succeeded || normalized.Value is null || !string.Equals(normalized.Value, path, StringComparison.Ordinal))
				throw new InvalidDataException("The Sober package contains an invalid asset path");
			if (!_canonicalPaths.TryAdd(normalized.Value, normalized.Value))
				throw new InvalidDataException("The Sober package contains asset paths that differ only by case");

			string fileName = normalized.Value[(normalized.Value.LastIndexOf('/') + 1)..];
			if (!_byFileName.TryGetValue(fileName, out List<string>? bucket))
			{
				bucket = [];
				_byFileName[fileName] = bucket;
			}
			bucket.Add(normalized.Value);

			for (int separator = normalized.Value.IndexOf('/'); separator > 0; separator = normalized.Value.IndexOf('/', separator + 1))
				_directories.TryAdd(normalized.Value[..separator], normalized.Value[..separator]);

			if (normalized.Value.StartsWith(PlatformContentRoot, StringComparison.OrdinalIgnoreCase))
			{
				int separator = normalized.Value.IndexOf('/', PlatformContentRoot.Length);
				if (separator > PlatformContentRoot.Length)
					platformSegments.Add(normalized.Value[PlatformContentRoot.Length..separator]);
			}
		}

		_platformSegments = [.. platformSegments];
	}

	public string PackageFile { get; }

	public string PackageSha256 { get; }

	public IReadOnlyCollection<string> CanonicalPaths => _canonicalPaths.Values;

	public OperationResult<string> Resolve(string logicalPath)
	{
		OperationResult<string> normalized = Normalize(logicalPath);
		if (!normalized.Succeeded || normalized.Value is null)
			return normalized;

		string requested = normalized.Value;
		if (_canonicalPaths.TryGetValue(requested, out string? canonical))
			return OperationResult<string>.Success(canonical);

		string? remapped = ResolveAcrossPlatformSegments(requested) ?? ResolveByUniqueTail(requested) ?? ResolveBySiblingExtension(requested);
		return remapped is null
			? OperationResult<string>.Fail("SoberAssetNotInPackage", "The modification does not match an asset in the installed Sober Roblox package")
			: OperationResult<string>.Success(remapped);
	}

	// The files directly inside a folder. They keep the name of the folder that was asked for, also where the package has another one
	public IReadOnlyList<string> List(string logicalDirectory)
	{
		string prefix = CanonicalizeAdditivePath(logicalDirectory + "/_")[..^1];
		return
		[
			.. _canonicalPaths.Values
				.Where(path => path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && path.IndexOf('/', prefix.Length) < 0)
				.Order(StringComparer.Ordinal)
				.Select(path => logicalDirectory + "/" + path[prefix.Length..])
		];
	}

	// Reads files straight out of the package, those it doesn't have are left out
	public async Task<Dictionary<string, byte[]>> ReadAsync(IReadOnlyCollection<string> logicalPaths, CancellationToken cancellationToken = default)
	{
		Dictionary<string, byte[]> files = new(StringComparer.Ordinal);
		using ZipArchive? archive = File.Exists(PackageFile) ? ZipFile.OpenRead(PackageFile) : null;
		foreach (string logicalPath in logicalPaths)
		{
			cancellationToken.ThrowIfCancellationRequested();
			if (!_canonicalPaths.TryGetValue(CanonicalizeAdditivePath(logicalPath), out string? path))
				continue;
			if (archive is null)
			{
				files[logicalPath] = await File.ReadAllBytesAsync(Path.Combine(PackageFile, path), cancellationToken).ConfigureAwait(false);
				continue;
			}
			if (archive.GetEntry("assets/" + path) is not { } entry)
				continue;
			await using Stream input = entry.Open();
			using MemoryStream content = new(checked((int)entry.Length));
			await input.CopyToAsync(content, cancellationToken).ConfigureAwait(false);
			files[logicalPath] = content.ToArray();
		}
		return files;
	}

	public string CanonicalizeAdditivePath(string logicalPath)
	{
		OperationResult<string> normalized = Normalize(logicalPath);
		if (!normalized.Succeeded || normalized.Value is null)
			return logicalPath;

		List<string> segments = [.. normalized.Value.Split('/')];
		if (segments.Count > 2 && string.Equals(segments[0], PlatformContentRoot.TrimEnd('/'), StringComparison.OrdinalIgnoreCase))
			segments = [AndroidPlatformRoot, .. segments.Skip(2)];

		string prefix = string.Empty;
		for (int index = 0; index < segments.Count - 1; index++)
		{
			string candidate = prefix.Length == 0 ? segments[index] : prefix + "/" + segments[index];
			if (_directories.TryGetValue(candidate, out string? canonical))
			{
				segments[index] = canonical[(canonical.LastIndexOf('/') + 1)..];
				prefix = canonical;
				continue;
			}

			break;
		}

		return string.Join('/', segments);
	}

	private string? ResolveAcrossPlatformSegments(string requested)
	{
		if (!requested.StartsWith(PlatformContentRoot, StringComparison.OrdinalIgnoreCase))
			return null;

		int separator = requested.IndexOf('/', PlatformContentRoot.Length);
		if (separator <= PlatformContentRoot.Length)
			return null;

		string tail = requested[separator..];
		foreach (string segment in _platformSegments)
		{
			string candidate = PlatformContentRoot + segment + tail;
			if (_canonicalPaths.TryGetValue(candidate, out string? canonical))
				return canonical;
		}

		return _canonicalPaths.TryGetValue(AndroidPlatformRoot + tail, out string? android) ? android : null;
	}

	private string? ResolveBySiblingExtension(string requested)
	{
		string extension = Path.GetExtension(requested);
		string[]? family = InterchangeableExtensions.FirstOrDefault(set => set.Contains(extension, StringComparer.OrdinalIgnoreCase));
		if (family is null)
			return null;

		string stem = requested[..^extension.Length];
		foreach (string sibling in family)
		{
			if (string.Equals(sibling, extension, StringComparison.OrdinalIgnoreCase))
				continue;

			string candidate = stem + sibling;
			if (_canonicalPaths.TryGetValue(candidate, out string? canonical))
				return canonical;
			string? remapped = ResolveAcrossPlatformSegments(candidate) ?? ResolveByUniqueTail(candidate);
			if (remapped is not null)
				return remapped;
		}

		return null;
	}

	public async Task<OperationResult<int>> ExtractClientTreeAsync(string destinationDirectory, CancellationToken cancellationToken = default)
	{
		int extracted = 0;
		try
		{
			string root = Path.GetFullPath(destinationDirectory);
			Directory.CreateDirectory(root);
			if (Directory.Exists(PackageFile))
			{
				foreach (string relativeCanonical in CanonicalPaths)
				{
					cancellationToken.ThrowIfCancellationRequested();
					string relative = relativeCanonical;
					if (relative.StartsWith(AndroidPlatformRoot + "/", StringComparison.Ordinal))
						relative = PlatformContentRoot + "pc" + relative[AndroidPlatformRoot.Length..];
					else if (!relative.StartsWith("content/", StringComparison.Ordinal) && !relative.StartsWith("ExtraContent/", StringComparison.Ordinal))
						continue;

					string source = Path.Combine(PackageFile, relativeCanonical.Replace('/', Path.DirectorySeparatorChar));
					if (!File.Exists(source))
						continue;
					string destination = Path.GetFullPath(Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar)));
					if (!destination.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal))
						continue;

					Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
					await using FileStream input = new(source, FileMode.Open, FileAccess.Read, FileShare.Read);
					await using FileStream output = new(destination, FileMode.Create, FileAccess.Write, FileShare.None);
					await input.CopyToAsync(output, cancellationToken).ConfigureAwait(false);
					extracted++;
				}
				return OperationResult<int>.Success(extracted);
			}

			using ZipArchive archive = ZipFile.OpenRead(PackageFile);
			foreach (ZipArchiveEntry entry in archive.Entries)
			{
				cancellationToken.ThrowIfCancellationRequested();
				string fullName = entry.FullName.Normalize(NormalizationForm.FormC);
				if (!fullName.StartsWith("assets/", StringComparison.Ordinal) || fullName.EndsWith('/'))
					continue;

				OperationResult<string> normalized = Normalize(fullName["assets/".Length..]);
				if (!normalized.Succeeded || normalized.Value is null)
					continue;

				string relative = normalized.Value;
				if (relative.StartsWith(AndroidPlatformRoot + "/", StringComparison.Ordinal))
					relative = PlatformContentRoot + "pc" + relative[AndroidPlatformRoot.Length..];
				else if (!relative.StartsWith("content/", StringComparison.Ordinal) && !relative.StartsWith("ExtraContent/", StringComparison.Ordinal))
					continue;

				string destination = Path.GetFullPath(Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar)));
				if (!destination.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal))
					continue;

				Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
				await using FileStream output = new(destination, FileMode.Create, FileAccess.Write, FileShare.None);
				await using Stream input = entry.Open();
				await input.CopyToAsync(output, cancellationToken).ConfigureAwait(false);
				extracted++;
			}
		}
		catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
		{
			throw;
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
		{
			return OperationResult<int>.Fail("SoberApkExtractFailed", "The installed Roblox package could not be read: " + ex.Message);
		}

		return OperationResult<int>.Success(extracted);
	}

	private string? ResolveByUniqueTail(string requested)
	{
		string fileName = requested[(requested.LastIndexOf('/') + 1)..];
		if (!_byFileName.TryGetValue(fileName, out List<string>? candidates) || candidates.Count == 0)
			return null;

		string? best = null;
		int bestLength = -1;
		bool ambiguous = false;
		foreach (string candidate in candidates)
		{
			int length = CommonTailLength(requested, candidate);
			if (length > bestLength)
			{
				bestLength = length;
				best = candidate;
				ambiguous = false;
			}
			else if (length == bestLength)
			{
				ambiguous = true;
			}
		}

		return ambiguous || best is null || SharedTailSegments(requested, best) < MinimumSharedTailSegments ? null : best;
	}

	private static int SharedTailSegments(string left, string right)
	{
		string[] leftSegments = left.Split('/');
		string[] rightSegments = right.Split('/');
		int shared = 0;
		while (shared < leftSegments.Length && shared < rightSegments.Length
			&& string.Equals(leftSegments[^(shared + 1)], rightSegments[^(shared + 1)], StringComparison.OrdinalIgnoreCase))
		{
			shared++;
		}

		return shared;
	}

	private static int CommonTailLength(string left, string right)
	{
		int length = 0;
		while (length < left.Length && length < right.Length
			&& char.ToUpperInvariant(left[^(length + 1)]) == char.ToUpperInvariant(right[^(length + 1)]))
		{
			length++;
		}

		return length;
	}

	public async Task<OperationResult<int>> ExtractEntriesAsync(
		string logicalDirectory,
		string destinationDirectory,
		string searchExtension,
		CancellationToken cancellationToken = default)
	{
		OperationResult<string> normalized = Normalize(logicalDirectory);
		if (!normalized.Succeeded || normalized.Value is null)
			return OperationResult<int>.Fail(normalized.Failure!.Code, normalized.Failure.Message, normalized.Failure.State);

		string prefix = "assets/" + normalized.Value + "/";
		int extracted = 0;
		try
		{
			Directory.CreateDirectory(destinationDirectory);
			if (Directory.Exists(PackageFile))
			{
				string sourceDirectory = Path.Combine(PackageFile, normalized.Value.Replace('/', Path.DirectorySeparatorChar));
				if (Directory.Exists(sourceDirectory))
				{
					foreach (string sourceFile in Directory.EnumerateFiles(sourceDirectory))
					{
						cancellationToken.ThrowIfCancellationRequested();
						string name = Path.GetFileName(sourceFile);
						if (!string.IsNullOrEmpty(searchExtension) && !name.EndsWith(searchExtension, StringComparison.OrdinalIgnoreCase))
							continue;
						string destination = Path.Combine(destinationDirectory, name);
						await using FileStream input = new(sourceFile, FileMode.Open, FileAccess.Read, FileShare.Read);
						await using FileStream output = new(destination, FileMode.Create, FileAccess.Write, FileShare.None);
						await input.CopyToAsync(output, cancellationToken).ConfigureAwait(false);
						extracted++;
					}
				}
				return OperationResult<int>.Success(extracted);
			}

			using ZipArchive archive = ZipFile.OpenRead(PackageFile);
			foreach (ZipArchiveEntry entry in archive.Entries)
			{
				cancellationToken.ThrowIfCancellationRequested();
				string fullName = entry.FullName.Normalize(NormalizationForm.FormC);
				if (!fullName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) || fullName.EndsWith('/'))
					continue;

				string name = fullName[prefix.Length..];
				if (name.Length == 0 || name.Contains('/', StringComparison.Ordinal))
					continue;
				if (!string.IsNullOrEmpty(searchExtension) && !name.EndsWith(searchExtension, StringComparison.OrdinalIgnoreCase))
					continue;

				string destination = Path.Combine(destinationDirectory, name);
				await using FileStream output = new(destination, FileMode.Create, FileAccess.Write, FileShare.None);
				await using Stream input = entry.Open();
				await input.CopyToAsync(output, cancellationToken).ConfigureAwait(false);
				extracted++;
			}
		}
		catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
		{
			throw;
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
		{
			return OperationResult<int>.Fail("SoberApkExtractFailed", "The installed Sober Roblox package could not be read: " + ex.Message);
		}

		return OperationResult<int>.Success(extracted);
	}

	internal static OperationResult<string> Normalize(string? logicalPath)
	{
		if (string.IsNullOrWhiteSpace(logicalPath) || logicalPath.Contains('\0'))
			return OperationResult<string>.Fail("SoberAssetPathInvalid", "The modification contains an invalid asset path");

		string normalized = logicalPath.Replace('\\', '/').Normalize(NormalizationForm.FormC);
		if (normalized.StartsWith('/') || Path.IsPathRooted(normalized) || normalized.Contains(':', StringComparison.Ordinal))
			return OperationResult<string>.Fail("SoberAssetPathInvalid", "The modification contains an unsafe asset path");

		string[] segments = normalized.Split('/', StringSplitOptions.None);
		if (segments.Any(static segment => segment.Length == 0 || segment is "." or ".."))
			return OperationResult<string>.Fail("SoberAssetPathInvalid", "The modification contains an unsafe asset path");

		return OperationResult<string>.Success(string.Join('/', segments));
	}
}

public sealed class SoberApkAssetIndexProvider
{
	private const int MaximumAssetEntries = 300000;
	private const int MaximumPathLength = 4096;
	private static readonly JsonSerializerOptions JsonOptions = new()
	{
		WriteIndented = true
	};

	private readonly SoberApkAssetIndexPaths _paths;

	public SoberApkAssetIndexProvider(SoberApkAssetIndexPaths paths)
	{
		_paths = paths ?? throw new ArgumentNullException(nameof(paths));
	}

	public static SoberApkAssetIndexProvider CreateDefault()
	{
		return new SoberApkAssetIndexProvider(SoberApkAssetIndexPaths.CreateDefault());
	}

	public static SoberApkAssetIndexProvider CreateForMocktail(bool flatpak)
	{
		return new SoberApkAssetIndexProvider(SoberApkAssetIndexPaths.CreateForMocktail(flatpak));
	}

	public async Task<OperationResult<SoberApkAssetIndex>> LoadAsync(CancellationToken cancellationToken = default)
	{
		try
		{
			cancellationToken.ThrowIfCancellationRequested();
			OperationResult<string> packageResult = FindPackageFile(cancellationToken);
			if (!packageResult.Succeeded || packageResult.Value is null)
				return OperationResult<SoberApkAssetIndex>.Fail(packageResult.Failure!.Code, packageResult.Failure.Message, packageResult.Failure.State);

			string packageFile = packageResult.Value;
			bool directorySource = Directory.Exists(packageFile);
			string sha256 = directorySource
				? ComputeDirectoryDigest(packageFile)
				: await ComputeFileDigestAsync(packageFile, cancellationToken).ConfigureAwait(false);

			OperationResult<SoberApkAssetIndex>? cached = await TryReadCacheAsync(packageFile, sha256, cancellationToken).ConfigureAwait(false);
			if (cached is not null)
				return cached;

			OperationResult<List<string>> readResult = directorySource
				? ReadDirectoryAssets(packageFile, cancellationToken)
				: ReadPackageAssets(packageFile, cancellationToken);
			if (!readResult.Succeeded || readResult.Value is null)
				return OperationResult<SoberApkAssetIndex>.Fail(readResult.Failure!.Code, readResult.Failure.Message, readResult.Failure.State);

			SoberApkAssetIndex index;
			try
			{
				index = new SoberApkAssetIndex(packageFile, sha256, readResult.Value);
			}
			catch (InvalidDataException ex)
			{
				return OperationResult<SoberApkAssetIndex>.Fail("SoberApkAssetCaseCollision", ex.Message);
			}

			await WriteCacheAsync(index, cancellationToken).ConfigureAwait(false);
			return OperationResult<SoberApkAssetIndex>.Success(index);
		}
		catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
		{
			throw;
		}
		catch (InvalidDataException ex)
		{
			return OperationResult<SoberApkAssetIndex>.Fail("SoberApkInvalid", "The installed Roblox package is invalid: " + ex.Message);
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
		{
			return OperationResult<SoberApkAssetIndex>.Fail("SoberApkReadFailed", "The installed Roblox package could not be indexed: " + ex.Message);
		}
	}

	private static (string Path, long Length, DateTime Written, string Digest)? _lastDigest;

	// The package has more than 100 MB and is asked for several times in one launch, so its digest is kept until the file changes
	private static async Task<string> ComputeFileDigestAsync(string filePath, CancellationToken cancellationToken)
	{
		FileInfo file = new(filePath);
		if (_lastDigest is { } last && last.Path == file.FullName && last.Length == file.Length && last.Written == file.LastWriteTimeUtc)
			return last.Digest;

		await using FileStream stream = new(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, 131072, FileOptions.Asynchronous | FileOptions.SequentialScan);
		string digest = Convert.ToHexString(await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false));
		_lastDigest = (file.FullName, file.Length, file.LastWriteTimeUtc, digest);
		return digest;
	}

	private static string ComputeDirectoryDigest(string directoryPath)
	{
		string payloadJson = Path.Combine(Directory.GetParent(directoryPath)?.FullName ?? directoryPath, "roblox_payload.json");
		if (File.Exists(payloadJson))
		{
			try
			{
				using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(payloadJson));
				if (doc.RootElement.TryGetProperty("assets", out JsonElement assets)
					&& assets.TryGetProperty("sha256_tree", out JsonElement tree)
					&& tree.ValueKind == JsonValueKind.String
					&& !string.IsNullOrWhiteSpace(tree.GetString()))
					return "DIR:" + tree.GetString();
			}
			catch (Exception)
			{
			}
		}

		byte[] digest = SHA256.HashData(Encoding.UTF8.GetBytes(directoryPath + "|" + Directory.GetLastWriteTimeUtc(directoryPath).Ticks));
		return "DIR:" + Convert.ToHexString(digest);
	}

	private static OperationResult<List<string>> ReadDirectoryAssets(string assetsDirectory, CancellationToken cancellationToken)
	{
		List<string> paths = [];
		HashSet<string> exact = new(StringComparer.Ordinal);
		HashSet<string> insensitive = new(StringComparer.OrdinalIgnoreCase);
		Stack<string> pending = new();
		pending.Push(assetsDirectory);
		while (pending.Count > 0)
		{
			cancellationToken.ThrowIfCancellationRequested();
			string current = pending.Pop();
			foreach (FileSystemInfo entry in new DirectoryInfo(current).EnumerateFileSystemInfos())
			{
				cancellationToken.ThrowIfCancellationRequested();
				if (IsSymbolicLink(entry))
					continue;
				if (entry is DirectoryInfo)
				{
					pending.Push(entry.FullName);
					continue;
				}
				if (entry is not FileInfo)
					continue;
				if (paths.Count >= MaximumAssetEntries)
					return OperationResult<List<string>>.Fail("SoberApkTooLarge", "The installed Roblox package contains too many assets");
				string relative = Path.GetRelativePath(assetsDirectory, entry.FullName).Replace('\\', '/');
				OperationResult<string> normalized = SoberApkAssetIndex.Normalize(relative);
				if (!normalized.Succeeded || normalized.Value is null)
					continue;
				if (!exact.Add(normalized.Value) || !insensitive.Add(normalized.Value))
					continue;
				paths.Add(normalized.Value);
			}
		}

		if (paths.Count == 0)
			return OperationResult<List<string>>.Fail("SoberApkAssetsMissing", "The installed Roblox package does not contain an assets directory");
		paths.Sort(StringComparer.Ordinal);
		return OperationResult<List<string>>.Success(paths);
	}

	private OperationResult<string> FindPackageFile(CancellationToken cancellationToken)
	{
		string activePackage = Path.GetFullPath(_paths.ActivePackageFile);
		if (File.Exists(activePackage))
			return ValidatePackageFile(activePackage);

		OperationResult<string>? mocktailSource = TryFindMocktailPackageSource();
		if (mocktailSource is not null)
			return mocktailSource;

		string packagesRoot = Path.GetFullPath(_paths.PackagesDirectory);
		if (!Directory.Exists(packagesRoot))
			return OperationResult<string>.Fail("SoberApkMissing", "Sober must finish installing Roblox before modifications can be applied", CapabilityState.RequiresExternalRuntime);
		if (IsSymbolicLink(new DirectoryInfo(packagesRoot)))
			return OperationResult<string>.Fail("SoberApkPathInvalid", "The Sober packages directory cannot be a symbolic link");

		List<FileInfo> candidates = [];
		Stack<DirectoryInfo> pending = new();
		pending.Push(new DirectoryInfo(packagesRoot));
		while (pending.Count > 0)
		{
			cancellationToken.ThrowIfCancellationRequested();
			DirectoryInfo directory = pending.Pop();
			foreach (FileSystemInfo entry in directory.EnumerateFileSystemInfos())
			{
				cancellationToken.ThrowIfCancellationRequested();
				if (IsSymbolicLink(entry))
					return OperationResult<string>.Fail("SoberApkPathInvalid", "The Sober packages directory contains a symbolic link");
				if (entry is DirectoryInfo child)
				{
					pending.Push(child);
					continue;
				}
				if (entry is FileInfo file
					&& file.Extension.Equals(".apk", StringComparison.OrdinalIgnoreCase)
					&& string.Equals(file.Directory?.Name, "com.roblox.client", StringComparison.Ordinal))
				{
					candidates.Add(file);
				}
			}
		}

		if (candidates.Count == 0)
			return OperationResult<string>.Fail("SoberApkMissing", "Sober must finish installing Roblox before modifications can be applied", CapabilityState.RequiresExternalRuntime);

		List<FileInfo> preferred = candidates
			.Where(static candidate => string.Equals(candidate.Name, "base.apk", StringComparison.Ordinal))
			.ToList();
		if (preferred.Count == 0)
			preferred = candidates;

		preferred.Sort(static (left, right) =>
		{
			int size = right.Length.CompareTo(left.Length);
			return size != 0 ? size : StringComparer.Ordinal.Compare(left.FullName, right.FullName);
		});

		return ValidatePackageFile(preferred[0].FullName);
	}

	private OperationResult<string>? TryFindMocktailPackageSource()
	{
		string dataRoot = Path.GetFullPath(_paths.SoberDataDirectory);
		string currentManifest = Path.Combine(dataRoot, "current.json");
		if (File.Exists(currentManifest))
		{
			try
			{
				using JsonDocument document = JsonDocument.Parse(File.ReadAllText(currentManifest));
				if (document.RootElement.ValueKind == JsonValueKind.Object
					&& document.RootElement.TryGetProperty("payload_path", out JsonElement payloadElement)
					&& payloadElement.ValueKind == JsonValueKind.String
					&& payloadElement.GetString() is { Length: > 0 } payloadPath)
				{
					string payloadRoot = Path.GetFullPath(Path.Combine(dataRoot, payloadPath));
					if (payloadRoot.StartsWith(dataRoot + Path.DirectorySeparatorChar, StringComparison.Ordinal))
					{
						string baseApk = Path.Combine(payloadRoot, "sober_apk", "base.apk");
						if (File.Exists(baseApk))
							return ValidatePackageFile(baseApk);
						string assetsDir = Path.Combine(payloadRoot, "assets");
						if (Directory.Exists(assetsDir))
							return OperationResult<string>.Success(assetsDir);
					}
				}
			}
			catch (Exception)
			{
			}
		}

		string payloadsRoot = Path.Combine(dataRoot, "payloads");
		if (!Directory.Exists(payloadsRoot) || IsSymbolicLink(new DirectoryInfo(payloadsRoot)))
			return null;

		List<DirectoryInfo> payloadDirs = new DirectoryInfo(payloadsRoot)
			.EnumerateDirectories()
			.Where(static d => !IsSymbolicLink(d))
			.OrderByDescending(static d => d.LastWriteTimeUtc)
			.ToList();
		foreach (DirectoryInfo dir in payloadDirs)
		{
			string baseApk = Path.Combine(dir.FullName, "sober_apk", "base.apk");
			if (File.Exists(baseApk))
				return ValidatePackageFile(baseApk);
		}
		foreach (DirectoryInfo dir in payloadDirs)
		{
			string assetsDir = Path.Combine(dir.FullName, "assets");
			if (Directory.Exists(assetsDir))
				return OperationResult<string>.Success(assetsDir);
		}
		return null;
	}

	private static OperationResult<string> ValidatePackageFile(string packageFile)
	{
		FileInfo file = new(packageFile);
		if (IsSymbolicLink(file) || (file.Attributes & FileAttributes.Device) != 0)
			return OperationResult<string>.Fail("SoberApkPathInvalid", "The Sober Roblox package must be a regular file");
		if (file.Length == 0)
			return OperationResult<string>.Fail("SoberApkInvalid", "The installed Sober Roblox package is empty");
		return OperationResult<string>.Success(file.FullName);
	}

	private static OperationResult<List<string>> ReadPackageAssets(string packageFile, CancellationToken cancellationToken)
	{
		using FileStream stream = new(packageFile, FileMode.Open, FileAccess.Read, FileShare.Read, 131072, FileOptions.SequentialScan);
		using ZipArchive archive = new(stream, ZipArchiveMode.Read, false);
		List<string> paths = [];
		HashSet<string> exact = new(StringComparer.Ordinal);
		HashSet<string> insensitive = new(StringComparer.OrdinalIgnoreCase);
		foreach (ZipArchiveEntry entry in archive.Entries)
		{
			cancellationToken.ThrowIfCancellationRequested();
			string fullName = entry.FullName.Normalize(NormalizationForm.FormC);
			if (!fullName.StartsWith("assets/", StringComparison.Ordinal) || fullName.EndsWith('/'))
				continue;
			if (paths.Count >= MaximumAssetEntries)
				return OperationResult<List<string>>.Fail("SoberApkTooLarge", "The installed Sober Roblox package contains too many assets");
			if (fullName.Length > MaximumPathLength)
				return OperationResult<List<string>>.Fail("SoberApkPathInvalid", "The installed Sober Roblox package contains an invalid asset path");

			int unixType = (entry.ExternalAttributes >> 16) & 0xf000;
			if (unixType != 0 && unixType != 0x8000)
				return OperationResult<List<string>>.Fail("SoberApkAssetTypeInvalid", "The installed Sober Roblox package contains a nonregular asset");

			OperationResult<string> normalized = SoberApkAssetIndex.Normalize(fullName[7..]);
			if (!normalized.Succeeded || normalized.Value is null)
				return OperationResult<List<string>>.Fail("SoberApkPathInvalid", "The installed Sober Roblox package contains an invalid asset path");
			if (!exact.Add(normalized.Value))
				return OperationResult<List<string>>.Fail("SoberApkDuplicateAsset", "The installed Sober Roblox package contains a duplicate asset path");
			if (!insensitive.Add(normalized.Value))
				return OperationResult<List<string>>.Fail("SoberApkAssetCaseCollision", "The installed Sober Roblox package contains asset paths that differ only by case");
			paths.Add(normalized.Value);
		}

		if (paths.Count == 0)
			return OperationResult<List<string>>.Fail("SoberApkAssetsMissing", "The installed Sober Roblox package does not contain an assets directory");

		paths.Sort(StringComparer.Ordinal);
		return OperationResult<List<string>>.Success(paths);
	}

	private async Task<OperationResult<SoberApkAssetIndex>?> TryReadCacheAsync(string packageFile, string sha256, CancellationToken cancellationToken)
	{
		string cacheFile = Path.GetFullPath(_paths.CacheFile);
		if (!File.Exists(cacheFile))
			return null;
		if (IsSymbolicLink(new FileInfo(cacheFile)))
			return OperationResult<SoberApkAssetIndex>.Fail("SoberApkCacheInvalid", "The Sober asset index cache cannot be a symbolic link");

		await using FileStream stream = new(cacheFile, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.Asynchronous | FileOptions.SequentialScan);
		CacheDocument? cache = await JsonSerializer.DeserializeAsync<CacheDocument>(stream, JsonOptions, cancellationToken).ConfigureAwait(false);
		if (cache is null || !string.Equals(cache.PackageSha256, sha256, StringComparison.Ordinal) || cache.Paths is null)
			return null;

		try
		{
			return OperationResult<SoberApkAssetIndex>.Success(new SoberApkAssetIndex(packageFile, sha256, cache.Paths));
		}
		catch (InvalidDataException ex)
		{
			return OperationResult<SoberApkAssetIndex>.Fail("SoberApkCacheInvalid", ex.Message);
		}
	}

	private async Task WriteCacheAsync(SoberApkAssetIndex index, CancellationToken cancellationToken)
	{
		string cacheFile = Path.GetFullPath(_paths.CacheFile);
		string? directory = Path.GetDirectoryName(cacheFile);
		if (string.IsNullOrWhiteSpace(directory))
			throw new IOException("The Sober asset index cache path is invalid");
		Directory.CreateDirectory(directory);
		if (IsSymbolicLink(new DirectoryInfo(directory)) || (File.Exists(cacheFile) && IsSymbolicLink(new FileInfo(cacheFile))))
			throw new IOException("The Sober asset index cache path is unsafe");

		string temporary = Path.Combine(directory, ".voidstrap." + Guid.NewGuid().ToString("N") + ".tmp");
		try
		{
			CacheDocument cache = new(index.PackageSha256, index.CanonicalPaths.Order(StringComparer.Ordinal).ToArray());
			await using (FileStream stream = new(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, FileOptions.Asynchronous | FileOptions.SequentialScan))
			{
				await JsonSerializer.SerializeAsync(stream, cache, JsonOptions, cancellationToken).ConfigureAwait(false);
				await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
				stream.Flush(true);
			}
			if (!OperatingSystem.IsWindows())
				File.SetUnixFileMode(temporary, UnixFileMode.UserRead | UnixFileMode.UserWrite);
			File.Move(temporary, cacheFile, true);
		}
		finally
		{
			if (File.Exists(temporary))
				File.Delete(temporary);
		}
	}

	private static bool IsSymbolicLink(FileSystemInfo entry)
	{
		entry.Refresh();
		return entry.LinkTarget is not null || (entry.Exists && (entry.Attributes & FileAttributes.ReparsePoint) != 0);
	}

	private sealed record CacheDocument(string PackageSha256, string[] Paths);
}
