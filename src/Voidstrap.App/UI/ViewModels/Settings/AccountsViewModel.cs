using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;
using Voidstrap.Core.Search;
using Voidstrap.Integrations;

namespace Voidstrap.UI.ViewModels.Settings
{
    internal sealed class AccountsViewModel : NotifyPropertyChangedViewModel, IDisposable
    {
        internal const string GameIconFolder = "GameIcons";

        private readonly List<AccountRow> _all = new();
        private readonly CancellationTokenSource _cts = new();
        private CancellationTokenSource? _loadCts;
        private CancellationTokenSource? _signInCts;
        private CancellationTokenSource? _detailCts;
        private AccountRow? _selected;
        private AccountRow? _selectedByDefault;
        private string _searchText = "";
        private string _status = "";
        private string _cookieText = "";
        private bool _importVisible;
        private bool _busy;
        private bool _opened;
        private bool _disposed;
        private bool _updatingList;
        private bool _outfitsLoaded;
        private string _robux = "";
        private string _premium = "";
        private string _joined = "";
        private string _friends = "";
        private string _followers = "";
        private string _recentGameName = "";
        private string? _recentGameIconUrl;
        private string? _recentGameIcon;
        private string _recentGamePlayedText = "";
        private long _recentGamePlaceId;
        private bool _recentGameLoaded;

        public AccountsViewModel()
        {
            SignInCommand = new RelayCommand(() => _ = SignInAsync(false));
            QuickSignInCommand = new RelayCommand(() => _ = QuickSignInAsync());
            SignUpCommand = new RelayCommand(() => _ = SignInAsync(true));
            ToggleImportCommand = new RelayCommand(() => ImportVisible = !ImportVisible);
            ImportCommand = new RelayCommand(() => _ = ImportAsync());
            VaultExportCommand = new RelayCommand(() => _ = VaultExportAsync());
            VaultImportCommand = new RelayCommand(() => _ = VaultImportAsync());
            AddCurrentCommand = new RelayCommand(() => _ = AddCurrentAsync());
            SwitchCommand = new RelayCommand<AccountRow?>(row => _ = SwitchAsync(row ?? _selected, false));
            SwitchAndPlayCommand = new RelayCommand(() => _ = SwitchAsync(_selected, true, _recentGamePlaceId));
            PinCommand = new RelayCommand(() => _ = TogglePinAsync());
            RemoveCommand = new RelayCommand(() => _ = RemoveAsync());
            CopyIdCommand = new RelayCommand(() => Copy(_selected?.Model.UserId.ToString(CultureInfo.InvariantCulture)));
            CopyUsernameCommand = new RelayCommand(() => Copy(_selected?.Model.Username));
            OpenProfileCommand = new RelayCommand(() =>
            {
                if (_selected != null)
                    Utilities.OpenWebLink(RobloxProfileLink.Build(_selected.Model.UserId));
            });
            SignOutCommand = new RelayCommand(() => _ = SignOutAsync());
            CheckAllCommand = new RelayCommand(() => _ = CheckAllAsync());
            RefreshCommand = new RelayCommand(() =>
            {
                _signInCts?.Cancel();
                _ = LoadAsync();
            });
            WearOutfitCommand = new AsyncRelayCommand<OutfitRow?>(row => WearOutfitAsync(row));
            OutfitBackCommand = new RelayCommand(() => PageOutfits(-1));
            OutfitForwardCommand = new RelayCommand(() => PageOutfits(1));
            SaveCurrentOutfitCommand = new AsyncRelayCommand(SaveCurrentOutfitAsync);
            RenameOutfitCommand = new AsyncRelayCommand<OutfitRow?>(RenameOutfitAsync);
            UpdateOutfitCommand = new AsyncRelayCommand<OutfitRow?>(UpdateOutfitAsync);
            DeleteOutfitCommand = new AsyncRelayCommand<OutfitRow?>(DeleteOutfitAsync);
            SavedAccounts.Changed += OnStoreChanged;
            PlaySessionLog.Recorded += OnSessionRecorded;
        }

        public ObservableCollection<AccountRow> Accounts { get; } = new();

        public ObservableCollection<OutfitRow> Outfits { get; } = new();

        public ObservableCollection<OutfitRow> OutfitPage { get; } = new();

        public ICommand SignInCommand { get; }
        public ICommand QuickSignInCommand { get; }
        public ICommand SignUpCommand { get; }
        public ICommand ToggleImportCommand { get; }
        public ICommand ImportCommand { get; }
        public ICommand VaultExportCommand { get; }
        public ICommand VaultImportCommand { get; }
        public ICommand AddCurrentCommand { get; }
        public ICommand SwitchCommand { get; }
        public ICommand SwitchAndPlayCommand { get; }
        public ICommand PinCommand { get; }
        public ICommand RemoveCommand { get; }
        public ICommand CopyIdCommand { get; }
        public ICommand CopyUsernameCommand { get; }
        public ICommand OpenProfileCommand { get; }
        public ICommand SignOutCommand { get; }
        public ICommand CheckAllCommand { get; }
        public ICommand RefreshCommand { get; }
        public ICommand WearOutfitCommand { get; }
        public ICommand OutfitBackCommand { get; }
        public ICommand OutfitForwardCommand { get; }
        public ICommand SaveCurrentOutfitCommand { get; }
        public ICommand RenameOutfitCommand { get; }
        public ICommand UpdateOutfitCommand { get; }
        public ICommand DeleteOutfitCommand { get; }

        private static bool SignsInThroughRoblox =>
            Voidstrap.Utility.Platform.IsMacOS
            || (Voidstrap.Utility.Platform.UsesLinuxHost
                && (LinuxRuntimeChoice.PlayerUsesRosemary || LinuxRuntimeChoice.PlayerUsesMocktail));

        public Visibility InteractiveSignInVisibility =>
            Voidstrap.Utility.Platform.IsWindows || SignsInThroughRoblox ? Visibility.Visible : Visibility.Collapsed;

        public Visibility UnsupportedVisibility => SavedAccounts.SwitchingSupported ? Visibility.Collapsed : Visibility.Visible;

