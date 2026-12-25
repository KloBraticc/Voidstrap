using System.Globalization;
using System.Text.Json;
using Voidstrap.Core;

namespace Voidstrap.Platform.Linux;

public sealed record LinuxAudioStream(int NodeId, float Volume)
{
	public long Serial { get; init; } = NodeId;
}

public sealed record LinuxAudioSink(string Name, string Description);

public static class LinuxAudioSessions
{
	private const string SoberApplicationId = "org.vinegarhq.Sober";
	private const string SoberApplicationName = "Sober";
	private const string SoberBinary = "sober";
	private const string MocktailApplicationId = "space.bigrat.mocktail";
	private const string MocktailApplicationName = "Mocktail";
	private const string MocktailBinary = "mocktail";

	private static readonly string[] MusicClientProperties = ["application.name", "application.process.binary", "pipewire.access.portal.app_id", "node.name"];
	private static readonly SystemProcessService Processes = new();

	public static bool IsAvailable
	{
		get
		{
			if (LinuxFlatpakHost.IsSandboxed)
				return !string.IsNullOrWhiteSpace(Processes.FindExecutable("flatpak-spawn"));
			return !string.IsNullOrWhiteSpace(Processes.FindExecutable("pw-dump"))
				&& !string.IsNullOrWhiteSpace(Processes.FindExecutable("wpctl"));
		}
	}

	public static bool CanRoute
	{
		get
		{
			if (LinuxFlatpakHost.IsSandboxed)
				return IsAvailable;
			return IsAvailable && !string.IsNullOrWhiteSpace(Processes.FindExecutable("pw-metadata"));
		}
	}

	public static bool CanFilter
	{
		get
		{
			if (LinuxFlatpakHost.IsSandboxed)
				return IsAvailable;
			return CanRoute && !string.IsNullOrWhiteSpace(Processes.FindExecutable("pipewire"));
		}
	}

