using System.Drawing;
using System.Windows.Forms;
using Xunit;

namespace PixelCanvas.Tests;

[Trait("Category", "UiHost")]
public sealed class PreviewWindowTests
{
    [Fact]
    public void PopOutSharesPixelsButHasIndependentScaleAndLifetime() => UiTestSupport.RunInSta(() =>
    {
        using var form = new MainForm(4, 4);
        var sidebar = UiTestSupport.Field<CanvasPreviewControl>(form, "_previewControl");
        var open = sidebar.Parent!.Controls.OfType<Button>().Single(b => b.Text == UiText.PopOutPreview);
        UiTestSupport.Invoke(open, "OnClick", EventArgs.Empty);
        var window = Assert.IsType<PreviewWindow>(Assert.Single(form.OwnedForms));
        UiTestSupport.Invoke(sidebar, "OnDoubleClick", EventArgs.Empty);
        Assert.Same(window, Assert.Single(form.OwnedForms));
        var view = UiTestSupport.Field<CanvasPreviewControl>(window, "_view");
        Assert.False(UiTestSupport.Field<Button>(window, "_play").Enabled);
        Assert.True(view.FitMode);
        Assert.False(sidebar.FitMode);
        var info = UiTestSupport.Field<Label>(window, "_info");
        string before = info.Text;
        window.ClientSize += new Size(80, 80);
        Assert.NotEqual(before, info.Text);
        UiTestSupport.Field<Button>(window, "_mode").PerformClick();
        Assert.False(view.FitMode);
        Assert.StartsWith("1:1", info.Text);
        UiTestSupport.Handle(form, new { action = "paint", arguments = new { pixels = new[] { new { x = 0, y = 0, color = "#FF0000" } } } });
        Assert.Same(sidebar.CurrentBitmap, view.CurrentBitmap);
        using var bmp = new Bitmap(view.Width, view.Height);
        view.DrawToBitmap(bmp, view.ClientRectangle);
        var (rect, _) = CanvasPreviewControl.ComputeDrawRect(new Size(4, 4), view.ClientRectangle, false);
        Assert.Equal(Color.Red.ToArgb(), bmp.GetPixel(rect.X, rect.Y).ToArgb());
        window.Close();
        Assert.Empty(form.OwnedForms);
        Assert.Equal(Color.Red.ToArgb(), sidebar.CurrentBitmap!.GetPixel(0, 0).ToArgb());
        UiTestSupport.Invoke(sidebar, "OnDoubleClick", EventArgs.Empty);
        var reopened = Assert.Single(form.OwnedForms);
        form.Dispose();
        Assert.True(reopened.IsDisposed);
    });

    [Fact]
    public void PreviewPlaybackLeavesEditorOnActiveFrame() => UiTestSupport.RunInSta(() =>
    {
        using var form = new MainForm(4, 4);
        UiTestSupport.Invoke(form, "ShowPreviewWindow");
        var window = Assert.Single(form.OwnedForms);
        var play = UiTestSupport.Field<Button>(window, "_play");
        var view = UiTestSupport.Field<CanvasPreviewControl>(window, "_view");
        UiTestSupport.Handle(form, new { action = "add_frame", arguments = new { copy = false } });
        UiTestSupport.Handle(form, new { action = "paint", arguments = new { pixels = new[] { new { x = 0, y = 0, color = "#0000FF" } } } });
        UiTestSupport.Handle(form, new { action = "select_frame", arguments = new { frame = 0 } });
        play.PerformClick();
        form.AdvancePreviewPlayback(150);
        Assert.Equal(UiText.FrameStop, play.Text);
        Assert.Equal(0, form.Session.Document.ActiveFrame);
        Assert.Equal(Color.Blue.ToArgb(), view.CurrentBitmap!.GetPixel(0, 0).ToArgb());
        Assert.Contains("2/2", UiTestSupport.Field<Label>(window, "_info").Text);
        UiTestSupport.Invoke(form, "ToggleAnimation");
        Assert.False(play.Enabled);
        UiTestSupport.Invoke(form, "ToggleAnimation");
        Assert.True(play.Enabled);
        Assert.Equal(UiText.FramePlay, play.Text);
    });

    [Fact]
    public void OpenWindowTracksLanguageChanges() => UiTestSupport.RunInSta(() =>
    {
        var previous = UiText.CurrentPreference;
        try
        {
            using var form = new MainForm(8, 8);
            form.SetLanguagePreference(UiLanguagePreference.ZhCn, save: false);
            UiTestSupport.Invoke(form, "ShowPreviewWindow");
            var window = Assert.Single(form.OwnedForms);
            Assert.Contains("实时预览", window.Text);
            form.SetLanguagePreference(UiLanguagePreference.En, save: false);
            Assert.Contains("Live Preview", window.Text);
            Assert.Equal("Fit", UiTestSupport.Field<Button>(window, "_mode").Text);
            Assert.Equal("Play", UiTestSupport.Field<Button>(window, "_play").Text);
        }
        finally { UiText.SetPreference(previous, save: false); }
    });
}
