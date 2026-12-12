using PixelCanvas;
using Xunit;

namespace PixelCanvas.Core.Tests;

public class SelectionTransformTests
{
    private static readonly int Red = Argb.FromRgb(0xFF0000);
    private static readonly int Green = Argb.FromRgb(0x00FF00);
    private static readonly int Blue = Argb.FromRgb(0x0000FF);
    private static readonly int Yellow = Argb.FromRgb(0xFFFF00);

    [Fact]
    public void FlipHorizontal_MirrorsPixelsAndPreservesTransparency()
    {
        var grid = new PixelGrid(6, 4);
        grid.Set(1, 1, Red);
        grid.Set(3, 2, Green);
        grid.Set(0, 0, Blue); // outside selection

        var result = SelectionTransform.Apply(grid, new PixelRect(1, 1, 3, 2), SelectionTransformKind.FlipHorizontal);

        Assert.True(result.PixelsChanged);
        Assert.Equal(new PixelRect(1, 1, 3, 2), result.Bounds);
        Assert.Equal(Red, grid.Get(3, 1));
        Assert.Equal(Argb.Transparent, grid.Get(1, 1));
        Assert.Equal(Green, grid.Get(1, 2));
        Assert.Equal(Argb.Transparent, grid.Get(3, 2));
        Assert.Equal(Blue, grid.Get(0, 0));
    }

    [Fact]
    public void FlipVertical_MirrorsPixelsAndSymmetricSelectionReportsNoChange()
    {
        var grid = new PixelGrid(4, 4);
        grid.Set(1, 0, Red);
        grid.Set(1, 2, Green);

        var result = SelectionTransform.Apply(grid, new PixelRect(1, 0, 2, 3), SelectionTransformKind.FlipVertical);
        Assert.True(result.PixelsChanged);
        Assert.Equal(Green, grid.Get(1, 0));
        Assert.Equal(Red, grid.Get(1, 2));

        // Symmetric 2x2 selection should report PixelsChanged = false
        var sym = new PixelGrid(4, 4);
        sym.Set(1, 1, Red);
        sym.Set(1, 2, Red);
        var noChange = SelectionTransform.Apply(sym, new PixelRect(1, 1, 2, 2), SelectionTransformKind.FlipVertical);
        Assert.False(noChange.PixelsChanged);
    }

    [Fact]
    public void Rotate90Cw_FourTimesRestoresOriginalPixels()
    {
        var grid = new PixelGrid(8, 8);
        grid.Set(2, 2, Red);
        grid.Set(4, 2, Green);
        grid.Set(2, 3, Blue);
        int[] original = grid.Snapshot();

        var rect = new PixelRect(2, 2, 3, 2);
        for (int i = 0; i < 4; i++)
            rect = SelectionTransform.Apply(grid, rect, SelectionTransformKind.Rotate90Cw).Bounds;

        Assert.Equal(original, grid.RawPixels);
        Assert.Equal(new PixelRect(2, 2, 3, 2), rect);
    }

    [Fact]
    public void Rotate90Ccw_AndRotate180_MapCornersCorrectly()
    {
        var grid = new PixelGrid(5, 5);
        grid.Set(1, 1, Red);
        grid.Set(2, 1, Green);
        grid.Set(1, 2, Blue);
        grid.Set(2, 2, Yellow);

        var ccw = SelectionTransform.Apply(grid, new PixelRect(1, 1, 2, 2), SelectionTransformKind.Rotate90Ccw);
        Assert.True(ccw.PixelsChanged);
        Assert.Equal(Green, grid.Get(1, 1));
        Assert.Equal(Yellow, grid.Get(2, 1));
        Assert.Equal(Red, grid.Get(1, 2));
        Assert.Equal(Blue, grid.Get(2, 2));

        var r180 = SelectionTransform.Apply(grid, ccw.Bounds, SelectionTransformKind.Rotate180);
        Assert.True(r180.PixelsChanged);
        Assert.Equal(Blue, grid.Get(1, 1));
        Assert.Equal(Red, grid.Get(2, 1));
        Assert.Equal(Yellow, grid.Get(1, 2));
        Assert.Equal(Green, grid.Get(2, 2));
    }

