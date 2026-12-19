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

    [Fact]
    public async Task LargeCaptureValidatesBeforeReadingLiveFramesAfterAllocation()
    {
        var grid = new PixelGrid(1024, 1024);
        var frames = new List<AnimationFrame> { new([new Layer("a", grid), new Layer("b", grid)]) };
        var result = await RecoveryStore.CaptureAsync(frames, ["112233"], 0, 8, () =>
        {
            frames.Clear();
            return false;
        });
        Assert.Null(result);
        Assert.Empty(frames);
    }

    [Fact]
    public async Task ConcurrentEditsDoNotChangePublishedPixelsOrUndoGeneration()
    {
        using var dir = new TempDir();
        var path = dir.File("live.pxproj");
        var grid = new PixelGrid(1024, 1024);
        var layer = new Layer("paint", grid);
        var frames = new[] { new AnimationFrame([layer, new Layer("hidden", new PixelGrid(1024, 1024), false)]) };
        var stroke = new StrokeSnapshot();
        PaintOps.ApplyBrush(grid, 512, 512, 32, 0x74561234, true, true, stroke);
        stroke.Commit(layer.History, grid.RawPixels, History.NextSeq());
        var expected = grid.Snapshot();
        var store = new RecoveryStore();
        var copy = await RecoveryStore.CaptureAsync(frames, ["112233"], 0, 8, () => true);
        Assert.NotNull(copy);
        var write = Task.Run(() => store.Write(path, copy, store.Epoch));
        layer.History.ApplyTo(grid, false);
        Array.Fill(grid.RawPixels, 0x12345678);
        Assert.True(await write);
        var result = Assert.IsType<ProjectFile.LoadResult>(ProjectFile.TryLoad(path, out _));
        Assert.Equal(expected, result.Grid.RawPixels);
        Assert.False(result.Layers[1].Visible);
        Assert.True(UndoJournal.TryLoad(Path.ChangeExtension(path, ".undo"), result.Frames, out int steps, result.RecoveryGeneration));
        Assert.Equal(1, steps);
        result.Layers[0].History.ApplyTo(result.Grid, false);
        Assert.False(result.Grid.RawPixels.AsSpan().ContainsAnyExcept(0));
    }

    [Fact]
    public async Task PreparedCaptureRejectsChangedDimensionsOrMissingBuffers()
    {
        var frames = new[] { new AnimationFrame([new Layer("a", new PixelGrid(12, 8))]) };
        Assert.Null(await RecoveryStore.CopyAsync(frames, ["112233"], 0, 8, () => true,
            [new PixelGrid(8, 12)], allowYield: false));
        Assert.Null(await RecoveryStore.CopyAsync(frames, ["112233"], 0, 8, () => true,
            [], allowYield: true));
        Assert.Null(await RecoveryStore.CopyAsync(frames, ["112233"], 0, 8, () => false,
            [new PixelGrid(12, 8)], allowYield: false));
    }

    [Fact]
    public async Task PreparedCaptureUsesLatestCompleteVersionAndOwnsItsPixels()
    {
        var layer = new Layer("a", new PixelGrid(1024, 1024));
        var frames = new[] { new AnimationFrame([layer, new Layer("b", new PixelGrid(1024, 1024))]) };
        var buffers = await RecoveryStore.PrepareAsync(frames);
        Assert.NotNull(buffers);
        layer.History.Commit(layer.Grid.Snapshot());
        layer.Grid.Set(100, 200, 0x50403020);
        frames[0].Tag = "changed";
        var snapshot = await RecoveryStore.CopyAsync(frames, ["ABCDEF"], 0, 12, () => true, buffers, allowYield: false);
        Assert.NotNull(snapshot);
        layer.History.ApplyTo(layer.Grid, false);
        Assert.Equal(0, layer.Grid.Get(100, 200));
        Assert.Equal(0x50403020, snapshot.Frames[0].Layers[0].Grid.Get(100, 200));
        Assert.Equal("changed", snapshot.Frames[0].Tag);
        Assert.Equal(12, snapshot.Fps);
        Assert.Equal(0, Assert.Single(snapshot.History[0][0].Undo).Pixels[200 * 1024 + 100]);
    }

    [Fact]
    public void BothJournalTailsKeepStackOrderAndRemainImmutable()
    {
        var layer = new Layer("ink", new PixelGrid(8, 8));
        for (int i = 0; i < 60; i++)
        {
            layer.History.CommitPatch([i, 0], History.NextSeq());
            layer.Grid.RawPixels[i] = i + 1;
        }
        for (int i = 0; i < 30; i++) layer.History.ApplyTo(layer.Grid, false);
        var saved = UndoJournal.Capture([new AnimationFrame([layer])])[0][0];
        Assert.Equal(Enumerable.Range(10, 20), saved.Undo.Select(x => x.Pixels[0]));
        Assert.Equal(Enumerable.Range(30, 20).Reverse(), saved.Redo.Select(x => x.Pixels[0]));
        for (int i = 0; i < 30; i++) layer.History.ApplyTo(layer.Grid, true);
        for (int i = 0; i < 60; i++) layer.History.ApplyTo(layer.Grid, false);
        Assert.All(saved.Undo, x => Assert.Equal(0, x.Pixels[1]));
        Assert.All(saved.Redo, x => Assert.Equal(x.Pixels[0] + 1, x.Pixels[1]));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RetryFreezesActiveLayerAndHistoryButRejectsOtherChanges(bool switched)
    {
        var active = new Layer("ink", new PixelGrid(64, 64));
        var other = new Layer("base", new PixelGrid(64, 64), false);
        var frames = new[] { new AnimationFrame([other, active], 1) };
        active.History.CommitPatch([0, 0], History.NextSeq());
        active.Grid.Set(0, 0, 0x70112233);
        other.Grid.Set(0, 0, 0x45123456);
        string[] palette = ["123456"];
        int checks = 0;
        bool Valid()
        {
            if (++checks == 1)
            {
                Thread.Sleep(5); // 使下一图层跨越分片边界
                return true;
            }
            if (switched)
            {
                frames[0].Layers.Clear();
                return false;
            }
            active.History.ApplyTo(active.Grid, false);
            active.Grid.Set(0, 0, 0x10203040);
            palette[0] = "FFFFFF";
            return true;
        }
        var snapshot = await RecoveryStore.CopyAsync(frames, palette, 0, 8, Valid,
            [new PixelGrid(64, 64), new PixelGrid(64, 64)], allowYield: true, freeze: active.Grid);
        Assert.Equal(2, checks);
        if (switched) { Assert.Null(snapshot); return; }
        Assert.NotNull(snapshot);
        Assert.Equal("123456", snapshot.Palette[0]);
        Assert.Equal(0x70112233, snapshot.Frames[0].Layers[1].Grid.Get(0, 0));
        Assert.Equal(0x45123456, snapshot.Frames[0].Layers[0].Grid.Get(0, 0));
        Assert.False(snapshot.Frames[0].Layers[0].Visible);
        Assert.Equal(new[] { 0, 0 }, Assert.Single(snapshot.History[0][1].Undo).Pixels);
        Assert.Empty(snapshot.History[0][1].Redo);
    }

    [Fact]
    public async Task ForcedCaptureOwnsEveryLayerAcrossSubsequentStructuralChanges()
    {
        var frames = Enumerable.Range(0, 4).Select(i => new AnimationFrame(
            [new Layer("base", new PixelGrid(512, 512)), new Layer("ink", new PixelGrid(512, 512), false)], 1)
            { Tag = $"frame-{i}" }).ToList();
        var buffers = await RecoveryStore.PrepareAsync(frames);
        Assert.NotNull(buffers);
        int n = 0;
        foreach (var layer in frames.SelectMany(f => f.Layers))
        {
            layer.History.Commit(layer.Grid.Snapshot());
            Array.Fill(layer.Grid.RawPixels, 0x70123450 + n++);
        }
        var copy = await RecoveryStore.CopyAsync(frames, ["121212"], 2, 12, () => true, buffers, allowYield: false);
        Assert.NotNull(copy);
        foreach (var layer in frames.SelectMany(f => f.Layers)) layer.History.ApplyTo(layer.Grid, false);
        frames.Clear();
        Assert.Equal(2, copy.ActiveFrame);
        for (int i = 0; i < 8; i++)
        {
            var frame = copy.Frames[i / 2];
            Assert.Equal($"frame-{i / 2}", frame.Tag);
            Assert.Equal(i % 2 == 0, frame.Layers[i % 2].Visible);
            Assert.False(frame.Layers[i % 2].Grid.RawPixels.AsSpan().ContainsAnyExcept(0x70123450 + i));
            var undo = Assert.Single(copy.History[i / 2][i % 2].Undo);
            Assert.False(undo.Pixels.AsSpan().ContainsAnyExcept(0));
        }
    }

    [Fact]
    public async Task ForcedCaptureRejectsStaleVersionAndMismatchedLastLayer()
    {
        var layers = Enumerable.Range(0, 5).Select(i => new Layer($"L{i}", new PixelGrid(8, 8))).ToList();
        var buffers = layers.Select(_ => new PixelGrid(8, 8)).ToArray();
        var frames = new[] { new AnimationFrame(layers) };
        Assert.Null(await RecoveryStore.CopyAsync(frames, [], 0, 8, () => false, buffers, allowYield: false));
        buffers[^1] = new PixelGrid(4, 16);
        Assert.Null(await RecoveryStore.CopyAsync(frames, [], 0, 8, () => true, buffers, allowYield: false));
    }
}