        public bool CanSwitch => SavedAccounts.SwitchingSupported && !_busy;

        public bool CanReorder => !_busy && SearchText.Trim().Length == 0 && Accounts.Count > 1;

        public string SearchText
        {
            get => _searchText;
            set
            {
                if (SetProperty(ref _searchText, value ?? ""))
                {
                    ApplyFilter();
                    OnPropertyChanged(nameof(CanReorder));
                }
            }
        }

        public AccountRow? SelectedAccount
        {
            get => _selected;
            set
            {
                if (_updatingList)
                    return;
                if (!SetProperty(ref _selected, value))
                    return;
                OnPropertyChanged(nameof(DetailVisibility));
                OnPropertyChanged(nameof(EmptyVisibility));
                OnPropertyChanged(nameof(AvatarToolsVisibility));
                OnPropertyChanged(nameof(EmptyText));
                ShowDetails(value);
                if (_opened || (value != null && AccountPageCache.Find(value.Model.UserId) == null))
                    _ = LoadDetailsAsync(value);
            }
        }

        public Visibility DetailVisibility => _selected != null ? Visibility.Visible : Visibility.Collapsed;

        public Visibility EmptyVisibility => _selected == null ? Visibility.Visible : Visibility.Collapsed;

        public string EmptyText => _all.Count == 0
            ? Strings.Accounts_Empty
            : Accounts.Count == 0 && _searchText.Trim().Length > 0
                ? Strings.Ui_Main_NoResults
                : Strings.Accounts_SelectHint;

        public string Status
        {
            get => _status;
            private set
            {
                if (SetProperty(ref _status, value))
                    OnPropertyChanged(nameof(StatusVisibility));
            }
        }

        public Visibility StatusVisibility => string.IsNullOrEmpty(_status) && !_busy ? Visibility.Collapsed : Visibility.Visible;

        public bool IsBusy
        {
            get => _busy;
            private set
            {
                if (!SetProperty(ref _busy, value))
                    return;
                OnPropertyChanged(nameof(CanSwitch));
                OnPropertyChanged(nameof(CanContinue));
                OnPropertyChanged(nameof(CanReorder));
                OnPropertyChanged(nameof(StatusVisibility));
            }
        }

        public string CookieText
        {
            get => _cookieText;
            set => SetProperty(ref _cookieText, value ?? "");
        }

        public bool ImportVisible
        {
            get => _importVisible;
            set
            {
                if (SetProperty(ref _importVisible, value))
                    OnPropertyChanged(nameof(ImportVisibility));
            }
        }

        public Visibility ImportVisibility => _importVisible ? Visibility.Visible : Visibility.Collapsed;

        public string Robux
        {
            get => _robux;
            private set => SetProperty(ref _robux, value);
        }
        public string Premium
        {
            get => _premium;
            private set => SetProperty(ref _premium, value);
        }
        public string Joined
        {
            get => _joined;
            private set => SetProperty(ref _joined, value);
        }
        public string Friends
        {
            get => _friends;
            private set => SetProperty(ref _friends, value);
        }
        public string Followers
        {
            get => _followers;
            private set => SetProperty(ref _followers, value);
        }

        public Visibility OutfitsVisibility => _selected != null && _selected.Model.UserId > 0 ? Visibility.Visible : Visibility.Collapsed;

        public Visibility AvatarToolsVisibility => OutfitsVisibility;

        public Visibility OutfitEmptyVisibility => _outfitsLoaded && Outfits.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        public string RecentGameName
        {
            get => _recentGameName;
            private set => SetProperty(ref _recentGameName, value);
        }

        public string? RecentGameIconUrl
        {
            get => _recentGameIconUrl;
            private set => SetProperty(ref _recentGameIconUrl, value);
        }

        public string RecentGamePlayedText
        {
            get => _recentGamePlayedText;
            private set => SetProperty(ref _recentGamePlayedText, value);
        }

        public Visibility RecentGameVisibility =>
            _recentGameLoaded && _recentGamePlaceId > 0 ? Visibility.Visible : Visibility.Collapsed;

        public Visibility RecentGameEmptyVisibility =>
            _recentGameLoaded && _recentGamePlaceId == 0 ? Visibility.Visible : Visibility.Collapsed;

        public Visibility RecentGameLoadingVisibility =>
            !_recentGameLoaded && _selected != null && _selected.Model.UserId > 0
                ? Visibility.Visible
                : Visibility.Collapsed;

        public bool CanContinue => CanSwitch && _recentGameLoaded;

        public int OutfitColumns
        {
            get => _outfitColumns;
            set
            {
                if (SetProperty(ref _outfitColumns, Math.Max(1, value)))
                    PageOutfits(0);
            }
        }

        public Visibility OutfitPagingVisibility => Outfits.Count > _outfitColumns ? Visibility.Visible : Visibility.Collapsed;

        public bool CanPageOutfitsBack => _outfitOffset > 0;

        public bool CanPageOutfitsForward => _outfitOffset + _outfitColumns < Outfits.Count;

        private int _outfitColumns = 5;

        private int _outfitOffset;

        private void PageOutfits(int direction)
        {
            int maxOffset = Math.Max(0, Outfits.Count - _outfitColumns);
            _outfitOffset = Math.Clamp(_outfitOffset + direction * _outfitColumns, 0, maxOffset);
            UpdateOutfitPage();
        }

        private void UpdateOutfitPage()
        {
            List<OutfitRow> page = Outfits.Skip(_outfitOffset).Take(_outfitColumns).ToList();
            int kept = page.Zip(OutfitPage).TakeWhile(static pair => ReferenceEquals(pair.First, pair.Second)).Count();
            while (OutfitPage.Count > kept)
                OutfitPage.RemoveAt(OutfitPage.Count - 1);
            foreach (OutfitRow outfit in page.Skip(kept))
                OutfitPage.Add(outfit);
            OnPropertyChanged(nameof(CanPageOutfitsBack));
            OnPropertyChanged(nameof(CanPageOutfitsForward));
            OnPropertyChanged(nameof(OutfitPagingVisibility));
        }

