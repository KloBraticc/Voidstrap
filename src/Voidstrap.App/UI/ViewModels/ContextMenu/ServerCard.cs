using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Windows.Media;
using Voidstrap.Integrations;
using Voidstrap.Resources;

namespace Voidstrap.UI.ViewModels.ContextMenu;

public sealed class ServerRow
{
    public IReadOnlyList<ServerCard> Cards { get; }
    public int Columns { get; }

    public ServerRow(IReadOnlyList<ServerCard> cards, int columns)
    {
        Cards = cards;
        Columns = columns;
    }
}

public sealed class ServerCardLine
{
    public string Glyph { get; }
    public string Text { get; }

    public ServerCardLine(string glyph, string text)
    {
        Glyph = glyph;
        Text = text;
    }
}

public sealed class AvatarSlot : INotifyPropertyChanged
{
    private ImageSource? _image;
    private string? _url;

    public string Text { get; init; } = string.Empty;

    public bool IsMore => Text.Length > 0;

    public ImageSource? Image
    {
        get => _image;
        set
        {
            if (ReferenceEquals(_image, value))
                return;
            _image = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Image)));
        }
    }

    public string? Url
    {
        get => _url;
        set
        {
            if (string.Equals(_url, value, StringComparison.Ordinal))
                return;
            _url = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Url)));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}

public sealed class ServerCard : INotifyPropertyChanged
{
    private const int MaxFaces = 5;

