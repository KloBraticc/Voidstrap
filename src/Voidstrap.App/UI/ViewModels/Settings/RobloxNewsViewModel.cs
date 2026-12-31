using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;
using Voidstrap.Integrations;

namespace Voidstrap.UI.ViewModels.Settings
{
    internal sealed record RobloxNewsEntry
    {
        public long Id { get; init; }

        public string Title { get; init; } = string.Empty;

        public string Summary { get; init; } = string.Empty;

        public string Url { get; init; } = string.Empty;

        public string Tag { get; init; } = string.Empty;

        public string? ImageUrl { get; init; }

        public string DateLabel { get; init; } = string.Empty;

        public string StatsLabel { get; init; } = string.Empty;

        public bool HasImage => !string.IsNullOrEmpty(ImageUrl);

        public Visibility TagVisibility => string.IsNullOrEmpty(Tag) ? Visibility.Collapsed : Visibility.Visible;

        public static string BuildStats(int views, int replies)
        {
            string label = string.Format(CultureInfo.CurrentCulture, Strings.Ui_RobloxNews_Views, Format(views));
            return replies > 0 ? label + "  •  " + string.Format(CultureInfo.CurrentCulture, Strings.Ui_RobloxNews_Replies, Format(replies)) : label;
        }

        private static string Format(int value)
        {
            if (value >= 1000000)
                return (value / 1000000d).ToString("0.#", CultureInfo.CurrentCulture) + "M";
            return value >= 1000 ? (value / 1000d).ToString("0.#", CultureInfo.CurrentCulture) + "K" : value.ToString(CultureInfo.CurrentCulture);
        }
    }

    internal sealed class RobloxNewsViewModel : NotifyPropertyChangedViewModel
    {
        private readonly ObservableCollection<RobloxNewsEntry> _posts = new();
        private bool _isLoading;
        private bool _hasLoaded;
        private string _status = string.Empty;

        public RobloxNewsViewModel()
        {
            RefreshCommand = new AsyncRelayCommand(() => LoadAsync(true));
            OpenPostCommand = new RelayCommand<RobloxNewsEntry>(OpenPost);
            OpenFeedCommand = new RelayCommand(OpenFeed);
        }

        public ObservableCollection<RobloxNewsEntry> Posts => _posts;

        public ICommand RefreshCommand { get; }

        public ICommand OpenPostCommand { get; }

        public ICommand OpenFeedCommand { get; }

        public bool IsLoading
        {
            get => _isLoading;
            private set
            {
                _isLoading = value;
                OnPropertyChanged(nameof(IsLoading));
                OnPropertyChanged(nameof(HasPosts));
                OnPropertyChanged(nameof(ShowLoading));
                OnPropertyChanged(nameof(ShowError));
            }
        }

        public bool HasPosts => _posts.Count > 0;

        public bool ShowLoading => _isLoading && _posts.Count == 0;

        public bool ShowError => _hasLoaded && !_isLoading && _posts.Count == 0;

        public string Status
        {
            get => _status;
            private set { _status = value; OnPropertyChanged(nameof(Status)); }
        }

        public async Task LoadAsync(bool force)
        {
            const string LOG_IDENT = "RobloxNewsViewModel::LoadAsync";
            if (_isLoading)
                return;

            IsLoading = true;
            try
            {
                List<RobloxNews.NewsPost> source = force
                    ? await RobloxNews.RefreshAllAsync(CancellationToken.None).ConfigureAwait(true)
                    : await RobloxNews.GetAllAsync(CancellationToken.None).ConfigureAwait(true);
                if (source.Count > 0)
                    Show(source);
            }
            catch (Exception ex)
            {
                App.Logger.WriteException(LOG_IDENT, ex);
            }
            finally
            {
                _hasLoaded = true;
                IsLoading = false;
            }
        }

        private void Show(List<RobloxNews.NewsPost> source)
        {
            List<RobloxNewsEntry> entries = source.Select(post => new RobloxNewsEntry
            {
                Id = post.Id,
                Title = post.Title,
                Summary = post.Summary,
                Url = post.Url,
                Tag = post.Tag,
                ImageUrl = string.IsNullOrEmpty(post.ImageUrl) ? null : RobloxNews.Image(post.ImageUrl, 420),
                DateLabel = RobloxNews.DateLabel(post.Created),
                StatsLabel = RobloxNewsEntry.BuildStats(post.Views, post.Replies)
            }).ToList();
            Status = string.Format(CultureInfo.CurrentCulture, Strings.Ui_RobloxNews_Count, entries.Count);
            if (_posts.SequenceEqual(entries))
                return;
            _posts.Clear();
            foreach (RobloxNewsEntry entry in entries)
                _posts.Add(entry);
        }

        private static void OpenPost(RobloxNewsEntry? entry)
        {
            if (entry == null || string.IsNullOrWhiteSpace(entry.Url))
                return;
            try
            {
                Utilities.OpenWebLink(entry.Url);
            }
            catch (Exception ex)
            {
                App.Logger.WriteException("RobloxNewsViewModel::OpenPost", ex);
            }
        }

        private static void OpenFeed()
        {
            try
            {
                Utilities.ShellExecute(RobloxNews.FeedPageUrl);
            }
            catch (Exception ex)
            {
                App.Logger.WriteException("RobloxNewsViewModel::OpenFeed", ex);
            }
        }
    }
}
