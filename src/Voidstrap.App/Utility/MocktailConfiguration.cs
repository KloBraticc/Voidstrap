using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Voidstrap.Enums;
using Voidstrap.Platform;
using Voidstrap.Platform.Linux;

namespace Voidstrap.Utility;

internal static class MocktailConfiguration
{
	private const long MaximumConfigurationBytes = 1_048_576;
	private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
	private static readonly object PendingSaveGate = new();
	private static CancellationTokenSource? _pendingSaveDelay;
	private static string? _pendingSavePath;
	private static string? _pendingSaveContents;

	internal sealed record ConfigLocation(string Root, string Provider)
	{
		public string YamlPath => Path.Combine(Root, "config.yaml");
		public string FlagsPath => Path.Combine(Root, "fflags.json");
	}

	public static void QueueSave(string path, string contents)
	{
		if (string.IsNullOrWhiteSpace(path))
			return;
		CancellationTokenSource source;
		CancellationToken token;
		lock (PendingSaveGate)
		{
			_pendingSaveDelay?.Cancel();
			_pendingSavePath = path;
			_pendingSaveContents = contents;
			source = _pendingSaveDelay = new CancellationTokenSource();
			token = source.Token;
		}
		_ = SaveAfterDelayAsync(path, contents, source, token);
	}

	public static async Task FlushPendingSaveAsync(CancellationToken cancellationToken = default)
	{
		string? path;
		string? contents;
		lock (PendingSaveGate)
		{
			_pendingSaveDelay?.Cancel();
			_pendingSaveDelay = null;
			path = _pendingSavePath;
			contents = _pendingSaveContents;
			_pendingSavePath = null;
			_pendingSaveContents = null;
		}
		if (!string.IsNullOrWhiteSpace(path) && contents is not null)
			await SaveConfigurationAsync(path, contents, cancellationToken).ConfigureAwait(false);
	}

	private static async Task SaveAfterDelayAsync(string path, string contents, CancellationTokenSource source, CancellationToken token)
	{
		try
		{
			await Task.Delay(350, token).ConfigureAwait(false);
			bool shouldWrite;
			lock (PendingSaveGate)
			{
				shouldWrite = ReferenceEquals(_pendingSaveDelay, source);
				if (shouldWrite)
				{
					_pendingSaveDelay = null;
					_pendingSavePath = null;
					_pendingSaveContents = null;
				}
			}
			if (shouldWrite)
				await SaveConfigurationAsync(path, contents, token).ConfigureAwait(false);
		}
		catch (OperationCanceledException)
		{
		}
		catch (Exception ex)
		{
			App.Logger?.WriteException("MocktailConfiguration::Save", ex);
		}
		finally
		{
			source.Dispose();
		}
	}

	public static async Task<ConfigLocation> ResolveAsync(CancellationToken cancellationToken = default)
	{
		if (Platform.RuntimeHost is not LinuxPlatformHost host)
			throw new PlatformNotSupportedException("Mocktail settings are available on Linux hosts only.");

		host.MocktailRuntime.SetExecutablePath(App.Settings.Prop.MocktailExecutablePath);
		RuntimeInstallation installation = await host.MocktailRuntime.FindInstallationAsync(cancellationToken).ConfigureAwait(false);
		bool flatpak = string.Equals(installation.Provider, "Mocktail (Flatpak)", StringComparison.Ordinal);
		return new ConfigLocation(LinuxMocktailRuntimeProvider.MocktailConfigRoot(flatpak), installation.Provider);
	}

	public static string ReadExampleConfiguration()
	{
		Uri uri = new("pack://application:,,,/Resources/MocktailConfig.example.yaml", UriKind.Absolute);
		using Stream? stream = System.Windows.Application.GetResourceStream(uri)?.Stream;
		if (stream is null)
			return string.Empty;
		using StreamReader reader = new(stream, Encoding.UTF8, true);
		return reader.ReadToEnd();
	}

