using System.Drawing;
using System.Drawing.Imaging;
using System.Drawing.Text;
using Vortice.Direct3D11;
using Vortice.DXGI;
using MapFlags = Vortice.Direct3D11.MapFlags;

namespace Voidstrap.Integrations.Overlays
{
    internal sealed class OverlayHud : IDisposable
    {
        public const int Width = 156;
        public const int Height = LineHeight + NextLine;
        private const int LineHeight = 28;
        private const int NextLine = 20;

        private static readonly Rectangle Area = new(0, 0, Width, Height);

        private readonly ID3D11Texture2D _texture;
        private string _text = "";

        public OverlayHud(ID3D11Device device)
        {
            _texture = device.CreateTexture2D(
                new Texture2DDescription
                {
                    Width = Width,
                    Height = Height,
                    MipLevels = 1,
                    ArraySize = 1,
                    Format = Format.B8G8R8A8_UNorm,
                    SampleDescription = new SampleDescription(1, 0),
                    Usage = ResourceUsage.Dynamic,
                    BindFlags = BindFlags.ShaderResource,
                    CPUAccessFlags = CpuAccessFlags.Write,
                }
            );
            Read = device.CreateShaderResourceView(_texture);
        }

        public ID3D11ShaderResourceView Read { get; }

        public bool Update(ID3D11DeviceContext context, string text)
        {
            if (text == _text)
                return false;
            _text = text;
            var box = new Rectangle(0, 0, Width, LineHeight + (text.AsSpan().Count('\n') * NextLine));
            using var bitmap = new Bitmap(Width, Height, PixelFormat.Format32bppArgb);
            using (Graphics graphics = Graphics.FromImage(bitmap))
            using (var font = new Font("Consolas", 16f, FontStyle.Regular, GraphicsUnit.Pixel))
            using (var brush = new SolidBrush(Color.FromArgb(255, 150, 226, 150)))
            using (var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
            {
                graphics.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                graphics.Clear(Color.Transparent);
                graphics.SetClip(box);
                graphics.Clear(Color.FromArgb(190, 12, 13, 16));
                graphics.DrawString(text, font, brush, box, format);
            }

            BitmapData pixels = bitmap.LockBits(Area, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            MappedSubresource mapped = context.Map(_texture, 0, MapMode.WriteDiscard, MapFlags.None);
            unsafe
            {
                for (int y = 0; y < Height; y++)
                    Buffer.MemoryCopy(
                        (byte*)pixels.Scan0 + y * pixels.Stride,
                        (byte*)mapped.DataPointer + y * (int)mapped.RowPitch,
                        Width * 4,
                        Width * 4
                    );
            }
            context.Unmap(_texture, 0);
            bitmap.UnlockBits(pixels);
            return true;
        }

        public void Dispose()
        {
            Read.Dispose();
            _texture.Dispose();
        }
    }
}
