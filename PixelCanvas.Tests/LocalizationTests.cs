using System.Drawing;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using PixelCanvas;
using Xunit;

namespace PixelCanvas.Tests;

[Trait("Category", "UiHost")]
public class LocalizationTests
{
    private static readonly Regex CjkRegex = new(@"[\u4e00-\u9fff]", RegexOptions.Compiled);

    [Fact]
    public void UiText_EnglishCatalogHasNoAccidentalChineseCharacters()
    {
        UiLanguage previous = UiText.CurrentLanguage;
        try
        {
            UiText.CurrentLanguage = UiLanguage.En;
            foreach (PropertyInfo property in typeof(UiText).GetProperties(BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public))
            {
                if (property.PropertyType != typeof(string)) continue;
                if (property.Name is nameof(UiText.LanguageZhCn) or nameof(UiText.LanguageMenuToolTip)) continue;
                string value = (string)property.GetValue(null)!;
                Assert.False(string.IsNullOrWhiteSpace(value), $"UiText.{property.Name} is empty in English.");
                Assert.False(CjkRegex.IsMatch(value), $"UiText.{property.Name} still contains CJK text in English: {value}");
            }

            foreach (ToolKind tool in Enum.GetValues<ToolKind>())
            {
                Assert.DoesNotMatch(CjkRegex, UiText.ToolButtonName(tool));
                Assert.DoesNotMatch(CjkRegex, UiText.ToolStatusName(tool));
                Assert.DoesNotMatch(CjkRegex, UiText.ToolTipText(tool));
            }

            foreach (CanvasAnchor anchor in Enum.GetValues<CanvasAnchor>())
                Assert.DoesNotMatch(CjkRegex, UiText.ResizeCanvasAnchorName(anchor));

            Assert.DoesNotMatch(CjkRegex, UiText.RecentProjectMissing(@"C:\art\hero.pxproj"));
            Assert.DoesNotMatch(CjkRegex, UiText.StatusSelection(8, 6, 1, 2));
            Assert.DoesNotMatch(CjkRegex, UiText.ShapeFilled);
            Assert.DoesNotMatch(CjkRegex, UiText.GroupPreview);
            Assert.DoesNotMatch(CjkRegex, UiText.PreviewModeFit);
            Assert.DoesNotMatch(CjkRegex, UiText.PaletteOpenFilter);
            Assert.DoesNotMatch(CjkRegex, UiText.PaletteSaveFilter);

            foreach (var label in UiText.PresetsFormLabels()) Assert.DoesNotMatch(CjkRegex, label);
            foreach (var (keys, action) in UiText.ShortcutsModeItems()
                         .Concat(UiText.ShortcutsToolItems())
                         .Concat(UiText.ShortcutsEditItems())
                         .Concat(UiText.ShortcutsLayerItems())
                         .Concat(UiText.ShortcutsFileItems()))
            {
                Assert.DoesNotMatch(CjkRegex, keys);
                Assert.DoesNotMatch(CjkRegex, action);
            }
        }
        finally
        {
            UiText.CurrentLanguage = previous;
        }
    }

