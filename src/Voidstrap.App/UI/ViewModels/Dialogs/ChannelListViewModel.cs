using System.Collections.ObjectModel;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;
using Voidstrap;
using Voidstrap.RobloxInterfaces;

namespace Voidstrap.UI.ViewModels.Dialogs
{
    public class ChannelListsViewModel : NotifyPropertyChangedViewModel
    {
        private static readonly string[] ChannelsJsonUrls =
        {
            "https://raw.githubusercontent.com/SCR00M/gsagsssssssagdsgadgsgds/refs/heads/main/Channels.json",
            "https://raw.githubusercontent.com/KloBraticc/Voidstrap-Roblox-Channels/main/Channels.json",
        };

        private static readonly HttpClient _channelsClient = Voidstrap.Utility.VpnHttpClient.Create();

        private readonly Dictionary<string, ClientVersion> _channelInfoCache = new();
        private static readonly string CacheFilePath = Path.Combine(Paths.Cache, "channelCache.json");
        private static readonly string CacheMetaFilePath = Path.Combine(Paths.Cache, "channelCacheMeta.json");
        private const int CacheExpiryHours = 24;
        private DateTime _lastCacheUpdate = DateTime.MinValue;

        public ObservableCollection<DeployInfoDisplay> Channels { get; } = new();
        public ICommand RefreshCommand { get; }

        public ChannelListsViewModel()
        {
            RefreshCommand = new RelayCommand(async () => await ForceRefreshAsync());
            _ = InitializeAsync();
        }

        private bool _isLoading;
        public bool IsLoading
        {
            get => _isLoading;
            set
            {
                if (_isLoading != value)
                {
                    _isLoading = value;
                    OnPropertyChanged(nameof(IsLoading));
                }
            }
        }

        private async Task InitializeAsync()
        {
            await LoadCacheMetaAsync();
            await LoadCacheFromDiskAsync();

            Application.Current.Dispatcher.Invoke(() =>
            {
                Channels.Clear();
                foreach (var kvp in _channelInfoCache.OrderBy(k => k.Key))
                {
                    Channels.Add(
                        new DeployInfoDisplay
                        {
                            ChannelName = kvp.Key,
                            Version = kvp.Value.Version,
                            VersionGuid = kvp.Value.VersionGuid,
                        }
                    );
                }
            });

            if (DateTime.UtcNow - _lastCacheUpdate > TimeSpan.FromHours(CacheExpiryHours))
            {
                await RefreshAsync();
            }
        }

        private async Task ForceRefreshAsync() => await RefreshAsync();

        public async Task RefreshAsync()
        {
            if (IsLoading)
                return;

            IsLoading = true;

            try
            {
                string? json = null;
                foreach (var url in ChannelsJsonUrls)
                {
                    try
                    {
                        json = await Voidstrap.Utility.Http.GetStringBoundedAsync(_channelsClient, url);
                        if (!string.IsNullOrWhiteSpace(json))
                        {
                            App.Logger.WriteLine("ChannelListsViewModel::RefreshAsync", $"Successfully fetched channel data from {url}");
                            break;
                        }
                    }
                    catch (HttpRequestException ex)
                    {
                        App.Logger.WriteWarning("ChannelListsViewModel::RefreshAsync", $"Failed to fetch from {url}: {ex.Message}");
                    }
                    catch (Exception ex)
                    {
                        App.Logger.WriteWarning("ChannelListsViewModel::RefreshAsync", $"Unexpected error on {url}: {ex.Message}");
                    }
                }

                if (string.IsNullOrWhiteSpace(json))
                {
                    App.Logger.WriteWarning("ChannelListsViewModel::RefreshAsync", "All URLs failed to fetch channel data.");
                    return;
                }

                var channelNames = JsonSerializer.Deserialize<string[]>(json);
                if (channelNames == null)
                    return;

                var semaphore = new SemaphoreSlim(20);
                var tempCache = new Dictionary<string, ClientVersion>();
                var tasks = new List<Task>();

                foreach (var channel in channelNames)
                {
                    await semaphore.WaitAsync();

                    var task = Task.Run(async () =>
                    {
                        try
                        {
                            var info = await Deployment.GetInfo(channel, fallbackToProduction: false);
                            lock (tempCache)
                                tempCache[channel] = info;
                        }
                        catch (InvalidChannelException) { }
                        catch { }
                        finally
                        {
                            semaphore.Release();
                        }
                    });

                    tasks.Add(task);
                }

                await Task.WhenAll(tasks);

                lock (_channelInfoCache)
                {
                    _channelInfoCache.Clear();
                    foreach (var kvp in tempCache)
                        _channelInfoCache[kvp.Key] = kvp.Value;
                }

                Application.Current.Dispatcher.Invoke(() =>
                {
                    Channels.Clear();
                    foreach (var kvp in _channelInfoCache.OrderBy(k => k.Key))
                    {
                        Channels.Add(
                            new DeployInfoDisplay
                            {
                                ChannelName = kvp.Key,
                                Version = kvp.Value.Version,
                                VersionGuid = kvp.Value.VersionGuid,
                            }
                        );
                    }
                });

                _lastCacheUpdate = DateTime.UtcNow;

                await SaveCacheToDiskAsync();
                await SaveCacheMetaAsync();
            }
            catch (Exception ex)
            {
                App.Logger.WriteWarning("ChannelListsViewModel::RefreshAsync", $"Failed to refresh channels: {ex.Message}");
            }
            finally
            {
                IsLoading = false;
            }
        }

