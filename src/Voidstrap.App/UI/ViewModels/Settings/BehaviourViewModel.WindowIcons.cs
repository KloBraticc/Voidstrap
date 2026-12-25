using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using CommunityToolkit.Mvvm.Input;
using Voidstrap.Integrations;

namespace Voidstrap.UI.ViewModels.Settings;

public partial class BehaviourViewModel
{
    public sealed record WindowIconPlace(long PlaceId, string Name, string? Icon)
    {
        public bool IsWholeGame => PlaceId == 0;
    }

    public sealed class WindowIconOverrideItem : NotifyPropertyChangedViewModel
    {
        private string _name;

        private string _iconUrl = "";

        private string _iconPath;

        private ImageSource? _customIconPreview;

        public WindowIconOverrideItem(RobloxWindowIconOverride model)
        {
            Model = model;
            _name = string.IsNullOrWhiteSpace(model.Name)
                ? string.Format(
                    CultureInfo.CurrentUICulture,
                    Strings.Ui_Bootstrapper_WindowIconsPlaceFallback,
                    model.PlaceId.ToString(CultureInfo.InvariantCulture)
                )
                : model.Name;
            _iconPath = model.IconPath ?? "";
            ReloadCustomPreview();
        }

        public RobloxWindowIconOverride Model { get; }

        public long PlaceId => Model.PlaceId;

        public string PlaceIdDisplay => Model.PlaceId.ToString(CultureInfo.InvariantCulture);

        public long UniverseId
        {
            get => Model.UniverseId;
            set
            {
                if (Model.UniverseId == value)
                    return;
                Model.UniverseId = value;
                OnPropertyChanged(nameof(UniverseId));
                OnPropertyChanged(nameof(CanApplyToSubplaces));
            }
        }

        public bool CanApplyToSubplaces => Model.UniverseId > 0;

        public string Name
        {
            get => _name;
            set
            {
                if (string.IsNullOrWhiteSpace(value) || _name == value)
                    return;
                _name = value;
                Model.Name = value;
                OnPropertyChanged(nameof(Name));
            }
        }

        public string IconUrl
        {
            get => _iconUrl;
            set
            {
                if (_iconUrl == value)
                    return;
                _iconUrl = value ?? "";
                OnPropertyChanged(nameof(IconUrl));
                OnPropertyChanged(nameof(HasIcon));
            }
        }

        public bool HasIcon => !string.IsNullOrEmpty(_iconUrl);

        public string IconPath
        {
            get => _iconPath;
            set
            {
                if (_iconPath == value)
                    return;
                _iconPath = value ?? "";
                Model.IconPath = _iconPath;
                ReloadCustomPreview();
                OnPropertyChanged(nameof(IconPath));
                OnPropertyChanged(nameof(IconFileName));
            }
        }

        public string IconFileName => string.IsNullOrWhiteSpace(_iconPath) ? "" : Path.GetFileName(_iconPath);

        public ImageSource? CustomIconPreview => _customIconPreview;

        public bool HasCustomIconPreview => _customIconPreview != null;

        public bool AllPlaces
        {
            get => Model.AllPlaces;
            set
            {
                if (Model.AllPlaces == value)
                    return;
                Model.AllPlaces = value;
                App.Settings.SaveDeferred();
                OnPropertyChanged(nameof(AllPlaces));
            }
        }

        public void ReloadCustomPreview()
        {
            _customIconPreview =
                string.IsNullOrWhiteSpace(_iconPath) || !File.Exists(_iconPath)
                    ? null
                    : SafeImaging.FromFile(_iconPath, 64);
            OnPropertyChanged(nameof(CustomIconPreview));
            OnPropertyChanged(nameof(HasCustomIconPreview));
        }
    }

    private static readonly TimeSpan WindowIconPlacesTimeout = TimeSpan.FromSeconds(25);

    private GameSuggestion? _windowIconGame;

    private WindowIconPlace? _windowIconPlace;

    private bool _windowIconPlacesFailed;

    private CancellationTokenSource? _windowIconPlacesCts;

    public ObservableCollection<WindowIconPlace> WindowIconPlaces { get; } = [];

    public ObservableCollection<WindowIconOverrideItem> WindowIconOverrides { get; } = [];

