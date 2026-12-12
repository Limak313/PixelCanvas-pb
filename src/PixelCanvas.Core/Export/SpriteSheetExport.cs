using System.Text.Json;

namespace PixelCanvas;

internal static class SpriteSheetExport
{
    internal sealed record Layout(int Columns, int Rows, int FrameWidth, int FrameHeight, int Width, int Height, int FrameCount, int Scale, string? MetadataPath)
    {
        internal object ToData() => new { columns = Columns, rows = Rows, frameWidth = FrameWidth, frameHeight = FrameHeight, width = Width, height = Height, frameCount = FrameCount, scale = Scale };

        internal (int X, int Y) Origin(int index) => (index % Columns * FrameWidth, index / Columns * FrameHeight);
    }

    internal static string GetMetadataPath(string path) => path + ".json";

    internal static Layout Save(string path, IReadOnlyList<AnimationFrame> frames, int columns, int scale, bool overwrite = false,
        bool writeMetadata = false, int fps = 8, bool overwriteMetadata = false)
    {
        if (frames.Count is < 1 or > ProjectFile.MaxFrames || columns is < 1 or > ProjectFile.MaxFrames || scale is < 1 or > 16)
            throw new ArgumentException("帧数、列数或放大倍数不合法。");
        var grid = frames[0].Layers[0].Grid;
        int rows = (frames.Count + columns - 1) / columns;
        int frameWidth = checked(grid.Width * scale), frameHeight = checked(grid.Height * scale);
        int width = checked(frameWidth * columns), height = checked(frameHeight * rows);
        if (width > 16384 || height > 16384 || (long)width * height > 16_777_216)
            throw new ArgumentException("精灵表尺寸超过上限（边长 16384、总像素 16777216），请减少列数或放大倍数。");
        if (frames.Any(frame => frame.Layers.Count == 0 || frame.Layers.Any(layer => layer.Grid.Width != grid.Width || layer.Grid.Height != grid.Height)))
            throw new ArgumentException("动画帧尺寸不一致。");
        string? metadataPath = writeMetadata ? GetMetadataPath(path) : null;
        if (writeMetadata && (fps is < 1 or > ProjectFile.MaxFps)) throw new ArgumentOutOfRangeException(nameof(fps));
        if (metadataPath is not null && ((!overwriteMetadata && File.Exists(metadataPath)) || (!overwrite && File.Exists(path))))
            throw new IOException("精灵表 PNG 或 JSON 已存在。");
        var layout = new Layout(columns, rows, frameWidth, frameHeight, width, height, frames.Count, scale, metadataPath);

        var sheet = new int[width * height];   // 默认 0 = 透明
        var framePixels = new int[grid.Width * grid.Height];
        for (int i = 0; i < frames.Count; i++)
        {
            FrameComposite.Flatten(frames[i].Layers, framePixels);
            var (left, top) = layout.Origin(i);
            for (int y = 0; y < frameHeight; y++)
            {
                int sourceRow = y / scale * grid.Width;
                int targetRow = (top + y) * width + left;
                for (int x = 0; x < frameWidth; x++) sheet[targetRow + x] = framePixels[sourceRow + x / scale];
            }
        }
        if (metadataPath is null) PngExport.Save(path, sheet, width, height, 1, overwrite);
        else SaveWithMetadata(path, metadataPath, sheet, layout, frames, fps, overwrite, overwriteMetadata);
        return layout;
    }

    private static void SaveWithMetadata(string path, string metadataPath, int[] pixels, Layout layout,
        IReadOnlyList<AnimationFrame> source, int fps, bool overwrite, bool overwriteMetadata)
    {
        string suffix = "." + Guid.NewGuid().ToString("N");
        string pngStage = path + suffix + ".tmp";
        string jsonStage = metadataPath + suffix + ".tmp";
        string oldJson = metadataPath + suffix + ".bak";
        try
        {
            var frames = Enumerable.Range(0, layout.FrameCount).Select(index =>
            {
                var (x, y) = layout.Origin(index);
                return new
                {
                    index, x, y, width = layout.FrameWidth, height = layout.FrameHeight, tag = source[index].Tag,
                    durationMs = AnimationClock.DurationUnits(source[index], fps) / (double)fps,
                };
            });
            PngExport.Save(pngStage, pixels, layout.Width, layout.Height, 1);
            AtomicFile.Write(jsonStage, stream => JsonSerializer.Serialize(stream, new
            {
                format = "pixelcanvas-sprite-sheet", version = 1, image = Path.GetFileName(path),
                order = "row-major", fps, layout = layout.ToData(), frames,
            }), overwrite: false);

            bool replaced = overwriteMetadata && File.Exists(metadataPath);
            if (replaced) File.Replace(jsonStage, metadataPath, oldJson);
            else File.Move(jsonStage, metadataPath, overwrite: false);
            try { File.Move(pngStage, path, overwrite); }
            catch
            {
                if (replaced) File.Move(oldJson, metadataPath, overwrite: true);
                else File.Delete(metadataPath);
                throw;
            }
            AtomicFile.TryDelete(oldJson);
        }
        finally
        {
            AtomicFile.TryDelete(pngStage);
            AtomicFile.TryDelete(jsonStage);
        }
    }
}
