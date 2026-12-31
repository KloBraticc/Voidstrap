using System.Resources;

namespace Voidstrap.Resources;

public partial class Strings
{
    private static ResourceManager? _resourceManager;

    internal Strings() { }

    public static ResourceManager ResourceManager =>
        _resourceManager ??= new CompressedResourceManager("Voidstrap.Resources.Strings", typeof(Strings).Assembly);

    public static CultureInfo? Culture { get; set; }
}
