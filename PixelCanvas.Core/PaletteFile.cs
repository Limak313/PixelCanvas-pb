using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace PixelCanvas;

internal static class PaletteFile
{
    private const int MaxFileBytes = 131072;
    private static readonly Encoding Utf8NoBom = new UTF8Encoding(false);

    internal static readonly string[] SupportedExtensions = { ".pxpal", ".hex", ".gpl" };

    internal static bool IsSupportedExtension(string path)
    {
        string ext = Path.GetExtension(path);
        return SupportedExtensions.Any(e => e.Equals(ext, StringComparison.OrdinalIgnoreCase));
    }

    internal static List<string> NormalizeColors(IEnumerable<string> rawColors)
    {
        var colors = new List<string>();
        foreach (string? raw in rawColors)
        {
            if (raw is null) throw new ArgumentException("调色板颜色必须为 #RRGGBB。");
            colors.Add(NormalizeHex(raw));
            if (colors.Count > ProjectFile.MaxPaletteColors)
                throw new ArgumentException($"调色板必须包含 1–{ProjectFile.MaxPaletteColors} 种颜色。");
        }
        if (colors.Count < 1)
            throw new ArgumentException($"调色板必须包含 1–{ProjectFile.MaxPaletteColors} 种颜色。");
        return colors;
    }

