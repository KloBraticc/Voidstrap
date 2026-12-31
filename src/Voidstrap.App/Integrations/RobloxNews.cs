using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Voidstrap.Utility;

namespace Voidstrap.Integrations;

internal static class RobloxNews
{
    public const string FeedPageUrl = "https://devforum.roblox.com/c/updates/announcements/36";

    private const string FeedUrl = "https://devforum.roblox.com/c/updates/announcements/36.json";

    private const string TopicUrl = "https://devforum.roblox.com/t/";

    private const string SummaryHeading = "Key Takeaways";

    private static readonly Regex EmojiCode = new(":[a-z][a-z0-9_+-]*:", RegexOptions.CultureInvariant);

    private static readonly Regex TopicTag = new("^topic-\\d+$", RegexOptions.CultureInvariant);

    private static readonly TimeSpan CacheAge = TimeSpan.FromMinutes(30);

    public sealed class NewsPost
    {
        public long Id { get; init; }

        public string Title { get; init; } = string.Empty;

        public string Summary { get; init; } = string.Empty;

        public string Url { get; init; } = string.Empty;

        public string ImageUrl { get; init; } = string.Empty;

        public string Tag { get; init; } = string.Empty;

        public int Views { get; init; }

        public int Replies { get; init; }

        public DateTime Created { get; init; }
    }

    public static string Thumbnail(string? imageUrl, int width)
    {
        if (string.IsNullOrWhiteSpace(imageUrl))
            return string.Empty;
        return "https://wsrv.nl/?url=" + Uri.EscapeDataString(imageUrl) + "&w=" + width.ToString(CultureInfo.InvariantCulture) + "&output=webp&q=80&we";
    }

    public static string Image(string? imageUrl, int width) => DiskImageCache.Resolve(Thumbnail(imageUrl, width), "News");

    public static Task<List<NewsPost>> GetAllAsync(CancellationToken token) => GetAllAsync(CacheAge, token);

    public static Task<List<NewsPost>> RefreshAllAsync(CancellationToken token)
    {
        GitHubCache.ForgetFailures();
        return GetAllAsync(TimeSpan.Zero, token);
    }

    public static async Task<List<NewsPost>> GetLatestSavedAsync(int count, CancellationToken token)
    {
        List<NewsPost> posts = await GetAllAsync(TimeSpan.MaxValue, token).ConfigureAwait(false);
        return PickLatest(posts, count);
    }

    private static async Task<List<NewsPost>> GetAllAsync(TimeSpan maxAge, CancellationToken token)
    {
        FeedResponse? response = await GitHubCache.GetJsonAsync<FeedResponse>(FeedUrl, maxAge, token).ConfigureAwait(false);
        List<FeedTopic> topics = response?.TopicList?.Topics ?? [];
        return topics
            .Where(topic => topic.Id > 0 && !topic.Pinned && !string.IsNullOrWhiteSpace(topic.Title))
            .Select(Build)
            .OrderByDescending(post => post.Created)
            .ToList();
    }

    public static async Task<List<NewsPost>> GetLatestAsync(int count, CancellationToken token)
    {
        List<NewsPost> posts = await GetAllAsync(token).ConfigureAwait(false);
        return PickLatest(posts, count);
    }

    private static List<NewsPost> PickLatest(List<NewsPost> posts, int count)
    {
        List<NewsPost> illustrated = posts.Where(post => post.ImageUrl.Length > 0).ToList();
        return illustrated.Count >= count
            ? illustrated.Take(count).ToList()
            : illustrated.Concat(posts.Where(post => post.ImageUrl.Length == 0)).Take(count).ToList();
    }

    private static NewsPost Build(FeedTopic topic)
    {
        return new NewsPost
        {
            Id = topic.Id,
            Title = CleanTitle(topic.Title),
            Summary = CleanSummary(topic.Excerpt),
            Url = TopicUrl + (string.IsNullOrWhiteSpace(topic.Slug) ? "topic" : topic.Slug) + "/" + topic.Id.ToString(CultureInfo.InvariantCulture),
            ImageUrl = ResolveImage(topic.ImageUrl),
            Tag = ResolveTag(topic.Tags),
            Views = topic.Views,
            Replies = Math.Max(topic.PostsCount - 1, 0),
            Created = topic.CreatedAt ?? DateTime.MinValue
        };
    }