    public GameSuggestion? WindowIconGame
    {
        get => _windowIconGame;
        set
        {
            if (_windowIconGame == value)
                return;
            _windowIconGame = value;
            OnPropertyChanged(nameof(WindowIconGame));
            OnPropertyChanged(nameof(HasWindowIconGame));
            _ = LoadWindowIconPlacesAsync(value);
        }
    }

    public WindowIconPlace? SelectedWindowIconPlace
    {
        get => _windowIconPlace;
        set
        {
            if (_windowIconPlace == value)
                return;
            _windowIconPlace = value;
            OnPropertyChanged(nameof(SelectedWindowIconPlace));
        }
    }

    public bool WindowIconPlacesFailed
    {
        get => _windowIconPlacesFailed;
        private set
        {
            if (_windowIconPlacesFailed == value)
                return;
            _windowIconPlacesFailed = value;
            OnPropertyChanged(nameof(WindowIconPlacesFailed));
        }
    }

    public bool HasWindowIconGame => _windowIconGame != null;

    public bool HasWindowIconPlaces => WindowIconPlaces.Count > 0;

    public bool HasWindowIconOverrides => WindowIconOverrides.Count > 0;

    public ICommand SetWindowIconCommand => new RelayCommand(SetWindowIcon);

    public ICommand BrowseOverrideSubplacesCommand => new RelayCommand<WindowIconOverrideItem>(BrowseOverrideSubplaces);

    public ICommand ChangeWindowIconOverrideCommand => new RelayCommand<WindowIconOverrideItem>(ChangeWindowIconOverride);

    public ICommand RemoveWindowIconOverrideCommand => new RelayCommand<WindowIconOverrideItem>(RemoveWindowIconOverride);

    public ICommand ClearWindowIconOverridesCommand => new RelayCommand(ClearWindowIconOverrides);

    private async Task LoadWindowIconPlacesAsync(GameSuggestion? game)
    {
        const string LOG_IDENT = "BehaviourViewModel::LoadWindowIconPlacesAsync";
        _windowIconPlacesCts?.Cancel();
        _windowIconPlacesCts = null;
        ShowWindowIconPlaces(game, []);
        WindowIconPlacesFailed = false;
        if (game == null)
            return;
        using CancellationTokenSource cts = new(WindowIconPlacesTimeout);
        _windowIconPlacesCts = cts;
        try
        {
            IReadOnlyList<RobloxSubplaces.Place> places = await RobloxSubplaces.GetAsync(
                App.HttpClient,
                game.PlaceId,
                cts.Token,
                game.UniverseId
            );
            if (ReferenceEquals(_windowIconPlacesCts, cts))
                ShowWindowIconPlaces(game, places);
        }
        catch (Exception ex)
        {
            if (!ReferenceEquals(_windowIconPlacesCts, cts))
                return;
            App.Logger.WriteLine(LOG_IDENT, "The subplaces could not be loaded: " + ex.Message);
            WindowIconPlacesFailed = true;
        }
        finally
        {
            if (ReferenceEquals(_windowIconPlacesCts, cts))
                _windowIconPlacesCts = null;
        }
    }

    private void ShowWindowIconPlaces(GameSuggestion? game, IReadOnlyList<RobloxSubplaces.Place> places)
    {
        WindowIconPlaces.Clear();
        if (game != null && places.Count > 0)
        {
            WindowIconPlaces.Add(new WindowIconPlace(0, "", game.Icon));
            foreach (RobloxSubplaces.Place place in places)
                WindowIconPlaces.Add(new WindowIconPlace(place.Id, place.DisplayName, place.IconUrl.Length > 0 ? place.IconUrl : null));
        }
        SelectedWindowIconPlace = WindowIconPlaces.FirstOrDefault(place => place.PlaceId == game?.PlaceId) ?? WindowIconPlaces.FirstOrDefault();
        OnPropertyChanged(nameof(HasWindowIconPlaces));
    }

    private static string? PickWindowIcon(long placeId)
    {
        Microsoft.Win32.OpenFileDialog dialog = new() { Filter = WindowIconFileFilter };
        if (dialog.ShowDialog() != true)
            return null;
        try
        {
            return RobloxWindowIcons.Import(dialog.FileName, placeId);
        }
        catch (Exception ex)
        {
            Frontend.ShowMessageBox(
                string.Format(CultureInfo.CurrentUICulture, Strings.Ui_Bootstrapper_WindowIconsImportFailed, ex.Message),
                MessageBoxImage.Hand
            );
            return null;
        }
    }