        public async Task WarmAsync()
        {
            await Task.Run(() => PlaySessionLog.ForAccount(SavedAccounts.KnownUserId));
            if (_disposed || _opened)
                return;
            CancellationToken token = RestartLoad();
            ShowKnownAccounts();
            try
            {
                if (_all.Any(static row => row.Model.UserId > 0 && row.AvatarUrl == null))
                    await RefreshAvatarsAsync(token);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            IEnumerable<string?> pictures =
            [
                .. Accounts.Select(static row => row.AvatarPicture),
                .. OutfitPage.Select(static outfit => outfit.Picture),
                RecentGameIconUrl,
            ];
            DynamicRenderSystem.Prefetch(pictures.OfType<string>(), DynamicRenderSystem.FallbackDecodeWidth);
        }

        public async Task LoadAsync()
        {
            const string LOG_IDENT = "AccountsViewModel::LoadAsync";
            if (_disposed)
                return;
            _opened = true;
            OnPropertyChanged(nameof(InteractiveSignInVisibility));
            CancellationToken token = RestartLoad();
            try
            {
                AccountRow? shown = _selected;
                ShowKnownAccounts();
                if (shown != null && ReferenceEquals(shown, _selected))
                    _ = LoadDetailsAsync(shown);
                List<SavedAccount> stored = await Task.Run(() => SavedAccounts.LoadAsync(token), token);
                token.ThrowIfCancellationRequested();
                ShowAccounts(stored, SavedAccounts.KnownUserId);
                CurrentAccountInfo? current = await SavedAccounts.RefreshCurrentAsync(token);
                token.ThrowIfCancellationRequested();
                ShowCurrent(current?.UserId ?? 0);
                _selectedByDefault = null;
                await RefreshAvatarsAsync(token);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                App.Logger?.WriteWarning(LOG_IDENT, "The saved accounts could not be loaded: " + ex.Message);
                Status = AccountException.Describe(ex);
            }
        }

        private async Task RefreshAvatarsAsync(CancellationToken token)
        {
            Dictionary<long, string> avatars = await SavedAccounts.GetAvatarsAsync(_all.Select(a => a.Model.UserId), token);
            token.ThrowIfCancellationRequested();
            foreach (AccountRow row in _all)
            {
                if (!avatars.TryGetValue(row.Model.UserId, out string? url))
                    continue;
                row.AvatarUrl = url;
                AccountPageCache.Update(row.Model.UserId, saved => saved with { AvatarUrl = url });
            }
        }

        private void ShowKnownAccounts()
        {
            long current = SavedAccounts.KnownUserId;
            if (_all.Count == 0)
                ShowAccounts(SavedAccounts.ReadLaunchAccounts(), current);
            else
                ShowCurrent(current);
        }

        private void ShowAccounts(List<SavedAccount> stored, long currentUserId)
        {
            Dictionary<string, AccountRow> known = new(StringComparer.OrdinalIgnoreCase);
            foreach (AccountRow row in _all)
                known.TryAdd(row.Model.DatFile, row);
            List<AccountRow> rows = new(stored.Count);
            foreach (SavedAccount account in stored)
            {
                if (known.Remove(account.DatFile, out AccountRow? row))
                    row.Update(account);
                else
                    row = new AccountRow(account) { AvatarUrl = AccountPageCache.Find(account.UserId)?.AvatarUrl };
                rows.Add(row);
            }
            ReplaceRows(rows);
            MarkCurrent(currentUserId);
            ApplyFilter();
            SelectDefault();
            OnPropertyChanged(nameof(EmptyText));
        }

        private void ShowCurrent(long userId)
        {
            MarkCurrent(userId);
            SelectDefault();
        }

        private void SelectDefault()
        {
            if (_selected != null && (!ReferenceEquals(_selected, _selectedByDefault) || _selected.IsCurrent || !Accounts.Any(static row => row.IsCurrent)))
                return;
            _selectedByDefault = Accounts.FirstOrDefault(static row => row.IsCurrent) ?? Accounts.FirstOrDefault();
            SelectedAccount = _selectedByDefault;
        }

        private void ReplaceRows(List<AccountRow> rows)
        {
            foreach (AccountRow row in _all)
                row.NoteChanged -= OnNoteChanged;
            _all.Clear();
            _all.AddRange(rows);
            foreach (AccountRow row in rows)
                row.NoteChanged += OnNoteChanged;
        }

        private void OnNoteChanged(AccountRow row) => _ = SaveDetailsAsync(row);

        private async Task SaveDetailsAsync(AccountRow row)
        {
            const string LOG_IDENT = "AccountsViewModel::SaveDetailsAsync";
            try
            {
                await SavedAccounts.SaveDetailsAsync(row.Model);
            }
            catch (Exception ex)
            {
                App.Logger?.WriteWarning(LOG_IDENT, "The account details could not be saved: " + ex.Message);
                Status = AccountException.Describe(ex);
            }
        }

        private void OnStoreChanged()
        {
            if (_busy || _disposed)
                return;
            Application.Current?.Dispatcher.BeginInvoke(new Action(() => ShowCurrent(SavedAccounts.Current?.UserId ?? 0)));
        }

        private void OnSessionRecorded(object? sender, long userId)
        {
            if (_disposed || _selected?.Model.UserId != userId)
                return;
            Application.Current?.Dispatcher.BeginInvoke(new Action(() =>
            {
                if (_detailCts is { IsCancellationRequested: false } details)
                    _ = LoadRecentGameAsync(userId, details.Token);
            }));
        }

        private void MarkCurrent(long userId)
        {
            foreach (AccountRow row in _all)
                row.IsCurrent = userId != 0 && row.Model.UserId == userId;
        }

        private void ApplyFilter()
        {
            IEnumerable<AccountRow> rows = _all.Any(a => a.Model.Order != 0)
                ? _all.OrderBy(a => a.Model.Order == 0 ? int.MaxValue : a.Model.Order)
                : _all.OrderByDescending(a => a.Model.Pinned)
                    .ThenByDescending(a => a.Model.LastUsedUtc)
                    .ThenBy(a => a.Title, StringComparer.CurrentCultureIgnoreCase);
            IReadOnlyList<AccountRow> found = SearchFilter.Apply(
                rows,
                _searchText,
                static row => [row.Model.Username, row.Model.DisplayName, row.Model.Note, row.Model.UserId.ToString(CultureInfo.InvariantCulture)]
            );
            AccountRow? keep = _selected;
            if (!found.SequenceEqual(Accounts))
            {
                _updatingList = true;
                Accounts.Clear();
                foreach (AccountRow row in found)
                    Accounts.Add(row);
                _updatingList = false;
            }
            AccountRow? next = keep != null && Accounts.Contains(keep) ? keep : null;
            if (next == _selected)
                OnPropertyChanged(nameof(SelectedAccount));
            else
                SelectedAccount = next;
            OnPropertyChanged(nameof(EmptyText));
            OnPropertyChanged(nameof(CanReorder));
        }

        private async Task SignInAsync(bool signUp)
        {
            if (_busy)
                return;
            if (SignsInThroughRoblox)
            {
                await SignInThroughRobloxAsync();
                return;
            }
#if !CROSSPLAT
            string? cookie = Voidstrap.UI.Elements.Overlay.RobloxSignInWindow.Prompt(signUp);
            if (!string.IsNullOrEmpty(cookie))
                await SaveCookieAsync(cookie);
#else
            await Task.CompletedTask;
#endif
        }

        private async Task QuickSignInAsync()
        {
            if (_busy)
                return;
            string? cookie = Voidstrap.UI.Elements.Dialogs.QuickSignInDialog.Prompt(Application.Current.MainWindow);
            if (!string.IsNullOrEmpty(cookie))
                await SaveCookieAsync(cookie);
        }

        private async Task SignInThroughRobloxAsync()
        {
            const string LOG_IDENT = "AccountsViewModel::SignInThroughRobloxAsync";
            if (!await EnsureRobloxClosedAsync())
                return;
            IsBusy = true;
            using CancellationTokenSource signIn = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
            _signInCts = signIn;
            CancellationToken token = signIn.Token;
            try
            {
                CurrentAccountSave saved = await SavedAccounts.EnsureCurrentAccountSavedAsync(token);
                token.ThrowIfCancellationRequested();
                if (saved == CurrentAccountSave.Failed)
                {
                    Status = Strings.Ui_Friends_Failed;
                    return;
                }
                await SavedAccounts.SignOutAsync();
                MarkCurrent(0);
                LaunchHandler.LaunchRoblox(LaunchMode.Player);
                Status = Strings.Accounts_SignIn_RobloxApp;
                DateTime deadline = DateTime.UtcNow.AddMinutes(15);
                while (DateTime.UtcNow < deadline)
                {
                    await Task.Delay(2000, token);
                    string? cookie = SavedAccounts.ReadLiveCookie();
                    if (string.IsNullOrEmpty(cookie)
                        || await SavedAccounts.EnsureCurrentAccountSavedAsync(token, userRequested: true) != CurrentAccountSave.Saved)
                        continue;
                    IsBusy = false;
                    await LoadAsync();
                    if (SavedAccounts.Current is { } current)
                    {
                        Status = string.Format(Strings.Accounts_Status_Added, current.Username);
                        SelectedAccount = Accounts.FirstOrDefault(a => a.Model.UserId == current.UserId) ?? SelectedAccount;
                    }
                    return;
                }
                Status = "";
            }
            catch (OperationCanceledException)
            {
                Status = "";
            }
            catch (Exception ex)
            {
                App.Logger?.WriteWarning(LOG_IDENT, "Signing in through Roblox failed: " + ex.Message);
                Status = AccountException.Describe(ex);
            }
            finally
            {
                _signInCts = null;
                IsBusy = false;
            }
        }

        private static string? AskVaultPassword(bool choosing)
        {
            Voidstrap.UI.Elements.Dialogs.AccountPasswordDialog dialog = new(choosing);
            return dialog.ShowOwnedDialog() == true ? dialog.Password : null;
        }

        private async Task VaultExportAsync()
        {
            const string LOG_IDENT = "AccountsViewModel::VaultExportAsync";
            SavedAccount? account = _selected?.Model;
            if (account == null || _busy)
                return;
            if (SavedAccounts.ReadCurrentCookie(account) is not { Length: > 0 } cookie)
            {
                Status = Strings.Accounts_MissingLogin;
                return;
            }
            Microsoft.Win32.SaveFileDialog picker = new()
            {
                FileName = account.Username + AccountVault.Extension,
                Filter = "Voidstrap|*" + AccountVault.Extension,
            };
            if (picker.ShowDialog() != true || AskVaultPassword(true) is not { } password)
                return;
            IsBusy = true;
            try
            {
                byte[] sealedFile = await Task.Run(() => AccountVault.Seal(cookie, password));
                await File.WriteAllBytesAsync(picker.FileName, sealedFile);
                Status = string.Format(Strings.Ui_ExportedTo, Path.GetFileName(picker.FileName));
                App.Logger.WriteLine(LOG_IDENT, "Exported an encrypted account");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                App.Logger.WriteWarning(LOG_IDENT, "The encrypted account could not be saved: " + ex.GetType().Name);
                Status = string.Format(Strings.Library_PrivateServers_Settings_SaveFailed, ex.Message);
            }
            finally
            {
                IsBusy = false;
            }
        }

        private async Task VaultImportAsync()
        {
            const string LOG_IDENT = "AccountsViewModel::VaultImportAsync";
            if (_busy)
                return;
            Microsoft.Win32.OpenFileDialog picker = new() { Filter = "Voidstrap|*" + AccountVault.Extension };
            if (picker.ShowDialog() != true || AskVaultPassword(false) is not { } password)
                return;
            IsBusy = true;
            string? cookie;
            try
            {
                byte[] file = await File.ReadAllBytesAsync(picker.FileName);
                cookie = await Task.Run(() => AccountVault.TryOpen(file, password));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                App.Logger.WriteWarning(LOG_IDENT, "The encrypted account could not be read: " + ex.GetType().Name);
                cookie = null;
            }
            IsBusy = false;
            if (cookie == null)
            {
                Status = Strings.Accounts_Vault_Wrong;
                return;
            }
            await SaveCookieAsync(cookie);
        }

        private async Task ImportAsync()
        {
            if (string.IsNullOrWhiteSpace(_cookieText))
                return;
            if (await SaveCookieAsync(_cookieText))
            {
                CookieText = "";
                ImportVisible = false;
            }
        }

        private async Task AddCurrentAsync()
        {
            string? cookie = RobloxCookie.Get();
            if (string.IsNullOrEmpty(cookie))
            {
                Status = Strings.Accounts_NotSignedIn;
                return;
            }
            await SaveCookieAsync(cookie);
        }

        private async Task<bool> SaveCookieAsync(string cookie)
        {
            const string LOG_IDENT = "AccountsViewModel::SaveCookieAsync";
            if (_busy)
                return false;
            IsBusy = true;
            Status = Strings.Accounts_SignIn_Verifying;
            try
            {
                SavedAccount saved = await SavedAccounts.AddFromCookieAsync(cookie, _cts.Token);
                IsBusy = false;
                await LoadAsync();
                Status = string.Format(Strings.Accounts_Status_Added, saved.Username);
                SelectedAccount = Accounts.FirstOrDefault(a => a.Model.UserId == saved.UserId) ?? SelectedAccount;
                return true;
            }
            catch (OperationCanceledException)
            {
                return false;
            }
            catch (Exception ex)
            {
                App.Logger?.WriteWarning(LOG_IDENT, "The account could not be saved: " + ex.Message);
                Status = AccountException.Describe(ex);
                return false;
            }
            finally
            {
                IsBusy = false;
            }
        }

        private async Task SwitchAsync(AccountRow? row, bool play, long placeId = 0)
        {
            const string LOG_IDENT = "AccountsViewModel::SwitchAsync";
            if (row == null || _busy || !SavedAccounts.SwitchingSupported)
                return;
            if (row.Model.Expired)
            {
                Status = Strings.Accounts_ExpiredDetail;
                return;
            }
            bool signedIn = row.IsCurrent && SavedAccounts.IsSignedIn(row.Model);
            if (signedIn && !play)
                return;
            if (!signedIn && !await EnsureRobloxClosedAsync())
                return;
            IsBusy = true;
            try
            {
                if (!signedIn)
                {
                    await SavedAccounts.SwitchAsync(row.Model);
                    MarkCurrent(row.Model.UserId);
                    row.Refresh();
                    ApplyFilter();
                    Status = string.Format(Strings.Accounts_Status_Switched, row.Model.Username);
                }
                if (placeId > 0)
                    Voidstrap.UI.ViewModels.Pages.HomePageViewModel.LaunchPlace(placeId);
                else if (play)
                    LaunchHandler.LaunchRoblox(LaunchMode.Player);
            }
            catch (Exception ex)
            {
                App.Logger?.WriteWarning(LOG_IDENT, "The account switch failed: " + ex);
                row.Refresh();
                Status = AccountException.Describe(ex);
            }
            finally
            {
                IsBusy = false;
            }
        }

        internal static async Task<bool> EnsureRobloxClosedAsync()
        {
            if (!SavedAccounts.IsRobloxRunning())
                return true;
            if (
                Frontend.ShowMessageBox(
                    Strings.Accounts_CloseRobloxPrompt,
                    MessageBoxImage.Question,
                    MessageBoxButton.YesNo,
                    MessageBoxResult.Yes
                ) != MessageBoxResult.Yes
            )
                return false;
            if (await SavedAccounts.CloseRobloxAsync())
                return true;
            Frontend.ShowMessageBox(Strings.Accounts_CloseRobloxFailed, MessageBoxImage.Warning);
            return false;
        }

        private async Task TogglePinAsync()
        {
            if (_selected is not { } row)
                return;
            row.Model.Pinned = !row.Model.Pinned;
            row.Refresh();
            ApplyFilter();
            await SaveDetailsAsync(row);
            if (row.Model.Pinned && _all.Any(a => a.Model.Order != 0) && CanReorder)
                await CommitOrderAsync(row, 0);
        }

        public async Task MoveToAsync(AccountRow source, int dropIndex)
        {
            if (!CanReorder || dropIndex < 0)
                return;
            int sourceIndex = Accounts.IndexOf(source);
            if (sourceIndex < 0)
                return;
            int finalIndex = dropIndex >= Accounts.Count ? Accounts.Count - 1 : dropIndex > sourceIndex ? dropIndex - 1 : dropIndex;
            if (finalIndex == sourceIndex)
                return;
            await CommitOrderAsync(source, finalIndex);
        }

        private async Task CommitOrderAsync(AccountRow source, int finalIndex)
        {
            const string LOG_IDENT = "AccountsViewModel::CommitOrderAsync";
            List<AccountRow> ordered = Accounts.ToList();
            ordered.Remove(source);
            ordered.Insert(Math.Clamp(finalIndex, 0, ordered.Count), source);
            try
            {
                for (int i = 0; i < ordered.Count; i++)
                    ordered[i].Model.Order = i + 1;
                ApplyFilter();
                await SavedAccounts.SaveOrderAsync(ordered.Select(a => a.Model).ToList());
            }
            catch (Exception ex)
            {
                App.Logger?.WriteWarning(LOG_IDENT, "The account order could not be saved: " + ex.Message);
                Status = AccountException.Describe(ex);
            }
        }

        private async Task RemoveAsync()
        {
            const string LOG_IDENT = "AccountsViewModel::RemoveAsync";
            AccountRow? row = _selected;
            if (row == null || _busy)
                return;
            if (
                Frontend.ShowMessageBox(
                    string.Format(Strings.Accounts_RemoveConfirm, row.Model.Username),
                    MessageBoxImage.Question,
                    MessageBoxButton.YesNo,
                    MessageBoxResult.No
                ) != MessageBoxResult.Yes
            )
                return;
            try
            {
                await SavedAccounts.RemoveAsync(row.Model);
            }
            catch (Exception ex)
            {
                App.Logger?.WriteWarning(LOG_IDENT, "The account could not be removed: " + ex.Message);
                Status = AccountException.Describe(ex);
                return;
            }
            row.NoteChanged -= OnNoteChanged;
            _all.Remove(row);
            SelectedAccount = null;
            AccountPageCache.Forget(row.Model.UserId);
            FriendsPageCache.Forget(row.Model.UserId);
            ApplyFilter();
            SelectedAccount = Accounts.FirstOrDefault();
            OnPropertyChanged(nameof(EmptyText));
        }

        private async Task SignOutAsync()
        {
            const string LOG_IDENT = "AccountsViewModel::SignOutAsync";
            if (_busy || !await EnsureRobloxClosedAsync())
                return;
            IsBusy = true;
            try
            {
                await SavedAccounts.SignOutAsync();
                MarkCurrent(0);
                Status = Strings.Accounts_Status_SignedOut;
            }
            catch (Exception ex)
            {
                App.Logger?.WriteWarning(LOG_IDENT, "Signing out failed: " + ex.Message);
                Status = AccountException.Describe(ex);
            }
            finally
            {
                IsBusy = false;
            }
        }

        private async Task CheckAllAsync()
        {
            const string LOG_IDENT = "AccountsViewModel::CheckAllAsync";
            if (_busy)
                return;
            IsBusy = true;
            try
            {
                List<AccountRow> rows = _all.ToList();
                AccountCheckResult result = await SavedAccounts.CheckAllAsync(rows.Select(row => row.Model).ToList(), _cts.Token);
                foreach (AccountRow row in rows)
                    row.Refresh();
                Status = result.Summary;
            }
            catch (OperationCanceledException) when (_cts.IsCancellationRequested) { }
            catch (Exception ex)
            {
                App.Logger?.WriteWarning(LOG_IDENT, "The saved accounts could not be checked: " + ex.Message);
                Status = AccountException.Describe(ex);
            }
            finally
            {
                IsBusy = false;
            }
        }

        private void ShowDetails(AccountRow? row)
        {
            StopDetails();
            long userId = row?.Model.UserId ?? 0;
            AccountOverview? saved = userId > 0 ? AccountPageCache.Find(userId) : null;
            ShowStats(saved ?? new AccountOverview(), "");
            ShowOutfits(saved?.Outfits?.Select(static outfit => new OutfitRow(outfit.Id, outfit.Name) { ImageUrl = outfit.ImageUrl }).ToList());
            _recentGameLoaded = false;
            _recentGamePlaceId = 0;
            RecentGameName = "";
            RecentGamePlayedText = "";
            ShowRecentGameIcon(0);
            if (userId > 0 && PlaySessionLog.FindLoaded(userId) is { } sessions)
                ShowRecentGame(LastPlayed(sessions));
            OnPropertyChanged(nameof(OutfitsVisibility));
            NotifyRecentGame();
        }

        private void StopDetails()
        {
            _detailCts?.Cancel();
            _detailCts?.Dispose();
            _detailCts = null;
        }

        private void ShowStats(AccountOverview overview, string? missing = null)
        {
            Robux = FormatNumber(overview.Robux) ?? missing ?? Robux;
            Premium = overview.Premium switch
            {
                true => Strings.Accounts_Premium_Active,
                false => Strings.Accounts_Premium_None,
                _ => missing ?? Premium,
            };
            Joined = overview.Created?.ToLocalTime().ToString("d", CultureInfo.CurrentCulture) ?? missing ?? Joined;
            Friends = FormatNumber(overview.Friends) ?? missing ?? Friends;
            Followers = FormatNumber(overview.Followers) ?? missing ?? Followers;
        }

        private static string? FormatNumber(long? value) => value?.ToString("N0", CultureInfo.CurrentCulture);

        private async Task LoadDetailsAsync(AccountRow? row)
        {
            StopDetails();
            if (row == null || row.Model.UserId == 0)
                return;
            _detailCts = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
            CancellationToken token = _detailCts.Token;
            long id = row.Model.UserId;
            try
            {
                Task recent = LoadRecentGameAsync(id, token);
                string? cookie = await Task.Run(() => SavedAccounts.ReadCurrentCookie(row.Model), token);
                Task outfits = LoadOutfitsAsync(id, cookie, token);
                await Task.WhenAll(
                    LoadStatAsync(id, "https://economy.roblox.com/v1/users/" + id + "/currency", cookie, static (saved, body) => saved with { Robux = ReadNumber(body, "robux") }, token),
                    LoadStatAsync(id, "https://premiumfeatures.roblox.com/v1/users/" + id + "/validate-membership", cookie, static (saved, body) => saved with { Premium = ReadFlag(body) }, token),
                    LoadStatAsync(id, "https://users.roblox.com/v1/users/" + id, null, static (saved, body) => saved with { Created = ReadDate(body) }, token),
                    LoadStatAsync(id, "https://friends.roblox.com/v1/users/" + id + "/friends/count", null, static (saved, body) => saved with { Friends = ReadNumber(body, "count") }, token),
                    LoadStatAsync(id, "https://friends.roblox.com/v1/users/" + id + "/followers/count", null, static (saved, body) => saved with { Followers = ReadNumber(body, "count") }, token)
                );
                ShowStats(AccountPageCache.Find(id) ?? new AccountOverview(), Strings.Common_NotAvailable);
                await outfits;
                await recent;
            }
            catch (OperationCanceledException) { }
        }

        private async Task LoadStatAsync(
            long userId,
            string url,
            string? cookie,
            Func<AccountOverview, string?, AccountOverview> read,
            CancellationToken token
        )
        {
            RobloxApiResponse response = await RobloxCookie.SendGetWithCookieAsync(url, cookie, token);
            token.ThrowIfCancellationRequested();
            if (response.Succeeded || response.StatusCode is 401 or 403)
                ShowStats(AccountPageCache.Update(userId, saved => read(saved, response.Body)));
        }

        private static PlaySessionLog.Entry? LastPlayed(IReadOnlyList<PlaySessionLog.Entry> sessions) => sessions.MaxBy(static entry => entry.End);

        private async Task LoadRecentGameAsync(long userId, CancellationToken token)
        {
            const string LOG_IDENT = "AccountsViewModel::LoadRecentGameAsync";
            try
            {
                PlaySessionLog.Entry? last = await Task.Run(() => LastPlayed(PlaySessionLog.ForAccount(userId)), token);
                if (token.IsCancellationRequested || _selected?.Model.UserId != userId)
                    return;
                ShowRecentGame(last);
                if (last?.UniverseId > 0)
                {
                    await AccountPageCache.RefreshIconsAsync([last.UniverseId], token);
                    if (!token.IsCancellationRequested && _selected?.Model.UserId == userId)
                        ShowRecentGameIcon(last.UniverseId);
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                App.Logger?.WriteWarning(LOG_IDENT, "The recent game could not be loaded: " + ex.Message);
                if (!token.IsCancellationRequested && _selected?.Model.UserId == userId && !_recentGameLoaded)
                    ShowRecentGame(null);
            }
        }

        private void ShowRecentGame(PlaySessionLog.Entry? last)
        {
            _recentGameLoaded = true;
            _recentGamePlaceId = last?.PlaceId ?? 0;
            if (last != null)
            {
                RecentGameName = string.IsNullOrWhiteSpace(last.Name) ? Strings.Common_NotAvailable : last.Name;
                RecentGamePlayedText = string.Format(
                    Strings.Accounts_Continue_LastPlayed,
                    last.EndUtc.ToLocalTime().ToString("g", CultureInfo.CurrentCulture)
                );
            }
            ShowRecentGameIcon(last?.UniverseId ?? 0);
            NotifyRecentGame();
        }

        private void ShowRecentGameIcon(long universeId)
        {
            string? icon = universeId > 0 ? AccountPageCache.FindIcon(universeId) : null;
            if (icon == _recentGameIcon)
                return;
            _recentGameIcon = icon;
            RecentGameIconUrl = icon == null ? null : DiskImageCache.Resolve(icon, GameIconFolder);
        }

        private void NotifyRecentGame()
        {
            OnPropertyChanged(nameof(RecentGameVisibility));
            OnPropertyChanged(nameof(RecentGameEmptyVisibility));
            OnPropertyChanged(nameof(RecentGameLoadingVisibility));
            OnPropertyChanged(nameof(CanContinue));
        }

        private async Task LoadOutfitsAsync(long userId, string? cookie, CancellationToken token)
        {
            const string LOG_IDENT = "AccountsViewModel::LoadOutfitsAsync";
            try
            {
                List<OutfitRow>? loaded = await RobloxOutfits.ListAsync(userId, cookie, token);
                token.ThrowIfCancellationRequested();
                if (loaded != null)
                {
                    if (!loaded.Select(static outfit => (outfit.Id, outfit.Name)).SequenceEqual(Outfits.Select(static outfit => (outfit.Id, outfit.Name))))
                    {
                        foreach (OutfitRow outfit in loaded)
                            outfit.ImageUrl = Outfits.FirstOrDefault(shown => shown.Id == outfit.Id)?.ImageUrl;
                        ShowOutfits(loaded);
                    }
                    SaveOutfits(userId);
                    await RobloxOutfits.FillThumbnailsAsync(Outfits.ToList(), token);
                    token.ThrowIfCancellationRequested();
                    SaveOutfits(userId);
                }
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
            {
                App.Logger?.WriteWarning(LOG_IDENT, "The outfit list could not be loaded: " + ex.Message);
            }
            _outfitsLoaded = true;
            OnPropertyChanged(nameof(OutfitEmptyVisibility));
        }

        private void ShowOutfits(List<OutfitRow>? outfits)
        {
            Outfits.Clear();
            foreach (OutfitRow outfit in outfits ?? [])
                Outfits.Add(outfit);
            _outfitOffset = 0;
            _outfitsLoaded = outfits != null;
            UpdateOutfitPage();
            OnPropertyChanged(nameof(OutfitEmptyVisibility));
        }

        private void SaveOutfits(long userId)
        {
            List<SavedOutfit> outfits = Outfits.Select(static outfit => new SavedOutfit(outfit.Id, outfit.Name, outfit.ImageUrl)).ToList();
            AccountPageCache.Update(userId, saved => saved.Outfits?.SequenceEqual(outfits) == true ? saved : saved with { Outfits = outfits });
        }

        private void SaveShownOutfits(OutfitRow changed)
        {
            if (_selected != null && Outfits.Contains(changed))
                SaveOutfits(_selected.Model.UserId);
        }

        private async Task WearOutfitAsync(OutfitRow? outfit)
        {
            const string LOG_IDENT = "AccountsViewModel::WearOutfitAsync";
            if (outfit == null)
                return;
            string? cookie = OutfitCookie();
            if (cookie == null)
                return;
            outfit.Busy = true;
            try
            {
                int status = await RobloxOutfits.WearAsync(outfit.Id, cookie, _cts.Token);
                if (status == 200)
                {
                    Status = string.Format(Strings.Accounts_Outfits_Applied, outfit.Name);
                }
                else
                {
                    App.Logger?.WriteLine(LOG_IDENT, "Wearing outfit " + outfit.Id + " returned " + status);
                    Status = Strings.Accounts_Outfits_Failed;
                }
            }
            catch (OperationCanceledException) { }
            finally
            {
                outfit.Busy = false;
            }
        }

        private string? OutfitCookie()
        {
            if (_selected == null || _busy)
                return null;
            string? cookie = SavedAccounts.ReadCurrentCookie(_selected.Model);
            if (string.IsNullOrEmpty(cookie))
            {
                Status = Strings.Accounts_MissingLogin;
                return null;
            }
            return cookie;
        }

        private async Task SaveCurrentOutfitAsync()
        {
            const string LOG_IDENT = "AccountsViewModel::SaveCurrentOutfitAsync";
            string? cookie = OutfitCookie();
            if (cookie == null)
                return;
            string? name = RobloxOutfits.AskName(Strings.Accounts_Outfits_SaveCurrent, Strings.Accounts_Outfits_DefaultName)?.Trim();
            if (string.IsNullOrEmpty(name))
                return;
            try
            {
                RobloxApiResponse response = await RobloxOutfits.CreateFromCurrentAsync(name, cookie, _cts.Token);
                if (response.StatusCode == 200)
                {
                    Status = string.Format(Strings.Accounts_Outfits_Saved, name);
                    await LoadDetailsAsync(_selected);
                }
                else
                {
                    App.Logger?.WriteLine(LOG_IDENT, "Saving the current avatar returned " + response.StatusCode);
                    Status = Strings.Accounts_Outfits_Failed;
                }
            }
            catch (OperationCanceledException) { }
        }

        private async Task RenameOutfitAsync(OutfitRow? outfit)
        {
            const string LOG_IDENT = "AccountsViewModel::RenameOutfitAsync";
            if (outfit == null)
                return;
            string? cookie = OutfitCookie();
            if (cookie == null)
                return;
            string? name = RobloxOutfits.AskName(Strings.Accounts_Outfits_Rename, outfit.Name)?.Trim();
            if (string.IsNullOrEmpty(name) || name == outfit.Name)
                return;
            outfit.Busy = true;
            try
            {
                RobloxApiResponse response = await RobloxOutfits.RenameAsync(outfit.Id, name, cookie, _cts.Token);
                if (response.StatusCode == 200)
                {
                    outfit.Name = name;
                    SaveShownOutfits(outfit);
                    Status = string.Format(Strings.Accounts_Outfits_Updated, name);
                }
                else
                {
                    App.Logger?.WriteLine(LOG_IDENT, "Renaming outfit " + outfit.Id + " returned " + response.StatusCode);
                    Status = Strings.Accounts_Outfits_Failed;
                }
            }
            catch (OperationCanceledException) { }
            finally
            {
                outfit.Busy = false;
            }
        }

        private async Task UpdateOutfitAsync(OutfitRow? outfit)
        {
            const string LOG_IDENT = "AccountsViewModel::UpdateOutfitAsync";
            if (outfit == null)
                return;
            string? cookie = OutfitCookie();
            if (cookie == null)
                return;
            outfit.Busy = true;
            try
            {
                RobloxApiResponse response = await RobloxOutfits.UpdateFromCurrentAsync(outfit.Id, outfit.Name, cookie, _cts.Token);
                if (response.StatusCode == 200)
                {
                    Status = string.Format(Strings.Accounts_Outfits_Updated, outfit.Name);
                    RobloxOutfits.ForgetThumbnail(outfit.Id);
                    outfit.ImageUrl = null;
                    await RobloxOutfits.FillThumbnailsAsync([outfit], _cts.Token);
                    SaveShownOutfits(outfit);
                }
                else
                {
                    App.Logger?.WriteLine(LOG_IDENT, "Updating outfit " + outfit.Id + " returned " + response.StatusCode);
                    Status = Strings.Accounts_Outfits_Failed;
                }
            }
            catch (OperationCanceledException) { }
            finally
            {
                outfit.Busy = false;
            }
        }

        private async Task DeleteOutfitAsync(OutfitRow? outfit)
        {
            const string LOG_IDENT = "AccountsViewModel::DeleteOutfitAsync";
            if (outfit == null)
                return;
            string? cookie = OutfitCookie();
            if (cookie == null)
                return;
            if (Frontend.ShowMessageBox(string.Format(Strings.Accounts_Outfits_DeleteConfirm, outfit.Name), MessageBoxImage.Warning, MessageBoxButton.YesNo) != MessageBoxResult.Yes)
                return;
            outfit.Busy = true;
            try
            {
                RobloxApiResponse response = await RobloxOutfits.DeleteAsync(outfit.Id, cookie, _cts.Token);
                if (response.StatusCode == 200)
                {
                    RobloxOutfits.ForgetThumbnail(outfit.Id);
                    if (Outfits.Remove(outfit) && _selected != null)
                        SaveOutfits(_selected.Model.UserId);
                    _outfitOffset = Math.Max(0, Math.Min(_outfitOffset, Outfits.Count - 1) / _outfitColumns * _outfitColumns);
                    UpdateOutfitPage();
                    _outfitsLoaded = true;
                    OnPropertyChanged(nameof(OutfitEmptyVisibility));
                }
                else
                {
                    App.Logger?.WriteLine(LOG_IDENT, "Deleting outfit " + outfit.Id + " returned " + response.StatusCode);
                    Status = Strings.Accounts_Outfits_Failed;
                }
            }
            catch (OperationCanceledException) { }
            finally
            {
                outfit.Busy = false;
            }
        }

        private static long? ReadNumber(string? json, string property) =>
            ReadProperty<long?>(json, property, static value => value.TryGetInt64(out long number) ? number : null);

        private static DateTime? ReadDate(string? json) =>
            ReadProperty<DateTime?>(json, "created", static value => value.TryGetDateTime(out DateTime created) ? created : null);

        private static bool? ReadFlag(string? body) => bool.TryParse(body, out bool value) ? value : null;

        private static T? ReadProperty<T>(string? json, string property, Func<JsonElement, T?> read)
        {
            if (string.IsNullOrEmpty(json))
                return default;
            try
            {
                using JsonDocument doc = JsonDocument.Parse(json);
                return doc.RootElement.TryGetProperty(property, out JsonElement value) ? read(value) : default;
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException)
            {
                return default;
            }
        }

        private void Copy(string? text)
        {
            if (string.IsNullOrEmpty(text))
                return;
            if (ClipboardService.SetText(text))
                Status = Strings.Accounts_Copied;
        }

        private CancellationToken RestartLoad()
        {
            _loadCts?.Cancel();
            _loadCts?.Dispose();
            _loadCts = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
            return _loadCts.Token;
        }

        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;
            SavedAccounts.Changed -= OnStoreChanged;
            PlaySessionLog.Recorded -= OnSessionRecorded;
            ReplaceRows([]);
            _loadCts?.Cancel();
            _loadCts?.Dispose();
            StopDetails();
            _cts.Cancel();
            _cts.Dispose();
            GC.SuppressFinalize(this);
        }
    }
}