    [Fact]
    public void MainForm_HotSwitchesBetweenChineseAndEnglishWithoutDirtyingCanvas()
    {
        UiLanguage previous = UiText.CurrentLanguage;
        UiTestSupport.RunInSta(() =>
        {
            try
            {
                UiText.CurrentLanguage = UiLanguage.En;
                using var form = new MainForm(16, 16);
                form.CreateControl();

                Assert.Equal("PixelCanvas - Untitled", form.Text);
                Assert.Equal("Segoe UI", form.Font.FontFamily.Name);
                AssertNoUnexpectedChineseControls(form);

                var placementCombo = UiTestSupport.Field<ComboBox>(form, "_placementCombo");
                placementCombo.SelectedIndex = 1;
                var sizeCombo = UiTestSupport.Field<ComboBox>(form, "_sizeCombo");
                int sizeIndexBefore = sizeCombo.SelectedIndex;

                // Switch to Chinese in place without saving to disk or dirtying the canvas.
                form.SetLanguagePreference(UiLanguagePreference.ZhCn, save: false);
                Assert.Equal("PixelCanvas - 未命名", form.Text);
                Assert.Equal("Microsoft YaHei UI", form.Font.FontFamily.Name);
                Assert.Equal(1, placementCombo.SelectedIndex);
                Assert.Equal("居中", placementCombo.SelectedItem);
                Assert.Equal(sizeIndexBefore, sizeCombo.SelectedIndex);
                Assert.False(UiTestSupport.Field<bool>(form, "_dirty"));
                Assert.Equal("检查更新", UiTestSupport.Field<LinkLabel>(form, "_updateLink").Text);
                Assert.Equal("中文 ▾", UiTestSupport.Field<LinkLabel>(form, "_languageLink").Text);
                AssertStatusBarLabelsFitText(form);

                // Switch back to English and verify all controls update cleanly.
                form.SetLanguagePreference(UiLanguagePreference.En, save: false);
                Assert.Equal("PixelCanvas - Untitled", form.Text);
                Assert.Equal("Segoe UI", form.Font.FontFamily.Name);
                Assert.Equal(1, placementCombo.SelectedIndex);
                Assert.Equal("Center", placementCombo.SelectedItem);
                Assert.Equal(sizeIndexBefore, sizeCombo.SelectedIndex);
                Assert.False(UiTestSupport.Field<bool>(form, "_dirty"));
                Assert.Equal("Updates", UiTestSupport.Field<LinkLabel>(form, "_updateLink").Text);
                Assert.Equal("EN ▾", UiTestSupport.Field<LinkLabel>(form, "_languageLink").Text);
                AssertStatusBarLabelsFitText(form);
                AssertNoUnexpectedChineseControls(form);

                // 最近工程菜单（空状态 & 有工程状态）在中英文下均应正确本地化
                form.RebuildRecentProjectsMenu();
                var recentMenu = UiTestSupport.Field<ContextMenuStrip>(form, "_recentMenu");
                Assert.Single(recentMenu.Items);
                Assert.DoesNotMatch(CjkRegex, recentMenu.Items[0].Text!);

                form.RecordRecentProject(@"C:\art\hero.pxproj");
                form.RebuildRecentProjectsMenu();
                Assert.Equal(3, recentMenu.Items.Count);
                Assert.DoesNotMatch(CjkRegex, recentMenu.Items[0].Text!);
                Assert.DoesNotMatch(CjkRegex, recentMenu.Items[2].Text!);
            }
            finally
            {
                UiText.CurrentLanguage = previous;
            }
        });
    }

    [Fact]
    public void FrameTimeline_RendersInBothLanguages()
    {
        UiLanguage previous = UiText.CurrentLanguage;
        UiTestSupport.RunInSta(() =>
        {
            try
            {
                using var timeline = new FrameTimeline();
                var frames = new List<AnimationFrame> { new(new List<Layer> { new("Layer 1", new PixelGrid(8, 8)) }) };
                timeline.UpdateFrames(frames, 0);

                foreach (var lang in new[] { UiLanguage.ZhCn, UiLanguage.En })
                {
                    UiText.CurrentLanguage = lang;
                    timeline.ApplyLocalization();
                    using var bmp = new Bitmap(160, 84);
                    using var g = Graphics.FromImage(bmp);
                    var paintMethod = typeof(FrameTimeline).GetMethod("OnPaint", BindingFlags.Instance | BindingFlags.NonPublic)!;
                    paintMethod.Invoke(timeline, new object[] { new PaintEventArgs(g, new Rectangle(0, 0, 160, 84)) });
                }
            }
            finally
            {
                UiText.CurrentLanguage = previous;
            }
        });
    }

