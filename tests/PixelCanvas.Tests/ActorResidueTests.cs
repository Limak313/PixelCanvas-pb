using Xunit;

namespace PixelCanvas.Tests;

public class ActorResidueTests
{
    [Theory]
    [InlineData(0xEFEEDD, 0x335577, 3)]
    [InlineData(0x182028, 0xE8E090, 9)]
    public void AutoReportsEnclosedMatteWithoutChangingPixels(int matte, int ink, int left)
    {
        int background = Argb.FromRgb(matte);
        var pixels = Enumerable.Repeat(background, 32 * 18).ToArray();
        for (int y = 3; y <= 12; y++)
            for (int x = left; x <= left + 10; x++)
                if (x == left || x == left + 10 || y is 3 or 12)
                    pixels[y * 32 + x] = Argb.FromRgb(ink);

        var a = ActorProject.Create(32, 18, pixels);
        a.Remove(24);
        var expected = a.Mask.ToArray();
        ActorPipeline.Background(a, new());
        Assert.Equal(expected, a.Mask);
        Assert.Contains("背景残留", a.MaskWarning);
        Assert.Contains(a.MaskWarning, a.Inspect());
        using var d = new TempDir();
        a.Save(d.File("draft.pxproj"));
        Assert.Equal(a.MaskWarning, ActorProject.Load(d.File("draft.pxproj")).MaskWarning);
        ActorPipeline.Background(a, new(Background: "Original"));
        Assert.Null(a.MaskWarning);
    }

    [Fact]
    public void CleanForegroundAndIsolatedSpecksDoNotRequireReview()
    {
        var pixels = Enumerable.Repeat(-1, 20 * 20).ToArray();
        for (int y = 4; y < 16; y++)
            Array.Fill(pixels, Argb.FromRgb(0x563378), y * 20 + 4, 12);
        var a = ActorProject.Create(20, 20, pixels);
        ActorPipeline.Background(a, new());
        Assert.Null(a.MaskWarning);
        a.Source[210] = -1;
        ActorPipeline.Background(a, new());
        Assert.Null(a.MaskWarning);
        Assert.Equal(-1, a.Pixel(210));
    }

    [Fact]
    public void ReviewRequiresRemovedUniformBorderAndStrongOpaqueMatches()
    {
        var pixels = Enumerable.Repeat(-1, 20 * 20).ToArray();
        var a = ActorProject.Create(20, 20, pixels);
        Assert.False(ActorPipeline.HasBackgroundResidue(a));
        Array.Clear(a.Mask);
        Array.Fill(a.Mask, (byte)96, 105, 10);
        Assert.False(ActorPipeline.HasBackgroundResidue(a));
        Array.Fill(a.Mask, (byte)255, 105, 10);
        Array.Fill(a.Source, unchecked((int)0x80FFFFFF), 105, 10);
        Assert.False(ActorPipeline.HasBackgroundResidue(a));
        Array.Fill(a.Source, -1, 105, 10);
        for (int i = 0; i < 20; i++)
            a.Source[i] = Argb.FromRgb(i);
        Assert.False(ActorPipeline.HasBackgroundResidue(a));
    }

    [Fact]
    public void SparseFringeOnLargeSubjectIsNotEnough()
    {
        var a = ActorProject.Create(64, 64, Enumerable.Repeat(-1, 4096).ToArray());
        Array.Clear(a.Mask);
        for (int y = 4; y < 60; y++)
        {
            Array.Fill(a.Source, Argb.FromRgb(0x445588), y * 64 + 4, 56);
            Array.Fill(a.Mask, (byte)255, y * 64 + 4, 56);
        }
        Array.Fill(a.Source, -1, 4 * 64 + 4, 10);
        Assert.False(ActorPipeline.HasBackgroundResidue(a));
    }
}
