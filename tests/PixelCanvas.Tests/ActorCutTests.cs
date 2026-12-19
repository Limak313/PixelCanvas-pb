using Xunit;

namespace PixelCanvas.Tests;

public class ActorCutTests
{
    // A heavy column anchors the body. The one-pixel arm extends to the opposite edge.
    private static ActorProject Arm(int width, bool mirror, ActorOptions options)
    {
        var pixels = new int[width * 5];
        Array.Fill(pixels, unchecked((int)0x80335577), 0, width);
        for (int y = 0; y < 5; y++)
            pixels[y * width + (mirror ? width - 1 : 0)] = -1;
        var a = ActorProject.Create(width, 5, pixels);
        ActorPipeline.Slice(a, options);
        return a;
    }

    [Theory]
    [InlineData(7, false, "Free")]
    [InlineData(8, true, "Free")]
    [InlineData(9, false, "Bands")]
    [InlineData(1024, true, "Free")]
    [InlineData(1024, false, "Free")]
    public void AutomaticSmartCutsFitBothSides(int width, bool mirror, string layout)
    {
        var a = Arm(width, mirror, new(Layout: layout));
        var f = Assert.Single(a.Frames);
        Assert.Equal("Smart", f.Mode);
        Assert.InRange(a.SizeX, width, 1024);
        if (width < 1024)
            Assert.Equal(a.SizeX / 2, f.Dx + (mirror ? width - 1 : 0));
        var output = a.Render(f).Layers[0].Grid.RawPixels;
        for (int y = 0; y < 5; y++)
            for (int x = 0; x < width; x++)
                Assert.Equal(a.Source[y * width + x], output[(y + f.Dy) * a.SizeX + x + f.Dx]);
        Assert.DoesNotContain(a.Inspect(), s => s.Contains("主体越界"));
    }

    [Fact]
    public void FixedAxesAndOriginalModeKeepTheirMeaning()
    {
        var fixedWidth = Arm(7, false, new(Width: 7));
        Assert.Equal(7, fixedWidth.SizeX);
        Assert.Equal(3, fixedWidth.Frames[0].Dx);
        Assert.Contains(fixedWidth.Inspect(), s => s.Contains("主体越界"));
        var fixedHeight = Arm(7, true, new(Height: 3));
        Assert.Equal(3, fixedHeight.SizeY);
        Assert.True(fixedHeight.SizeX > 7);
        Assert.Contains(fixedHeight.Inspect(), s => s.Contains("主体越界"));
        var original = Arm(7, true, new(Mode: "Original"));
        Assert.Equal(7, original.SizeX);
        Assert.Equal(0, original.Frames[0].Dx);
        var oversize = Arm(1025, false, new());
        Assert.Equal(1024, oversize.SizeX);
        Assert.Contains(oversize.Inspect(), s => s.Contains("主体越界"));
    }
}
