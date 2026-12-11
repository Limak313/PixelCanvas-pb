using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace PixelCanvas;

internal static class ImageImport
{
    internal const long MaxClipboardPixels = 33_554_432;

    internal static AnimationFrame FrameFromImage(Image source, int width, int height, out bool alphaQuantized)
    {
        if (source.Width != width || source.Height != height) throw new ArgumentException(UiText.ImportFrameSizeMismatch(width, height));
        var (pixels, _) = PixelsFromImage(source, width, height, out alphaQuantized);
        var grid = new PixelGrid(width, height);
        grid.Restore(pixels);
        return new AnimationFrame(new List<Layer> { new(UiText.DefaultLayerName(1), grid) });
    }

    internal static (int[] Pixels, Size Size) PixelsFromImage(Image source, int maxWidth, int maxHeight, out bool alphaQuantized)
    {
        if (source.Width < 1 || source.Height < 1 || (long)source.Width * source.Height > MaxClipboardPixels)
            throw new ArgumentException("剪贴板图片尺寸无效或超过上限。");

        int width = Math.Min(source.Width, maxWidth);
        int height = Math.Min(source.Height, maxHeight);
        alphaQuantized = false;
        Bitmap? owned = source is Bitmap ? null : new Bitmap(source);
        try
        {
            var bitmap = owned ?? (Bitmap)source;
            var pixels = new int[width * height];
            for (int y = 0; y < height; y++)
                for (int x = 0; x < width; x++)
                {
                    Color color = bitmap.GetPixel(x, y);
                    alphaQuantized |= color.A is > 0 and < 255;
                    pixels[y * width + x] = color.A < 128 ? Argb.Transparent : Argb.FromRgb(color.ToArgb());
                }
            return (pixels, new Size(width, height));
        }
        finally
        {
            owned?.Dispose();
        }
    }

    internal static Bitmap BitmapFromPixels(int[] pixels, Size size)
    {
        var bitmap = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppArgb);
        var data = bitmap.LockBits(new Rectangle(0, 0, size.Width, size.Height), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
        try
        {
            Marshal.Copy(pixels, 0, data.Scan0, size.Width * size.Height);
        }
        finally
        {
            bitmap.UnlockBits(data);
        }
        return bitmap;
    }
}
