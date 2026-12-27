namespace Voidstrap.Platform.Linux;

public static class LinuxSoberProxyCleanup
{
	private const string SoberApplicationId = "org.vinegarhq.Sober";

	private static readonly string[] ProxyVariables =
	[
		"ALL_PROXY",
		"HTTPS_PROXY",
		"HTTP_PROXY",
		"all_proxy",
		"https_proxy",
		"http_proxy"
	];

	private static readonly string[] TrustVariables =
	[
		"SSL_CERT_FILE",
		"CURL_CA_BUNDLE",
		"REQUESTS_CA_BUNDLE",
		"NODE_EXTRA_CA_CERTS"
	];

	private static readonly string[] BypassVariables =
	[
		"NO_PROXY",
		"no_proxy"
	];

	private const string LegacyBypassList = "localhost,127.0.0.1,::1,sober.vinegarhq.org,raw.githubusercontent.com";

	public static void RemoveLegacyOverride()
	{
		try
		{
			string dataHome = Environment.GetEnvironmentVariable("XDG_DATA_HOME") ?? "";
			if (string.IsNullOrWhiteSpace(dataHome) || !Path.IsPathRooted(dataHome))
			{
				string home = Environment.GetEnvironmentVariable("HOME") ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
				dataHome = Path.Combine(home, ".local", "share");
			}

			string path = Path.Combine(dataHome, "flatpak", "overrides", SoberApplicationId);
			if (!File.Exists(path))
				return;

			string[] lines = File.ReadAllLines(path);
			List<string> output = RemoveLegacyEntries(lines);
			if (output.Count == lines.Length && output.SequenceEqual(lines, StringComparer.Ordinal))
				return;

			string temporary = path + ".voidstrap.tmp";
			File.WriteAllLines(temporary, output);
			File.Move(temporary, path, true);
		}
		catch
		{
		}
	}

	internal static List<string> RemoveLegacyEntries(IReadOnlyList<string> lines)
	{
		bool legacyProxy = lines.Any(IsLegacyBypass);
		string section = "";
		List<string> output = [];
		foreach (string line in lines)
		{
			string trimmed = line.Trim();
			if (trimmed.StartsWith('[') && trimmed.EndsWith(']'))
			{
				section = trimmed;
				output.Add(line);
				continue;
			}

			int separator = line.IndexOf('=');
			if (section.Equals("[Environment]", StringComparison.Ordinal) && separator > 0
				&& IsLegacyVariable(line[..separator].Trim(), line[(separator + 1)..].Trim(), legacyProxy))
				continue;

			if (section.Equals("[Context]", StringComparison.Ordinal)
				&& separator > 0
				&& line[..separator].Trim().Equals("unset-environment", StringComparison.Ordinal))
			{
				string[] unset = line[(separator + 1)..].Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
				string[] legacy = [.. ProxyVariables, .. BypassVariables];
				if (legacy.All(variable => unset.Contains(variable, StringComparer.Ordinal)))
				{
					string retained = string.Join(';', unset.Except(legacy.Concat(TrustVariables), StringComparer.Ordinal));
					if (retained.Length > 0)
						output.Add(line[..(separator + 1)] + retained + ";");
					continue;
				}
			}

			output.Add(line);
		}
		return output;
	}

	private static bool IsLegacyBypass(string line)
	{
		int separator = line.IndexOf('=');
		return separator > 0
			&& BypassVariables.Contains(line[..separator].Trim(), StringComparer.Ordinal)
			&& line[(separator + 1)..].Trim().Equals(LegacyBypassList, StringComparison.Ordinal);
	}

	private static bool IsLegacyVariable(string name, string value, bool legacyProxy)
	{
		if (BypassVariables.Contains(name, StringComparer.Ordinal))
			return value.Equals(LegacyBypassList, StringComparison.Ordinal);
		if (ProxyVariables.Contains(name, StringComparer.Ordinal))
			return legacyProxy && Uri.TryCreate(value, UriKind.Absolute, out Uri? proxy) && proxy.Scheme == Uri.UriSchemeHttp && proxy.IsLoopback;
		return TrustVariables.Contains(name, StringComparer.Ordinal)
			&& (value.Contains("/AssetProxy/", StringComparison.Ordinal) || value.EndsWith("/voidstrap-ca-bundle.pem", StringComparison.Ordinal));
	}
}