	public static async Task SaveConfigurationAsync(string path, string contents, CancellationToken cancellationToken = default)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(path);
		if (Encoding.UTF8.GetByteCount(contents) > MaximumConfigurationBytes || contents.Contains('\0'))
			throw new InvalidDataException("The Mocktail configuration is too large or contains invalid data.");
		await WritePrivateFileAsync(path, Encoding.UTF8.GetBytes(contents), cancellationToken).ConfigureAwait(false);
	}

	public static async Task DisableDiscordRpcAsync(CancellationToken cancellationToken = default)
	{
		ConfigLocation location = await ResolveAsync(cancellationToken).ConfigureAwait(false);
		if (!File.Exists(location.YamlPath))
			return;

		string text = await File.ReadAllTextAsync(location.YamlPath, cancellationToken).ConfigureAwait(false);
		MocktailYaml yaml = new(text);
		if (string.Equals(yaml.Get("integrations.discord_rpc.enabled"), "false", StringComparison.OrdinalIgnoreCase))
			return;

		yaml.Set("integrations.discord_rpc.enabled", "false");
		await SaveConfigurationAsync(location.YamlPath, yaml.ToString(), cancellationToken).ConfigureAwait(false);
		App.Logger?.WriteLine("MocktailConfiguration", "Disabled Mocktail Discord rich presence");
	}

	public static async Task SyncFastFlagsAsync(CancellationToken cancellationToken = default)
	{
		ConfigLocation location = await ResolveAsync(cancellationToken).ConfigureAwait(false);
		bool apply = App.Settings.Prop.UseFastFlagManager
			&& App.Settings.Prop.FastFlagApplyTarget is ModApplyTarget.Both or ModApplyTarget.Player;
		Dictionary<string, string> activeFlags = apply
			? App.FastFlags.Prop.Where(pair => !string.IsNullOrWhiteSpace(pair.Key))
				.ToDictionary(pair => pair.Key, pair => pair.Value?.ToString() ?? string.Empty, StringComparer.Ordinal)
			: new Dictionary<string, string>(StringComparer.Ordinal);
		string managedPath = Path.Combine(location.Root, "voidstrap-fastflags.json");
		HashSet<string> previouslyManaged = ReadManagedKeys(managedPath);
		if (activeFlags.Count == 0 && previouslyManaged.Count == 0)
			return;

		JsonObject merged = new();
		if (File.Exists(location.FlagsPath))
		{
			FileInfo info = new(location.FlagsPath);
			if (info.Length > MaximumConfigurationBytes)
				throw new InvalidDataException("Mocktail's fflags.json exceeds the safe size limit.");
			JsonNode? parsed = JsonNode.Parse(await File.ReadAllTextAsync(location.FlagsPath, cancellationToken).ConfigureAwait(false));
			merged = parsed as JsonObject ?? throw new InvalidDataException("Mocktail's fflags.json must contain a JSON object.");
		}

		foreach (string key in previouslyManaged)
			if (!activeFlags.ContainsKey(key))
				merged.Remove(key);
		foreach ((string key, string value) in activeFlags)
			merged[key] = JsonValue.Create(value);

		Directory.CreateDirectory(location.Root);
		await WritePrivateFileAsync(location.FlagsPath, Encoding.UTF8.GetBytes(merged.ToJsonString(JsonOptions)), cancellationToken).ConfigureAwait(false);
		byte[] state = JsonSerializer.SerializeToUtf8Bytes(activeFlags.Keys.Order(StringComparer.Ordinal), JsonOptions);
		await WritePrivateFileAsync(managedPath, state, cancellationToken).ConfigureAwait(false);
		App.Logger?.WriteLine("MocktailConfiguration", $"Synchronized {activeFlags.Count} Voidstrap FastFlags to Mocktail");
	}

	private static HashSet<string> ReadManagedKeys(string path)
	{
		if (!File.Exists(path))
			return new HashSet<string>(StringComparer.Ordinal);
		try
		{
			using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(path));
			return document.RootElement.ValueKind == JsonValueKind.Array
				? document.RootElement.EnumerateArray()
					.Where(value => value.ValueKind == JsonValueKind.String)
					.Select(value => value.GetString()!)
					.ToHashSet(StringComparer.Ordinal)
				: new HashSet<string>(StringComparer.Ordinal);
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
		{
			App.Logger?.WriteLine("MocktailConfiguration", "The managed FastFlag index could not be read: " + ex.Message);
			return new HashSet<string>(StringComparer.Ordinal);
		}
	}

	private static async Task WritePrivateFileAsync(string path, byte[] contents, CancellationToken cancellationToken)
	{
		Directory.CreateDirectory(Path.GetDirectoryName(path)!);
		string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
		try
		{
			await using (FileStream stream = new(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.Asynchronous | FileOptions.WriteThrough))
			{
				await stream.WriteAsync(contents, cancellationToken).ConfigureAwait(false);
				await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
				stream.Flush(true);
			}
			if (!OperatingSystem.IsWindows())
				File.SetUnixFileMode(temporary, UnixFileMode.UserRead | UnixFileMode.UserWrite);
			File.Move(temporary, path, true);
		}
		finally
		{
			try { File.Delete(temporary); }
			catch (IOException) { }
		}
	}
}
