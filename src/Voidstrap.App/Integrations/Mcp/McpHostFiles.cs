using System;
using System.Diagnostics;
using System.IO;
using System.Text;

namespace Voidstrap.Integrations.Mcp;

// Reads and writes MCP client configs. Inside the Flatpak the configs of
// Claude, Codex and OpenCode live outside the sandbox, so the work runs on the
// host through flatpak-spawn, which Voidstrap is already allowed to use.
internal static class McpHostFiles
{
    private static readonly UTF8Encoding Utf8NoBom = new(false);

    public static bool Sandboxed => Voidstrap.Platform.Linux.LinuxFlatpakHost.IsSandboxed;

    public static string ConfigHome()
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!Sandboxed)
            return Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        string? hostConfig = Environment.GetEnvironmentVariable("HOST_XDG_CONFIG_HOME");
        return !string.IsNullOrWhiteSpace(hostConfig) && Path.IsPathRooted(hostConfig) ? hostConfig : Path.Combine(home, ".config");
    }

    public static bool Exists(string path) => Sandboxed ? Host(null, "test", "-f", path).ExitCode == 0 : File.Exists(path);

    public static string ReadText(string path)
    {
        if (!Sandboxed)
            return File.ReadAllText(path);
        (int exitCode, string output) = Host(null, "cat", "--", path);
        if (exitCode != 0)
            throw new IOException("Could not read " + path);
        return output;
    }

    public static void CreateDirectory(string path)
    {
        if (!Sandboxed)
        {
            Directory.CreateDirectory(path);
            return;
        }
        if (Host(null, "mkdir", "-p", "--", path).ExitCode != 0)
            throw new IOException("Could not create " + path);
    }

    public static void WriteSafely(string path, string text)
    {
        string backup = path + ".backup";
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        if (Sandboxed)
        {
            const string script = "set -e; [ -f \"$1\" ] && [ ! -e \"$2\" ] && cp -p -- \"$1\" \"$2\"; cat > \"$3\" && mv -f -- \"$3\" \"$1\" || { rm -f -- \"$3\"; exit 1; }";
            if (Host(text, "sh", "-c", script, "sh", path, backup, temporary).ExitCode != 0)
                throw new IOException("Could not write " + path);
            return;
        }
        if (File.Exists(path) && !File.Exists(backup))
            File.Copy(path, backup);
        try
        {
            File.WriteAllText(temporary, text, Utf8NoBom);
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary))
                File.Delete(temporary);
        }
    }

    private static (int ExitCode, string Output) Host(string? input, params string[] command)
    {
        ProcessStartInfo info = new("flatpak-spawn")
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Utf8NoBom,
            StandardInputEncoding = Utf8NoBom,
        };
        info.ArgumentList.Add("--host");
        foreach (string part in command)
            info.ArgumentList.Add(part);
        using Process process = Process.Start(info) ?? throw new IOException("flatpak-spawn did not start");
        if (input != null)
            process.StandardInput.Write(input);
        process.StandardInput.Close();
        string output = process.StandardOutput.ReadToEnd();
        process.StandardError.ReadToEnd();
        if (!process.WaitForExit(15000))
        {
            try { process.Kill(true); } catch { }
            return (-1, string.Empty);
        }
        return (process.ExitCode, output);
    }
}
