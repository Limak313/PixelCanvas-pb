using Xunit;

namespace PixelCanvas.Tests;

public sealed class RecoveryStoreTests
{
    [Fact]
    public async Task SlicedCaptureAbandonsStaleCopies()
    {
        var layer = new Layer("test", new PixelGrid(512, 512));
        var frame = new AnimationFrame([layer]);
        Assert.Null(await RecoveryStore.CaptureAsync([frame], ["123456"], 0, 8, () => false));
        var result = await RecoveryStore.CaptureAsync([frame], ["123456"], 0, 8, () => true);
        layer.Grid.Set(0, 0, -1);
        Assert.Equal(0, result!.Frames[0].Layers[0].Grid.Get(0, 0));
    }

    [Fact]
    public void FailedJournalPublishPreservesProjectAndReportsDegradation()
    {
        using var dir = new TempDir();
        string path = dir.File("backup.pxproj");
        Directory.CreateDirectory(dir.File("backup.undo"));
        var store = new RecoveryStore();
        var frame = new AnimationFrame([new Layer("Layer", new PixelGrid(4, 4))]);
        var snapshot = RecoveryStore.Capture([frame], ["FF0000"], 0, 8);
        Assert.True(store.Write(path, snapshot, store.Epoch));
        Assert.True(store.JournalUnavailable);
        Assert.NotNull(ProjectFile.TryLoad(path, out _));
        Assert.True(store.Write(dir.File("retry.pxproj"), snapshot, store.Epoch));
        Assert.False(store.JournalUnavailable);
    }

    [Fact]
    public void SnapshotIsIsolatedAndJournalRequiresMatchingGeneration()
    {
        using var dir = new TempDir();
        var path = dir.File("session.pxproj");
        var journalPath = Path.ChangeExtension(path, ".undo");
        var layer = new Layer("Layer", new PixelGrid(4, 4));
        var frames = new[] { new AnimationFrame([layer]) { Tag = "idle", DurationMs = 250 } };
        int red = Argb.FromRgb(0xff0000);
        int blue = Argb.FromRgb(0x0000ff);
        layer.History.Commit(layer.Grid.Snapshot());
        layer.Grid.Set(0, 0, red);
        var store = new RecoveryStore();
        var first = RecoveryStore.Capture(frames, ["FF0000"], 0, 8);

        layer.History.Commit(layer.Grid.Snapshot());
        layer.Grid.Set(0, 0, blue);
        layer.Name = "New layer";
        frames[0].Tag = "move";
        frames[0].DurationMs = 100;
        Assert.True(store.Write(path, first, store.Epoch));

        var recovered = Assert.IsType<ProjectFile.LoadResult>(ProjectFile.TryLoad(path, out _));
        Assert.Equal(red, recovered.Grid.Get(0, 0));
        Assert.Equal("Layer", recovered.Layers[0].Name);
        Assert.Equal("idle", recovered.Frames[0].Tag);
        Assert.Equal(250, recovered.Frames[0].DurationMs);
        Assert.True(UndoJournal.TryLoad(journalPath, recovered.Frames, out int steps, recovered.RecoveryGeneration));
        Assert.Equal(1, steps);
        byte[] oldJournal = File.ReadAllBytes(journalPath);

        Assert.True(store.Write(path, RecoveryStore.Capture(frames, ["FF0000"], 0, 8), store.Epoch));
        File.WriteAllBytes(journalPath, oldJournal);
        var newer = Assert.IsType<ProjectFile.LoadResult>(ProjectFile.TryLoad(path, out _));
        Assert.Equal(blue, newer.Grid.Get(0, 0));
        Assert.False(UndoJournal.TryLoad(journalPath, newer.Frames, out _, newer.RecoveryGeneration));
        Assert.False(newer.Layers[0].History.CanUndo);
    }

    [Fact]
    public void InvalidatedWriteCannotRecreateDeletedBackup()
    {
        using var dir = new TempDir();
        string path = dir.File("session.pxproj");
        var store = new RecoveryStore();
        var frame = new AnimationFrame([new Layer("Layer", new PixelGrid(4, 4))]);
        var snapshot = RecoveryStore.Capture([frame], ["FF0000"], 0, 8);
        long oldEpoch = store.Epoch;
        store.InvalidatePendingWrite();

        Assert.False(store.Write(path, snapshot, oldEpoch));
        Assert.Empty(Directory.GetFiles(dir.Path));
    }

    [Fact]
    public void CandidatesAreNewestFirstAndExcludeOpenSessions()
    {
        using var dir = new TempDir();
        string[] paths = [dir.File("older.pxproj"), dir.File("newer.pxproj"), dir.File("busy.pxproj"), dir.File("current.pxproj")];
        for (int index = 0; index < paths.Length; index++)
        {
            File.WriteAllText(paths[index], "backup");
            File.SetLastWriteTimeUtc(paths[index], DateTime.UtcNow.AddMinutes(index - 10));
        }

        using var busy = RecoveryStore.TryLock(paths[2]);
        Assert.NotNull(busy);
        var candidates = RecoveryStore.FindCandidates(dir.Path, paths[3]).Select(item => item.Path).ToArray();
        Assert.Equal(new[] { paths[1], paths[0] }, candidates);
    }

    [Fact]
    public void InterruptedStagesAreRemovedOnlyForInactiveSessions()
    {
        using var dir = new TempDir();
        string activeProject = dir.File(Guid.NewGuid().ToString("N") + ".pxproj");
        string inactiveProject = dir.File(Guid.NewGuid().ToString("N") + ".pxproj");
        string activeStage = activeProject + "." + Guid.NewGuid().ToString("N") + ".stage";
        string abandonedStage = inactiveProject + "." + Guid.NewGuid().ToString("N") + ".stage.undo";
        string unrelated = dir.File("notes.pxproj.notes.stage");
        File.WriteAllText(activeStage, "active");
        File.WriteAllText(abandonedStage, "abandoned");
        File.WriteAllText(unrelated, "notes");
        using var lease = RecoveryStore.TryLock(activeProject);
        Assert.NotNull(lease);

        RecoveryStore.RemoveInterruptedStages(dir.Path);

        Assert.True(File.Exists(activeStage));
        Assert.False(File.Exists(abandonedStage));
        Assert.True(File.Exists(unrelated));
    }
}
