using Xunit;
namespace PixelCanvas.Tests;

public class SequenceTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RollbackOnlyOwnFrames(bool conflict)
    {
        using var temp = new TempDir();
        var frame = new AnimationFrame([new Layer("a", new PixelGrid(4, 4))]);
        string dir = temp.File("out");
        string second = Path.Combine(dir, "frame-002.png");
        Assert.Throws<IOException>(() => FrameSequenceExport.Save(dir, "frame", [frame, frame], beforeFrame: index =>
        {
            if (index != 1) return;
            if (conflict) File.WriteAllText(second, "other");
            else throw new IOException("interrupted");
        }));
        Assert.False(File.Exists(Path.Combine(dir, "frame-001.png")));
        if (conflict) Assert.Equal("other", File.ReadAllText(second));
        else Assert.False(Directory.Exists(dir));
    }
}
