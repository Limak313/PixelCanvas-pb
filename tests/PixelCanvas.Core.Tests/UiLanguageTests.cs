using System.Globalization;
using PixelCanvas;
using Xunit;

namespace PixelCanvas.Tests;

public class UiLanguageTests
{
    [Theory]
    [InlineData("auto", UiLanguagePreference.Auto)]
    [InlineData("SYSTEM", UiLanguagePreference.Auto)]
    [InlineData("zh", UiLanguagePreference.ZhCn)]
    [InlineData("zh-CN", UiLanguagePreference.ZhCn)]
    [InlineData("zh_TW", UiLanguagePreference.ZhCn)]
    [InlineData("en", UiLanguagePreference.En)]
    [InlineData("en-US", UiLanguagePreference.En)]
    [InlineData("invalid", UiLanguagePreference.Auto)]
    [InlineData(null, UiLanguagePreference.Auto)]
    public void ParsePreference_NormalizesKnownValuesAndFallsBackToAuto(string? raw, UiLanguagePreference expected)
    {
        Assert.Equal(expected, UiLanguageResolver.ParsePreference(raw));
    }

    [Fact]
    public void Resolve_UsesSystemCultureWhenAuto()
    {
        Assert.Equal(UiLanguage.ZhCn, UiLanguageResolver.Resolve(UiLanguagePreference.Auto, new CultureInfo("zh-CN")));
        Assert.Equal(UiLanguage.ZhCn, UiLanguageResolver.Resolve(UiLanguagePreference.Auto, new CultureInfo("zh-TW")));
        Assert.Equal(UiLanguage.En, UiLanguageResolver.Resolve(UiLanguagePreference.Auto, new CultureInfo("en-US")));
        Assert.Equal(UiLanguage.En, UiLanguageResolver.Resolve(UiLanguagePreference.Auto, new CultureInfo("ja-JP")));
    }

    [Fact]
    public void Resolve_RespectsSavedPreferenceAndEnvironmentOverride()
    {
        var zh = new CultureInfo("zh-CN");
        var en = new CultureInfo("en-US");

        Assert.Equal(UiLanguage.En, UiLanguageResolver.Resolve(UiLanguagePreference.En, zh));
        Assert.Equal(UiLanguage.ZhCn, UiLanguageResolver.Resolve(UiLanguagePreference.ZhCn, en));
        Assert.Equal(UiLanguage.En, UiLanguageResolver.Resolve(UiLanguagePreference.ZhCn, zh, envOverride: "en-US"));
        Assert.Equal(UiLanguage.ZhCn, UiLanguageResolver.Resolve(UiLanguagePreference.En, en, envOverride: "zh-CN"));
        Assert.Equal(UiLanguage.En, UiLanguageResolver.Resolve(UiLanguagePreference.ZhCn, en, envOverride: "auto"));
        // Invalid env override is ignored in favor of saved preference.
        Assert.Equal(UiLanguage.En, UiLanguageResolver.Resolve(UiLanguagePreference.En, zh, envOverride: "bogus"));
    }

    [Fact]
    public void PreferencesFile_RoundTripsAndHandlesMissingOrCorruptFiles()
    {
        using var temp = new TempDir();
        Assert.Equal(UiLanguagePreference.Auto, UiPreferencesFile.Load(temp.Path).Language);

        UiPreferencesFile.Save(temp.Path, new UiPreferences(UiLanguagePreference.En));
        Assert.Equal(UiLanguagePreference.En, UiPreferencesFile.Load(temp.Path).Language);

        UiPreferencesFile.Save(temp.Path, new UiPreferences(UiLanguagePreference.ZhCn));
        Assert.Equal(UiLanguagePreference.ZhCn, UiPreferencesFile.Load(temp.Path).Language);

        File.WriteAllText(UiPreferencesFile.FilePath(temp.Path), "{not valid json");
        Assert.Equal(UiLanguagePreference.Auto, UiPreferencesFile.Load(temp.Path).Language);
    }
}
