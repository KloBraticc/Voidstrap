using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using CommunityToolkit.Mvvm.Input;
using Voidstrap.Integrations;

namespace Voidstrap.UI.ViewModels.Settings;

public partial class BehaviourViewModel
{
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
            }
        }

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

    private WindowIconOverrideItem? _windowIconPlacesOwner;

    private string _windowIconPlacesStatus = "";

    private CancellationTokenSource? _windowIconPlacesCts;

    public ObservableCollection<RobloxSubplaces.Place> WindowIconPlaces { get; } = [];

    public ObservableCollection<WindowIconOverrideItem> WindowIconOverrides { get; } = [];

    public string WindowIconPlacesStatus
    {
        get => _windowIconPlacesStatus;
        private set
        {
            if (_windowIconPlacesStatus == value)
                return;
            _windowIconPlacesStatus = value;
            OnPropertyChanged(nameof(WindowIconPlacesStatus));
            OnPropertyChanged(nameof(HasWindowIconPlacesStatus));
        }
    }

    public bool HasWindowIconPlacesStatus => _windowIconPlacesStatus.Length > 0;

    public bool HasWindowIconOverrides => WindowIconOverrides.Count > 0;

    public ICommand AddWindowIconGameCommand => new RelayCommand<GameSuggestion>(AddWindowIconGame);

    public ICommand BrowseWindowIconPlacesCommand => new AsyncRelayCommand<WindowIconOverrideItem>(BrowseWindowIconPlacesAsync);

    public ICommand ChangeWindowIconOverrideCommand => new RelayCommand<WindowIconOverrideItem>(ChangeWindowIconOverride);

    public ICommand RemoveWindowIconOverrideCommand => new RelayCommand<WindowIconOverrideItem>(RemoveWindowIconOverride);

    public ICommand ClearWindowIconOverridesCommand => new RelayCommand(ClearWindowIconOverrides);

    private void AddWindowIconGame(GameSuggestion? game)
    {
        if (game == null)
            return;
        if (WindowIconOverrides.FirstOrDefault(item => item.PlaceId == game.PlaceId) is { } existing)
        {
            WindowIconOverrides.Move(WindowIconOverrides.IndexOf(existing), 0);
            SaveWindowIconOverrides();
            return;
        }
        bool isSubplace = UniverseDetails.TryGetRootPlaceId(game.UniverseId, out long rootPlaceId) && rootPlaceId != game.PlaceId;
        InsertWindowIconOverride(0, game.PlaceId, game.UniverseId, game.Name, isSubplace ? null : game.Icon, !isSubplace);
    }

    public void AddWindowIconPlace(RobloxSubplaces.Place place)
    {
        if (_windowIconPlacesOwner is not { } owner || !WindowIconPlaces.Remove(place))
            return;
        InsertWindowIconOverride(
            WindowIconOverrides.IndexOf(owner) + 1,
            place.Id,
            owner.UniverseId,
            string.IsNullOrWhiteSpace(place.Name) ? place.DisplayName : place.Name,
            place.IconUrl,
            false
        );
    }

    private void InsertWindowIconOverride(int index, long placeId, long universeId, string name, string? icon, bool allPlaces)
    {
        RobloxWindowIconOverride model = new()
        {
            PlaceId = placeId,
            UniverseId = universeId,
            Name = name,
            AllPlaces = allPlaces,
        };
        WindowIconOverrides.Insert(index, new WindowIconOverrideItem(model) { IconUrl = icon ?? "" });
        SaveWindowIconOverrides();
        _ = ResolveWindowIconOverrideDetailsAsync();
    }

    private void SaveWindowIconOverrides()
    {
        App.Settings.Prop.RobloxWindowIconOverrides = WindowIconOverrides.Select(static item => item.Model).ToList();
        App.Settings.SaveDeferred();
        OnPropertyChanged(nameof(HasWindowIconOverrides));
    }

    private async Task BrowseWindowIconPlacesAsync(WindowIconOverrideItem? item)
    {
        const string LOG_IDENT = "BehaviourViewModel::BrowseWindowIconPlacesAsync";
        _windowIconPlacesCts?.Cancel();
        _windowIconPlacesCts = null;
        _windowIconPlacesOwner = item;
        WindowIconPlaces.Clear();
        if (item == null)
            return;
        WindowIconPlacesStatus = Strings.Shortcuts_SubplaceLoading;
        using CancellationTokenSource cts = new(WindowIconPlacesTimeout);
        _windowIconPlacesCts = cts;
        try
        {
            IReadOnlyList<RobloxSubplaces.Place> places = await RobloxSubplaces.GetAsync(
                App.HttpClient,
                item.PlaceId,
                cts.Token,
                item.UniverseId
            );
            if (!ReferenceEquals(_windowIconPlacesCts, cts))
                return;
            foreach (RobloxSubplaces.Place place in places.Where(place => WindowIconOverrides.All(saved => saved.PlaceId != place.Id)))
                WindowIconPlaces.Add(place);
            WindowIconPlacesStatus = WindowIconPlaces.Count == 0 ? Strings.Shortcuts_SubplaceEmpty : "";
        }
        catch (Exception ex)
        {
            if (!ReferenceEquals(_windowIconPlacesCts, cts))
                return;
            App.Logger.WriteWarning(LOG_IDENT, "The subplaces could not be loaded: " + ex.Message);
            WindowIconPlacesStatus = Strings.Ui_Bootstrapper_WindowIconsSubplacesFailed;
        }
        finally
        {
            if (ReferenceEquals(_windowIconPlacesCts, cts))
                _windowIconPlacesCts = null;
        }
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

    private static void ChangeWindowIconOverride(WindowIconOverrideItem? item)
    {
        if (item == null || PickWindowIcon(item.PlaceId) is not { } imported)
            return;
        string previous = item.IconPath;
        item.IconPath = imported;
        RobloxWindowIcons.TryDelete(previous);
        App.Settings.SaveDeferred();
    }

    private void RemoveWindowIconOverride(WindowIconOverrideItem? item)
    {
        if (item == null)
            return;

        WindowIconOverrides.Remove(item);
        RobloxWindowIcons.TryDelete(item.IconPath);
        SaveWindowIconOverrides();
    }

    private void ClearWindowIconOverrides()
    {
        foreach (WindowIconOverrideItem item in WindowIconOverrides.ToList())
            RobloxWindowIcons.TryDelete(item.IconPath);

        WindowIconOverrides.Clear();
        SaveWindowIconOverrides();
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
                App.Logger?.WriteWarning(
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
