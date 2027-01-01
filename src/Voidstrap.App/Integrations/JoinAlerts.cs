using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Voidstrap.UI.Elements.Overlay;
using Voidstrap.UI.ViewModels.Pages;

namespace Voidstrap.Integrations;

internal static class JoinAlerts
{
    private static readonly TimeSpan FirstCheckDelay = TimeSpan.FromSeconds(4);

    private static readonly TimeSpan CheckInterval = TimeSpan.FromSeconds(30);

    private static readonly TimeSpan SharedInterval = TimeSpan.FromSeconds(25);

    private static readonly TimeSpan LongestRetry = TimeSpan.FromMinutes(5);

    private static readonly TimeSpan SaveInterval = TimeSpan.FromMinutes(1);

    private static readonly TimeSpan RejoinGrace = TimeSpan.FromMinutes(3);

    private static int _watching;

    private static string FilePath => Path.Combine(Paths.Data, "JoinAlerts.json");

    public static bool Active => App.Settings.Prop.VoidNotify && Read().Users.Count > 0;

    public static bool IsOn(long userId) => Read().Users.Exists(user => user.UserId == userId);

    public static HashSet<long> WatchedIds() => Read().Users.Select(static user => user.UserId).ToHashSet();

    public static bool Set(long userId, string name, bool on, FriendPresenceInfo? current)
    {
        const string LOG_IDENT = "JoinAlerts::Set";
        Update(list =>
        {
            int removed = list.Users.RemoveAll(user => user.UserId == userId);
            if (!on)
                return removed > 0;
            JoinAlert alert = new() { UserId = userId, Name = name };
            if (current != null)
                Observe(alert, current, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), out _);
            list.Users.Add(alert);
            return true;
        });
        bool saved = IsOn(userId);
        App.Logger.WriteLine(LOG_IDENT, saved ? "Join alerts are on for one more user" : "Join alerts are off for a user");
        return saved;
    }

    public static async Task WatchAsync(CancellationToken token)
    {
        if (Interlocked.Exchange(ref _watching, 1) != 0)
            return;
        try
        {
            TimeSpan wait = FirstCheckDelay;
            while (true)
            {
                await Task.Delay(wait, token).ConfigureAwait(false);
                if (await CheckAsync(token).ConfigureAwait(false))
                    wait = CheckInterval;
                else
                    wait = wait < CheckInterval ? CheckInterval : wait * 2 < LongestRetry ? wait * 2 : LongestRetry;
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally
        {
            Interlocked.Exchange(ref _watching, 0);
        }
    }

    public static async Task<string?> JoinAsync(long userId, string name, CancellationToken token)
    {
        const string LOG_IDENT = "JoinAlerts::JoinAsync";
        if (await Task.Run(RobloxCookie.Get, token) is not { Length: > 0 })
            return Strings.Accounts_SignIn_Title;
        FriendPresenceInfo? presence = null;
        try
        {
            presence = (await Task.Run(() => RobloxFriends.GetPresenceAsync([userId], token, null, false), token)).GetValueOrDefault(userId);
        }
        catch (Exception ex) when (!token.IsCancellationRequested)
        {
            App.Logger.WriteWarning(LOG_IDENT, "Roblox did not say where the user is: " + ex.Message);
        }
        if (presence == null)
            return Strings.Ui_Friends_Failed;
        if (presence.Kind != FriendPresenceKind.InGame || presence.PlaceId <= 0)
            return string.Format(Locale.CurrentCulture, Strings.Ui_JoinAlerts_NotJoinable, name);
        HomePageViewModel.LaunchPlace(presence.PlaceId, presence.GameId);
        return null;
    }

    private static async Task<bool> CheckAsync(CancellationToken token)
    {
        const string LOG_IDENT = "JoinAlerts::CheckAsync";
        try
        {
            if (!Active || RobloxCookie.Get() is not { Length: > 0 } cookie || !ClaimCheck())
                return true;
            List<long> watched = Read().Users.ConvertAll(static user => user.UserId);
            Dictionary<long, FriendPresenceInfo> found = await RobloxFriends.GetPresenceAsync(watched, token, cookie, false).ConfigureAwait(false);
            if (found.Count == 0 && watched.Count > 0)
            {
                App.Logger.WriteWarning(LOG_IDENT, "Roblox did not say what the watched users are doing");
                return false;
            }
            List<JoinAlert> joined = [];
            Update(list =>
            {
                bool changed = false;
                long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                foreach (JoinAlert alert in list.Users)
                {
                    if (!found.TryGetValue(alert.UserId, out FriendPresenceInfo? presence))
                        continue;
                    if (Observe(alert, presence, now, out bool updated))
                        joined.Add(alert);
                    changed |= updated;
                }
                return changed;
            });
            if (joined.Count > 0)
                await NotifyAsync(joined, found, token).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex) when (!token.IsCancellationRequested)
        {
            App.Logger.WriteWarning(LOG_IDENT, "The watched users could not be checked: " + ex.Message);
            return false;
        }
    }

    private static bool ClaimCheck()
    {
        bool claimed = false;
        Update(list =>
        {
            long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            long age = now - list.CheckedAt;
            if (age >= 0 && age < SharedInterval.TotalMilliseconds)
                return false;
            list.CheckedAt = now;
            claimed = true;
            return true;
        });
        return claimed;
    }

    private static bool Observe(JoinAlert alert, FriendPresenceInfo presence, long now, out bool changed)
    {
        bool first = !alert.Seen;
        alert.Seen = true;
        changed = first;
        if (presence.Kind != FriendPresenceKind.InGame)
            return false;
        bool recent = now - alert.InGameAt < RejoinGrace.TotalMilliseconds;
        bool sameGame = presence.UniverseId == 0 || presence.UniverseId == alert.UniverseId;
        bool sameServer = presence.GameId.Length > 0 && string.Equals(presence.GameId, alert.GameId, StringComparison.OrdinalIgnoreCase);
        bool entered = !sameServer && !(recent && sameGame);
        if (entered || (presence.UniverseId > 0 && presence.UniverseId != alert.UniverseId))
        {
            alert.UniverseId = presence.UniverseId;
            changed = true;
        }
        if (entered || (presence.GameId.Length > 0 && !sameServer))
        {
            alert.GameId = presence.GameId;
            changed = true;
        }
        if (changed || now - alert.InGameAt >= SaveInterval.TotalMilliseconds || alert.InGameAt > now)
        {
            alert.InGameAt = now;
            changed = true;
        }
        return entered && !first;
    }

    private static async Task NotifyAsync(List<JoinAlert> joined, Dictionary<long, FriendPresenceInfo> found, CancellationToken token)
    {
        const string LOG_IDENT = "JoinAlerts::NotifyAsync";
        List<ServerFriend> profiles = await RobloxPresence.GetProfilesAsync(joined.ConvertAll(static alert => alert.UserId), token).ConfigureAwait(false);
        foreach (JoinAlert alert in joined)
        {
            FriendPresenceInfo presence = found[alert.UserId];
            ServerFriend? profile = profiles.Find(friend => friend.UserId == alert.UserId);
            SessionNote note = new()
            {
                Title = profile is { DisplayName.Length: > 0 } ? profile.DisplayName : alert.Name,
                Text = presence.LastLocation.Length > 0 && presence.PlaceId > 0
                    ? string.Format(Locale.CurrentCulture, Strings.Ui_JoinAlerts_Joined, presence.LastLocation)
                    : Strings.Ui_JoinAlerts_JoinedHidden,
                ImageUrl = profile?.HeadshotUrl,
                Kind = NotificationKind.Friends,
            };
            AppNotifications.RecordJoin(alert.UserId, note.Title, note.Text, note.ImageUrl ?? string.Empty, presence.PlaceId);
            await ShowOnScreenAsync(note).ConfigureAwait(false);
        }
        App.Logger.WriteLine(LOG_IDENT, joined.Count.ToString(CultureInfo.InvariantCulture) + " watched user(s) joined an experience");
    }

    private static async Task ShowOnScreenAsync(SessionNote note)
    {
        const string LOG_IDENT = "JoinAlerts::ShowOnScreenAsync";
        if (!App.Settings.Prop.NotificationWindowShow)
            return;
        if (!Voidstrap.Utility.Platform.IsWindows)
        {
            Frontend.ShowBalloonTip(note.Title, note.Text);
            return;
        }
        if (Application.Current?.Dispatcher is not { HasShutdownStarted: false } dispatcher)
            return;
        BitmapSource? image = await NotificationWindow.LoadPictureAsync(note.ImageUrl).ConfigureAwait(false);
        try
        {
            await dispatcher.InvokeAsync(
                () => NotificationWindow.Shared.ShowNotification(note.Title, note.Text, image, 6.0, null, string.Empty, default, note.Kind),
                DispatcherPriority.Background
            );
        }
        catch (Exception ex) when (ex is InvalidOperationException or TaskCanceledException)
        {
            App.Logger.WriteWarning(LOG_IDENT, "The notification could not be shown on the screen: " + ex.Message);
        }
    }

    private static JoinAlertList Read() => TryRead(out JoinAlertList list) ? list : new JoinAlertList();

    private static bool TryRead(out JoinAlertList list)
    {
        const string LOG_IDENT = "JoinAlerts::TryRead";
        list = new JoinAlertList();
        if (!File.Exists(FilePath))
            return true;
        if (!JsonFile.TryLoad(FilePath, JsonOptions.Tolerant, out JoinAlertList? saved, out _, out Exception? failure) || saved == null)
        {
            App.Logger.WriteWarning(LOG_IDENT, "The list of watched users could not be read: " + failure?.Message);
            return !File.Exists(FilePath);
        }
        saved.Users = (saved.Users ?? []).Where(static user => user is { UserId: > 0 }).DistinctBy(static user => user.UserId).ToList();
        list = saved;
        return true;
    }

    private static void Update(Func<JoinAlertList, bool> change)
    {
        const string LOG_IDENT = "JoinAlerts::Update";
        try
        {
            using InterProcessLock gate = new("JoinAlerts", TimeSpan.FromSeconds(3));
            if (!gate.IsAcquired)
            {
                App.Logger.WriteLine(LOG_IDENT, "The list of watched users is busy");
                return;
            }
            if (!TryRead(out JoinAlertList list) || !change(list))
                return;
            Directory.CreateDirectory(Paths.Data);
            JsonFile.SerializeAtomic(FilePath, list, createBackup: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            App.Logger.WriteWarning(LOG_IDENT, "The list of watched users could not be saved: " + ex.Message);
        }
    }
}