    private void SetWindowIcon()
    {
        if (_windowIconGame is not { } game)
            return;
        WindowIconPlace? subplace = _windowIconPlace is { IsWholeGame: false } place ? place : null;
        long placeId = subplace?.PlaceId ?? game.PlaceId;
        if (PickWindowIcon(placeId) is not { } imported)
            return;

        string name = subplace?.Name ?? game.Name;
        string icon = (subplace == null ? game.Icon : subplace.Icon) ?? "";
        WindowIconOverrideItem? item = WindowIconOverrides.FirstOrDefault(existing => existing.PlaceId == placeId);
        if (item == null)
        {
            RobloxWindowIconOverride model = new()
            {
                PlaceId = placeId,
                UniverseId = game.UniverseId,
                Name = name,
                IconPath = imported,
                AllPlaces = subplace == null,
            };
            (App.Settings.Prop.RobloxWindowIconOverrides ??= []).Add(model);
            WindowIconOverrides.Add(new WindowIconOverrideItem(model) { IconUrl = icon });
        }
        else
        {
            ReplaceWindowIcon(item, imported);
            item.Name = name;
            if (game.UniverseId > 0)
                item.UniverseId = game.UniverseId;
            if (icon.Length > 0)
                item.IconUrl = icon;
        }
        App.Settings.SaveDeferred();
        OnPropertyChanged(nameof(HasWindowIconOverrides));
        WindowIconGame = null;
        _ = ResolveWindowIconOverrideDetailsAsync();
    }

    private static void ReplaceWindowIcon(WindowIconOverrideItem item, string imported)
    {
        string previous = item.IconPath;
        item.IconPath = imported;
        RobloxWindowIcons.TryDelete(previous);
    }

    private void BrowseOverrideSubplaces(WindowIconOverrideItem? item)
    {
        if (item != null)
            WindowIconGame = new GameSuggestion(item.PlaceId, item.UniverseId, item.Name, "", item.HasIcon ? item.IconUrl : null);
    }

    private static void ChangeWindowIconOverride(WindowIconOverrideItem? item)
    {
        if (item == null || PickWindowIcon(item.PlaceId) is not { } imported)
            return;
        ReplaceWindowIcon(item, imported);
        App.Settings.SaveDeferred();
    }

    private void RemoveWindowIconOverride(WindowIconOverrideItem? item)
    {
        if (item == null)
            return;

        (App.Settings.Prop.RobloxWindowIconOverrides ??= []).RemoveAll(o => o == null || o.PlaceId == item.PlaceId);
        WindowIconOverrides.Remove(item);
        RobloxWindowIcons.TryDelete(item.IconPath);
        App.Settings.SaveDeferred();
        OnPropertyChanged(nameof(HasWindowIconOverrides));
    }

    private void ClearWindowIconOverrides()
    {
        foreach (WindowIconOverrideItem item in WindowIconOverrides.ToList())
            RobloxWindowIcons.TryDelete(item.IconPath);

        (App.Settings.Prop.RobloxWindowIconOverrides ??= []).Clear();
        WindowIconOverrides.Clear();
        App.Settings.SaveDeferred();
        OnPropertyChanged(nameof(HasWindowIconOverrides));
    }

    public void RefreshWindowIconOverrides()
    {
        RebuildRobloxIcons();
        OnPropertyChanged(nameof(RobloxIcon));
        OnPropertyChanged(nameof(IsRobloxIconCustom));
        List<RobloxWindowIconOverride> saved = App.Settings.Prop.RobloxWindowIconOverrides ??= [];
        if (
            WindowIconOverrides.Count == saved.Count
            && WindowIconOverrides.All(vm => saved.Any(s => s != null && s.PlaceId == vm.PlaceId && s.IconPath == vm.IconPath))
        )
            return;
        LoadWindowIconOverrides();
    }

    private void LoadWindowIconOverrides()
    {
        WindowIconOverrides.Clear();
        List<RobloxWindowIconOverride> saved = App.Settings.Prop.RobloxWindowIconOverrides ??= [];
        foreach (RobloxWindowIconOverride entry in saved.Where(e => e != null && e.PlaceId > 0))
            WindowIconOverrides.Add(new WindowIconOverrideItem(entry));
        OnPropertyChanged(nameof(HasWindowIconOverrides));
        _ = ResolveWindowIconOverrideDetailsAsync();
    }

