using Voidstrap.Core;

namespace Voidstrap.Platform.MacOS;

public static class MacOSHostsBlock
{
	public const string HostsPath = "/etc/hosts";

	public static async Task<OperationResult> WriteAsync(string marker, IReadOnlyList<string> lines, CancellationToken cancellationToken = default)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(marker);
		ArgumentNullException.ThrowIfNull(lines);
		if (!File.Exists("/usr/bin/osascript"))
			return OperationResult.Fail("PrivilegeToolMissing", "The macOS administrator prompt is unavailable, so the hosts file cannot be changed");

		string shell = BuildScript(marker, lines);
		string script = "do shell script " + AppleScriptQuote(shell) + " with prompt \"Voidstrap needs to update the hosts file.\" with administrator privileges";
		OperationResult<ProcessExecution> result = await new SystemProcessService()
			.ExecuteAsync(new ProcessCommand("/usr/bin/osascript", ["-e", script]), cancellationToken)
			.ConfigureAwait(false);
		if (!result.Succeeded || result.Value is null)
			return OperationResult.Fail("HostsWriteFailed", result.Failure?.Message ?? "The hosts file could not be changed");
		if (result.Value.ExitCode != 0)
		{
			string detail = string.IsNullOrWhiteSpace(result.Value.StandardError) ? result.Value.StandardOutput : result.Value.StandardError;
			return detail.Contains("-128", StringComparison.Ordinal)
				? OperationResult.Fail("HostsWriteDenied", "Changing the hosts file was not authorized")
				: OperationResult.Fail("HostsWriteFailed", "The hosts file could not be changed: " + detail.Trim());
		}
		return OperationResult.Success();
	}

	private static string BuildScript(string marker, IReadOnlyList<string> lines)
	{
		string append = lines.Count == 0
			? string.Empty
			: "if [ -s \"$staged\" ] && [ -n \"$(/usr/bin/tail -c 1 \"$staged\")\" ]; then printf '\\n' >> \"$staged\"; fi; "
				+ "printf '%s\\n' " + string.Join(' ', lines.Select(ShellQuote)) + " >> \"$staged\"; ";
		return "set -e; staged=$(/usr/bin/mktemp); trap '/bin/rm -f \"$staged\"' EXIT; "
			+ "/usr/bin/grep -vF -- " + ShellQuote(marker) + " " + HostsPath + " > \"$staged\" || [ $? -eq 1 ]; "
			+ append
			+ "/bin/cat \"$staged\" > " + HostsPath + "; "
			+ "/usr/bin/dscacheutil -flushcache || true; /usr/bin/killall -HUP mDNSResponder 2>/dev/null || true";
	}

	private static string ShellQuote(string value) => "'" + value.Replace("'", "'\\''", StringComparison.Ordinal) + "'";

	private static string AppleScriptQuote(string value) => "\"" + value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";
}