	public static FileStream? TryAcquireOwnership(string name = "voidstrap-audio")
	{
		string directory = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR") is { Length: > 0 } runtime ? runtime : Path.GetTempPath();
		try
		{
			return new FileStream(Path.Combine(directory, name + ".lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
		}
		catch (IOException)
		{
			return null;
		}
		catch (UnauthorizedAccessException)
		{
			return null;
		}
	}

	public static async Task<LinuxGameMusicStreams?> FindGameMusicStreamsAsync(Func<string, bool> isMusicClient, CancellationToken cancellationToken = default)
	{
		IReadOnlyList<int> soberProcessIds = LinuxSoberProcessProbe.GetSandboxProcessIds();
		IReadOnlyList<int> rosemaryProcessIds = RosemaryPlayerProcessIds();
		IReadOnlyList<int> mocktailProcessIds = LinuxMocktailRuntimeProvider.GetMocktailProcessIds();
		OperationResult<ProcessExecution> result = await RunAsync("pw-dump", [], cancellationToken).ConfigureAwait(false);
		if (!result.Succeeded || result.Value is null || result.Value.ExitCode != 0)
			return null;
		try
		{
			string dump = result.Value.StandardOutput;
			return new LinuxGameMusicStreams(
				ParseRobloxStreams(dump, soberProcessIds, rosemaryProcessIds, mocktailProcessIds),
				ParseMusicStreams(dump, isMusicClient));
		}
		catch (JsonException)
		{
			return null;
		}
	}

	public static async Task<IReadOnlyList<LinuxAudioStream>?> FindRobloxStreamsAsync(CancellationToken cancellationToken = default)
	{
		IReadOnlyList<int> soberProcessIds = LinuxSoberProcessProbe.GetSandboxProcessIds();
		IReadOnlyList<int> rosemaryProcessIds = RosemaryPlayerProcessIds();
		IReadOnlyList<int> mocktailProcessIds = LinuxMocktailRuntimeProvider.GetMocktailProcessIds();
		if (soberProcessIds.Count == 0 && rosemaryProcessIds.Count == 0 && mocktailProcessIds.Count == 0 && !LinuxFlatpakHost.IsSandboxed)
			return [];
		OperationResult<ProcessExecution> result = await RunAsync("pw-dump", [], cancellationToken).ConfigureAwait(false);
		if (!result.Succeeded || result.Value is null || result.Value.ExitCode != 0)
			return null;
		try
		{
			return ParseRobloxStreams(result.Value.StandardOutput, soberProcessIds, rosemaryProcessIds, mocktailProcessIds);
		}
		catch (JsonException)
		{
			return null;
		}
	}

	public static IReadOnlyList<int> RosemaryPlayerProcessIds()
	{
		return LinuxRosemary.IsSupportedHost ? LinuxRosemary.RunningProcessIds(RosemaryApplication.Player) : [];
	}

	public static async Task<IReadOnlyList<LinuxAudioSink>?> FindSinksAsync(CancellationToken cancellationToken = default)
	{
		OperationResult<ProcessExecution> result = await RunAsync("pw-dump", [], cancellationToken).ConfigureAwait(false);
		if (!result.Succeeded || result.Value is null || result.Value.ExitCode != 0)
			return null;
		try
		{
			return ParseSinks(result.Value.StandardOutput);
		}
		catch (JsonException)
		{
			return null;
		}
	}

	public static IReadOnlyList<LinuxAudioSink> ParseSinks(string dump)
	{
		List<LinuxAudioSink> sinks = [];
		if (string.IsNullOrWhiteSpace(dump))
			return sinks;

		using JsonDocument document = JsonDocument.Parse(dump);
		if (document.RootElement.ValueKind != JsonValueKind.Array)
			return sinks;

		foreach (JsonElement item in document.RootElement.EnumerateArray())
		{
			if (TryGetString(item, "type") != "PipeWire:Interface:Node"
				|| !TryGetProps(item, out JsonElement props)
				|| TryGetString(props, "media.class") != "Audio/Sink"
				|| TryGetString(props, "node.name") is not { Length: > 0 } name
				|| name.StartsWith("voidstrap_", StringComparison.Ordinal))
				continue;

			string description = TryGetString(props, "node.description") ?? TryGetString(props, "node.nick") ?? name;
			sinks.Add(new LinuxAudioSink(name, description));
		}

		return sinks;
	}

	public static async Task<bool> SetStreamTargetAsync(int nodeId, string? target, CancellationToken cancellationToken = default)
	{
		string id = nodeId.ToString(CultureInfo.InvariantCulture);
		IReadOnlyList<string> arguments = string.IsNullOrEmpty(target)
			? ["-d", id, "target.object"]
			: [id, "target.object", target];
		OperationResult<ProcessExecution> result = await RunAsync("pw-metadata", arguments, cancellationToken).ConfigureAwait(false);
		return result.Succeeded && result.Value is not null && result.Value.ExitCode == 0;
	}

	public static async Task<bool> SetVolumeAsync(int nodeId, float linearVolume, CancellationToken cancellationToken = default)
	{
		double cubic = Math.Cbrt(Math.Clamp(linearVolume, 0f, 1.5f));
		OperationResult<ProcessExecution> result = await RunAsync(
			"wpctl",
			["set-volume", nodeId.ToString(CultureInfo.InvariantCulture), cubic.ToString("0.0000", CultureInfo.InvariantCulture)],
			cancellationToken).ConfigureAwait(false);
		return result.Succeeded && result.Value is not null && result.Value.ExitCode == 0;
	}

	public static async Task<float?> ReadVolumeAsync(int nodeId, CancellationToken cancellationToken = default)
	{
		OperationResult<ProcessExecution> result = await RunAsync(
			"pw-dump",
			[nodeId.ToString(CultureInfo.InvariantCulture)],
			cancellationToken).ConfigureAwait(false);
		if (!result.Succeeded || result.Value is null || result.Value.ExitCode != 0)
			return null;
		try
		{
			return ParseStreams(result.Value.StandardOutput, static _ => true).FirstOrDefault(stream => stream.NodeId == nodeId)?.Volume;
		}
		catch (JsonException)
		{
			return null;
		}
	}

	public static IReadOnlyList<LinuxAudioStream> ParseMusicStreams(string dump, Func<string, bool> isMusicClient)
	{
		return ParseStreams(dump, props => MusicClientProperties.Any(name => TryGetString(props, name) is { Length: > 0 } value && isMusicClient(value)));
	}

	public static IReadOnlyList<LinuxAudioStream> ParseRobloxStreams(string dump, IReadOnlyCollection<int> soberProcessIds, IReadOnlyCollection<int> rosemaryProcessIds)
	{
		return ParseRobloxStreams(dump, soberProcessIds, rosemaryProcessIds, Array.Empty<int>());
	}

	public static IReadOnlyList<LinuxAudioStream> ParseRobloxStreams(
		string dump,
		IReadOnlyCollection<int> soberProcessIds,
		IReadOnlyCollection<int> rosemaryProcessIds,
		IReadOnlyCollection<int> mocktailProcessIds)
	{
		return ParseStreams(dump, props => IsRoblox(props, soberProcessIds, rosemaryProcessIds, mocktailProcessIds));
	}

	private static List<LinuxAudioStream> ParseStreams(string dump, Func<JsonElement, bool> matches)
	{
		List<LinuxAudioStream> streams = [];
		if (string.IsNullOrWhiteSpace(dump))
			return streams;

		using JsonDocument document = JsonDocument.Parse(dump);
		if (document.RootElement.ValueKind != JsonValueKind.Array)
			return streams;

		Dictionary<int, JsonElement> clients = [];
		foreach (JsonElement item in document.RootElement.EnumerateArray())
		{
			if (TryGetString(item, "type") == "PipeWire:Interface:Client"
				&& item.TryGetProperty("id", out JsonElement id)
				&& id.TryGetInt32(out int clientId)
				&& TryGetProps(item, out JsonElement props))
				clients[clientId] = props;
		}

		foreach (JsonElement item in document.RootElement.EnumerateArray())
		{
			if (TryGetString(item, "type") != "PipeWire:Interface:Node"
				|| !item.TryGetProperty("id", out JsonElement id)
				|| !id.TryGetInt32(out int nodeId)
				|| !TryGetProps(item, out JsonElement props)
				|| TryGetString(props, "media.class") != "Stream/Output/Audio")
				continue;

			JsonElement? client = null;
			if (TryGetInt(props, "client.id") is int clientId && clients.TryGetValue(clientId, out JsonElement clientProps))
				client = clientProps;

			if (!matches(props) && (client is not JsonElement found || !matches(found)))
				continue;

			streams.Add(new LinuxAudioStream(nodeId, ReadLinearVolume(item)) { Serial = TryGetInt(props, "object.serial") ?? nodeId });
		}

		return streams;
	}

	private static bool IsRoblox(
		JsonElement props,
		IReadOnlyCollection<int> soberProcessIds,
		IReadOnlyCollection<int> rosemaryProcessIds,
		IReadOnlyCollection<int> mocktailProcessIds)
	{
		if (rosemaryProcessIds.Count > 0
			&& ((TryGetInt(props, "pipewire.sec.pid") is int securePid && rosemaryProcessIds.Contains(securePid))
				|| (TryGetInt(props, "application.process.id") is int processId && rosemaryProcessIds.Contains(processId))))
			return true;
		return IsSober(props, soberProcessIds) || IsMocktail(props, mocktailProcessIds);
	}

	private static bool IsSober(JsonElement props, IReadOnlyCollection<int> soberProcessIds)
	{
		if (string.Equals(TryGetString(props, "pipewire.access.portal.app_id"), SoberApplicationId, StringComparison.Ordinal)
			|| string.Equals(TryGetString(props, "application.name"), SoberApplicationName, StringComparison.Ordinal)
			|| string.Equals(TryGetString(props, "application.process.binary"), SoberBinary, StringComparison.Ordinal))
			return true;

		return TryGetInt(props, "pipewire.sec.pid") is int processId && soberProcessIds.Contains(processId);
	}

	private static bool IsMocktail(JsonElement props, IReadOnlyCollection<int> mocktailProcessIds)
	{
		string? appName = TryGetString(props, "application.name");
		if (string.Equals(TryGetString(props, "pipewire.access.portal.app_id"), MocktailApplicationId, StringComparison.Ordinal)
			|| string.Equals(appName, MocktailApplicationName, StringComparison.OrdinalIgnoreCase)
			|| string.Equals(TryGetString(props, "application.process.binary"), MocktailBinary, StringComparison.OrdinalIgnoreCase))
			return true;

		if (mocktailProcessIds.Count > 0)
		{
			if ((TryGetInt(props, "pipewire.sec.pid") is int securePid && mocktailProcessIds.Contains(securePid))
				|| (TryGetInt(props, "application.process.id") is int processId && mocktailProcessIds.Contains(processId)))
				return true;
		}
		return false;
	}

	private static float ReadLinearVolume(JsonElement node)
	{
		if (!node.TryGetProperty("info", out JsonElement info)
			|| !info.TryGetProperty("params", out JsonElement parameters)
			|| parameters.ValueKind != JsonValueKind.Object
			|| !parameters.TryGetProperty("Props", out JsonElement entries)
			|| entries.ValueKind != JsonValueKind.Array)
			return 1f;

		foreach (JsonElement entry in entries.EnumerateArray())
		{
			if (entry.ValueKind != JsonValueKind.Object
				|| !entry.TryGetProperty("channelVolumes", out JsonElement channels)
				|| channels.ValueKind != JsonValueKind.Array)
				continue;

			float highest = 0f;
			int count = 0;
			foreach (JsonElement channel in channels.EnumerateArray())
			{
				if (channel.TryGetDouble(out double value))
				{
					highest = Math.Max(highest, (float)value);
					count++;
				}
			}
			if (count > 0)
				return highest;
		}

		return 1f;
	}

	private static bool TryGetProps(JsonElement item, out JsonElement props)
	{
		props = default;
		return item.TryGetProperty("info", out JsonElement info)
			&& info.ValueKind == JsonValueKind.Object
			&& info.TryGetProperty("props", out props)
			&& props.ValueKind == JsonValueKind.Object;
	}

	private static string? TryGetString(JsonElement element, string name)
	{
		return element.ValueKind == JsonValueKind.Object
			&& element.TryGetProperty(name, out JsonElement value)
			&& value.ValueKind == JsonValueKind.String
				? value.GetString()
				: null;
	}

	private static int? TryGetInt(JsonElement element, string name)
	{
		if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(name, out JsonElement value))
			return null;
		if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int number))
			return number;
		if (value.ValueKind == JsonValueKind.String && int.TryParse(value.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out number))
			return number;
		return null;
	}

	private static Task<OperationResult<ProcessExecution>> RunAsync(string tool, IReadOnlyList<string> arguments, CancellationToken cancellationToken)
	{
		return TryResolveTool(tool, arguments, out string fileName, out IReadOnlyList<string> commandArguments)
			? Processes.ExecuteAsync(new ProcessCommand(fileName, commandArguments), cancellationToken)
			: Task.FromResult(OperationResult<ProcessExecution>.Fail("AudioToolMissing", tool + " is not installed"));
	}

	internal static bool TryResolveTool(string tool, IReadOnlyList<string> arguments, out string fileName, out IReadOnlyList<string> commandArguments)
	{
		bool sandboxed = LinuxFlatpakHost.IsSandboxed;
		fileName = Processes.FindExecutable(sandboxed ? "flatpak-spawn" : tool) ?? string.Empty;
		commandArguments = sandboxed ? ["--host", "--watch-bus", "--directory=/", tool, .. arguments] : arguments;
		return !string.IsNullOrWhiteSpace(fileName);
	}
}
