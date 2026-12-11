using System.Text.Json;

namespace PixelCanvas;

/// <summary>跨平台屏幕工作区矩形（用于校验多显示器窗口位置）。</summary>
internal readonly record struct ScreenRect(int X, int Y, int Width, int Height);

/// <summary>主窗口正常状态下的位置与尺寸。</summary>
internal sealed record UiWindowBounds(int X, int Y, int Width, int Height);

/// <summary>桌面 UI 偏好设置：语言、窗口位置与大小、各边栏显隐及画布常用开关。</summary>
internal sealed record UiPreferences(
    UiLanguagePreference Language = UiLanguagePreference.Auto,
    UiWindowBounds? WindowBounds = null,
    bool WindowMaximized = false,
    bool LeftSidebarVisible = true,
    bool RightSidebarVisible = true,
    bool BottomBarVisible = true,
    bool CenterCanvas = false,
    bool ShowGrid = true,
    int ExportScale = 8,
    bool ShowReference = true,
    int ReferenceOpacity = 35,
    bool OnionSkin = false);

/// <summary>桌面 UI 偏好的轻量原子持久化（ui-settings.json，兼容 v1 仅语言配置与 v2 完整布局配置）。</summary>
internal static class UiPreferencesFile
{
    internal const int MinWindowWidth = 960;
    internal const int MinWindowHeight = 600;
    internal const int MaxWindowExtent = 16384;
    internal const int MaxCoordinate = 32768;
    internal const int DefaultExportScale = 8;
    internal const int DefaultReferenceOpacity = 35;
    internal const int MaxFileBytes = 64 * 1024;
    internal static readonly int[] AllowedExportScales = { 1, 2, 4, 8, 16 };

    internal static string FilePath(string root) => Path.Combine(root, "ui-settings.json");

    internal static UiPreferences Sanitize(UiPreferences preferences)
    {
        UiWindowBounds? bounds = preferences.WindowBounds;
        if (bounds is not null)
        {
            if (bounds.Width is < MinWindowWidth or > MaxWindowExtent
                || bounds.Height is < MinWindowHeight or > MaxWindowExtent
                || Math.Abs(bounds.X) > MaxCoordinate
                || Math.Abs(bounds.Y) > MaxCoordinate)
            {
                bounds = null;
            }
        }

        int scale = Array.IndexOf(AllowedExportScales, preferences.ExportScale) >= 0
            ? preferences.ExportScale
            : DefaultExportScale;
        int opacity = Math.Clamp(preferences.ReferenceOpacity, 0, 100);

        return preferences with
        {
            WindowBounds = bounds,
            ExportScale = scale,
            ReferenceOpacity = opacity,
        };
    }

