using PixelCanvas;
using Xunit;

namespace PixelCanvas.Core.Tests;

public class LayerOpsTests
{
    private static readonly int Red = Argb.FromRgb(0xFF0000);
    private static readonly int Green = Argb.FromRgb(0x00FF00);
    private static readonly int Blue = Argb.FromRgb(0x0000FF);

    [Fact]
    public void ValidateName_TrimsValidAndRejectsEmptyOrTooLong()
    {
        Assert.Equal("前景", LayerOps.ValidateName("  前景  "));
        Assert.Throws<ArgumentException>(() => LayerOps.ValidateName(null));
        Assert.Throws<ArgumentException>(() => LayerOps.ValidateName("   "));
        Assert.Throws<ArgumentException>(() => LayerOps.ValidateName(new string('A', LayerOps.MaxLayerNameLength + 1)));
    }

    [Fact]
    public void MakeCopyName_TruncatesWithinMaxLength()
    {
        Assert.Equal("Layer 1 Copy", LayerOps.MakeCopyName("Layer 1", " Copy"));
        string longName = new('X', LayerOps.MaxLayerNameLength);
        string copied = LayerOps.MakeCopyName(longName, " 副本");
        Assert.Equal(LayerOps.MaxLayerNameLength, copied.Length);
        Assert.EndsWith(" 副本", copied);
    }

    [Fact]
    public void CloneLayer_CreatesIndependentPixelGridAndHistory()
    {
        var sourceGrid = new PixelGrid(4, 4);
        sourceGrid.Set(1, 1, Red);
        var source = new Layer("Base", sourceGrid, visible: true);
        var budget = new HistoryBudget();

        var clone = LayerOps.CloneLayer(source, "Base Copy", budget);

        Assert.Equal("Base Copy", clone.Name);
        Assert.True(clone.Visible);
        Assert.Equal(Red, clone.Grid.Get(1, 1));

        clone.Grid.Set(1, 1, Green);
        Assert.Equal(Red, source.Grid.Get(1, 1));
    }

    [Fact]
    public void MergeOver_CombinesPixelsWithoutMutatingOriginals()
    {
        var bottomGrid = new PixelGrid(4, 4);
        bottomGrid.Set(0, 0, Red);
        bottomGrid.Set(1, 0, Green);
        var bottom = new Layer("Bottom", bottomGrid, visible: true);

        var topGrid = new PixelGrid(4, 4);
        topGrid.Set(1, 0, Blue);
        topGrid.Set(2, 0, Blue);
        var top = new Layer("Top", topGrid, visible: true);

        var merged = LayerOps.MergeOver(bottom, top, new HistoryBudget());

        Assert.Equal("Bottom", merged.Name);
        Assert.Equal(Red, merged.Grid.Get(0, 0));
        Assert.Equal(Blue, merged.Grid.Get(1, 0));
        Assert.Equal(Blue, merged.Grid.Get(2, 0));
        Assert.Equal(Argb.Transparent, merged.Grid.Get(3, 0));

        // 源图层必须保持未修改，确保 StructureUndo 撤销时无损还原
        Assert.Equal(Green, bottom.Grid.Get(1, 0));
        Assert.Equal(Argb.Transparent, bottom.Grid.Get(2, 0));
        Assert.Equal(Argb.Transparent, top.Grid.Get(0, 0));
    }
}
