using Xunit;
namespace PixelCanvas.Tests;

public class StructureBudgetTests
{
    [Fact]
    public void SharedGridsAreCountedOnce()
    {
        var history = new StructureUndo();
        var frame = new AnimationFrame(Enumerable.Range(0, 32)
            .Select(i => new Layer(i.ToString(), new PixelGrid(512, 512))).ToList());
        for (int i = 0; i < 32; i++)
        {
            history.Commit(history.Capture([frame], 0));
            frame.Layers[0].Name = (i + 1).ToString();
        }
        for (int i = 31; i >= 0; i--)
        {
            history.Restore(history.Undo(history.Capture([frame], 0)));
            Assert.Equal(i.ToString(), frame.Layers[0].Name);
        }
        Assert.False(history.CanUndo);
    }
}
