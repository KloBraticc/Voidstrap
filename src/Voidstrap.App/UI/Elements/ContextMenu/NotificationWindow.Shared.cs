using System.Windows;
using System.Windows.Media.Imaging;

namespace Voidstrap.UI.Elements.Overlay;

public partial class NotificationWindow
{
    private const string ResourceKey = "NotificationWindow";

    private const int PictureSize = 96;

    private const int MaxPictureBytes = 4 * 1024 * 1024;

    private static readonly HttpClient PictureClient = new() { Timeout = TimeSpan.FromSeconds(8), MaxResponseContentBufferSize = MaxPictureBytes };

    internal static NotificationWindow Shared
    {
        get
        {
            if (Application.Current.Resources[ResourceKey] is not NotificationWindow window || !window.IsUsable)
            {
                window = new NotificationWindow();
                Application.Current.Resources[ResourceKey] = window;
            }
            return window;
        }
    }

    internal static async Task<BitmapSource?> LoadPictureAsync(string? url)
    {
        const string LOG_IDENT = "NotificationWindow::LoadPictureAsync";
        if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) || uri.Scheme != Uri.UriSchemeHttps)
            return null;
        try
        {
            byte[] bytes = await PictureClient.GetByteArrayAsync(uri);
            BitmapImage image = new();
            using MemoryStream stream = new(bytes);
            image.BeginInit();
            image.StreamSource = stream;
            image.DecodePixelWidth = PictureSize;
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning(LOG_IDENT, "The picture could not be loaded: " + ex.Message);
            return null;
        }
    }
}
