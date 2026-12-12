using Xunit;

namespace PixelCanvas.Tests;

public class StudioTests
{
    [Fact]
    public void Embedded()
    {
        using var d = new TempDir();
        var a = ActorProject.Create(128, 2, Enumerable.Repeat(0x7f123456, 256).ToArray());
        a.Grid(64, 1);
        var f = a.Frames[16];
        f.Ink[f.Key(1, 1)] = 0;
        f.Ink[f.Key(0, 0)] = -1;
        a.Frames[16] = f.Crop(31, 0, 3, 2);
        a.SizeX = 1;
        Assert.Throws<InvalidOperationException>(() => a.Grid(1, 1));
        a.Save(d.File("a.pxproj"));
        var b = ActorProject.Load(d.File("a.pxproj"));
        b.SizeX = 2;
        Assert.Equal(64, b.Frames.Count);
        Assert.Equal(
            new[] { -1, 0x7f123456, 0x7f123456, 0 },
            b.Render(b.Frames[16]).Layers[0].Grid.RawPixels
        );
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Cut(bool bands)
    {
        var pixels = Enumerable.Repeat(-1, 64).ToArray();
        foreach (int i in new[] { 9, 10, 13, 14, 42, 46 })
            pixels[i] = 0x7f000001;
        var a = ActorProject.Create(8, 8, pixels);
        a.Remove(4);
        a.Detect(32, 0, bands);
        a.Group("Row", 0);
        Assert.Equal(4, a.Frames.Count);
        Assert.Equal("Walk", a.Frames[2].Action);
        Assert.Equal(0x7f000001, a.Pixel(9));
        Assert.Equal(0, a.Pixel(0));
    }

    [Fact]
    public void Flight()
    {
        var a = ActorProject.Create(
            4,
            4,
            Enumerable.Range(0, 16).Select(i => i == 12 || i == 6 ? -1 : 0).ToArray()
        );
        a.Grid(2, 1);
        a.Align("Smart", "Walk");
        Assert.Equal(2, a.Frames[1].Dy);
        a.Align("Smart", "Jump");
        Assert.Equal(0, a.Frames[1].Dy);
        a.Align("Original");
        Assert.All(a.Frames, p => Assert.Equal(0, p.Dx));
        foreach (var m in ActorMotion.Modes)
            foreach (var t in ActorMotion.Presets)
                a.Align(m, t);
        Assert.NotEmpty(a.Inspect());
    }

    [Fact]
    public void ShrinkRollbackRegrowAndPreserveExternalEdits()
    {
        using var d = new TempDir();
        var a = ActorProject.Create(8, 4, Enumerable.Repeat(-1, 32).ToArray());
        a.Grid(2, 1);
        a.Frames[1].Action = "Jump";
        a.Export(d.Path);
        var second = d.File("frame-002.png");
        var gif = d.File("preview-002.gif");
        var hash = ActorExport.Hash(second);
        a.Grid(1, 1);
        Assert.Throws<IOException>(() => a.Export(d.Path, before: i =>
        {
            if (i == 2) throw new IOException();
        }));
        Assert.Equal(hash, ActorExport.Hash(second));
        Assert.True(File.Exists(gif));
        a.Export(d.Path);
        Assert.False(File.Exists(second));
        Assert.False(File.Exists(gif));
        a.Grid(2, 1);
        a.Source[7] = 0;
        a.Export(d.Path);
        File.WriteAllText(second, "edited");
        a.Grid(1, 1);
        a.Export(d.Path);
        Assert.Equal("edited", File.ReadAllText(second));
        a.Grid(2, 1);
        Assert.Throws<IOException>(() => a.Export(d.Path));
    }

    [Fact]
    public void Export()
    {
        using var d = new TempDir();
        var a = ActorProject.Create(8, 4, Enumerable.Repeat(-1, 32).ToArray());
        a.Grid(2, 1);
        a.Frames[1].Action = "Jump";
        a.Frames[1].Loop = false;
        a.Export(d.Path);
        var hash = ActorExport.Hash(d.File("Actor.png"));
        a.Source[0] = 0;
        Assert.Throws<IOException>(() => a.Export(d.Path, false, i =>
            {
                if (i == 1)
                    throw new IOException();
            }));
        Assert.Equal(hash, ActorExport.Hash(d.File("Actor.png")));
        File.AppendAllText(d.File("Actor.tscn"), "; edited");
        Assert.Throws<IOException>(() => a.Export(d.Path));
        Assert.Equal(hash, ActorExport.Hash(d.File("Actor.png")));
        if (Environment.GetEnvironmentVariable("PC_TEST_EXPORT") is string path)
            a.Export(path);
    }

    [Fact]
    public void AutoGroupAndQuality()
    {
        var a = ActorProject.Create(12, 4, new int[48]);
        a.Grid(3, 1);
        a.Source[5] = a.Source[9] = -1;
        a.Group("Row", 1);
        Assert.All(a.Frames, p => Assert.Equal("Down", p.Action));
        var issues = a.Inspect();
        Assert.Contains(issues, x => x.Contains("空帧"));
        Assert.Contains(issues, x => x.Contains("重复"));
        a.Frames[1].Dx = 5;
        Assert.Contains(a.Inspect(), x => x.Contains("越界"));
    }

    [Fact]
    public void PreserveExistingSceneAndSkipUnchanged()
    {
        using var d = new TempDir();
        var a = ActorProject.Create(8, 8, new int[64]);
        a.Export(d.Path);
        var file = d.File("Actor.tscn");
        File.SetLastWriteTimeUtc(file, new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        var stamp = File.GetLastWriteTimeUtc(file);
        a.Source[5] = -1;
        a.Export(d.Path);
        Assert.Equal(stamp, File.GetLastWriteTimeUtc(file));
        File.AppendAllText(file, "; my edits");
        Assert.Throws<IOException>(() => a.Export(d.Path));
        Assert.EndsWith("; my edits", File.ReadAllText(file));
    }

    [Fact]
    public void SparseLargeFrames()
    {
        using var d = new TempDir();
        var a = ActorProject.Create(42, 1, new int[42]);
        a.Grid(42, 1);
        a.SizeX = a.SizeY = 512;
        foreach (var p in a.Frames)
            p.Ink[p.Key(511, 511)] = 0x7fffffff;
        a.Save(d.File("large.pxproj"));
        Assert.True(new FileInfo(d.File("large.pxproj")).Length < 100000);
        var opened = ActorProject.Load(d.File("large.pxproj"));
        Assert.All(opened.Frames, p =>
            Assert.Equal(0x7fffffff, opened.Render(p).Layers[0].Grid.RawPixels[^1])
        );
    }

    [Fact]
    public void UniqueCropKeepsPaintAndConflictIsNonDestructive()
    {
        var a = ActorProject.Create(8, 4, new int[32]);
        a.Grid(2, 1);
        var f = a.Frames[0];
        f.Ink[f.Key(1, 2)] = -1;
        a.Replace([new Pose(1, 0, 3, 4), new Pose(4, 0, 4, 4)]);
        Assert.Equal(f.Id, a.Frames[0].Id);
        Assert.Equal(-1, a.Render(a.Frames[0]).Layers[0].Grid.RawPixels[9]);
        Assert.Throws<InvalidOperationException>(() => a.Grid(4, 1));
        Assert.Equal(2, a.Frames.Count);
    }
}
