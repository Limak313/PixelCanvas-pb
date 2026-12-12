using System.Text.Json;
using PixelCanvas;
using Xunit;

namespace PixelCanvas.Tests;

public class PreferencesAndRecentTests
{
    [Fact]
    public void UiPreferencesFile_ReadsLegacyV1AndSanitizesV2()
    {
        using var temp = new TempDir();
        Assert.Equal(new UiPreferences(), UiPreferencesFile.Load(temp.Path));

        // 兼容 v1 仅语言设置
        File.WriteAllText(UiPreferencesFile.FilePath(temp.Path), JsonSerializer.Serialize(new
        {
            format = "pixelcanvas-ui-settings",
            version = 1,
            language = "en",
        }));
        var fromV1 = UiPreferencesFile.Load(temp.Path);
        Assert.Equal(UiLanguagePreference.En, fromV1.Language);
        Assert.Null(fromV1.WindowBounds);
        Assert.True(fromV1.LeftSidebarVisible);
        Assert.True(fromV1.ShowGrid);
        Assert.Equal(8, fromV1.ExportScale);
        Assert.Equal(35, fromV1.ReferenceOpacity);

        // 非法或越界字段回退/钳位
        File.WriteAllText(UiPreferencesFile.FilePath(temp.Path), JsonSerializer.Serialize(new
        {
            format = "pixelcanvas-ui-settings",
            version = 2,
            language = "zh-CN",
            windowBounds = new { x = 10, y = 20, width = 400, height = 300 },
            windowMaximized = true,
            leftSidebarVisible = false,
            rightSidebarVisible = false,
            bottomBarVisible = false,
            centerCanvas = true,
            showGrid = false,
            exportScale = 7,
            showReference = false,
            referenceOpacity = 250,
            onionSkin = true,
        }));
        var sanitized = UiPreferencesFile.Load(temp.Path);
        Assert.Equal(UiLanguagePreference.ZhCn, sanitized.Language);
        Assert.Null(sanitized.WindowBounds);
        Assert.True(sanitized.WindowMaximized);
        Assert.False(sanitized.LeftSidebarVisible);
        Assert.False(sanitized.RightSidebarVisible);
        Assert.False(sanitized.BottomBarVisible);
        Assert.True(sanitized.CenterCanvas);
        Assert.False(sanitized.ShowGrid);
        Assert.Equal(8, sanitized.ExportScale);
        Assert.False(sanitized.ShowReference);
        Assert.Equal(100, sanitized.ReferenceOpacity);
        Assert.True(sanitized.OnionSkin);

        // 超过 64 KiB 或非对象根均安全回退默认
        File.WriteAllText(UiPreferencesFile.FilePath(temp.Path), new string(' ', 70 * 1024));
        Assert.Equal(new UiPreferences(), UiPreferencesFile.Load(temp.Path));
        File.WriteAllText(UiPreferencesFile.FilePath(temp.Path), "[1,2,3]");
        Assert.Equal(new UiPreferences(), UiPreferencesFile.Load(temp.Path));
    }

    [Fact]
    public void UiPreferencesFile_FullRoundTripAndUpdatePreservesFields()
    {
        using var temp = new TempDir();
        var expected = new UiPreferences(
            Language: UiLanguagePreference.ZhCn,
            WindowBounds: new UiWindowBounds(120, 80, 1440, 900),
            WindowMaximized: false,
            LeftSidebarVisible: false,
            RightSidebarVisible: true,
            BottomBarVisible: false,
            CenterCanvas: true,
            ShowGrid: false,
            ExportScale: 16,
            ShowReference: false,
            ReferenceOpacity: 75,
            OnionSkin: true);

        UiPreferencesFile.Save(temp.Path, expected);
        Assert.Equal(expected, UiPreferencesFile.Load(temp.Path));

        // 仅切换语言时，不得覆盖窗口与边栏偏好
        UiPreferences updatedLang = UiPreferencesFile.Update(temp.Path, cur => cur with { Language = UiLanguagePreference.En });
        Assert.Equal(expected with { Language = UiLanguagePreference.En }, updatedLang);
        Assert.Equal(expected with { Language = UiLanguagePreference.En }, UiPreferencesFile.Load(temp.Path));

        // 仅更新布局时，保留语言偏好
        UiPreferences updatedLayout = UiPreferencesFile.Update(temp.Path, cur => cur with { ShowGrid = true, ExportScale = 4 });
        Assert.Equal(UiLanguagePreference.En, updatedLayout.Language);
        Assert.True(updatedLayout.ShowGrid);
        Assert.Equal(4, updatedLayout.ExportScale);
    }

