using System.Text.Json;

namespace PixelCanvas;

/// <summary>最近打开或保存的工程路径列表（纯内存无状态操作 + 菜单标签格式化）。</summary>
internal static class RecentProjects
{
    internal const int MaxItems = 10;
    internal const int MaxFileBytes = 64 * 1024;
    internal const int MaxPathLength = 1024;

    internal static StringComparer PathComparer =>
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    internal static string? NormalizePath(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        string trimmed = raw.Trim();
        if (trimmed.Length > MaxPathLength) return null;
        if (!Path.IsPathFullyQualified(trimmed)) return null;
        if (!string.Equals(Path.GetExtension(trimmed), ".pxproj", StringComparison.OrdinalIgnoreCase)) return null;
        try
        {
            return Path.GetFullPath(trimmed);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    internal static List<string> Sanitize(IEnumerable<string?> raw, int maxItems = MaxItems)
    {
        var result = new List<string>();
        var seen = new HashSet<string>(PathComparer);
        int cap = Math.Max(0, maxItems);
        if (cap == 0) return result;

        foreach (string? item in raw)
        {
            string? normalized = NormalizePath(item);
            if (normalized is null || !seen.Add(normalized)) continue;
            result.Add(normalized);
            if (result.Count >= cap) break;
        }
        return result;
    }

    internal static List<string> Add(IReadOnlyList<string> current, string path, int maxItems = MaxItems)
    {
        string? normalized = NormalizePath(path);
        if (normalized is null) return Sanitize(current, maxItems);
        return Sanitize(new[] { normalized }.Concat(current), maxItems);
    }

    internal static List<string> Remove(IReadOnlyList<string> current, string path)
    {
        string? normalized = NormalizePath(path);
        string? trimmed = string.IsNullOrWhiteSpace(path) ? null : path.Trim();
        var comparer = PathComparer;
        var result = new List<string>(current.Count);
        foreach (string item in current)
        {
            if (normalized is not null && comparer.Equals(item, normalized)) continue;
            if (trimmed is not null && comparer.Equals(item, trimmed)) continue;
            result.Add(item);
        }
        return result;
    }

    /// <summary>生成带序号与父目录提示的菜单标题，并转义 WinForms 助记符 &amp;。</summary>
    internal static string FormatMenuLabel(
        int index,
        string fullPath,
        IReadOnlyList<string> allPaths,
        int maxNameChars = 36,
        int maxParentChars = 28)
    {
        _ = allPaths;
        string fileName = Path.GetFileName(fullPath);
        if (string.IsNullOrWhiteSpace(fileName)) fileName = fullPath;
        string displayName = Truncate(fileName, maxNameChars);

        string? parentDir = Path.GetDirectoryName(fullPath);
        string? parentName = string.IsNullOrEmpty(parentDir) ? null : Path.GetFileName(parentDir);
        string raw = string.IsNullOrEmpty(parentName)
            ? $"{index + 1}. {displayName}"
            : $"{index + 1}. {displayName} — {Truncate(parentName, maxParentChars)}";

        return raw.Replace("&", "&&", StringComparison.Ordinal);
    }

    private static string Truncate(string text, int maxChars)
    {
        if (maxChars < 2 || text.Length <= maxChars) return text;
        return string.Concat(text.AsSpan(0, maxChars - 1), "…");
    }
}

/// <summary>最近工程列表的轻量原子持久化（recent-projects.json）。</summary>
internal static class RecentProjectsFile
{
    internal static string FilePath(string root) => Path.Combine(root, "recent-projects.json");

    internal static List<string> Load(string root)
    {
        string path = FilePath(root);
        try
        {
            if (!File.Exists(path)) return new List<string>();
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length > RecentProjects.MaxFileBytes) return new List<string>();
            using var document = JsonDocument.Parse(stream);
            var rootNode = document.RootElement;
            if (rootNode.ValueKind != JsonValueKind.Object) return new List<string>();
            if (!rootNode.TryGetProperty("items", out var itemsNode) || itemsNode.ValueKind != JsonValueKind.Array)
                return new List<string>();

            var raw = new List<string?>();
            foreach (var item in itemsNode.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String)
                    raw.Add(item.GetString());
            }
            return RecentProjects.Sanitize(raw);
        }
        catch (IOException) { return new List<string>(); }
        catch (JsonException) { return new List<string>(); }
        catch (UnauthorizedAccessException) { return new List<string>(); }
    }

    internal static void Save(string root, IReadOnlyList<string> items)
    {
        List<string> sanitized = RecentProjects.Sanitize(items);
        Directory.CreateDirectory(root);
        AtomicFile.WriteText(FilePath(root), JsonSerializer.Serialize(new
        {
            format = "pixelcanvas-recent-projects",
            version = 1,
            items = sanitized,
        }));
    }

    internal static List<string> Record(string root, string path, int maxItems = RecentProjects.MaxItems)
    {
        List<string> updated = RecentProjects.Add(Load(root), path, maxItems);
        Save(root, updated);
        return updated;
    }

    internal static List<string> Remove(string root, string path)
    {
        List<string> updated = RecentProjects.Remove(Load(root), path);
        Save(root, updated);
        return updated;
    }

    internal static void Clear(string root) => Save(root, Array.Empty<string>());
}
