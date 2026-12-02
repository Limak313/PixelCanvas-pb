using System.Globalization;
using System.Text.Json;

namespace PixelCanvas;

/// <summary>用户可选的界面语言偏好：跟随系统、简体中文或英文。</summary>
public enum UiLanguagePreference
{
    Auto = 0,
    ZhCn = 1,
    En = 2,
}

/// <summary>解析后的实际界面显示语言。</summary>
public enum UiLanguage
{
    ZhCn = 0,
    En = 1,
}

/// <summary>语言偏好解析与回退规则：环境变量 > 用户配置 > 系统区域设置。</summary>
internal static class UiLanguageResolver
{
    internal const string LanguageEnv = "PIXELCANVAS_LANG";

    internal static UiLanguagePreference? TryParsePreference(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        string normalized = value.Trim().Replace('_', '-').ToLowerInvariant();
        if (normalized is "auto" or "system" or "default") return UiLanguagePreference.Auto;
        if (normalized == "zh" || normalized.StartsWith("zh-", StringComparison.Ordinal)) return UiLanguagePreference.ZhCn;
        if (normalized == "en" || normalized.StartsWith("en-", StringComparison.Ordinal)) return UiLanguagePreference.En;
        return null;
    }

    internal static UiLanguagePreference ParsePreference(string? value) =>
        TryParsePreference(value) ?? UiLanguagePreference.Auto;

    internal static string FormatPreference(UiLanguagePreference preference) => preference switch
    {
        UiLanguagePreference.ZhCn => "zh-CN",
        UiLanguagePreference.En => "en",
        _ => "auto",
    };

    internal static UiLanguage FromCulture(CultureInfo? culture)
    {
        CultureInfo effective = culture ?? CultureInfo.CurrentUICulture;
        return string.Equals(effective.TwoLetterISOLanguageName, "zh", StringComparison.OrdinalIgnoreCase)
            ? UiLanguage.ZhCn
            : UiLanguage.En;
    }

    internal static UiLanguage Resolve(
        UiLanguagePreference preference,
        CultureInfo? systemCulture = null,
        string? envOverride = null)
    {
        UiLanguagePreference? fromEnv = TryParsePreference(envOverride);
        UiLanguagePreference effective = fromEnv ?? preference;
        return effective switch
        {
            UiLanguagePreference.ZhCn => UiLanguage.ZhCn,
            UiLanguagePreference.En => UiLanguage.En,
            _ => FromCulture(systemCulture),
        };
    }
}

/// <summary>桌面 UI 偏好设置（当前包含界面语言）。</summary>
internal sealed record UiPreferences(UiLanguagePreference Language = UiLanguagePreference.Auto);

/// <summary>桌面 UI 偏好的轻量原子持久化（ui-settings.json）。</summary>
internal static class UiPreferencesFile
{
    internal static string FilePath(string root) => Path.Combine(root, "ui-settings.json");

    internal static UiPreferences Load(string root)
    {
        string path = FilePath(root);
        try
        {
            if (!File.Exists(path)) return new UiPreferences();
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length > 64 * 1024) return new UiPreferences();
            using var document = JsonDocument.Parse(stream);
            var rootNode = document.RootElement;
            if (rootNode.ValueKind != JsonValueKind.Object) return new UiPreferences();
            string? raw = rootNode.TryGetProperty("language", out var langNode) && langNode.ValueKind == JsonValueKind.String
                ? langNode.GetString()
                : null;
            return new UiPreferences(UiLanguageResolver.ParsePreference(raw));
        }
        catch (IOException) { return new UiPreferences(); }
        catch (JsonException) { return new UiPreferences(); }
        catch (UnauthorizedAccessException) { return new UiPreferences(); }
    }

    internal static void Save(string root, UiPreferences preferences)
    {
        Directory.CreateDirectory(root);
        AtomicFile.WriteText(FilePath(root), JsonSerializer.Serialize(new
        {
            format = "pixelcanvas-ui-settings",
            version = 1,
            language = UiLanguageResolver.FormatPreference(preferences.Language),
        }));
    }
}