    internal static UiPreferences Load(string root)
    {
        string path = FilePath(root);
        try
        {
            if (!File.Exists(path)) return new UiPreferences();
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length > MaxFileBytes) return new UiPreferences();
            using var document = JsonDocument.Parse(stream);
            var rootNode = document.RootElement;
            if (rootNode.ValueKind != JsonValueKind.Object) return new UiPreferences();

            var defaults = new UiPreferences();
            UiLanguagePreference language = ReadString(rootNode, "language") is { } rawLang
                ? UiLanguageResolver.ParsePreference(rawLang)
                : defaults.Language;

            return Sanitize(new UiPreferences(
                Language: language,
                WindowBounds: ReadBounds(rootNode, "windowBounds"),
                WindowMaximized: ReadBool(rootNode, "windowMaximized", defaults.WindowMaximized),
                LeftSidebarVisible: ReadBool(rootNode, "leftSidebarVisible", defaults.LeftSidebarVisible),
                RightSidebarVisible: ReadBool(rootNode, "rightSidebarVisible", defaults.RightSidebarVisible),
                BottomBarVisible: ReadBool(rootNode, "bottomBarVisible", defaults.BottomBarVisible),
                CenterCanvas: ReadBool(rootNode, "centerCanvas", defaults.CenterCanvas),
                ShowGrid: ReadBool(rootNode, "showGrid", defaults.ShowGrid),
                ExportScale: ReadInt(rootNode, "exportScale", defaults.ExportScale),
                ShowReference: ReadBool(rootNode, "showReference", defaults.ShowReference),
                ReferenceOpacity: ReadInt(rootNode, "referenceOpacity", defaults.ReferenceOpacity),
                OnionSkin: ReadBool(rootNode, "onionSkin", defaults.OnionSkin)));
        }
        catch (IOException) { return new UiPreferences(); }
        catch (JsonException) { return new UiPreferences(); }
        catch (UnauthorizedAccessException) { return new UiPreferences(); }
    }

    internal static void Save(string root, UiPreferences preferences)
    {
        UiPreferences sanitized = Sanitize(preferences);
        Directory.CreateDirectory(root);
        AtomicFile.WriteText(FilePath(root), JsonSerializer.Serialize(new
        {
            format = "pixelcanvas-ui-settings",
            version = 2,
            language = UiLanguageResolver.FormatPreference(sanitized.Language),
            windowBounds = sanitized.WindowBounds is { } b
                ? new { x = b.X, y = b.Y, width = b.Width, height = b.Height }
                : null,
            windowMaximized = sanitized.WindowMaximized,
            leftSidebarVisible = sanitized.LeftSidebarVisible,
            rightSidebarVisible = sanitized.RightSidebarVisible,
            bottomBarVisible = sanitized.BottomBarVisible,
            centerCanvas = sanitized.CenterCanvas,
            showGrid = sanitized.ShowGrid,
            exportScale = sanitized.ExportScale,
            showReference = sanitized.ShowReference,
            referenceOpacity = sanitized.ReferenceOpacity,
            onionSkin = sanitized.OnionSkin,
        }));
    }

    internal static UiPreferences Update(string root, Func<UiPreferences, UiPreferences> transform)
    {
        UiPreferences current = Load(root);
        UiPreferences updated = Sanitize(transform(current));
        Save(root, updated);
        return updated;
    }

    /// <summary>
    /// 根据当前可用显示器工作区校验并修正已保存的窗口位置与尺寸：
    /// 若原显示器已断开导致标题栏不可达，则返回 null（回退居中）。
    /// </summary>
    internal static UiWindowBounds? ResolveWindowBounds(
        UiWindowBounds? saved,
        IReadOnlyList<ScreenRect> workingAreas,
        int minWidth = MinWindowWidth,
        int minHeight = MinWindowHeight)
    {
        if (saved is null || workingAreas.Count == 0) return null;
        if (saved.Width < minWidth || saved.Height < minHeight) return null;

        ScreenRect? bestArea = null;
        long bestIntersection = 0;

        foreach (var area in workingAreas)
        {
            if (area.Width <= 0 || area.Height <= 0) continue;
            int left = Math.Max(saved.X, area.X);
            int top = Math.Max(saved.Y, area.Y);
            int right = Math.Min(saved.X + saved.Width, area.X + area.Width);
            int bottom = Math.Min(saved.Y + saved.Height, area.Y + area.Height);
            int interW = right - left;
            int interH = bottom - top;
            if (interW < 120 || interH < 80) continue;

            // 确保窗口顶部标题栏可被用户拖动（不能完全跑到屏幕上沿之上或下沿之外）
            if (saved.Y < area.Y - 16 || saved.Y >= area.Y + area.Height - 40) continue;

            long areaProduct = (long)interW * interH;
            if (areaProduct > bestIntersection)
            {
                bestIntersection = areaProduct;
                bestArea = area;
            }
        }

        if (bestArea is not { } target) return null;

        int width = Math.Clamp(saved.Width, minWidth, Math.Max(minWidth, target.Width));
        int height = Math.Clamp(saved.Height, minHeight, Math.Max(minHeight, target.Height));
        int x = Math.Clamp(saved.X, target.X - width + 120, target.X + target.Width - 120);
        int y = Math.Clamp(saved.Y, target.Y, Math.Max(target.Y, target.Y + target.Height - 40));
        return new UiWindowBounds(x, y, width, height);
    }

    private static string? ReadString(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.String
            ? prop.GetString()
            : null;

    private static bool ReadBool(JsonElement obj, string name, bool fallback)
    {
        if (!obj.TryGetProperty(name, out var prop)) return fallback;
        return prop.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => fallback,
        };
    }

    private static int ReadInt(JsonElement obj, string name, int fallback) =>
        obj.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.Number && prop.TryGetInt32(out int value)
            ? value
            : fallback;

    private static UiWindowBounds? ReadBounds(JsonElement obj, string name)
    {
        if (!obj.TryGetProperty(name, out var prop) || prop.ValueKind != JsonValueKind.Object) return null;
        if (!prop.TryGetProperty("x", out var xProp) || xProp.ValueKind != JsonValueKind.Number || !xProp.TryGetInt32(out int x)) return null;
        if (!prop.TryGetProperty("y", out var yProp) || yProp.ValueKind != JsonValueKind.Number || !yProp.TryGetInt32(out int y)) return null;
        if (!prop.TryGetProperty("width", out var wProp) || wProp.ValueKind != JsonValueKind.Number || !wProp.TryGetInt32(out int w)) return null;
        if (!prop.TryGetProperty("height", out var hProp) || hProp.ValueKind != JsonValueKind.Number || !hProp.TryGetInt32(out int h)) return null;
        return new UiWindowBounds(x, y, w, h);
    }
}
