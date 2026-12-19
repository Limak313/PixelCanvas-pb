using System.Globalization;
using System.Text.Json;

namespace PixelCanvas;

/// <summary>.pxproj 工程文件读写：UTF-8 JSON + 按行 RLE 像素编码，载入时逐项校验。</summary>
public static class ProjectFile
{
    public const string FormatName = "pixel-canvas-project";
    public const int CurrentVersion = 4;

    /// <summary>实现保护上限：载入时宽/高超过该值直接拒绝，防止异常文件耗尽内存。</summary>
    public const int MaxSide = 1024;
    public const long MaxFileBytes = 256L * 1024 * 1024;
    public const int MaxPaletteColors = 1024;
    public const int MaxFrames = 128;
    public const int MaxFps = 60;
    // 保留 JSON/RLE 体积余量，确保多帧作品最坏情况下仍能低于文件上限。
    public const long MaxAnimationPixels = 22_000_000;

    public sealed class LoadResult
    {
        public required PixelGrid Grid { get; init; }
        public required List<string> Palette { get; init; }
        public required List<Layer> Layers { get; init; }
        public int ActiveLayer { get; init; }
        public List<AnimationFrame> Frames { get; init; } = new();
        public int ActiveFrame { get; init; }
        public int FramesPerSecond { get; init; } = 8;
        internal Guid? RecoveryGeneration { get; init; }
    }

    // ---------- 保存 ----------

    /// <summary>
    /// 保存工程：UTF-8 JSON，pixels 为按行 RLE（token 形如 NxRRGGBBAA，逗号分隔）。
    /// 写入采用「临时文件 + 替换」方式，保证失败时原工程文件不被破坏。
    /// </summary>
    public static void Save(string path, IReadOnlyList<Layer> layers, int activeLayer, IReadOnlyList<string> palette, bool overwrite = true,
        IReadOnlyList<AnimationFrame>? frames = null, int activeFrame = 0, int framesPerSecond = 8) =>
        SaveCore(path, layers, activeLayer, palette, overwrite, frames, activeFrame, framesPerSecond, recoveryGeneration: null);

    internal static void SaveRecovery(string path, IReadOnlyList<AnimationFrame> frames, IReadOnlyList<string> palette, int activeFrame,
        int framesPerSecond, Guid generation) =>
        SaveCore(path, frames[activeFrame].Layers, frames[activeFrame].ActiveLayer, palette, false, frames, activeFrame, framesPerSecond, generation);

