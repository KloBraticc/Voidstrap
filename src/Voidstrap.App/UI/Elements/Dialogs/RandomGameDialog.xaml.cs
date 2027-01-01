using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Voidstrap.Integrations;
using Voidstrap.UI.Elements.Base;
using Voidstrap.UI.Elements.Settings;
using Voidstrap.UI.ViewModels.Pages;

namespace Voidstrap.UI.Elements.Dialogs;

public partial class RandomGameDialog : WpfUiWindow
{
    private const double TileHeight = 170;

    private const int LoopTileCount = 6;

    private const int FillerTileCount = 18;

    private const int LoopDurationMs = 450;

    private const int MinSpinMs = 900;

    private const int LandDurationMs = 2200;

    private readonly IReadOnlyList<DiscoverGameEntry> _pageGames;

    private readonly ObservableCollection<DiscoverGameEntry> _reel = new();

    private readonly CancellationTokenSource _lifetime = new();

    private CancellationTokenSource? _rollCts;

    private int _rollToken;

    private int _landingRoll;

    private DoubleAnimation? _landingAnimation;

    private bool _rolling;

    private DiscoverGameEntry? _result;

    internal RandomGameDialog(IReadOnlyList<DiscoverGameEntry> pageGames)
    {
        _pageGames = pageGames;
        InitializeComponent();
        Reel.ItemsSource = _reel;
        Loaded += OnDialogLoaded;
        Closed += OnDialogClosed;
    }

    private void OnDialogLoaded(object sender, RoutedEventArgs e)
    {
        Loaded -= OnDialogLoaded;
        _ = RollAsync();
    }

    private void OnDialogClosed(object? sender, EventArgs e)
    {
        Loaded -= OnDialogLoaded;
        Closed -= OnDialogClosed;
        _rollCts?.Cancel();
        _rollCts?.Dispose();
        _rollCts = null;
        _lifetime.Cancel();
        _lifetime.Dispose();
        StopReelAnimation();
    }

    private void RollAgain_Click(object sender, RoutedEventArgs e)
    {
        if (_rolling)
            return;
        _ = RollAsync();
    }

    private void Play_Click(object sender, RoutedEventArgs e)
    {
        if (_result is not DiscoverGameEntry game)
            return;
        Close();
        HomePageViewModel.LaunchPlace(game.PlaceId);
    }

    private void View_Click(object sender, RoutedEventArgs e)
    {
        if (_result is not DiscoverGameEntry game)
            return;
        MainWindow? window = Owner as MainWindow ?? Application.Current?.Windows.OfType<MainWindow>().FirstOrDefault();
        if (window == null)
            return;
        Close();
        window.ShowGameDetail(game.PlaceId, game.UniverseId, game.Name);
    }

    private void StopReelAnimation()
    {
        if (_landingAnimation != null)
        {
            _landingAnimation.Completed -= Landing_Completed;
            _landingAnimation = null;
        }
        ReelTransform.BeginAnimation(TranslateTransform.YProperty, null);
    }

