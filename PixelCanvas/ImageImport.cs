using System.Drawing;

namespace PixelCanvas;

internal static class ImageImport
{
    internal static AnimationFrame FrameFromImage(Image source, int width, int height)
    {
        if (source.Width != width || source.Height != height) throw new ArgumentException(UiText.ImportFrameSizeMismatch(width, height));
        using var bitmap = new Bitmap(source);
        var grid = new PixelGrid(width, height);
        for (int y = 0; y < height; y++) for (int x = 0; x < width; x++)
        {
            Color color = bitmap.GetPixel(x, y);
            grid.Set(x, y, color.A < 128 ? Argb.Transparent : Argb.FromRgb(color.ToArgb()));
        }
        return new AnimationFrame(new List<Layer> { new(UiText.DefaultLayerName(1), grid) });
    }
}