    private static void SaveCore(string path, IReadOnlyList<Layer> layers, int activeLayer, IReadOnlyList<string> palette, bool overwrite,
        IReadOnlyList<AnimationFrame>? frames, int activeFrame, int framesPerSecond, Guid? recoveryGeneration)
    {
        if (palette.Count is < 1 or > MaxPaletteColors) throw new ArgumentException($"调色板颜色数量必须为 1–{MaxPaletteColors}。");
        if (palette.Any(color => !IsRgbHex(color)) || layers.Count is < 1 or > 32 || (uint)activeLayer >= layers.Count)
            throw new ArgumentException("调色板、图层数量或当前图层不合法。");
        var grid = layers[activeLayer].Grid;
        bool InvalidLayer(Layer layer) => layer.Grid.Width != grid.Width || layer.Grid.Height != grid.Height ||
            string.IsNullOrWhiteSpace(layer.Name) || layer.Name.Length > LayerOps.MaxLayerNameLength;
        if (grid.Width is < 1 or > MaxSide || grid.Height is < 1 or > MaxSide || layers.Any(InvalidLayer))
            throw new ArgumentException("图层名称或尺寸不合法。");
        if (frames is not null && (frames.Count is < 1 or > MaxFrames || activeFrame < 0 || activeFrame >= frames.Count || framesPerSecond is < 1 or > MaxFps ||
            (frames.Count > 1 && frames.Sum(f => (long)f.Layers.Count * grid.Width * grid.Height) > MaxAnimationPixels) ||
            frames.Any(f => f.Layers.Count is < 1 or > 32 || f.ActiveLayer < 0 || f.ActiveLayer >= f.Layers.Count || f.Layers.Any(InvalidLayer))))
            throw new ArgumentException("动画帧、图层、尺寸或帧率超出支持范围。");
        if (frames is not null && frames.Any(frame => !AnimationFrame.ValidDetails(frame.Tag, frame.DurationMs)))
            throw new ArgumentException("帧标签或时长不合法。");
        bool alpha = (frames?.SelectMany(f => f.Layers) ?? layers).Any(l =>
            Array.Exists(l.Grid.RawPixels, p => Argb.AlphaOf(p) is > 0 and < 255));
        if (alpha && frames is null) frames = [new AnimationFrame(layers.ToList(), activeLayer)];
        bool animation = frames is not null && (alpha || frames.Count > 1 || framesPerSecond != 8 || frames[0].Tag is not null || frames[0].DurationMs is not null);
        AtomicFile.Write(path, output =>
        {
            using var json = new Utf8JsonWriter(output);
            void WriteLayers(IReadOnlyList<Layer> items)
            {
                json.WriteStartArray("layers");
                foreach (var layer in items)
                {
                    json.WriteStartObject();
                    json.WriteString("name", layer.Name);
                    json.WriteBoolean("visible", layer.Visible);
                    json.WriteStartArray("pixels");
                    var row = new char[grid.Width * 11];
                    for (int y = 0; y < grid.Height; y++)
                    {
                        int length = EncodeRow(row, layer.Grid.RawPixels.AsSpan(y * grid.Width, grid.Width));
                        json.WriteStringValue(row.AsSpan(0, length));
                        if (json.BytesPending >= 65536) json.Flush();
                        if (json.BytesCommitted + json.BytesPending > MaxFileBytes)
                            throw new IOException("工程文件超过大小上限。");
                    }
                    json.WriteEndArray();
                    json.WriteEndObject();
                }
                json.WriteEndArray();
            }

            json.WriteStartObject();
            json.WriteString("format", FormatName);
            json.WriteNumber("version", alpha ? CurrentVersion : animation ? 3 : 2);
            json.WriteNumber("width", grid.Width);
            json.WriteNumber("height", grid.Height);
            json.WriteStartArray("palette");
            foreach (string color in palette) json.WriteStringValue(color.ToUpperInvariant());
            json.WriteEndArray();
            json.WriteNumber("activeLayer", activeLayer);
            if (animation)
            {
                json.WriteNumber("activeFrame", activeFrame);
                json.WriteNumber("fps", framesPerSecond);
                json.WriteStartArray("frames");
                foreach (var frame in frames!)
                {
                    json.WriteStartObject();
                    json.WriteNumber("activeLayer", frame.ActiveLayer);
                    if (frame.Tag is not null) json.WriteString("tag", frame.Tag);
                    if (frame.DurationMs is int ms) json.WriteNumber("durationMs", ms);
                    WriteLayers(frame.Layers);
                    json.WriteEndObject();
                }
                json.WriteEndArray();
            }
            else WriteLayers(layers);
            if (recoveryGeneration is Guid generation) json.WriteString("recoveryGeneration", generation);
            json.WriteEndObject();
            json.Flush();
            if (json.BytesCommitted > MaxFileBytes) throw new IOException("工程文件超过大小上限。");
        }, overwrite);
    }

    internal static string[] EncodeRows(PixelGrid grid) => EncodeRows(grid.RawPixels, grid.Width, grid.Height);

    internal static string[] EncodeRows(IReadOnlyList<int> pixels, int width, int height)
    {
        var row = new char[width * 11];
        var source = pixels as int[] ?? pixels.ToArray();
        var rows = new string[height];
        for (int y = 0; y < height; y++)
        {
            int length = EncodeRow(row, source.AsSpan(y * width, width));
            rows[y] = new string(row, 0, length);
        }
        return rows;
    }

    // 最坏为每像素一个 1xRRGGBBAA 和分隔符，整行复用同一缓冲区。
    private static int EncodeRow(Span<char> row, ReadOnlySpan<int> pixels)
    {
        int p = 0;
        while (!pixels.IsEmpty)
        {
            int color = pixels[0];
            int run = pixels.IndexOfAnyExcept(color);
            if (run < 0) run = pixels.Length;
            if (p != 0) row[p++] = ',';
            if (!run.TryFormat(row[p..], out int digits, provider: CultureInfo.InvariantCulture))
                throw new InvalidOperationException();
            p += digits;
            row[p++] = 'x';
            uint rgba = Argb.AlphaOf(color) == 0 ? 0 : System.Numerics.BitOperations.RotateLeft((uint)color, 8);
            if (!rgba.TryFormat(row[p..], out int written, "X8", CultureInfo.InvariantCulture))
                throw new InvalidOperationException();
            p += written;
            pixels = pixels[run..];
        }
        return p;
    }

    // ---------- 载入 ----------

    /// <summary>
    /// 尝试载入工程；失败返回 null 并通过 error 给出中文原因（调用方保持当前画布不变）。
    /// 校验：format、version、width/height、palette、pixels（行数、每行 N 之和、十六进制合法性）。
    /// </summary>
    public static LoadResult? TryLoad(string path, out string error)
    {
        try { return LoadChecked(path, out error); }
        catch (Exception ex) when (ex is InvalidOperationException or FormatException or ArgumentException or OverflowException)
        {
            error = $"工程字段无效：{ex.Message}";
            return null;
        }
    }

