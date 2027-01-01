using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace Voidstrap.Integrations.Keystrokes;

internal static class KeystrokeSoundPlayer
{
    private const int RetryMilliseconds = 5000;

    private static readonly Lock Gate = new();
    private static readonly WaveFormat Format = WaveFormat.CreateIeeeFloatWaveFormat(KeystrokeSoundPacks.SampleRate, 2);
    private static WaveOut? _output;
    private static MixingSampleProvider? _mixer;
    private static long _retryAt;

    public static void Open()
    {
        const string LOG_IDENT = "KeystrokeSoundPlayer::Open";

        lock (Gate)
        {
            if (_output != null || Environment.TickCount64 < _retryAt)
                return;
            WaveOut output = new() { BufferMilliseconds = 40, NumberOfBuffers = 2 };
            try
            {
                MixingSampleProvider mixer = new(Format);
                output.Init(mixer);
                output.PlaybackStopped += OnPlaybackStopped;
                _mixer = mixer;
                _output = output;
            }
            catch (Exception ex)
            {
                output.Dispose();
                _retryAt = Environment.TickCount64 + RetryMilliseconds;
                App.Logger.WriteWarning(LOG_IDENT, "The audio device could not be opened: " + ex.Message);
            }
        }
    }

    public static void Play(float[] samples, double volume)
    {
        const string LOG_IDENT = "KeystrokeSoundPlayer::Play";

        lock (Gate)
        {
            Open();
            if (_output is not { } output || _mixer is not { } mixer)
                return;
            try
            {
                mixer.AddMixerInput(new SoundReader(samples, (float)volume));
                if (output.PlaybackState != PlaybackState.Playing)
                    output.Play();
            }
            catch (Exception ex)
            {
                App.Logger.WriteWarning(LOG_IDENT, "The sound could not be played: " + ex.Message);
                Close();
            }
        }
    }

    private static void OnPlaybackStopped(object? sender, StoppedEventArgs e)
    {
        const string LOG_IDENT = "KeystrokeSoundPlayer::OnPlaybackStopped";

        lock (Gate)
        {
            if (!ReferenceEquals(sender, _output))
                return;
            if (e.Exception != null)
            {
                App.Logger.WriteWarning(LOG_IDENT, "The audio device stopped: " + e.Exception.Message);
                Close();
            }
            else if (_mixer?.MixerInputs.Any() == true)
            {
                _output?.Play();
            }
        }
    }

    private static void Close()
    {
        if (_output is not { } output)
            return;
        _output = null;
        _mixer = null;
        _retryAt = Environment.TickCount64 + RetryMilliseconds;
        output.PlaybackStopped -= OnPlaybackStopped;
        output.Dispose();
    }

    private sealed class SoundReader(float[] samples, float volume) : ISampleProvider
    {
        private int _position;

        public WaveFormat WaveFormat => Format;

        public int Read(Span<float> buffer)
        {
            int count = Math.Min(samples.Length - _position, buffer.Length);
            for (int i = 0; i < count; i++)
                buffer[i] = samples[_position + i] * volume;
            _position += count;
            return count;
        }
    }
}
