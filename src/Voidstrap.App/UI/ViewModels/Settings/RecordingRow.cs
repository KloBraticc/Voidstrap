using System.Windows.Media;
using Voidstrap.Integrations.Clipper;

namespace Voidstrap.UI.ViewModels.Settings;

public sealed class RecordingRow(Recording recording, CancellationToken token) : NotifyPropertyChangedViewModel
{
    private static readonly SemaphoreSlim Loading = new(2, 2);

    private bool _isWanted;

    private bool _isFavorite = RecordingStore.IsFavorite(recording.FullPath);

    private long _durationMs;

    private ImageSource? _picture;

    public Recording Recording => recording;

    public string Title => recording.Title;

    public string FileName => recording.FileName;

    public string Details => $"{recording.Started.ToString("g", Locale.CurrentCulture)}  \u00B7  {SavedClipInfo.FormatSize(recording.SizeBytes)}";

    public long DurationMs
    {
        get => _durationMs;
        private set
        {
            if (SetProperty(ref _durationMs, value))
            {
                OnPropertyChanged(nameof(DurationText));
                OnPropertyChanged(nameof(HasDuration));
            }
        }
    }

    public string DurationText => SavedClipInfo.FormatTime(_durationMs);

    public bool HasDuration => _durationMs > 0;

    public bool IsFavorite
    {
        get => _isFavorite;
        set => SetProperty(ref _isFavorite, value);
    }

    public ImageSource? Picture
    {
        get
        {
            if (!_isWanted)
            {
                _isWanted = true;
                _ = LoadAsync();
            }
            return _picture;
        }
    }

    public async Task LoadAsync()
    {
        const string LOG_IDENT = "RecordingRow::LoadAsync";
        _isWanted = true;
        try
        {
            await Loading.WaitAsync(token);
            try
            {
                DurationMs = await RecordingLibrary.ReadLengthAsync(recording, token);
                _picture ??= await RecordingLibrary.ReadPictureAsync(recording, _durationMs, token);
            }
            finally
            {
                Loading.Release();
            }
            OnPropertyChanged(nameof(Picture));
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            App.Logger.WriteWarning(LOG_IDENT, "A recording could not be read: " + ex.Message);
        }
    }

    public bool Matches(string text) =>
        text.Length == 0
        || Title.Contains(text, StringComparison.CurrentCultureIgnoreCase)
        || FileName.Contains(text, StringComparison.CurrentCultureIgnoreCase)
        || recording.Game.Contains(text, StringComparison.CurrentCultureIgnoreCase);
}
