using Xunit;

namespace PixelCanvas.Tests;

public class ActorPaletteTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DetachedDetailsRequireNearbyRepeatedBodyColours(bool mirror)
    {
        const int width = 24;
        int At(int x, int y) => y * width + (mirror ? width - 1 - x : x);
        var source = Enumerable.Range(0, width * 16).Select(i => Argb.FromRgb(i)).ToArray();
        var mask = new byte[source.Length];
        int red = Argb.FromRgb(0xff0000), blue = Argb.FromRgb(0x1010ff);
        for (int x = 3; x < 19; x++)
        {
            source[At(x, 2)] = x % 2 == 0 ? red : blue;
            if (x < 11)
                mask[At(x, 2)] = 255;
        }
        source[At(4, 4)] = red;
        source[At(5, 5)] = blue;
        source[At(6, 5)] = red;
        source[At(4, 7)] = red;
        source[At(5, 7)] = blue;
        source[At(11, 4)] = source[At(12, 4)] = red;
        source[At(16, 4)] = red;
        source[At(17, 4)] = source[At(17, 0)] = -1;
        for (int y = 4; y < 13; y++)
            source[At(20, y)] = y % 2 == 0 ? red : blue;
        var a = ActorProject.Create(width, 16, source);
        ActorPipeline.RecoverPalette(a, mask);
        Assert.NotNull(a.MaskWarning);
        var expected = new byte[source.Length];
        for (int x = 3; x < 19; x++)
            expected[At(x, 2)] = 255;
        expected[At(4, 4)] = expected[At(5, 5)] = expected[At(6, 5)] = 255;
        Assert.Equal(expected, mask);
    }
}
