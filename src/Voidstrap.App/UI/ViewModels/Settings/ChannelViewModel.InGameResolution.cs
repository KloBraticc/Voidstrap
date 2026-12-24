using System.ComponentModel;
using Voidstrap.Integrations;
using Voidstrap.UI.Elements.Settings;

namespace Voidstrap.UI.ViewModels.Settings;

public partial class ChannelViewModel
{
    public sealed record ResolutionChoice(int Width, int Height)
    {
        public string Name => Width == 0 ? Strings.PrivateServers_Off : $"{Width} x {Height}";
    }

    private const int MinimumInGameWidth = 640;

    private static readonly ResolutionChoice OffChoice = new(0, 0);

    private GameSuggestion? _inGameResolutionGame;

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

    public GameSuggestion? InGameResolutionGame
    {
        get => _inGameResolutionGame;
        set
        {
            if (_inGameResolutionGame == value)
                return;
            _inGameResolutionGame = value;
            AppSettings settings = App.Settings.Prop;
            settings.UsePlaceId = value != null;
            settings.PlaceId = value?.PlaceId.ToString(CultureInfo.InvariantCulture) ?? "";
            settings.TargetUniverseId = value is { UniverseId: > 0 } ? value.UniverseId : null;
            App.Settings.SaveDeferred();
            OnPropertyChanged(nameof(InGameResolutionGame));
        }
    }

    private void StartInGameResolution()
    {
        LocalizedStrings.Instance.PropertyChanged += OnInGameResolutionLanguageChanged;
        if (!App.Settings.Prop.UsePlaceId)
            return;
        string saved = App.Settings.Prop.PlaceId ?? "";
        long placeId = MainWindow.ParseCommandPalettePlaceId(saved.Trim());
        if (placeId <= 0)
            return;
        _inGameResolutionGame = new GameSuggestion(placeId, App.Settings.Prop.TargetUniverseId ?? 0, saved, "", null);
        RunSafeAsync(() => LoadInGameResolutionGameAsync(_inGameResolutionGame, _lifetimeCts.SafeToken()));
    }

    private void StopInGameResolution()
    {
        LocalizedStrings.Instance.PropertyChanged -= OnInGameResolutionLanguageChanged;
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

    private async Task LoadInGameResolutionGameAsync(GameSuggestion saved, CancellationToken token)
    {
        const string LOG_IDENT = "ChannelViewModel::LoadInGameResolutionGameAsync";
        try
        {
            string placeId = saved.PlaceId.ToString(CultureInfo.InvariantCulture);
            List<GameSuggestion> found = await GameSuggestionSearch.FindAsync(placeId, token);
            if (found.Count > 0 && ReferenceEquals(_inGameResolutionGame, saved))
                InGameResolutionGame = found[0];
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            App.Logger.WriteLine(LOG_IDENT, "The saved game could not be loaded: " + ex.Message);
        }
    }
}
