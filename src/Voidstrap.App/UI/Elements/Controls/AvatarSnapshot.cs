using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Voidstrap.UI.Elements.Controls;

internal static class AvatarSnapshot
{
    public static BitmapSource? Read(string? path)
    {
        if (string.IsNullOrEmpty(path) || !NativeImaging.IsAvailable)
            return null;
        return NativeAvatar.ReadSnapshot(
            path,
            static (pixels, width, height) =>
            {
                BitmapSource picture = BitmapSource.Create(width, height, 96.0, 96.0, PixelFormats.Pbgra32, null, pixels, width * height * 4, width * 4);
                picture.Freeze();
                return picture;
            }
        );
    }

    public static Task WriteAsync(AvatarScene scene, AvatarBackdropHandle backdrop, int width, int height, string path)
    {
        const string LOG_IDENT = "AvatarSnapshot::WriteAsync";
        return Task.Run(() =>
        {
            if (!NativeAvatar.WriteSnapshot(scene.Handle, backdrop, width, height, path))
                App.Logger?.WriteWarning(LOG_IDENT, "The avatar picture could not be kept for next time");
        });
    }
}
