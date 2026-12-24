using System.ComponentModel;
using Voidstrap.UI.Elements.Settings;

namespace Voidstrap.UI.ViewModels.Settings;

public partial class ChannelViewModel
{
    public sealed record ResolutionChoice(int Width, int Height)
    {
        public string Name => Width == 0 ? Strings.PrivateServers_Off : $"{Width} x {Height}";
    }

    private const int MinimumInGameWidth = 640;

    private const int GameLookupDelayMs = 500;

    private static readonly ResolutionChoice OffChoice = new(0, 0);

    private string _inGameResolutionGame = "";

    private string _inGameResolutionStatus = "";

    private CancellationTokenSource? _gameLookupCts;

    public IReadOnlyList<ResolutionChoice> InGameResolutions { get; private set; } = [OffChoice];

    public ResolutionChoice? InGameResolution
    {
        get =>
            App.Settings.Prop.InGameResolution is { Width: > 0, Height: > 0 } saved
                ? new ResolutionChoice(saved.Width, saved.Height)
                : OffChoice;
        set
        {
            if (value == null || value == InGameResolution)
                return;
            App.Settings.Prop.InGameResolution =
                value == OffChoice ? null : new AppSettings.ResolutionSetting { Width = value.Width, Height = value.Height };
            App.Settings.SaveDeferred();
            OnPropertyChanged(nameof(InGameResolution));
            OnPropertyChanged(nameof(InGameResolutionEnabled));
        }
    }

    public bool InGameResolutionEnabled => InGameResolution != OffChoice;

    public string InGameResolutionGame
    {
        get => _inGameResolutionGame;
        set
        {
            string text = value ?? "";
            if (_inGameResolutionGame == text)
                return;
            _inGameResolutionGame = text;
            OnPropertyChanged(nameof(InGameResolutionGame));
            SaveInGameResolutionGame(text.Trim());
        }
    }

    public string InGameResolutionStatus
    {
        get => _inGameResolutionStatus;
        private set
        {
            if (_inGameResolutionStatus == value)
                return;
            _inGameResolutionStatus = value;
            OnPropertyChanged(nameof(InGameResolutionStatus));
            OnPropertyChanged(nameof(HasInGameResolutionStatus));
        }
    }

    public bool HasInGameResolutionStatus => _inGameResolutionStatus.Length > 0;

    private void StartInGameResolution()
    {
        LocalizedStrings.Instance.PropertyChanged += OnInGameResolutionLanguageChanged;
        if (!App.Settings.Prop.UsePlaceId)
            return;
        _inGameResolutionGame = App.Settings.Prop.PlaceId;
        long placeId = MainWindow.ParseCommandPalettePlaceId(_inGameResolutionGame.Trim());
        if (placeId > 0)
            BeginGameLookup(placeId);
        else
            InGameResolutionStatus = Strings.Library_InvalidPlace;
    }

    private void StopInGameResolution()
    {
        LocalizedStrings.Instance.PropertyChanged -= OnInGameResolutionLanguageChanged;
        CancelGameLookup();
    }

    private void OnInGameResolutionLanguageChanged(object? sender, PropertyChangedEventArgs e) =>
        _revertTimer.Dispatcher.BeginInvoke(RefreshInGameResolutionTexts);

    private void RefreshInGameResolutionTexts()
    {
        if (!_disposed)
            SetInGameResolutions(InGameResolutions.ToList());
    }

    private void LoadInGameResolutions(IEnumerable<DisplayInfo> displays)
    {
        IEnumerable<ResolutionChoice> supported = displays
            .SelectMany(display => DisplaySystem.GetModes(display.DeviceName))
            .Where(mode => mode.Width >= MinimumInGameWidth)
            .Select(mode => new ResolutionChoice(mode.Width, mode.Height));
        if (InGameResolution is { } saved && saved != OffChoice)
            supported = supported.Append(saved);
        SetInGameResolutions(
            supported.Distinct().OrderByDescending(choice => choice.Width).ThenByDescending(choice => choice.Height).Prepend(OffChoice).ToList()
        );
    }

    private void SetInGameResolutions(IReadOnlyList<ResolutionChoice> choices)
    {
        InGameResolutions = choices.Select(choice => new ResolutionChoice(choice.Width, choice.Height)).ToList();
        OnPropertyChanged(nameof(InGameResolutions));
        OnPropertyChanged(nameof(InGameResolution));
    }

    private void SaveInGameResolutionGame(string text)
    {
        CancelGameLookup();
        long placeId = MainWindow.ParseCommandPalettePlaceId(text);
        if (text.Length > 0 && placeId <= 0)
        {
            InGameResolutionStatus = Strings.Library_InvalidPlace;
            return;
        }
        InGameResolutionStatus = "";
        AppSettings settings = App.Settings.Prop;
        settings.UsePlaceId = placeId > 0;
        settings.PlaceId = placeId > 0 ? placeId.ToString(CultureInfo.InvariantCulture) : "";
        settings.TargetUniverseId = null;
        App.Settings.SaveDeferred();
        if (placeId > 0)
            BeginGameLookup(placeId);
    }

    private void BeginGameLookup(long placeId)
    {
        CancelGameLookup();
        _gameLookupCts = CancellationTokenSource.CreateLinkedTokenSource(_lifetimeCts.SafeToken());
        CancellationToken token = _gameLookupCts.Token;
        RunSafeAsync(() => LookUpGameAsync(placeId, token));
    }

    private void CancelGameLookup()
    {
        _gameLookupCts?.Cancel();
        _gameLookupCts?.Dispose();
        _gameLookupCts = null;
    }

    private async Task LookUpGameAsync(long placeId, CancellationToken token)
    {
        const string LOG_IDENT = "ChannelViewModel::LookUpGameAsync";
        try
        {
            await Task.Delay(GameLookupDelayMs, token);
            await UniverseDetails.ResolvePlacesToUniversesAsync([placeId], token);
            token.ThrowIfCancellationRequested();
            if (!UniverseDetails.TryGetUniverseForPlace(placeId, out long universeId) || universeId <= 0)
                return;
            if (App.Settings.Prop.TargetUniverseId != universeId)
            {
                App.Settings.Prop.TargetUniverseId = universeId;
                App.Settings.SaveDeferred();
            }
            if (UniverseDetails.LoadFromCache(universeId) == null)
                await UniverseDetails.FetchSingle(universeId, token);
            token.ThrowIfCancellationRequested();
            InGameResolutionStatus = UniverseDetails.LoadFromCache(universeId)?.Data?.Name ?? "";
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            App.Logger.WriteLine(LOG_IDENT, "The game could not be looked up: " + ex.Message);
        }
    }
}
