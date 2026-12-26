using Voidstrap.UI.ViewModels.Settings;

namespace Voidstrap.Models;

internal sealed record ProfilePageResult(List<ProfileTile> Tiles, string? Cursor);