    private async Task RollAsync()
    {
        const string LOG_IDENT = "RandomGameDialog::RollAsync";

        _rollCts?.Cancel();
        _rollCts?.Dispose();
        CancellationTokenSource request = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _rollCts = request;
        CancellationToken token = request.Token;
        int roll = ++_rollToken;

        _rolling = true;
        _result = null;
        PlayButton.IsEnabled = false;
        ViewButton.IsEnabled = false;
        RollAgainButton.IsEnabled = false;
        ResultPanel.Visibility = Visibility.Hidden;
        MessagePanel.Visibility = Visibility.Collapsed;
        Reel.Visibility = Visibility.Visible;
        StatusPanel.Visibility = Visibility.Visible;
        StatusText.Text = Strings.Library_Roll_Rolling;

        List<DiscoverGameEntry> fillers = BuildFillers(FillerTileCount + 1);
        DiscoverGameEntry trailing = fillers[FillerTileCount];
        _reel.Clear();
        for (int index = 0; index < FillerTileCount; index++)
            _reel.Add(fillers[index]);
        _ = FillThumbnailsAsync(fillers, token);
        StopReelAnimation();
        ReelTransform.Y = 0;

        bool animate = SystemParameters.ClientAreaAnimation;
        if (animate)
        {
            DoubleAnimation spin = new(0, -TileHeight * LoopTileCount, TimeSpan.FromMilliseconds(LoopDurationMs))
            {
                RepeatBehavior = RepeatBehavior.Forever,
            };
            ReelTransform.BeginAnimation(TranslateTransform.YProperty, spin);
        }

        RandomGameRollResult outcome;
        DiscoverGameEntry? game = null;
        try
        {
            Task<RandomGameRollResult> requestTask = RobloxRandomGame.RollAsync(token);
            await Task.WhenAll(requestTask, Task.Delay(MinSpinMs, token)).ConfigureAwait(true);
            outcome = await requestTask.ConfigureAwait(true);
            if (outcome.Status == RandomGameRollStatus.Ok)
            {
                game = await RobloxGameSearch.FindByPlaceAsync(outcome.PlaceId, token).ConfigureAwait(true) is { } found
                    ? DiscoverGameEntry.From(found)
                    : new DiscoverGameEntry
                    {
                        UniverseId = outcome.UniverseId,
                        PlaceId = outcome.PlaceId,
                        Name = "Place " + outcome.PlaceId.ToString(CultureInfo.InvariantCulture),
                    };
                await FillThumbnailsAsync(new List<DiscoverGameEntry> { game }, token).ConfigureAwait(true);
                if (string.IsNullOrEmpty(game.ThumbnailUrl))
                    await HomePageViewModel.FillGameIconsAsync(new List<DiscoverGameEntry> { game }, token).ConfigureAwait(true);
            }
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning(LOG_IDENT, "The random game roll failed: " + ex.Message);
            outcome = new RandomGameRollResult(RandomGameRollStatus.Failed, 0, 0, null);
        }

        if (token.IsCancellationRequested || roll != _rollToken)
            return;

        if (outcome.Status != RandomGameRollStatus.Ok || game == null)
        {
            ShowMessage(MessageFor(outcome.Status));
            RollAgainButton.IsEnabled = true;
            _rolling = false;
            return;
        }

        _result = game;
        _reel.Add(game);
        _reel.Add(trailing);
        double targetOffset = -TileHeight * FillerTileCount;
        double startOffset = ReelTransform.Y;
        StopReelAnimation();
        if (!animate)
        {
            ReelTransform.Y = targetOffset;
            FinishRoll(game, roll);
            return;
        }
        _landingRoll = roll;
        _landingAnimation = new DoubleAnimation(startOffset, targetOffset, TimeSpan.FromMilliseconds(LandDurationMs))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            FillBehavior = FillBehavior.HoldEnd,
        };
        _landingAnimation.Completed += Landing_Completed;
        ReelTransform.BeginAnimation(TranslateTransform.YProperty, _landingAnimation);
    }

    private static async Task FillThumbnailsAsync(List<DiscoverGameEntry> games, CancellationToken token)
    {
        const string LOG_IDENT = "RandomGameDialog::FillThumbnailsAsync";

        try
        {
            await HomePageViewModel.FillDiscoverThumbnailsAsync(games.FindAll(static game => game.UniverseId > 0), token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            App.Logger.WriteWarning(LOG_IDENT, "Could not load the game pictures: " + ex.Message);
        }
    }

    private void Landing_Completed(object? sender, EventArgs e)
    {
        if (_landingAnimation != null)
        {
            _landingAnimation.Completed -= Landing_Completed;
            _landingAnimation = null;
        }
        if (_landingRoll != _rollToken || _result is not DiscoverGameEntry game)
            return;
        FinishRoll(game, _landingRoll);
    }

    private void FinishRoll(DiscoverGameEntry game, int roll)
    {
        if (roll != _rollToken)
            return;
        _rolling = false;
        StatusText.Text = Strings.Library_Roll_Result;
        ResultName.Text = game.Name;
        ResultPlayers.Text = game.PlayerCount;
        ResultLikes.Text = game.LikePercent;
        Visibility likeVisibility = string.IsNullOrEmpty(game.LikePercent) ? Visibility.Collapsed : Visibility.Visible;
        ResultLikeDot.Visibility = likeVisibility;
        ResultLikes.Visibility = likeVisibility;
        ResultPanel.Visibility = Visibility.Visible;
        PlayButton.IsEnabled = game.PlaceId > 0;
        ViewButton.IsEnabled = game.PlaceId > 0;
        RollAgainButton.IsEnabled = true;
    }

    private void ShowMessage(string message)
    {
        StopReelAnimation();
        _reel.Clear();
        Reel.Visibility = Visibility.Collapsed;
        StatusPanel.Visibility = Visibility.Hidden;
        MessageText.Text = message;
        MessagePanel.Visibility = Visibility.Visible;
    }

    private static string MessageFor(RandomGameRollStatus status) => status switch
    {
        RandomGameRollStatus.NotSignedIn => Strings.Library_Roll_NotSignedIn,
        RandomGameRollStatus.RateLimited => Strings.Library_Roll_RateLimited,
        RandomGameRollStatus.NoResult => Strings.Library_Roll_NoResult,
        _ => Strings.Library_Roll_Failed,
    };

    private List<DiscoverGameEntry> BuildFillers(int count)
    {
        List<DiscoverGameEntry> games = _pageGames
            .Where(static game => !string.IsNullOrEmpty(game.ThumbnailUrl))
            .GroupBy(static game => game.UniverseId)
            .Select(static group => group.First())
            .ToList();
        if (games.Count == 0)
        {
            List<DiscoverGameEntry> placeholders = new(count);
            for (int index = 0; index < count; index++)
                placeholders.Add(new DiscoverGameEntry());
            return placeholders;
        }
        Shuffle(games);
        List<DiscoverGameEntry> fillers = new(count);
        for (int index = 0; index < count; index++)
        {
            int source = index < LoopTileCount * 2 ? index % LoopTileCount : index;
            DiscoverGameEntry entry = games[source % games.Count];
            fillers.Add(new DiscoverGameEntry
            {
                UniverseId = entry.UniverseId,
                PlaceId = entry.PlaceId,
                Name = entry.Name,
                ThumbnailUrl = entry.ThumbnailUrl,
            });
        }
        return fillers;
    }

    private static void Shuffle(List<DiscoverGameEntry> items)
    {
        for (int index = items.Count - 1; index > 0; index--)
        {
            int swap = Random.Shared.Next(index + 1);
            (items[index], items[swap]) = (items[swap], items[index]);
        }
    }
}
