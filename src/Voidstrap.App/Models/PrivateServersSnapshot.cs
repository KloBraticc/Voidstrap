using Voidstrap.Integrations;

namespace Voidstrap.Models;

internal sealed record PrivateServersSnapshot
{
    public long UserId { get; init; }

    public List<AccountPrivateServer> Servers { get; init; } = [];

    public Dictionary<long, string> Banners { get; init; } = [];

    public Dictionary<long, string> Icons { get; init; } = [];

    public DateTime ImagesAt { get; init; }
}
