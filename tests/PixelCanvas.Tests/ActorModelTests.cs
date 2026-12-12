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
        Assert.Contains(ActorProject.Load(d.File("review.pxproj")).Inspect(), s => s.Contains("残缺"));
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
            if (i < 8) mask[42 + i] = 255;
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
