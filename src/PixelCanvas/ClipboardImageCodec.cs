using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace PixelCanvas;

internal sealed class ClipboardPayload : IDisposable
{
    private readonly Bitmap _bitmap;
    private readonly MemoryStream _pngStream;

    internal ClipboardPayload(DataObject dataObject, Bitmap bitmap, MemoryStream pngStream)
    {
        DataObject = dataObject;
        _bitmap = bitmap;
        _pngStream = pngStream;
    }

    internal DataObject DataObject { get; }

    public void Dispose()
    {
        _bitmap.Dispose();
        _pngStream.Dispose();
    }
}

internal static class ClipboardImageCodec
{
    private const long MaxClipboardFileBytes = 64L * 1024 * 1024;
    private static readonly HashSet<string> AllowedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".bmp", ".gif", ".jpg", ".jpeg"
    };

    internal static ClipboardPayload CreatePayload(int[] pixels, Size size)
    {
        Bitmap? bitmap = null;
        MemoryStream? pngStream = null;
        try
        {
            bitmap = ImageImport.BitmapFromPixels(pixels, size);
            pngStream = new MemoryStream();
            bitmap.Save(pngStream, ImageFormat.Png);
            pngStream.Position = 0;

            var data = new DataObject();
            data.SetData("PNG", false, pngStream);
            data.SetData(DataFormats.Bitmap, true, bitmap);
            return new ClipboardPayload(data, bitmap, pngStream);
        }
        catch
        {
            pngStream?.Dispose();
            bitmap?.Dispose();
            throw;
        }
    }

    internal static bool TryReadDataObject(
        IDataObject? data,
        int maxWidth,
        int maxHeight,
        out int[] pixels,
        out Size size,
        out bool alphaQuantized,
        bool disposeRetrievedImages = false)
    {
        pixels = Array.Empty<int>();
        size = Size.Empty;
        alphaQuantized = false;
        if (data is null) return false;

        try
        {
            if (TryReadPngFormat(data, "PNG", maxWidth, maxHeight, disposeRetrievedImages, out pixels, out size, out alphaQuantized) ||
                TryReadPngFormat(data, "image/png", maxWidth, maxHeight, disposeRetrievedImages, out pixels, out size, out alphaQuantized))
            {
                return true;
            }

            if (data.GetDataPresent(DataFormats.Bitmap) && data.GetData(DataFormats.Bitmap) is Image bmp)
            {
                try
                {
                    (pixels, size) = ImageImport.PixelsFromImage(bmp, maxWidth, maxHeight, out alphaQuantized);
                    return true;
                }
                finally
                {
                    if (disposeRetrievedImages) bmp.Dispose();
                }
            }

            if (data.GetDataPresent(DataFormats.FileDrop) &&
                data.GetData(DataFormats.FileDrop) is string[] { Length: 1 } files)
            {
                string? path = files[0];
                if (!string.IsNullOrWhiteSpace(path) &&
                    File.Exists(path) &&
                    AllowedExtensions.Contains(Path.GetExtension(path)))
                {
                    var info = new FileInfo(path);
                    if (info.Length is >= 1 and <= MaxClipboardFileBytes)
                    {
                        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                        using var image = Image.FromStream(fs);
                        (pixels, size) = ImageImport.PixelsFromImage(image, maxWidth, maxHeight, out alphaQuantized);
                        return true;
                    }
                }
            }
        }
        catch (Exception ex) when (ex is ExternalException
            or ThreadStateException
            or InvalidOperationException
            or ArgumentException
            or IOException
            or UnauthorizedAccessException
            or OutOfMemoryException)
        {
        }

        pixels = Array.Empty<int>();
        size = Size.Empty;
        alphaQuantized = false;
        return false;
    }

    private static bool TryReadPngFormat(
        IDataObject data,
        string format,
        int maxWidth,
        int maxHeight,
        bool disposeRetrievedImages,
        out int[] pixels,
        out Size size,
        out bool alphaQuantized)
    {
        pixels = Array.Empty<int>();
        size = Size.Empty;
        alphaQuantized = false;
        if (!data.GetDataPresent(format)) return false;

        object? raw = data.GetData(format);
        if (raw is Stream stream)
        {
            try
            {
                if (stream.CanSeek) stream.Position = 0;
                using var image = Image.FromStream(stream);
                (pixels, size) = ImageImport.PixelsFromImage(image, maxWidth, maxHeight, out alphaQuantized);
                return true;
            }
            finally
            {
                if (disposeRetrievedImages) stream.Dispose();
            }
        }

        if (raw is byte[] bytes && bytes.Length > 0)
        {
            using var ms = new MemoryStream(bytes, writable: false);
            using var image = Image.FromStream(ms);
            (pixels, size) = ImageImport.PixelsFromImage(image, maxWidth, maxHeight, out alphaQuantized);
            return true;
        }

        return false;
    }
}