    private static string NormalizeHex(string raw)
    {
        string hex = raw.Trim();
        if (hex.StartsWith('#')) hex = hex[1..];
        if (hex.Length != 6 || !int.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out _))
            throw new ArgumentException("调色板颜色必须为 #RRGGBB。");
        return hex.ToUpperInvariant();
    }

    internal static List<string> Validate(JsonNode? node)
    {
        if (node is not JsonArray array || array.Count is < 1 or > ProjectFile.MaxPaletteColors)
            throw new ArgumentException($"调色板必须包含 1–{ProjectFile.MaxPaletteColors} 种颜色。");
        var colors = new List<string>(array.Count);
        foreach (var item in array)
        {
            if (item is not JsonValue value || !value.TryGetValue<string>(out var hex) || hex is null)
                throw new ArgumentException("调色板颜色必须为 #RRGGBB。");
            colors.Add(NormalizeHex(hex));
        }
        return colors;
    }

    /// <summary>把已验证的 #RRGGBB 颜色转为不透明 ARGB。</summary>
    internal static int ToArgb(string hex)
    {
        string value = hex.StartsWith('#') ? hex[1..] : hex;
        if (value.Length != 6 || !int.TryParse(value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int rgb))
            throw new ArgumentException("调色板颜色必须为 #RRGGBB。");
        return unchecked((int)0xFF000000) | rgb;
    }

    internal static List<string> Load(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length > MaxFileBytes) throw new ArgumentException("调色板文件超过 128 KiB。");
        string ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext == ".pxpal")
        {
            var json = JsonNode.Parse(stream) as JsonObject ?? throw new ArgumentException("调色板文件格式不正确。");
            if (json["format"]?.GetValue<string>() != "pixelcanvas-palette" || json["version"]?.GetValue<int>() != 1)
                throw new ArgumentException("调色板格式或版本不受支持。");
            return Validate(json["colors"]);
        }
        if (ext is ".hex" or ".gpl")
        {
            using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            string text = reader.ReadToEnd();
            return ext == ".hex" ? ParseHex(text) : ParseGpl(text);
        }
        throw new ArgumentException("调色板文件仅支持 .pxpal、.hex 或 .gpl 格式。");
    }

    internal static List<string> ParseHex(string text)
    {
        var colors = new List<string>();
        bool first = true;
        foreach (string rawLine in text.Split('\n'))
        {
            string line = rawLine.Trim();
            if (first)
            {
                first = false;
                line = line.TrimStart('\uFEFF').Trim();
            }
            if (line.Length == 0 || line.StartsWith("//", StringComparison.Ordinal) || line.StartsWith(';'))
                continue;
            colors.Add(NormalizeHex(line));
            if (colors.Count > ProjectFile.MaxPaletteColors)
                throw new ArgumentException($"调色板必须包含 1–{ProjectFile.MaxPaletteColors} 种颜色。");
        }
        if (colors.Count < 1)
            throw new ArgumentException($"调色板必须包含 1–{ProjectFile.MaxPaletteColors} 种颜色。");
        return colors;
    }

    internal static List<string> ParseGpl(string text)
    {
        var colors = new List<string>();
        bool sawHeader = false;
        bool first = true;
        foreach (string rawLine in text.Split('\n'))
        {
            string line = rawLine.Trim();
            if (first)
            {
                first = false;
                line = line.TrimStart('\uFEFF').Trim();
            }
            if (line.Length == 0) continue;
            if (!sawHeader)
            {
                if (!line.Equals("GIMP Palette", StringComparison.OrdinalIgnoreCase))
                    throw new ArgumentException("GPL 调色板缺少 GIMP Palette 文件头。");
                sawHeader = true;
                continue;
            }
            if (line.StartsWith('#') ||
                line.StartsWith("Name:", StringComparison.OrdinalIgnoreCase) ||
                line.StartsWith("Columns:", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            string[] parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 3 ||
                !int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int r) ||
                !int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int g) ||
                !int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int b) ||
                r is < 0 or > 255 || g is < 0 or > 255 || b is < 0 or > 255)
            {
                throw new ArgumentException("GPL 调色板颜色行格式不正确。");
            }
            colors.Add($"{r:X2}{g:X2}{b:X2}");
            if (colors.Count > ProjectFile.MaxPaletteColors)
                throw new ArgumentException($"调色板必须包含 1–{ProjectFile.MaxPaletteColors} 种颜色。");
        }
        if (!sawHeader)
            throw new ArgumentException("GPL 调色板缺少 GIMP Palette 文件头。");
        if (colors.Count < 1)
            throw new ArgumentException($"调色板必须包含 1–{ProjectFile.MaxPaletteColors} 种颜色。");
        return colors;
    }

    internal static void Save(string path, IReadOnlyList<string> colors, bool overwrite = false, string? paletteName = null)
    {
        var normalized = NormalizeColors(colors);
        string ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext == ".pxpal")
        {
            AtomicFile.Write(path, stream => JsonSerializer.Serialize(stream, new { format = "pixelcanvas-palette", version = 1, colors = normalized }), overwrite);
            return;
        }
        if (ext == ".hex")
        {
            var sb = new StringBuilder(normalized.Count * 8);
            foreach (string hex in normalized) sb.Append(hex.ToLowerInvariant()).Append('\n');
            byte[] bytes = Utf8NoBom.GetBytes(sb.ToString());
            AtomicFile.Write(path, stream => stream.Write(bytes, 0, bytes.Length), overwrite);
            return;
        }
        if (ext == ".gpl")
        {
            string safeName = (paletteName ?? "PixelCanvas").Replace('\r', ' ').Replace('\n', ' ').Trim();
            if (safeName.Length == 0) safeName = "PixelCanvas";
            var sb = new StringBuilder();
            sb.Append("GIMP Palette\nName: ").Append(safeName).Append("\nColumns: 8\n#\n");
            foreach (string hex in normalized)
            {
                int rgb = int.Parse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                int r = (rgb >> 16) & 0xFF, g = (rgb >> 8) & 0xFF, b = rgb & 0xFF;
                sb.Append($"{r,3} {g,3} {b,3}\t#{hex}\n");
            }
            byte[] bytes = Utf8NoBom.GetBytes(sb.ToString());
            AtomicFile.Write(path, stream => stream.Write(bytes, 0, bytes.Length), overwrite);
            return;
        }
        throw new ArgumentException("调色板文件仅支持 .pxpal、.hex 或 .gpl 格式。");
    }
}