    public static string DateLabel(DateTime created)
    {
        if (created == DateTime.MinValue)
            return string.Empty;
        DateTime local = created.ToLocalTime();
        int days = (DateTime.Now.Date - local.Date).Days;
        return days switch
        {
            <= 0 => Strings.Library_Today,
            1 => Strings.Library_Yesterday,
            < 7 => string.Format(CultureInfo.CurrentCulture, Strings.Stats_Ring_DaysAgo, days),
            _ => local.ToString("D", CultureInfo.CurrentCulture),
        };
    }

    private static string CleanText(string? text) =>
        Regex.Replace(EmojiCode.Replace(WebUtility.HtmlDecode(text ?? string.Empty), " "), "\\s+", " ").Trim();

    private static string CleanTitle(string? title)
    {
        string value = CleanText(title);
        return value.Length <= 90 ? value : value[..89].TrimEnd() + "...";
    }

    private static string CleanSummary(string? excerpt)
    {
        string value = CleanText(excerpt);
        if (value.StartsWith(SummaryHeading, StringComparison.OrdinalIgnoreCase))
            value = value[SummaryHeading.Length..].TrimStart(' ', ':');
        return value.Length <= 150 ? value : value[..149].TrimEnd() + "...";
    }

    private static string ResolveImage(string? image)
    {
        string value = (image ?? string.Empty).Trim();
        if (value.Length == 0)
            return string.Empty;
        if (value.StartsWith("//", StringComparison.Ordinal))
            return "https:" + value;
        return value.StartsWith("http", StringComparison.OrdinalIgnoreCase) ? value : string.Empty;
    }

    private static readonly string[] Acronyms = ["rdc", "ip", "ugc", "api", "sdk", "ai", "ui", "ux", "vr", "ar", "os", "fps", "cdn", "npc", "id"];

    private static string ResolveTag(List<JsonElement>? tags)
    {
        string? tag = tags?.Select(TagName).FirstOrDefault(entry => !string.IsNullOrWhiteSpace(entry) && !entry.Equals("featured", StringComparison.OrdinalIgnoreCase) && !TopicTag.IsMatch(entry));
        if (string.IsNullOrWhiteSpace(tag))
            return string.Empty;
        string[] words = tag.Replace('-', ' ').Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return string.Join(' ', words.Select(word => word.Equals("apis", StringComparison.OrdinalIgnoreCase) ? "APIs" : Acronyms.Contains(word, StringComparer.OrdinalIgnoreCase)
            ? word.ToUpperInvariant()
            : char.ToUpper(word[0], CultureInfo.InvariantCulture) + word[1..]));
    }

    private static string? TagName(JsonElement tag)
    {
        if (tag.ValueKind == JsonValueKind.String)
            return tag.GetString();
        if (tag.ValueKind != JsonValueKind.Object)
            return null;
        foreach (string property in new[] { "name", "slug" })
        {
            if (tag.TryGetProperty(property, out JsonElement value) && value.ValueKind == JsonValueKind.String)
                return value.GetString();
        }
        return null;
    }

    private sealed class FeedResponse
    {
        [JsonPropertyName("topic_list")]
        public FeedTopicList? TopicList { get; set; }
    }

    private sealed class FeedTopicList
    {
        [JsonPropertyName("topics")]
        public List<FeedTopic> Topics { get; set; } = [];
    }

    private sealed class FeedTopic
    {
        [JsonPropertyName("id")]
        public long Id { get; set; }

        [JsonPropertyName("title")]
        public string? Title { get; set; }

        [JsonPropertyName("slug")]
        public string? Slug { get; set; }

        [JsonPropertyName("excerpt")]
        public string? Excerpt { get; set; }

        [JsonPropertyName("image_url")]
        public string? ImageUrl { get; set; }

        [JsonPropertyName("pinned")]
        public bool Pinned { get; set; }

        [JsonPropertyName("views")]
        public int Views { get; set; }

        [JsonPropertyName("posts_count")]
        public int PostsCount { get; set; }

        [JsonPropertyName("tags")]
        public List<JsonElement>? Tags { get; set; }

        [JsonPropertyName("created_at")]
        public DateTime? CreatedAt { get; set; }
    }
}
