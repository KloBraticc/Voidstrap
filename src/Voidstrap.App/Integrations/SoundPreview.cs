using System.Windows.Threading;
using NAudio.Wave;
using Voidstrap.UI.ViewModels.ContextMenu;

namespace Voidstrap.Integrations;

internal sealed class SoundPreview : IDisposable
{
    private readonly Dispatcher _dispatcher;

    private readonly GStreamerPlayback? _playback;

    private readonly string? _temporary;

    private readonly WaveStream? _reader;

    private readonly IWavePlayer? _output;

    private bool _disposed;

    public SoundPreview(byte[] data, string extension, Dispatcher dispatcher)
    {
        _dispatcher = dispatcher;
        try
        {
            if (Voidstrap.Utility.Platform.UsesLinuxHost)
            {
                Directory.CreateDirectory(Paths.Temp);
                _temporary = Path.Combine(Paths.Temp, "Preview" + Guid.NewGuid().ToString("N") + extension);
                File.WriteAllBytes(_temporary, data);
                _playback = new GStreamerPlayback();
                if (!_playback.Load(_temporary))
                    throw _playback.LastError ?? new InvalidDataException("The sound could not be opened");
                _playback.PlaybackEnded += Playback_Ended;
                return;
            }
            _reader = OpenReader(data, extension);
            _output = Voidstrap.Utility.Platform.IsMacOS ? new MacWavePlayer() : new WaveOut();
            _output.Init(_reader);
            _output.PlaybackStopped += Output_Stopped;
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public event Action? Ended;

    public TimeSpan Length => _reader?.TotalTime ?? _playback?.Duration ?? TimeSpan.Zero;

    public TimeSpan Position
    {
        get => _reader?.CurrentTime ?? _playback?.Position ?? TimeSpan.Zero;
        set
        {
            if (_reader != null)
                _reader.CurrentTime = value;
            else if (_playback != null)
                _playback.Position = value;
        }
    }

    public double Volume
    {
        set
        {
            double volume = Math.Clamp(value, 0, 1);
            if (_output != null)
                _output.Volume = (float)volume;
            else if (_playback != null)
                _playback.Volume = volume;
        }
    }

    public void Play()
    {
        _output?.Play();
        _playback?.Play();
    }

    public void Pause()
    {
        _output?.Pause();
        _playback?.Pause();
    }

    public static WaveStream OpenReader(byte[] data, string extension)
    {
        MemoryStream stream = new(data, writable: false);
        return extension.ToLowerInvariant() switch
        {
            ".ogg" => new VorbisWaveStream(stream, closeOnDispose: true),
            ".wav" => new WaveFileReader(stream),
            ".mp3" => new Mp3FileReader(stream),
            _ => new StreamMediaFoundationReader(stream),
        };
    }

    private void Output_Stopped(object? sender, StoppedEventArgs e)
    {
        const string LOG_IDENT = "SoundPreview::Output_Stopped";
        if (e.Exception == null)
            ReportEnd();
        else
            App.Logger.WriteWarning(LOG_IDENT, "The sound stopped early: " + e.Exception.Message);
    }

    private void Playback_Ended(object? sender, EventArgs e) => ReportEnd();

    private void ReportEnd() => _dispatcher.BeginInvoke(DispatcherPriority.Background, RaiseEnded);

    private void RaiseEnded()
    {
        if (!_disposed)
            Ended?.Invoke();
    }

    public void Dispose()
    {
        const string LOG_IDENT = "SoundPreview::Dispose";
        if (_disposed)
            return;
        _disposed = true;
        Ended = null;
        try
        {
            if (_output != null)
            {
                _output.PlaybackStopped -= Output_Stopped;
                _output.Stop();
                _output.Dispose();
            }
            _reader?.Dispose();
            if (_playback != null)
            {
                _playback.PlaybackEnded -= Playback_Ended;
                _playback.Dispose();
            }
            if (_temporary != null)
                File.Delete(_temporary);
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning(LOG_IDENT, "The sound could not be closed: " + ex.Message);
        }
        GC.SuppressFinalize(this);
    }
}
