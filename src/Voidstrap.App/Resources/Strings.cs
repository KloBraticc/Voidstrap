using System.Resources;

namespace Voidstrap.Resources;

public partial class Strings
{
    internal Strings() { }

    public static ResourceManager ResourceManager { get; internal set; } =
        new CompressedResourceManager("Voidstrap.Resources.Strings", typeof(Strings).Assembly);

    public static CultureInfo? Culture { get; set; }
}
