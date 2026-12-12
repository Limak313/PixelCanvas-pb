using System.IO.Compression;
using System.Text;

namespace PixelCanvas;

/// <summary>
/// 撤销历史的磁盘副本：跟随自动恢复副本一起写入，进程异常退出后恢复作品时把像素撤销栈一并接回。
/// 只持久化图层像素历史；帧 / 图层结构快照不落盘 —— 它们可能引用已删除的图层，体积也不可控。
/// 文件为 gzip 压缩的 RLE 行编码；恢复时要求与工程代次及结构匹配。
/// </summary>
internal static class UndoJournal
{
    /// <summary>每层最多保留的撤销步数（比内存上限更保守，避免恢复文件过大）。</summary>
    internal const int MaxUndoEntries = 20;

    /// <summary>每层最多保留的重做步数。</summary>
    internal const int MaxRedoEntries = 20;

    internal const long MaxFileBytes = 128L * 1024 * 1024;
    private const string Magic = "PCUJ";
    private const byte FormatVersion = 4; // 1/2 legacy, 3/4 support sparse entries; even versions carry a generation.

    internal sealed record LayerStacks((int[] Pixels, long Seq)[] Undo, (int[] Pixels, long Seq)[] Redo);

    // Entry pixel arrays are immutable history snapshots. Copy stack membership on the UI thread.
    internal static LayerStacks[][] Capture(IReadOnlyList<AnimationFrame> frames) => frames.Select(frame => frame.Layers.Select(layer =>
        new LayerStacks(layer.History.UndoEntries().TakeLast(MaxUndoEntries).ToArray(), layer.History.RedoEntries().TakeLast(MaxRedoEntries).ToArray())).ToArray()).ToArray();

    internal static void Save(string path, IReadOnlyList<AnimationFrame> frames, Guid? generation = null)
    {
        var grid = frames[0].Layers[0].Grid;
        Save(path, Capture(frames), grid.Width, grid.Height, generation);
    }

    internal static void Save(string path, LayerStacks[][] frames, int width, int height, Guid? generation)
    {
        AtomicFile.Write(path, stream =>
        {
            using var gzip = new GZipStream(stream, CompressionLevel.Fastest, leaveOpen: true);
            using var writer = new BinaryWriter(gzip, Encoding.UTF8, leaveOpen: true);
            writer.Write(Encoding.ASCII.GetBytes(Magic));
            writer.Write(generation.HasValue ? FormatVersion : (byte)3);
            if (generation is { } id) writer.Write(id.ToByteArray());
            writer.Write(width);
            writer.Write(height);
            writer.Write(frames.Length);
            foreach (var frame in frames)
            {
                writer.Write(frame.Length);
                foreach (var layer in frame)
                {
                    WriteStack(writer, layer.Undo, width, height);
                    WriteStack(writer, layer.Redo, width, height);
                }
            }
        }, overwrite: true, flushToDisk: false);
    }

    /// <summary>
    /// 尝试把撤销栈套用到给定文档；结构与文档不匹配、文件损坏或读取失败时返回 false 且不修改任何图层。
    /// </summary>
    internal static bool TryLoad(string path, IReadOnlyList<AnimationFrame> frames, out int restoredSteps, Guid? generation = null)
    {
        restoredSteps = 0;
        try
        {
            if (!File.Exists(path)) return false;
            if (frames.Count == 0 || frames[0].Layers.Count == 0) return false;
            var grid = frames[0].Layers[0].Grid;

            var plan = new List<(Layer Layer, List<(int[], long)> Undo, List<(int[], long)> Redo)>();
            using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                if (file.Length > MaxFileBytes) return false;
                using var gzip = new GZipStream(file, CompressionMode.Decompress);
                using var reader = new BinaryReader(gzip, Encoding.UTF8);
                if (Encoding.ASCII.GetString(reader.ReadBytes(Magic.Length)) != Magic) return false;
                byte version = reader.ReadByte();
                if (generation is { } id)
                {
                    if (version is not (2 or FormatVersion) || !reader.ReadBytes(16).AsSpan().SequenceEqual(id.ToByteArray())) return false;
                }
                else if (version is not (1 or 3)) return false;
                int width = reader.ReadInt32(), height = reader.ReadInt32(), frameCount = reader.ReadInt32();
                if (width != grid.Width || height != grid.Height || frameCount != frames.Count) return false;
                foreach (var frame in frames)
                {
                    int layerCount = reader.ReadInt32();
                    if (layerCount != frame.Layers.Count) return false;
                    foreach (var layer in frame.Layers)
                    {
                        var undo = ReadStack(reader, MaxUndoEntries, width, height, version >= 3);
                        if (undo is null) return false;
                        var redo = ReadStack(reader, MaxRedoEntries, width, height, version >= 3);
                        if (redo is null) return false;
                        plan.Add((layer, undo, redo));
                    }
                }
            }

            foreach (var item in plan)
            {
                item.Layer.History.Restore(item.Undo, item.Redo, grid.RawPixels.Length);
                restoredSteps += item.Undo.Count + item.Redo.Count;
            }
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or EndOfStreamException
            or ArgumentException or OutOfMemoryException or FormatException)
        {
            restoredSteps = 0;
            return false;
        }
    }

    private static void WriteStack(BinaryWriter writer, (int[] Pixels, long Seq)[] entries, int width, int height)
    {
        writer.Write(entries.Length);
        foreach (var entry in entries)
        {
            writer.Write(entry.Seq);
            bool sparse = entry.Pixels.Length < width * height;
            writer.Write(sparse ? entry.Pixels.Length : 0);
            if (sparse)
            {
                foreach (int value in entry.Pixels) writer.Write(value);
                continue;
            }
            foreach (string row in ProjectFile.EncodeRows(entry.Pixels, width, height)) writer.Write(row);
        }
    }

    private static List<(int[], long)>? ReadStack(BinaryReader reader, int max, int width, int height, bool supportsDelta)
    {
        int count = reader.ReadInt32();
        if (count < 0 || count > max) return null;
        var entries = new List<(int[], long)>(count);
        for (int i = 0; i < count; i++)
        {
            long seq = reader.ReadInt64();
            int length = supportsDelta ? reader.ReadInt32() : 0;
            if (length < 0 || length >= width * height || length % 2 != 0) return null;
            if (length > 0)
            {
                var patch = new int[length];
                for (int p = 0; p < length; p += 2)
                {
                    int index = reader.ReadInt32();
                    if ((uint)index >= width * height || (p != 0 && index <= patch[p - 2])) return null;
                    patch[p] = index;
                    patch[p + 1] = reader.ReadInt32();
                }
                entries.Add((patch, seq));
                continue;
            }
            var rows = new string[height];
            for (int y = 0; y < height; y++) rows[y] = reader.ReadString();
            var pixels = DecodeRows(rows, width, height);
            if (pixels is null) return null;
            entries.Add((pixels, seq));
        }
        return entries;
    }

    private static int[]? DecodeRows(string[] rows, int width, int height)
    {
        if (rows.Length != height) return null;
        var grid = new PixelGrid(width, height);
        for (int y = 0; y < height; y++) if (!ProjectFile.ParseRow(rows[y], width, grid, y)) return null;
        return grid.Snapshot();
    }
}