    private async Task ResolveWindowIconOverrideDetailsAsync()
    {
        WindowIconOverrideItem[] pending = WindowIconOverrides
            .Where(o => !o.HasIcon || o.UniverseId <= 0 || o.Name.StartsWith("Place ", StringComparison.Ordinal))
            .ToArray();
        if (pending.Length == 0)
            return;

        foreach (WindowIconOverrideItem[] chunk in pending.Chunk(25))
        {
            try
            {
                string ids = string.Join(",", chunk.Select(g => g.PlaceId.ToString(CultureInfo.InvariantCulture)));
                await ApplyWindowIconOverrideNamesAsync(chunk, ids).ConfigureAwait(true);
                await ApplyWindowIconOverrideThumbnailsAsync(chunk, ids).ConfigureAwait(true);
            }
            catch (Exception ex)
            {
                App.Logger?.WriteLine(
                    "BehaviourViewModel::ResolveWindowIconOverrideDetails",
                    "Could not resolve override game details: " + ex.Message
                );
            }
        }
        App.Settings.SaveDeferred();
    }

    private static async Task ApplyWindowIconOverrideNamesAsync(WindowIconOverrideItem[] chunk, string ids)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Get,
            "https://games.roblox.com/v1/games/multiget-place-details?placeIds=" + ids
        );
        string? cookie = RobloxCookie.Get();
        if (!string.IsNullOrEmpty(cookie))
            request.Headers.TryAddWithoutValidation("Cookie", ".ROBLOSECURITY=" + cookie);

        using HttpResponseMessage response = await App.HttpClient.SendAsync(request).ConfigureAwait(true);
        if (response.IsSuccessStatusCode)
        {
            using JsonDocument json = JsonDocument.Parse(await response.Content.ReadAsStringAsync().ConfigureAwait(true));
            if (json.RootElement.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement entry in json.RootElement.EnumerateArray())
                {
                    if (!entry.TryGetProperty("placeId", out JsonElement idElement) || !idElement.TryGetInt64(out long placeId))
                        continue;
                    WindowIconOverrideItem? match = chunk.FirstOrDefault(g => g.PlaceId == placeId);
                    if (match == null)
                        continue;
                    if (entry.TryGetProperty("name", out JsonElement nameElement) && nameElement.ValueKind == JsonValueKind.String)
                        match.Name = nameElement.GetString() ?? "";
                    if (entry.TryGetProperty("universeId", out JsonElement uidElement) && uidElement.TryGetInt64(out long uid) && uid > 0)
                        match.UniverseId = uid;
                }
            }
        }

        foreach (WindowIconOverrideItem unresolved in chunk.Where(c => c.UniverseId <= 0))
        {
            try
            {
                using HttpResponseMessage uniResp = await App
                    .HttpClient.GetAsync(
                        "https://apis.roblox.com/universes/v1/places/"
                            + unresolved.PlaceId.ToString(CultureInfo.InvariantCulture)
                            + "/universe"
                    )
                    .ConfigureAwait(true);
                if (uniResp.IsSuccessStatusCode)
                {
                    using JsonDocument uniDoc = JsonDocument.Parse(await uniResp.Content.ReadAsStringAsync().ConfigureAwait(true));
                    if (
                        uniDoc.RootElement.ValueKind == JsonValueKind.Object
                        && uniDoc.RootElement.TryGetProperty("universeId", out JsonElement uidEl)
                        && uidEl.TryGetInt64(out long uid)
                        && uid > 0
                    )
                        unresolved.UniverseId = uid;
                }
            }
            catch { }
        }
    }

    private static async Task ApplyWindowIconOverrideThumbnailsAsync(WindowIconOverrideItem[] chunk, string ids)
    {
        ApiArrayResponse<ThumbnailResponse>? response = await Http.GetJson<ApiArrayResponse<ThumbnailResponse>>(
                "https://thumbnails.roblox.com/v1/places/gameicons?placeIds="
                    + ids
                    + "&returnPolicy=PlaceHolder&size=150x150&format=Png&isCircular=false"
            )
            .ConfigureAwait(true);

        if (response?.Data == null)
            return;

        foreach (var thumbnail in response.Data)
        {
            if (thumbnail == null || string.IsNullOrWhiteSpace(thumbnail.ImageUrl))
                continue;
            WindowIconOverrideItem? match = chunk.FirstOrDefault(g => g.PlaceId == thumbnail.TargetId);
            if (match != null)
                match.IconUrl = thumbnail.ImageUrl;
        }
    }
}