    public long PlaceId { get; init; }
    public string JobId { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public IReadOnlyList<ServerCardLine> Lines { get; private set; } = Array.Empty<ServerCardLine>();
    public IReadOnlyList<AvatarSlot> Avatars { get; init; } = Array.Empty<AvatarSlot>();
    public string[] Tokens { get; init; } = [];
    public double Fill { get; init; }
    public bool CanJoin { get; init; } = true;
    public string JoinText { get; init; } = Strings.ContextMenu_ServerBrowser_Join;
    public string Region { get; private set; } = string.Empty;
    public int Playing { get; init; }
    public int Ping { get; private set; } = int.MaxValue;
    public bool IsFull { get; init; }
    public bool IsBlocked { get; private set; }
    public string AccessCode { get; init; } = string.Empty;
    public long VipServerId { get; init; }
    public bool CanManage { get; init; }
    public System.Windows.Visibility ManageVisibility => CanManage ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;
    public MatchmakerCandidate? Server { get; private set; }
    public bool IsLocated => Server?.Datacenter != null;
    public bool AvatarsRequested { get; set; }
    public int AvatarAttempts { get; set; }

    public event PropertyChangedEventHandler? PropertyChanged;

    public void Locate(MatchmakerCandidate server, bool blocked)
    {
        Server = server;
        Region = DescribeRegion(server.Datacenter);
        Ping = server.EstimatedPingMs;
        IsBlocked = blocked;
        ShowLines(BuildLines(server, blocked, false));
    }

    public void StopLocating()
    {
        if (Server != null && !IsLocated)
            ShowLines(BuildLines(Server, IsBlocked, false));
    }

    private void ShowLines(IReadOnlyList<ServerCardLine> lines)
    {
        Lines = lines;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Lines)));
    }

    private static List<ServerCardLine> BuildLines(MatchmakerCandidate server, bool blocked, bool locating)
    {
        List<ServerCardLine> lines = new();
        if (server.Fps > 0)
            lines.Add(
                new ServerCardLine(
                    "",
                    string.Format(Strings.ContextMenu_ServerBrowser_ServerPerformance, Math.Round(Math.Clamp(server.Fps / 60, 0, 1) * 100))
                )
            );
        if (VoidstrapMatchmaker.KnownServerStart(server.JobId) is DateTimeOffset started)
            lines.Add(new ServerCardLine("", "~" + Compact(DateTimeOffset.UtcNow - started)));
        lines.Add(new ServerCardLine("", DescribeLocation(server, locating)));
        if (blocked)
            lines.Add(new ServerCardLine("", Strings.ContextMenu_ServerBrowser_RegionBlocked));
        return lines;
    }

    private static string DescribeLocation(MatchmakerCandidate server, bool locating)
    {
        if (server.Datacenter == null)
            return locating ? Strings.Ui_Misc2_Loading : Strings.ContextMenu_ServerBrowser_UnknownLocation;
        string region = DescribeRegion(server.Datacenter);
        return (region.Length > 0 ? region : Strings.ContextMenu_ServerBrowser_UnknownLocation)
            + "  ·  ~"
            + server.EstimatedPingMs.ToString(CultureInfo.CurrentCulture)
            + " ms";
    }

    public static ServerCard ForPublic(MatchmakerCandidate server, bool current, bool blocked, bool locating = false)
    {
        return new ServerCard
        {
            JobId = server.JobId,
            Server = server,
            Title =
                server.MaxPlayers > 0
                    ? string.Format(Strings.ContextMenu_ServerBrowser_Capacity, server.Playing, server.MaxPlayers)
                    : string.Format(Strings.ContextMenu_ServerBrowser_CapacityUnknown, server.Playing),
            Lines = BuildLines(server, blocked, locating),
            Avatars = Faces(server.Playing, server.PlayerTokens.Length),
            Tokens = server.PlayerTokens,
            Fill = server.MaxPlayers > 0 ? Math.Clamp((double)server.Playing / server.MaxPlayers, 0, 1) : 0,
            CanJoin = !current,
            JoinText = current ? Strings.ContextMenu_ServerBrowser_YouAreHere : Strings.ContextMenu_ServerBrowser_Join,
            Region = DescribeRegion(server.Datacenter),
            Playing = server.Playing,
            Ping = server.Datacenter == null ? int.MaxValue : server.EstimatedPingMs,
            IsFull = server.MaxPlayers > 0 && server.Playing >= server.MaxPlayers,
            IsBlocked = blocked,
        };
    }

    public static ServerCard ForPrivate(RobloxPrivateServer server, long currentUserId = 0)
    {
        List<ServerCardLine> lines = new();
        if (server.OwnerName.Length > 0)
            lines.Add(new ServerCardLine("", string.Format(Strings.ContextMenu_ServerBrowser_OwnedBy, server.OwnerName)));
        lines.Add(
            new ServerCardLine(
                "",
                server.MaxPlayers > 0
                    ? string.Format(Strings.ContextMenu_ServerBrowser_Capacity, server.Playing, server.MaxPlayers)
                    : string.Format(Strings.ContextMenu_ServerBrowser_CapacityUnknown, server.Playing)
            )
        );
        return new ServerCard
        {
            JobId = server.JobId,
            Title = server.Name.Length > 0 ? server.Name : Strings.ContextMenu_ServerBrowser_PrivateServer,
            Lines = lines,
            Avatars = Faces(server.Playing, server.PlayerTokens.Length),
            Tokens = server.PlayerTokens,
            Fill = server.MaxPlayers > 0 ? Math.Clamp((double)server.Playing / server.MaxPlayers, 0, 1) : 0,
            AccessCode = server.AccessCode,
            Playing = server.Playing,
            VipServerId = server.VipServerId,
            CanManage = currentUserId > 0 && server.OwnerId == currentUserId && server.VipServerId > 0,
        };
    }

    public static ServerCard ForRecent(ActivityData entry)
    {
        List<ServerCardLine> lines = new()
        {
            new ServerCardLine(
                "",
                Voidstrap.Resources.Strings.Accounts_Joined
                    + " "
                    + entry.TimeJoined.ToString("t", CultureInfo.CurrentCulture)
                    + (entry.TimeLeft is DateTime left ? " \u2192 " + left.ToString("t", CultureInfo.CurrentCulture) : string.Empty)
            ),
            new ServerCardLine("", entry.JobId.Length > 13 ? entry.JobId[..13] + "…" : entry.JobId),
        };
        return new ServerCard
        {
            PlaceId = entry.PlaceId,
            JobId = entry.JobId,
            Title = string.IsNullOrWhiteSpace(entry.GameName) ? Voidstrap.Resources.Strings.Ui_SessionNotify_Server : entry.GameName,
            Lines = lines,
            JoinText = Voidstrap.Resources.Strings.ContextMenu_GameHistory_Rejoin,
        };
    }

    internal static IReadOnlyList<AvatarSlot> Faces(int playing, int tokens, int maxFaces = MaxFaces)
    {
        int people = Math.Max(playing, tokens);
        List<AvatarSlot> slots = new();
        if (people <= maxFaces + 1)
        {
            for (int i = 0; i < people; i++)
                slots.Add(new AvatarSlot());
            return slots;
        }
        for (int i = 0; i < maxFaces; i++)
            slots.Add(new AvatarSlot());
        slots.Add(new AvatarSlot { Text = "+" + (people - maxFaces).ToString(CultureInfo.CurrentCulture) });
        return slots;
    }

    private static string DescribeRegion(RobloxDatacenter? dc)
    {
        if (dc == null)
            return string.Empty;
        string country = string.IsNullOrEmpty(dc.Country) ? string.Empty : VoidstrapMatchmaker.CountryToDisplayName(dc.Country);
        return string.Join(", ", new[] { dc.City, country }.Where(part => !string.IsNullOrWhiteSpace(part)));
    }

    private static string Compact(TimeSpan span)
    {
        if (span < TimeSpan.Zero)
            span = TimeSpan.Zero;
        if (span.TotalHours >= 1)
            return $"{(int)span.TotalHours}h {span.Minutes}m {span.Seconds}s";
        return span.TotalMinutes >= 1 ? $"{span.Minutes}m {span.Seconds}s" : $"{span.Seconds}s";
    }
}