        private async Task SaveCacheToDiskAsync()
        {
            try
            {
                var folder = Path.GetDirectoryName(CacheFilePath);
                if (!Directory.Exists(folder!))
                    Directory.CreateDirectory(folder!);

                Dictionary<string, ClientVersion> snapshot;
                lock (_channelInfoCache)
                {
                    snapshot = new Dictionary<string, ClientVersion>(_channelInfoCache);
                }
                await Task.Run(() => Voidstrap.Utility.JsonFile.SerializeAtomic(CacheFilePath, snapshot)).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                App.Logger.WriteWarning("ChannelListsViewModel::SaveCacheToDisk", $"Failed to save cache: {ex.Message}");
            }
        }

        private async Task LoadCacheFromDiskAsync()
        {
            try
            {
                if (!File.Exists(CacheFilePath))
                    return;

                var cache = await Task.Run(() =>
                        Voidstrap.Utility.JsonFile.Deserialize<Dictionary<string, ClientVersion>>(
                            CacheFilePath,
                            Voidstrap.Utility.JsonOptions.Tolerant,
                            8388608
                        )
                    )
                    .ConfigureAwait(false);
                if (cache != null)
                {
                    lock (_channelInfoCache)
                    {
                        _channelInfoCache.Clear();
                        foreach (var kvp in cache)
                            _channelInfoCache[kvp.Key] = kvp.Value;
                    }
                }
            }
            catch (Exception ex)
            {
                App.Logger.WriteWarning("ChannelListsViewModel::LoadCacheFromDisk", $"Failed to load cache: {ex.Message}");
            }
        }

        private async Task SaveCacheMetaAsync()
        {
            try
            {
                var folder = Path.GetDirectoryName(CacheMetaFilePath);
                if (!Directory.Exists(folder!))
                    Directory.CreateDirectory(folder!);

                CacheMeta snapshot = new CacheMeta { LastUpdatedUtc = _lastCacheUpdate };
                await Task.Run(() => Voidstrap.Utility.JsonFile.SerializeAtomic(CacheMetaFilePath, snapshot)).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                App.Logger.WriteWarning("ChannelListsViewModel::SaveCacheMeta", $"Failed to save cache meta: {ex.Message}");
            }
        }

        private async Task LoadCacheMetaAsync()
        {
            try
            {
                if (!File.Exists(CacheMetaFilePath))
                    return;

                var meta = await Task.Run(() =>
                        Voidstrap.Utility.JsonFile.Deserialize<CacheMeta>(
                            CacheMetaFilePath,
                            Voidstrap.Utility.JsonOptions.Tolerant,
                            1048576
                        )
                    )
                    .ConfigureAwait(false);
                if (meta != null)
                {
                    _lastCacheUpdate = meta.LastUpdatedUtc;
                }
            }
            catch (Exception ex)
            {
                App.Logger.WriteWarning("ChannelListsViewModel::LoadCacheMeta", $"Failed to load cache meta: {ex.Message}");
            }
        }

        private sealed class CacheMeta
        {
            public DateTime LastUpdatedUtc { get; set; }
        }
    }

    public class DeployInfoDisplay
    {
        public string ChannelName { get; set; } = null!;
        public string Version { get; set; } = null!;
        public string VersionGuid { get; set; } = null!;
    }
}
