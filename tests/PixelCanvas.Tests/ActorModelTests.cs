using Xunit;

namespace PixelCanvas.Tests;

public class ActorModelTests
{
    [Fact]
    public void StudioOpensWithEmbeddedFrame()
    {
        UiTestSupport.RunInSta(() =>
        {
            using var d = new TempDir();
            var a = ActorProject.Create(32, 16, new int[512]);
            a.Grid(2, 1);
            a.Save(d.File("test.pxproj"));
            using var studio = new ActorStudio(d.File("test.pxproj"));
            studio.Show();
            studio.Refresh();
            Assert.True(studio.Visible);
            using var bitmap = new System.Drawing.Bitmap(studio.Width, studio.Height);
            studio.DrawToBitmap(bitmap, studio.ClientRectangle);
            studio.Close();
        });
    }

    [Theory]
    [InlineData(96, 800, 560)]
    [InlineData(120, 800, 567)]
    [InlineData(144, 940, 680)]
    [InlineData(168, 1097, 793)]
    [InlineData(192, 1253, 907)]
    [InlineData(216, 1410, 1020)]
    [InlineData(240, 1567, 1133)]
    public void StudioSizesRespectWorkArea(int dpi, int width, int height)
    {
        var full = ActorStudio.StudioSizes(dpi, new Size(3840, 2160));
        Assert.Equal(new Size(width, height), full.Minimum);
        var area = new Size(1366, 720);
        var small = ActorStudio.StudioSizes(dpi, area);
        Assert.Equal(new Size(Math.Min(width, area.Width), Math.Min(height, area.Height)), small.Minimum);
        Assert.InRange(small.Preferred.Width, small.Minimum.Width, area.Width);
        Assert.InRange(small.Preferred.Height, small.Minimum.Height, area.Height);
    }

    [Theory]
    [InlineData(940, 680)]
    [InlineData(1260, 820)]
    [InlineData(1133, 779)]
    public void StudioRestoresNormalSizeAfterDpiChanges(int width, int height)
    {
        var area = new Size(2560, 1528);
        var original = new Size(width, height);
        var minimum = ActorStudio.StudioSizes(144, area).Minimum;
        var request = WindowRequest.Capture(original, minimum, 144);
        foreach (int dpi in new[] { 240, 96, 120, 168, 144 })
        {
            var target = ActorStudio.StudioSizes(dpi, area).Minimum;
            var size = request.Fit(dpi, target, area);
            Assert.InRange(size.Width, target.Width, area.Width);
            Assert.InRange(size.Height, target.Height, area.Height);
            if (original == minimum)
                Assert.Equal(target, size);
            if (dpi == 144)
                Assert.Equal(original, size);
        }
    }

    [Theory]
    [InlineData(940, 680, 9)]
    [InlineData(940, 680, 12)]
    [InlineData(1260, 820, 9)]
    public void StudioToolsFitWithoutScrolling(int width, int height, int points)
    {
        UiTestSupport.RunInSta(() =>
        {
            using var studio = new ActorStudio();
            studio.Show();
            studio.Size = new System.Drawing.Size(width, height);
            using var font = new System.Drawing.Font(studio.Font.FontFamily, points);
            studio.Font = font;
            var strips = studio.Controls.OfType<FlowLayoutPanel>().ToArray();
            var tabs = strips
                .Single(s => s.AccessibleName == "工具分组")
                .Controls.OfType<RadioButton>()
                .ToArray();
            Assert.Equal(5, tabs.Length);
            foreach (var tab in tabs)
            {
                tab.Checked = true;
                studio.PerformLayout();
                var visible = strips.Where(s => s.Visible).ToArray();
                Assert.Equal(3, visible.Length);
                Assert.Contains(visible, s => s.AccessibleName == tab.Text);
                foreach (var strip in visible)
                {
                    Assert.False(strip.VerticalScroll.Visible || strip.HorizontalScroll.Visible);
                    Assert.True(studio.ClientRectangle.Contains(strip.Bounds));
                    foreach (var pair in strip.Controls.OfType<FlowLayoutPanel>())
                        foreach (Control field in pair.Controls)
                            Assert.True(pair.ClientRectangle.Contains(field.Bounds), field.Text);
                    foreach (Control child in strip.Controls)
                        Assert.True(
                            strip.ClientRectangle.Contains(child.Bounds),
                            $"{tab.Text} / {child.Text}"
                        );
                }
                Assert.True(studio.Controls.OfType<TableLayoutPanel>().Single().Height >= 150);
            }
            studio.Close();
        });
    }

    [Fact]
    public async Task RejectInvalidWeights()
    {
        using var d = new TempDir();
        File.WriteAllText(d.File("bad"), "invalid");
        await Assert.ThrowsAsync<InvalidDataException>(() => ActorModel.Install(d.File("bad")));
    }

    [Fact]
    public void IncompletePredictionRetainsReferenceAndFlagsDraft()
    {
        using var d = new TempDir();
        var a = ActorProject.Create(10, 10, Enumerable.Repeat(-1, 100).ToArray());
        Array.Clear(a.Mask, 0, 80);
        var prediction = new byte[100];
        prediction[99] = 255;
        ActorPipeline.ChooseMask(a, prediction, 80);
        Assert.Equal(20, a.Mask.Count(v => v == 255));
        a.Save(d.File("review.pxproj"));
        Assert.Contains(ActorProject.Load(d.File("review.pxproj")).Inspect(), s =>
            s.Contains("残缺")
        );
        ActorPipeline.Background(a, new(Background: "Original"));
        Assert.Null(a.MaskWarning);
    }

    [Fact]
    public void PaletteGrowthOnlyReachesConnectedColours()
    {
        var pixels = Enumerable.Range(0, 400).Select(i => Argb.FromRgb(i)).ToArray();
        var mask = new byte[400];
        for (int i = 0; i < 15; i++)
        {
            pixels[42 + i] = pixels[202 + i] = -1;
            if (i < 8)
                mask[42 + i] = 255;
        }
        var a = ActorProject.Create(20, 20, pixels);
        ActorPipeline.RecoverPalette(a, mask);
        Assert.Equal(255, mask[56]);
        Assert.Equal(0, mask[202]);
        Assert.NotNull(a.MaskWarning);
    }

    [Fact]
    public void UniformBackgroundStaysEmptyForReview()
    {
        var a = ActorProject.Create(16, 16, Enumerable.Repeat(-1, 256).ToArray());
        ActorPipeline.Background(a, new());
        Assert.All(a.Mask, value => Assert.Equal(0, value));
        Assert.Contains(a.Inspect(), message => message.Contains("空帧"));
    }

    [Fact]
    public void LocalInference()
    {
        if (!File.Exists(ActorModel.FileName))
            return;
        var a = ActorProject.Create(
            64,
            64,
            Enumerable
                .Range(0, 4096)
                .Select(i =>
                    i % 64 is > 16 and < 48 && i / 64 is > 8 and < 56 ? Argb.FromRgb(0xff0000) : -1
                )
                .ToArray()
        );
        var m = ActorModel.Predict(a);
        Assert.True(m[2080] > m[0]);
    }
}
