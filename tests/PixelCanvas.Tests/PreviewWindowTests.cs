using System.Drawing;
using System.Windows.Forms;
using Xunit;

namespace PixelCanvas.Tests;

[Trait("Category", "UiHost")]
public sealed class PreviewWindowTests
{
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern int GetWindowLongW(nint window, int index);

    [Fact]
    public void PreviewScanlinesMatchGdiForAllAlphaValues() => UiTestSupport.RunInSta(() =>
    {
        using var source = new Bitmap(256, 256);
        using var reference = new Bitmap(256, 256, System.Drawing.Imaging.PixelFormat.Format32bppRgb);
        for (int y = 0; y < 256; y++)
        for (int x = 0; x < 256; x++)
        {
            source.SetPixel(x, y, Color.FromArgb(y, x, 255 - x, x ^ y));
            reference.SetPixel(x, y, ((x / 4 + y / 4) & 1) == 0 ? Color.FromArgb(204, 204, 204) : Color.White);
        }
        using (var g = Graphics.FromImage(reference))
            g.DrawImageUnscaled(source, 0, 0);
        for (int y = 0; y < 256; y++)
        for (int x = 0; x < 256; x++)
            Assert.Equal(reference.GetPixel(x, y).ToArgb(),
                CanvasPreviewControl.OverChecker(source.GetPixel(x, y).ToArgb(), x, y));
    });

    [Fact]
    public void PreviewScanlinesSubmitOnlyTheRequestedTileToTheDeviceContext() => UiTestSupport.RunInSta(() =>
    {
        using var source = new Bitmap(257, 131);
        for (int y = 0; y < source.Height; y++)
        for (int x = 0; x < source.Width; x++)
            source.SetPixel(x, y, Color.FromArgb((x + 3 * y) & 255, x & 255, y, 127));

        using var view = new CanvasPreviewControl { Size = new Size(119, 83) };
        view.SetLiveSource(() => source);
        var (dest, _) = CanvasPreviewControl.ComputeDrawRect(source.Size, view.ClientRectangle, false);
        var tile = new Rectangle(dest.Left + 7, dest.Top + 3, 37, 23);
        using var expected = new Bitmap(view.Width, view.Height);
        view.DrawToBitmap(expected, view.ClientRectangle);
        using var actual = new Bitmap(view.Width, view.Height, System.Drawing.Imaging.PixelFormat.Format32bppRgb);
        using (var graphics = Graphics.FromImage(actual))
        {
            graphics.Clear(Color.Magenta);
            var dc = graphics.GetHdc();
            try { Assert.True((bool)UiTestSupport.Invoke(view, "TryDrawScanlines", dc, source, dest, tile)); }
            finally { graphics.ReleaseHdc(dc); }
        }
        for (int y = 0; y < actual.Height; y++)
        for (int x = 0; x < actual.Width; x++)
        {
            var pixel = tile.Contains(x, y) ? expected.GetPixel(x, y) : Color.Magenta;
            Assert.Equal(pixel.ToArgb(), actual.GetPixel(x, y).ToArgb());
        }
    });

    [Fact]
    public void DrawingWindowsUseDesktopCompositionPolicy() => UiTestSupport.RunInSta(() =>
    {
        using var form = new MainForm(32, 32);
        form.Show();
        UiTestSupport.Invoke(form, "ShowPreviewWindow");
        var preview = Assert.IsType<PreviewWindow>(Assert.Single(form.OwnedForms));
        Control[] controls =
        [
            UiTestSupport.Field<CanvasControl>(form, "_canvas"),
            UiTestSupport.Field<CanvasPreviewControl>(form, "_previewControl"),
            UiTestSupport.Field<CanvasPreviewControl>(preview, "_view")
        ];
        bool background = CanvasWindowStyle.IsBackgroundDesktop();
        foreach (var control in controls)
        {
            Assert.True(control.IsHandleCreated);
            Assert.Equal(background, (GetWindowLongW(control.Handle, -20) & 0x02000000) != 0);
        }
    });