    [Fact]
    public void Rotate90Cw_ClampsToCanvasEdges_AndCropsOnOversizedNonSquareCanvas()
    {
        // Edge clamp: 4x2 selection at bottom-right (2, 4) in 6x6 -> rotated 2x4 clamped to (3, 2, 2, 4)
        var grid = new PixelGrid(6, 6);
        grid.Set(2, 4, Red);
        var edgeResult = SelectionTransform.Apply(grid, new PixelRect(2, 4, 4, 2), SelectionTransformKind.Rotate90Cw);
        Assert.Equal(new PixelRect(3, 2, 2, 4), edgeResult.Bounds);
        Assert.Equal(Red, grid.Get(4, 2));

        // Oversized non-square canvas: 6x2 selection on 6x4 canvas rotated 90° CW -> 2x6 cropped to 2x4
        var wide = new PixelGrid(6, 4);
        wide.Set(0, 1, Red);
        wide.Set(2, 1, Green);
        wide.Set(5, 1, Blue);
        var cropped = SelectionTransform.Apply(wide, new PixelRect(0, 1, 6, 2), SelectionTransformKind.Rotate90Cw);
        Assert.Equal(new PixelRect(2, 0, 2, 4), cropped.Bounds);
        Assert.Equal(Green, wide.Get(3, 1));
    }

    [Fact]
    public void Scale_UpsizesDownsizesNonUniformAndPreservesOutsidePixels()
    {
        // Upscale 2x2 -> 4x4
        var grid = new PixelGrid(8, 8);
        grid.Set(0, 0, Yellow); // outside selection
        grid.Set(2, 2, Red);
        grid.Set(3, 2, Green);
        grid.Set(2, 3, Blue);

        var up = SelectionTransform.Scale(grid, new PixelRect(2, 2, 2, 2), 4, 4);
        Assert.True(up.PixelsChanged);
        Assert.Equal(new PixelRect(1, 1, 4, 4), up.Bounds);
        Assert.Equal(Red, grid.Get(1, 1));
        Assert.Equal(Red, grid.Get(2, 2));
        Assert.Equal(Green, grid.Get(3, 1));
        Assert.Equal(Blue, grid.Get(1, 3));
        Assert.Equal(Yellow, grid.Get(0, 0));

        // Downsize 4x4 -> 2x2
        var down = SelectionTransform.Scale(grid, up.Bounds, 2, 2);
        Assert.True(down.PixelsChanged);
        Assert.Equal(new PixelRect(2, 2, 2, 2), down.Bounds);
        Assert.Equal(Red, grid.Get(2, 2));
        Assert.Equal(Green, grid.Get(3, 2));
        Assert.Equal(Blue, grid.Get(2, 3));

        // Non-uniform 2x2 -> 3x1 and 1x1
        var nonUniform = SelectionTransform.Scale(grid, down.Bounds, 3, 1);
        Assert.Equal(new PixelRect(2, 2, 3, 1), nonUniform.Bounds);
        var single = SelectionTransform.Scale(grid, nonUniform.Bounds, 1, 1);
        Assert.Equal(new PixelRect(3, 2, 1, 1), single.Bounds);
    }

    [Fact]
    public void InvalidSelectionOrTargetDimensions_ThrowArgumentOutOfRangeException()
    {
        var grid = new PixelGrid(4, 4);
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            SelectionTransform.Apply(grid, new PixelRect(-1, 0, 2, 2), SelectionTransformKind.FlipHorizontal));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            SelectionTransform.Apply(grid, new PixelRect(3, 0, 2, 2), SelectionTransformKind.FlipHorizontal));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            SelectionTransform.Scale(grid, new PixelRect(0, 0, 2, 2), 0, 2));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            SelectionTransform.Scale(grid, new PixelRect(0, 0, 2, 2), 5, 2));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            SelectionTransform.Scale(grid, new PixelRect(0, 0, 2, 2), 2, 5));
    }
}
