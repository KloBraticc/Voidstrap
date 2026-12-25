using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;

namespace Voidstrap.Platform.Linux;

public sealed class LinuxAudioLevelMeter : IDisposable
{
	private const int BufferBytes = 4096;

	private static int _preferPulse;

	private readonly Process _process;
	private readonly CancellationTokenSource _cancellation = new();
	private readonly Lock _gate = new();
	private float _peak;
	private bool _heard;

	private LinuxAudioLevelMeter(Process process, bool pulse)
	{
		_process = process;
		_ = ReadAsync(process.StandardOutput.BaseStream, pulse, _cancellation.Token);
		_ = process.StandardError.BaseStream.CopyToAsync(Stream.Null, _cancellation.Token);
	}

	public static bool IsAvailable => LinuxAudioSessions.IsAvailable
		&& (LinuxAudioSessions.TryResolveTool("pw-record", [], out _, out _) || LinuxAudioSessions.TryResolveTool("parec", [], out _, out _));

	public bool IsRunning { get; private set; } = true;

	public static LinuxAudioLevelMeter? TryStart(long streamSerial)
	{
		bool pulse = Volatile.Read(ref _preferPulse) != 0;
		return TryStart(streamSerial, pulse) ?? TryStart(streamSerial, !pulse);
	}

	public float TakePeak()
	{
		lock (_gate)
		{
			float peak = _peak;
			_peak = 0f;
			return peak;
		}
	}

	public void Dispose()
	{
		_cancellation.Cancel();
		try
		{
			_process.Kill(true);
		}
		catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
		{
		}
		_process.Dispose();
		_cancellation.Dispose();
	}

	private static LinuxAudioLevelMeter? TryStart(long streamSerial, bool pulse)
	{
		string serial = streamSerial.ToString(CultureInfo.InvariantCulture);
		string[] arguments = pulse
			? ["--monitor-stream=" + serial, "--raw", "--format=float32le", "--rate=16000", "--channels=1", "--latency-msec=50"]
			: ["--target", serial, "--raw", "--format", "f32", "--rate", "16000", "--channels", "1", "--latency", "50ms",
				"-P", "{ node.dont-fallback=true node.dont-reconnect=true }", "-"];
		if (!LinuxAudioSessions.TryResolveTool(pulse ? "parec" : "pw-record", arguments, out string fileName, out IReadOnlyList<string> resolved))
			return null;
		ProcessStartInfo startInfo = new(fileName)
		{
			UseShellExecute = false,
			RedirectStandardOutput = true,
			RedirectStandardError = true,
			CreateNoWindow = true
		};
		foreach (string argument in resolved)
			startInfo.ArgumentList.Add(argument);
		try
		{
			return Process.Start(startInfo) is { } process ? new LinuxAudioLevelMeter(process, pulse) : null;
		}
		catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
		{
			return null;
		}
	}

	private async Task ReadAsync(Stream stream, bool pulse, CancellationToken cancellationToken)
	{
		byte[] buffer = new byte[BufferBytes];
		int kept = 0;
		try
		{
			int read;
			while ((read = await stream.ReadAsync(buffer.AsMemory(kept), cancellationToken).ConfigureAwait(false)) > 0)
			{
				int available = kept + read;
				int complete = available - available % sizeof(float);
				Observe(MemoryMarshal.Cast<byte, float>(buffer.AsSpan(0, complete)));
				kept = available - complete;
				buffer.AsSpan(complete, kept).CopyTo(buffer);
			}
			if (!_heard)
				Volatile.Write(ref _preferPulse, pulse ? 0 : 1);
		}
		catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException)
		{
		}
		IsRunning = false;
	}

	private void Observe(ReadOnlySpan<float> samples)
	{
		float peak = 0f;
		foreach (float sample in samples)
			peak = Math.Max(peak, Math.Abs(sample));
		_heard |= samples.Length > 0;
		lock (_gate)
			_peak = Math.Max(_peak, peak);
	}
}
