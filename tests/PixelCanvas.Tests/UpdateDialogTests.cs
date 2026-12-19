using System.Windows.Forms;
using Xunit;

namespace PixelCanvas.Tests;

public class UpdateDialogTests
{
    [Theory]
    [InlineData(UiLanguage.En)]
    [InlineData(UiLanguage.ZhCn)]
    public void CompactUpdateKeepsActionsVisible(UiLanguage language) => UiTestSupport.RunInSta(() =>
    {
        var previous = UiText.CurrentLanguage;
        try
        {
            UiText.CurrentLanguage = language;
            using var dialog = new UpdateDialog(Info(), "1.3.0", true);
            dialog.MaximumSize = new Size(1600, 440);
            dialog.Show();
            Application.DoEvents();
            foreach (var action in new[] { dialog.AcceptButton, dialog.CancelButton })
            {
                var button = Assert.IsAssignableFrom<Button>(action);
                var bounds = dialog.RectangleToClient(button.RectangleToScreen(button.ClientRectangle));
                Assert.True(dialog.ClientRectangle.Contains(bounds), button.Text);
                Assert.True(button.Height >= button.Font.Height);
            }
            Assert.False(dialog.HorizontalScroll.Visible);
        }
        finally { UiText.CurrentLanguage = previous; }
    });

    private static UpdateInfo Info() => new UpdateInfo(
        "1.1.0",
        "v1.1.0",
        new Uri("https://github.com/Limak313/PixelCanvas-pb/releases/tag/v1.1.0"),
        "Release notes",
        new UpdateAsset(
            "PixelCanvas-1.1.0-win-x64-setup.exe",
            new Uri("https://example.test/PixelCanvas-1.1.0-win-x64-setup.exe"),
            new Uri("https://example.test/PixelCanvas-1.1.0-win-x64-setup.exe.sha256"),
            59538481));

    [Theory]
    [InlineData(UiLanguage.ZhCn, "下载并安装", "稍后")]
    [InlineData(UiLanguage.En, "Download & Install", "Later")]
    public void Dialog_ReflectsAutoCheckAndOffersInstall(UiLanguage language, string installText, string laterText)
    {
        UiLanguage previous = UiText.CurrentLanguage;
        try
        {
            UiText.CurrentLanguage = language;
            using var dialog = new UpdateDialog(Info(), "1.0.47", autoCheck: false);
            dialog.CreateControl();
            Assert.False(dialog.AutoCheck);
            Assert.NotNull(FindButton(dialog, installText));
            Assert.NotNull(FindButton(dialog, laterText));
        }
        finally
        {
            UiText.CurrentLanguage = previous;
        }
    }

    [Fact]
    public void Dialog_CanPreserveAutoCheckEnabled()
    {
        using var dialog = new UpdateDialog(Info(), "1.0.47", autoCheck: true);
        dialog.CreateControl();
        Assert.True(dialog.AutoCheck);
    }

    [Theory]
    [InlineData(UiLanguage.ZhCn, "下载并安装", "关闭")]
    [InlineData(UiLanguage.En, "Download & Install", "Close")]
    public void Dialog_UpToDateModeAllowsSettingsWithoutInstallButton(UiLanguage language, string installText, string closeText)
    {
        UiLanguage previous = UiText.CurrentLanguage;
        try
        {
            UiText.CurrentLanguage = language;
            using var dialog = new UpdateDialog(null, "1.1.0", autoCheck: true);
            dialog.CreateControl();
            Assert.True(dialog.AutoCheck);
            Assert.Null(FindButton(dialog, installText));
            Assert.NotNull(FindButton(dialog, closeText));
        }
        finally
        {
            UiText.CurrentLanguage = previous;
        }
    }

    private static Button? FindButton(Control parent, string text)
    {
        foreach (Control control in parent.Controls)
        {
            if (control is Button button && button.Text == text) return button;
            var nested = FindButton(control, text);
            if (nested is not null) return nested;
        }
        return null;
    }
}