    [Fact]
    public void MainForm_EdgeTogglesHideAndRestoreLeftRightAndBottomBars()
    {
        UiLanguage previous = UiText.CurrentLanguage;
        UiTestSupport.RunInSta(() =>
        {
            try
            {
                UiText.CurrentLanguage = UiLanguage.ZhCn;
                using var form = new MainForm(16, 16);
                form.CreateControl();
                form.PerformLayout();

                var leftDock = UiTestSupport.Field<Panel>(form, "_leftDock");
                var rightDock = UiTestSupport.Field<Panel>(form, "_rightDock");
                var bottomDock = UiTestSupport.Field<Panel>(form, "_bottomDock");
                var leftToggle = Assert.IsType<PixelEdgeToggle>(UiTestSupport.Field<Control>(form, "_leftHandle"));
                var rightToggle = Assert.IsType<PixelEdgeToggle>(UiTestSupport.Field<Control>(form, "_rightHandle"));
                var bottomToggle = Assert.IsType<PixelEdgeToggle>(UiTestSupport.Field<Control>(form, "_bottomHandle"));

                Assert.Same(leftDock, leftToggle.Parent);
                Assert.Same(rightDock, rightToggle.Parent);
                Assert.Same(bottomDock, bottomToggle.Parent);
                Assert.True(leftToggle.PanelVisible);
                Assert.True(rightToggle.PanelVisible);
                Assert.True(bottomToggle.PanelVisible);
                Assert.Equal("隐藏下边栏（序列帧）", bottomToggle.AccessibleName);
                Assert.True(bottomDock.Height > bottomToggle.Height);

                UiTestSupport.Invoke(bottomToggle, "OnClick", EventArgs.Empty);
                Assert.False(bottomToggle.PanelVisible);
                Assert.Equal(bottomToggle.Height, bottomDock.Height);
                Assert.Equal("显示下边栏（序列帧）", bottomToggle.AccessibleName);

                // 进出沉浸模式后保持用户已隐藏的下边栏状态。
                UiTestSupport.Invoke(form, "ToggleImmersive");
                Assert.True(UiTestSupport.Field<bool>(form, "_immersive"));
                UiTestSupport.Invoke(form, "ToggleImmersive");
                Assert.False(UiTestSupport.Field<bool>(form, "_immersive"));
                Assert.False(bottomToggle.PanelVisible);

                form.SetLanguagePreference(UiLanguagePreference.En, save: false);
                Assert.Equal("Show Timeline Bar", bottomToggle.AccessibleName);

                UiTestSupport.Invoke(bottomToggle, "OnClick", EventArgs.Empty);
                Assert.True(bottomToggle.PanelVisible);
                Assert.True(bottomDock.Height > bottomToggle.Height);
                Assert.Equal("Hide Timeline Bar", bottomToggle.AccessibleName);

                UiTestSupport.Invoke(leftToggle, "OnClick", EventArgs.Empty);
                UiTestSupport.Invoke(rightToggle, "OnClick", EventArgs.Empty);
                Assert.False(leftToggle.PanelVisible);
                Assert.False(rightToggle.PanelVisible);
                Assert.Equal(leftToggle.Width, leftDock.Width);
                Assert.Equal(rightToggle.Width, rightDock.Width);

                var leftViewport = Assert.IsType<PixelSidebarViewport>(UiTestSupport.Field<Panel>(form, "_leftSidebar"));
                var rightViewport = Assert.IsType<PixelSidebarViewport>(UiTestSupport.Field<Panel>(form, "_rightSidebar"));
                Assert.False(leftViewport.AutoScroll);
                Assert.False(leftViewport.Content.AutoScroll);
                Assert.False(rightViewport.AutoScroll);
                Assert.False(rightViewport.Content.AutoScroll);
                leftViewport.ScrollBy(100);
                Assert.InRange(leftViewport.ScrollOffset, 0, leftViewport.MaxScroll);
                leftViewport.ScrollTo(-50);
                Assert.Equal(0, leftViewport.ScrollOffset);
            }
            finally
            {
                UiText.CurrentLanguage = previous;
            }
        });
    }

    private static void AssertStatusBarLabelsFitText(MainForm form)
    {
        form.PerformLayout();
        foreach (string field in new[] { "_updateLink", "_languageLink", "_statusHint" })
        {
            var control = UiTestSupport.Field<Control>(form, field);
            int measured = TextRenderer.MeasureText(control.Text, control.Font).Width;
            Assert.True(control.Width >= measured,
                $"Status bar control {field} ('{control.Text}') width {control.Width} is narrower than measured text {measured}.");
        }
    }

    private static void AssertNoUnexpectedChineseControls(Control root)
    {
        foreach (Control control in EnumerateControls(root))
        {
            if (!string.IsNullOrEmpty(control.Text))
            {
                Assert.False(
                    CjkRegex.IsMatch(control.Text),
                    $"Control {control.GetType().Name} still displays CJK text in English mode: '{control.Text}'");
            }
            if (!string.IsNullOrEmpty(control.AccessibleName))
            {
                Assert.False(
                    CjkRegex.IsMatch(control.AccessibleName),
                    $"Control {control.GetType().Name} has CJK AccessibleName in English mode: '{control.AccessibleName}'");
            }
            if (control is ComboBox combo)
            {
                foreach (object item in combo.Items)
                {
                    string text = item?.ToString() ?? "";
                    Assert.False(CjkRegex.IsMatch(text), $"ComboBox item contains CJK text in English mode: '{text}'");
                }
            }
        }
    }

    private static IEnumerable<Control> EnumerateControls(Control parent)
    {
        foreach (Control child in parent.Controls)
        {
            yield return child;
            foreach (Control nested in EnumerateControls(child)) yield return nested;
        }
    }
}