    [Theory]
    [InlineData(false, 0x100)]
    [InlineData(true, 0x02000100)]
    public void BackgroundCompositionPreservesExistingWindowStyles(bool background, int expected)
    {
        var parameters = new CreateParams { ExStyle = 0x100, Style = 42 };
        Assert.Same(parameters, CanvasWindowStyle.ForDesktop(parameters, background));
        Assert.Equal(expected, CanvasWindowStyle.ForDesktop(parameters, background).ExStyle);
        Assert.Equal(42, parameters.Style);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CompactWindowsKeepCommandsAccessible(bool english) => UiTestSupport.RunInSta(() =>
    {
        var previous = UiText.CurrentPreference;
        try
        {
            using var form = new MainForm();
            form.SetLanguagePreference(english ? UiLanguagePreference.En : UiLanguagePreference.ZhCn, save: false);
            form.Show();
            form.Size = form.MinimumSize;
            Application.DoEvents();
            foreach (string name in new[] { "_commandBar", "_frameCommands" })
            {
                var bar = UiTestSupport.Field<FlowLayoutPanel>(form, name);
                Assert.False(bar.HorizontalScroll.Visible || bar.VerticalScroll.Visible);
                foreach (Control control in bar.Controls)
                {
                    Assert.True(bar.ClientRectangle.Contains(control.Bounds), control.Text);
                    foreach (Control field in control.Controls)
                        Assert.True(control.ClientRectangle.Contains(field.Bounds), field.Text);
                }
            }
            var timeline = UiTestSupport.Field<FrameTimeline>(form, "_timeline");
            Assert.True(timeline.Height <= timeline.Parent!.ClientSize.Height);
            var workspace = UiTestSupport.Field<Panel>(form, "_canvasPanel");
            Assert.True(workspace.Width >= 200 && workspace.Height >= 150);
            Assert.False(workspace.VerticalScroll.Visible || workspace.HorizontalScroll.Visible);
            UiTestSupport.Invoke(form, "ShowPreviewWindow");
            var preview = Assert.IsType<PreviewWindow>(Assert.Single(form.OwnedForms));
            preview.Size = preview.MinimumSize;
            Application.DoEvents();
            Assert.True(UiTestSupport.Field<CanvasPreviewControl>(preview, "_view").Height >= 80);
            foreach (string name in new[] { "_play", "_mode" })
            {
                var button = UiTestSupport.Field<Button>(preview, name);
                Assert.True(button.Parent!.ClientRectangle.Contains(button.Bounds));
                Assert.True(button.Height >= button.Font.Height);
                Assert.True(button.Width >= TextRenderer.MeasureText(button.Text, button.Font).Width);
            }
        }
        finally { UiText.SetPreference(previous, save: false); }
    });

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

    [Theory]
    [InlineData(257, 131, 119, 83, false)]
    [InlineData(257, 131, 179, 181, true)]
    [InlineData(31, 23, 134, 110, true)]
    [InlineData(31, 23, 134, 110, false)]
    public void LocalPreviewUpdatesCoverAllChangedPixels(int width, int height, int w, int h, bool fit)
        => UiTestSupport.RunInSta(() =>
    {
        using var source = new Bitmap(width, height);
        using var view = new CanvasPreviewControl { Size = new Size(w, h), FitMode = fit };
        view.SetLiveSource(() => source);
        _ = view.Handle;
        var dirty = new List<Rectangle>();
        view.Invalidated += (_, e) => dirty.Add(e.InvalidRect);
        using var current = new Bitmap(w, h);
        using var expected = new Bitmap(w, h);
        view.DrawToBitmap(current, view.ClientRectangle);
        foreach (var point in new[] { Point.Empty, new Point(width / 2, height / 2), new Point(width - 5, height - 5) })
        {
            var region = new Rectangle(point, new Size(5, 5));
            foreach (int alpha in new[] { 1, 128, 255, 0 })
            {
                for (int y = region.Top; y < region.Bottom; y++)
                    for (int x = region.Left; x < region.Right; x++)
                        source.SetPixel(x, y, Color.FromArgb(alpha, 40, 190, 70));
                dirty.Clear();
                view.InvalidatePixels(region);
                var clip = Assert.Single(dirty);
                Assert.True(clip.Width < w && clip.Height < h);
                using (var g = Graphics.FromImage(current))
                {
                    g.SetClip(clip);
                    using var e = new PaintEventArgs(g, clip);
                    UiTestSupport.Invoke(view, "OnPaint", e);
                }
                view.DrawToBitmap(expected, view.ClientRectangle);
                for (int y = 0; y < h; y++)
                    for (int x = 0; x < w; x++)
                        Assert.Equal(expected.GetPixel(x, y), current.GetPixel(x, y));
            }
        }
        dirty.Clear();
        view.InvalidatePixels(Rectangle.Empty);
        Assert.Equal(view.ClientRectangle, Assert.Single(dirty));
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PreviewRepaintsMarginsAndClearsRemovedSource(bool fit) => UiTestSupport.RunInSta(() =>
    {
        using var view = new CanvasPreviewControl { Size = new Size(127, 83), FitMode = fit };
        using var source = new Bitmap(31, 19);
        using (var g = Graphics.FromImage(source)) g.Clear(Color.FromArgb(117, 59, 101, 213));
        Bitmap? live = source;
        view.SetLiveSource(() => live);
        using var target = new Bitmap(view.Width, view.Height);
        using var expected = new Bitmap(view.Width, view.Height);
        using (var g = Graphics.FromImage(target)) g.Clear(Color.Magenta);
        foreach (var frame in new Bitmap?[] { source, null, source })
        {
            live = frame;
            view.DrawToBitmap(expected, view.ClientRectangle);
            Assert.Equal(PixelTheme.InputBg.ToArgb(), expected.GetPixel(2, 2).ToArgb());
            if (frame is null) Assert.Equal(PixelTheme.InputBg.ToArgb(), expected.GetPixel(63, 41).ToArgb());
            for (int y = 0; y < view.Height; y += 11)
            for (int x = 0; x < view.Width; x += 17)
            {
                var clip = Rectangle.Intersect(new Rectangle(x, y, 17, 11), view.ClientRectangle);
                using var g = Graphics.FromImage(target);
                g.SetClip(clip);
                using var e = new PaintEventArgs(g, clip);
                UiTestSupport.Invoke(view, "OnPaint", e);
            }
            for (int y = 0; y < view.Height; y++)
                for (int x = 0; x < view.Width; x++)
                    Assert.Equal(expected.GetPixel(x, y), target.GetPixel(x, y));
        }
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PreviewRepaintsImageAndAdjacentOnePixelBorders(bool fit) => UiTestSupport.RunInSta(() =>
    {
        using var source = new Bitmap(31, 23);
        using (var g = Graphics.FromImage(source)) g.Clear(Color.FromArgb(127, 40, 190, 70));
        using var view = new CanvasPreviewControl { Size = new Size(135, 109), FitMode = fit };
        view.SetLiveSource(() => source);
        using var full = new Bitmap(view.Width, view.Height);
        view.DrawToBitmap(full, view.ClientRectangle);
        using var parts = new Bitmap(view.Width, view.Height);
        var (dest, _) = CanvasPreviewControl.ComputeDrawRect(source.Size, view.ClientRectangle, fit);

        void Paint(Rectangle clip)
        {
            using var g = Graphics.FromImage(parts);
            g.SetClip(clip);
            using var e = new PaintEventArgs(g, clip);
            UiTestSupport.Invoke(view, "OnPaint", e);
        }

        Paint(dest);
        foreach (var rect in new[] { Rectangle.Inflate(dest, 1, 1), view.ClientRectangle })
        {
            Paint(new Rectangle(rect.Left, rect.Top, rect.Width, 1));
            Paint(new Rectangle(rect.Left, rect.Bottom - 1, rect.Width, 1));
            Paint(new Rectangle(rect.Left, rect.Top, 1, rect.Height));
            Paint(new Rectangle(rect.Right - 1, rect.Top, 1, rect.Height));
        }

        var image = Rectangle.Inflate(dest, 1, 1);
        var inner = Rectangle.Inflate(view.ClientRectangle, -1, -1);
        for (int y = 0; y < view.Height; y++)
            for (int x = 0; x < view.Width; x++)
                if (image.Contains(x, y) || !inner.Contains(x, y))
                    Assert.Equal(full.GetPixel(x, y), parts.GetPixel(x, y));
    });

    [Theory]
    [InlineData(512, 512, 264, 154)]
    [InlineData(512, 512, 702, 493)]
    [InlineData(257, 131, 119, 83)]
    [InlineData(256, 256, 264, 154)]
    [InlineData(321, 555, 173, 211)]
    [InlineData(1024, 1024, 51, 39)]
    [InlineData(1024, 17, 101, 25)]
    [InlineData(19, 999, 43, 111)]
    [InlineData(513, 511, 506, 499)]
    public void PartialDownscaleUsesFullFrameSampling(int w, int h, int vw, int vh) => UiTestSupport.RunInSta(() =>
    {
        using var source = new Bitmap(w, h);
        var random = new Random(1216);
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
                source.SetPixel(x, y, Color.FromArgb((x + y) & 255, random.Next(256), random.Next(256), random.Next(256)));
        using var view = new CanvasPreviewControl { Size = new Size(vw, vh) };
        view.SetLiveSource(() => source);
        using var full = new Bitmap(vw, vh);
        using var parts = new Bitmap(vw, vh);
        view.DrawToBitmap(full, view.ClientRectangle);
        for (int y = 0; y < vh; y += 17)
        for (int x = 0; x < vw; x += 41)
        {
            var clip = Rectangle.Intersect(new Rectangle(x, y, 41, 17), view.ClientRectangle);
            using var g = Graphics.FromImage(parts);
            g.SetClip(clip);
            using var e = new PaintEventArgs(g, clip);
            UiTestSupport.Invoke(view, "OnPaint", e);
        }
        for (int y = 0; y < vh; y++)
            for (int x = 0; x < vw; x++)
                if (full.GetPixel(x, y) != parts.GetPixel(x, y))
                    Assert.Fail($"Pixel {x},{y} expected {full.GetPixel(x,y)} got {parts.GetPixel(x,y)}");
    });

    [Theory]
    [InlineData(1024, 1024, 132, 96)]
    [InlineData(1201, 811, 296, 199)]
    public void RestoredPreviewResamplesCurrentFrameWithCachedCoordinates(int w, int h, int vw, int vh) => UiTestSupport.RunInSta(() =>
    {
        using var first = new Bitmap(w, h);
        using var second = new Bitmap(w, h);
        using var view = new CanvasPreviewControl { Size = new Size(vw, vh) };
        view.SetLiveSource(() => first);
        using var actual = new Bitmap(vw, vh);
        using (var g = Graphics.FromImage(actual))
        using (var e = new PaintEventArgs(g, new Rectangle(vw / 2, vh / 2, 2, 2)))
            UiTestSupport.Invoke(view, "OnPaint", e);

        view.SetLiveSource(() => second);
        using (var graphics = Graphics.FromImage(second))
        for (int i = 0; i < 256; i++)
        {
            using var brush = new SolidBrush(Color.FromArgb(i, 255 - i, i, i ^ 127));
            graphics.FillRectangle(brush, i * w / 256, 0, (i + 1) * w / 256 - i * w / 256, h);
        }
        using var reference = new CanvasPreviewControl { Size = view.Size };
        reference.SetLiveSource(() => second);
        using var expected = new Bitmap(vw, vh);
        reference.DrawToBitmap(expected, reference.ClientRectangle);
        view.DrawToBitmap(actual, view.ClientRectangle);
        for (int y = 0; y < vh; y++)
            for (int x = 0; x < vw; x++)
                Assert.Equal(expected.GetPixel(x, y), actual.GetPixel(x, y));
    });
}
