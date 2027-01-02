using System.Collections.Concurrent;

namespace Voidstrap.Integrations;

internal static class AvatarFigures
{
    private const int MaxFigures = 3;

    private const int TextureDetail = 512;

    private static readonly TimeSpan LookAgainAfter = TimeSpan.FromMinutes(10);

    private static readonly Dictionary<ChatMood, (long Modern, long Classic)> EmoteIds = new()
    {
        [ChatMood.Wave] = (507770239, 128777973),
        [ChatMood.Laugh] = (507770818, 129423131),
        [ChatMood.Love] = (507770677, 129423030),
        [ChatMood.Cheer] = (507770677, 129423030),
        [ChatMood.Dance] = (507776043, 182435998),
        [ChatMood.Point] = (507770453, 128853357),
    };

    private static readonly ConcurrentDictionary<long, Task<AvatarAnimationHandle?>> Emotes = new();

    private static readonly SemaphoreSlim Building = new(1, 1);

    private static readonly Lock Gate = new();

    private static readonly LinkedList<(long UserId, string Look, DateTime SeenUtc, AvatarFigure Figure)> Figures = new();

    public static bool IsSupported => NativeImaging.IsAvailable && !LowEndPc.Memory;

    public static AvatarFigure? Find(long userId) => Touch(userId)?.Figure;

    public static async Task<AvatarFigure?> LoadAsync(long userId, CancellationToken token)
    {
        if (!IsSupported)
            return null;
        await Building.WaitAsync(token).ConfigureAwait(false);
        try
        {
            (long UserId, string Look, DateTime SeenUtc, AvatarFigure Figure)? known = Touch(userId);
            if (known is { } recent && DateTime.UtcNow - recent.SeenUtc < LookAgainAfter)
                return recent.Figure;
            AvatarState? state = await RobloxAvatar.GetForUserAsync(userId, token).ConfigureAwait(false);
            if (state == null)
                return known?.Figure;
            string look = RobloxAvatar.Signature(state);
            AvatarFigure? figure = known is { } same && same.Look == look ? same.Figure : await BuildAsync(state, token).ConfigureAwait(false);
            if (figure != null)
                Keep(userId, look, figure);
            return figure;
        }
        finally
        {
            Building.Release();
        }
    }

    private static async Task<AvatarFigure?> BuildAsync(AvatarState state, CancellationToken token)
    {
        string? cookie = await Task.Run(RobloxCookie.Get, token).ConfigureAwait(false);
        AvatarScene? scene = await RobloxAvatar.BuildLiveSceneAsync(state, cookie, token, requireEveryItem: true, detail: TextureDetail).ConfigureAwait(false);
        NativeAvatar.Forget();
        return scene == null ? null : new AvatarFigure(scene, state.AvatarType == "R6");
    }

    public static void Release()
    {
        lock (Gate)
            Figures.Clear();
    }

    private static (long UserId, string Look, DateTime SeenUtc, AvatarFigure Figure)? Touch(long userId)
    {
        lock (Gate)
        {
            for (LinkedListNode<(long UserId, string Look, DateTime SeenUtc, AvatarFigure Figure)>? node = Figures.First; node != null; node = node.Next)
            {
                if (node.Value.UserId != userId)
                    continue;
                Figures.Remove(node);
                Figures.AddFirst(node);
                return node.Value;
            }
        }
        return null;
    }

    private static void Keep(long userId, string look, AvatarFigure figure)
    {
        lock (Gate)
        {
            if (Touch(userId) != null)
                Figures.RemoveFirst();
            Figures.AddFirst((userId, look, DateTime.UtcNow, figure));
            if (Figures.Count > MaxFigures)
                Figures.RemoveLast();
        }
    }

    public static async Task<AvatarAnimationHandle?> LoadEmoteAsync(ChatMood mood, bool isClassic)
    {
        if (!EmoteIds.TryGetValue(mood, out (long Modern, long Classic) ids))
            return null;
        long id = isClassic ? ids.Classic : ids.Modern;
        AvatarAnimationHandle? emote = await Emotes.GetOrAdd(id, static wanted => Task.Run(() => ReadEmoteAsync(wanted))).ConfigureAwait(false);
        if (emote == null)
            Emotes.TryRemove(id, out _);
        return emote;
    }

    private static async Task<AvatarAnimationHandle?> ReadEmoteAsync(long id)
    {
        const string LOG_IDENT = "AvatarFigures::ReadEmoteAsync";
        try
        {
            if (await RobloxAvatar.DownloadAssetAsync(id, null, CancellationToken.None).ConfigureAwait(false) is not { Length: > 0 } bytes)
                return null;
            AvatarAnimationHandle emote = NativeAvatar.ReadAnimation(bytes);
            return emote.IsInvalid ? null : emote;
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning(LOG_IDENT, "An emote could not be loaded: " + ex.Message);
            return null;
        }
    }
}