    private static LoadResult? LoadChecked(string path, out string error)
    {
        error = "";
        JsonDocument doc;
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length > MaxFileBytes) { error = $"工程文件超过 {MaxFileBytes / 1024 / 1024} MiB 上限。"; return null; }
            doc = JsonDocument.Parse(stream);
        }
        catch (JsonException ex) { error = "不是有效的 JSON：" + ex.Message; return null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        { error = "无法读取文件：" + ex.Message; return null; }

        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            { error = "文件结构不正确：根元素必须是 JSON 对象。"; return null; }

            if (!root.TryGetProperty("format", out var fmt) || fmt.ValueKind != JsonValueKind.String || fmt.GetString() != FormatName)
            { error = $"format 字段必须是 \"{FormatName}\"。"; return null; }

            if (!root.TryGetProperty("version", out var ver) || ver.ValueKind != JsonValueKind.Number
                || !ver.TryGetInt32(out int version) || version is < 1 or > CurrentVersion)
            { error = "工程版本不受支持。"; return null; }

            if (!TryGetDim(root, "width", out int width) || !TryGetDim(root, "height", out int height))
            { error = "width / height 必须是正整数。"; return null; }
            if (width > MaxSide || height > MaxSide)
            { error = $"画布尺寸 {width}×{height} 超出支持上限 {MaxSide}×{MaxSide}。"; return null; }

            if (!root.TryGetProperty("palette", out var pal) || pal.ValueKind != JsonValueKind.Array || pal.GetArrayLength() is < 1 or > MaxPaletteColors)
            { error = $"palette 颜色数量必须为 1–{MaxPaletteColors}。"; return null; }
            var palette = new List<string>(pal.GetArrayLength());
            foreach (var item in pal.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.String || !IsRgbHex(item.GetString()))
                { error = "palette 中存在非法颜色值（应为 6 位十六进制 RGB）。"; return null; }
                palette.Add(item.GetString()!.ToUpperInvariant());
            }

            var layers = new List<Layer>();
            var frames = new List<AnimationFrame>();
            int active = 0;
            int selectedFrame = 0, fps = 8;
            if (version == 1)
            {
                if (!root.TryGetProperty("pixels", out var rows) || !TryParseRows(rows, width, height, out var grid))
                { error = "像素数据不合法。"; return null; }
                layers.Add(new Layer("图层 1", grid!));
            }
            else if (version == 2)
            {
                if (!root.TryGetProperty("layers", out var entries) || entries.ValueKind != JsonValueKind.Array || entries.GetArrayLength() is < 1 or > 32)
                { error = "图层数量必须为 1–32。"; return null; }
                foreach (var entry in entries.EnumerateArray())
                {
                    if (entry.ValueKind != JsonValueKind.Object || !entry.TryGetProperty("name", out var name) || name.ValueKind != JsonValueKind.String
                        || string.IsNullOrWhiteSpace(name.GetString()) || name.GetString()!.Length > 100
                        || !entry.TryGetProperty("visible", out var visible) || visible.ValueKind is not (JsonValueKind.True or JsonValueKind.False)
                        || !entry.TryGetProperty("pixels", out var rows) || !TryParseRows(rows, width, height, out var grid))
                    { error = "图层数据不合法。"; return null; }
                    layers.Add(new Layer(name.GetString()!, grid!, visible.GetBoolean()));
                }
                if (!root.TryGetProperty("activeLayer", out var selected) || selected.ValueKind != JsonValueKind.Number || !selected.TryGetInt32(out active) || active < 0 || active >= layers.Count)
                { error = "当前图层索引不合法。"; return null; }
            }
            else
            {
                if (!root.TryGetProperty("frames", out var frameEntries) || frameEntries.ValueKind != JsonValueKind.Array || frameEntries.GetArrayLength() is < 1 or > MaxFrames ||
                    !root.TryGetProperty("activeFrame", out var frameIndex) || frameIndex.ValueKind != JsonValueKind.Number || !frameIndex.TryGetInt32(out selectedFrame) || selectedFrame < 0 || selectedFrame >= frameEntries.GetArrayLength() ||
                    !root.TryGetProperty("fps", out var rate) || rate.ValueKind != JsonValueKind.Number || !rate.TryGetInt32(out fps) || fps is < 1 or > MaxFps)
                { error = "动画帧或帧率不合法。"; return null; }
                long pixelBudget = 0;
                foreach (var frame in frameEntries.EnumerateArray())
                {
                    if (frame.ValueKind != JsonValueKind.Object || !frame.TryGetProperty("layers", out var entries) || entries.ValueKind != JsonValueKind.Array || entries.GetArrayLength() is < 1 or > 32 ||
                        !frame.TryGetProperty("activeLayer", out var selected) || selected.ValueKind != JsonValueKind.Number || !selected.TryGetInt32(out int frameActive) || frameActive < 0 || frameActive >= entries.GetArrayLength())
                    { error = "动画帧图层数据不合法。"; return null; }
                    if (!TryFrameDetails(frame, out string? tag, out int? durationMs))
                    { error = "帧标签或时长不合法。"; return null; }
                    pixelBudget += (long)entries.GetArrayLength() * width * height;
                    if (frameEntries.GetArrayLength() > 1 && pixelBudget > MaxAnimationPixels) { error = "动画帧总像素超过上限。"; return null; }
                    var frameLayers = new List<Layer>();
                    foreach (var entry in entries.EnumerateArray())
                    {
                        if (entry.ValueKind != JsonValueKind.Object || !entry.TryGetProperty("name", out var name) || name.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(name.GetString()) || name.GetString()!.Length > 100 ||
                            !entry.TryGetProperty("visible", out var visible) || visible.ValueKind is not (JsonValueKind.True or JsonValueKind.False) ||
                            !entry.TryGetProperty("pixels", out var rows) || !TryParseRows(rows, width, height, out var grid))
                        { error = "动画帧图层数据不合法。"; return null; }
                        frameLayers.Add(new Layer(name.GetString()!, grid!, visible.GetBoolean()));
                    }
                    frames.Add(new AnimationFrame(frameLayers, frameActive) { Tag = tag, DurationMs = durationMs });
                }
                layers = frames[selectedFrame].Layers;
                active = frames[selectedFrame].ActiveLayer;
            }
            if (frames.Count == 0) frames.Add(new AnimationFrame(layers, active));
            Guid? recoveryGeneration = root.TryGetProperty("recoveryGeneration", out var generation) &&
                generation.ValueKind == JsonValueKind.String && generation.TryGetGuid(out Guid id) ? id : null;
            return new LoadResult { Grid = layers[active].Grid, Palette = palette, Layers = layers, ActiveLayer = active, Frames = frames, ActiveFrame = selectedFrame, FramesPerSecond = fps, RecoveryGeneration = recoveryGeneration };
        }
    }

    private static bool TryFrameDetails(JsonElement frame, out string? tag, out int? durationMs)
    {
        tag = null;
        durationMs = null;
        if (frame.TryGetProperty("tag", out var name))
        {
            if (name.ValueKind != JsonValueKind.String) return false;
            tag = name.GetString();
        }
        if (frame.TryGetProperty("durationMs", out var length))
        {
            if (length.ValueKind != JsonValueKind.Number || !length.TryGetInt32(out int ms)) return false;
            durationMs = ms;
        }
        return AnimationFrame.ValidDetails(tag, durationMs);
    }

    private static bool TryParseRows(JsonElement rows, int width, int height, out PixelGrid? grid)
    {
        grid = null;
        if (rows.ValueKind != JsonValueKind.Array || rows.GetArrayLength() != height) return false;
        var result = new PixelGrid(width, height);
        int y = 0;
        foreach (var row in rows.EnumerateArray())
        {
            if (row.ValueKind != JsonValueKind.String || !ParseRow(row.GetString()!, width, result, y++)) return false;
        }
        grid = result;
        return true;
    }

    /// <summary>解析一行 RLE：形如 "3x00000000,2xFF0000FF"，所有 N 之和必须等于 width。</summary>
    internal static bool ParseRow(string line, int width, PixelGrid grid, int y)
    {
        int written = 0;
        foreach (var token in line.Split(','))
        {
            int sep = token.IndexOf('x');
            if (sep <= 0) return false;                          // 缺少小写 'x' 或 N 为空
            if (!int.TryParse(token[..sep], out int n) || n < 1) return false;
            string colorHex = token[(sep + 1)..];
            if (colorHex.Length != 8 || !IsHex(colorHex)) return false;

            int argb;
            string alphaHex = colorHex[6..];
            if (alphaHex == "00") argb = Argb.Transparent;              // 规范：AA=00 一律视为透明
            else argb = (Convert.ToInt32(alphaHex, 16) << 24) | Convert.ToInt32(colorHex[..6], 16);

            for (int i = 0; i < n; i++)
            {
                if (written >= width) return false;                 // 超出 width
                grid.Set(written, y, argb);
                written++;
            }
        }
        return written == width;                                    // 不足 width 也判为非法
    }

    private static bool TryGetDim(JsonElement root, string name, out int value)
    {
        value = 0;
        if (!root.TryGetProperty(name, out var el) || el.ValueKind != JsonValueKind.Number) return false;
        if (!el.TryGetInt32(out value)) return false;
        return value >= 1;
    }

    private static bool IsRgbHex(string? s) => s is { Length: 6 } && IsHex(s);

    private static bool IsHex(string s)
    {
        foreach (char c in s)
        {
            if (!(c is >= '0' and <= '9' || c is >= 'a' and <= 'f' || c is >= 'A' and <= 'F')) return false;
        }
        return true;
    }
}