    [Fact]
    public void UiPreferencesFile_ResolveWindowBounds_HandlesMultiMonitorAndDisconnectedScreens()
    {
        var primary = new ScreenRect(0, 0, 1920, 1040);
        var leftMonitor = new ScreenRect(-1920, 0, 1920, 1040);

        // 单屏正常范围内原样保留
        Assert.Equal(
            new UiWindowBounds(100, 80, 1280, 720),
            UiPreferencesFile.ResolveWindowBounds(new UiWindowBounds(100, 80, 1280, 720), new[] { primary }));

        // 左侧副屏负坐标有效
        Assert.Equal(
            new UiWindowBounds(-1600, 60, 1280, 720),
            UiPreferencesFile.ResolveWindowBounds(new UiWindowBounds(-1600, 60, 1280, 720), new[] { primary, leftMonitor }));

        // 副屏拔掉后原坐标完全在屏幕外 -> 返回 null 回退居中
        Assert.Null(UiPreferencesFile.ResolveWindowBounds(new UiWindowBounds(-1600, 60, 1280, 720), new[] { primary }));

        // 标题栏超出屏幕上沿太多 -> 拒绝
        Assert.Null(UiPreferencesFile.ResolveWindowBounds(new UiWindowBounds(100, -100, 1280, 720), new[] { primary }));

        // 尺寸大于当前工作区 -> 钳位到当前工作区
        var clamped = UiPreferencesFile.ResolveWindowBounds(new UiWindowBounds(100, 50, 2560, 1400), new[] { primary });
        Assert.NotNull(clamped);
        Assert.Equal(1920, clamped!.Width);
        Assert.Equal(1040, clamped.Height);
    }

    [Fact]
    public void RecentProjects_NormalizesDeduplicatesCapsAndFormatsLabels()
    {
        using var dir = new TempDir();
        Assert.Null(RecentProjects.NormalizePath(null));
        Assert.Null(RecentProjects.NormalizePath("   "));
        Assert.Null(RecentProjects.NormalizePath("relative\\art.pxproj"));
        Assert.Null(RecentProjects.NormalizePath(Path.Combine(dir.Path, "not-project.png")));

        var list = new List<string>();
        for (int i = 0; i < 12; i++)
        {
            string p = Path.Combine(dir.Path, $"art-{i:D2}.pxproj");
            list = RecentProjects.Add(list, p);
        }
        Assert.Equal(RecentProjects.MaxItems, list.Count);
        Assert.EndsWith("art-11.pxproj", list[0]);
        Assert.EndsWith("art-02.pxproj", list[^1]);

        // 重复添加已有项应置顶而不增加数量
        string existing = list[5];
        list = RecentProjects.Add(list, existing);
        Assert.Equal(RecentProjects.MaxItems, list.Count);
        Assert.Equal(existing, list[0]);

        // Windows 下不区分大小写去重
        if (OperatingSystem.IsWindows())
        {
            list = RecentProjects.Add(list, existing.ToUpperInvariant());
            Assert.Equal(RecentProjects.MaxItems, list.Count);
        }

        list = RecentProjects.Remove(list, existing);
        Assert.Equal(RecentProjects.MaxItems - 1, list.Count);
        Assert.DoesNotContain(existing, list);

        // 转义 & 助记符并附带父目录名
        string ampersandPath = Path.Combine(dir.Path, "Q&A", "hero&idle.pxproj");
        string label = RecentProjects.FormatMenuLabel(0, ampersandPath, new[] { ampersandPath });
        Assert.Contains("1. hero&&idle.pxproj", label);
        Assert.Contains("Q&&A", label);

        // 长文件名截断
        string longPath = Path.Combine(dir.Path, new string('a', 60) + ".pxproj");
        string longLabel = RecentProjects.FormatMenuLabel(0, longPath, new[] { longPath }, maxNameChars: 20);
        Assert.Contains("…", longLabel);
    }

    [Fact]
    public void RecentProjectsFile_RoundTripsAndHandlesCorruption()
    {
        using var settingsDir = new TempDir();
        using var workDir = new TempDir();
        Assert.Empty(RecentProjectsFile.Load(settingsDir.Path));

        string p1 = Path.Combine(workDir.Path, "one.pxproj");
        string p2 = Path.Combine(workDir.Path, "two.pxproj");
        RecentProjectsFile.Record(settingsDir.Path, p1);
        RecentProjectsFile.Record(settingsDir.Path, p2);
        RecentProjectsFile.Record(settingsDir.Path, p1);

        List<string> loaded = RecentProjectsFile.Load(settingsDir.Path);
        Assert.Equal(new[] { Path.GetFullPath(p1), Path.GetFullPath(p2) }, loaded);

        RecentProjectsFile.Remove(settingsDir.Path, p1);
        Assert.Equal(new[] { Path.GetFullPath(p2) }, RecentProjectsFile.Load(settingsDir.Path));

        RecentProjectsFile.Clear(settingsDir.Path);
        Assert.Empty(RecentProjectsFile.Load(settingsDir.Path));

        File.WriteAllText(RecentProjectsFile.FilePath(settingsDir.Path), "{bad json");
        Assert.Empty(RecentProjectsFile.Load(settingsDir.Path));
    }
}
