using Xunit;
namespace PixelCanvas.Tests;

public class SessionTests
{
    [Fact]
    public void SparseHistoryAndJournalAreReversible()
    {
        using var temp = new TempDir();
        var session = new EditorSession();
        var layer = new Layer("test", new PixelGrid(512, 512));
        layer.SetHistoryBudget(session.Budget);
        session.Document.Frames.Add(new AnimationFrame([layer]));
        for (int i = 0; i < 100; i++)
        {
            var before = layer.Grid.Snapshot();
            layer.Grid.Set(i, i, 0x40ABCDEF);
            session.History.Commit(layer, before);
        }
        Assert.Equal(800, session.Budget.RetainedBytes);
        var final = layer.Grid.Snapshot();
        for (int i = 0; i < 100; i++) Assert.True(session.History.Step(false));
        Assert.Equal(new int[512 * 512], layer.Grid.Snapshot());
        for (int i = 0; i < 100; i++) Assert.True(session.History.Step(true));
        Assert.Equal(final, layer.Grid.Snapshot());
        UndoJournal.Save(temp.File("log"), session.Document.Frames);
        layer.History.Clear();
        Assert.True(UndoJournal.TryLoad(temp.File("log"), session.Document.Frames, out var count));
        Assert.Equal(20, count);
        Assert.True(session.History.Step(false));
        Assert.Equal(0, layer.Grid.Get(99, 99));
        Assert.True(session.History.Step(true));
        Assert.Equal(final, layer.Grid.Snapshot());
    }

    [Fact]
    public void HeadlessEditRoundTrip()
    {
        using var tmp = new TempDir();
        string file = tmp.File("legacy.pxproj");
        ProjectFile.Save(file, [new Layer("one", new PixelGrid(4, 4))], 0, ["ABCDEF"]);
        var session = new EditorSession();
        session.Load(ProjectFile.TryLoad(file, out _)!, file, null);
        Assert.True(session.AtSavePoint);
        session.Document.Current.Layers[0].Grid.Set(1, 2, 0x40123456);
        Assert.False(session.AtSavePoint);
        session.Document.Write(file, true);
        Assert.Equal(session.Document.Digest(), CanvasDocument.FromProject(ProjectFile.TryLoad(file, out _)!).Digest());
    }
}
