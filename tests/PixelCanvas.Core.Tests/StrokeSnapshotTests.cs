using Xunit;

namespace PixelCanvas.Tests;

public sealed class StrokeSnapshotTests
{
    [Theory]
    [InlineData(64, 511)]
    [InlineData(64, 512)]
    [InlineData(64, 2048)]
    [InlineData(1024, 65535)]
    [InlineData(1024, 65536)]
    [InlineData(1024, 65537)]
    public void OriginalPixelsSurviveRepeatedWritesAndFallback(int side, int count)
    {
        using var dir = new TempDir();
        var session = new EditorSession();
        var grid = new PixelGrid(side, side);
        var layer = new Layer("alpha", grid);
        layer.SetHistoryBudget(session.Budget);
        session.Document.Frames.Add(new AnimationFrame([layer]));
        var pixels = grid.RawPixels;
        for (int i = 0; i < pixels.Length; i++) pixels[i] = 0x47000000 | i;
        var before = grid.Snapshot();
        var stroke = new StrokeSnapshot();
        for (int i = count - 1; i >= 0; i--)
        {
            int index = i * 37 % pixels.Length;
            stroke.Record(pixels, index);
            pixels[index] = 0;
            stroke.Record(pixels, index);
            pixels[index] = 0x20223344;
        }
        Assert.Equal(before, stroke.Materialize(pixels));
        session.History.Commit(layer, stroke);
        var after = grid.Snapshot();
        Assert.Equal(Math.Min(count * 8L, pixels.Length * 4L), session.Budget.RetainedBytes);
        var path = dir.File("brush.undo");
        UndoJournal.Save(path, session.Document.Frames);
        layer.History.Clear();
        Assert.True(UndoJournal.TryLoad(path, session.Document.Frames, out int restored));
        Assert.Equal(1, restored);
        Assert.True(session.History.Step(false));
        Assert.Equal(before, grid.RawPixels);
        Assert.True(session.History.Step(true));
        Assert.Equal(after, grid.RawPixels);
    }

    [Fact]
    public void BrushAndEraserMatchMirrorReferenceIncludingClippedEdges()
    {
        var random = new Random(1215);
        for (int pass = 0; pass < 80; pass++)
        {
            var grid = new PixelGrid(65, 43);
            var expected = new PixelGrid(65, 43);
            var stroke = new StrokeSnapshot();
            for (int i = 0; i < 12; i++)
            {
                int x = random.Next(-8, 68), y = random.Next(-8, 46), size = random.Next(1, 33);
                int color = i % 3 == 2 ? 0 : (int)random.NextInt64(1L << 32);
                bool h = (pass & 1) != 0, v = (pass & 2) != 0, changed = false;
                for (int py = y; py < y + size; py++)
                    for (int px = x; px < x + size; px++)
                        if (expected.InBounds(px, py))
                            foreach (var (mx, my) in PaintOps.MirrorPoints(expected, px, py, h, v))
                            {
                                changed |= expected.Get(mx, my) != color;
                                expected.Set(mx, my, color);
                            }
                Assert.Equal(changed, PaintOps.ApplyBrush(grid, x, y, size, color, h, v, stroke));
                Assert.Equal(expected.RawPixels, grid.RawPixels);
            }
            Assert.Equal(new int[65 * 43], stroke.Materialize(grid.RawPixels));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CapturedJournalAndGridReferencesSurviveRepeatedTransfers(bool dense)
    {
        var session = new EditorSession();
        var grid = new PixelGrid(129, 97);
        var layer = new Layer("a", grid);
        layer.SetHistoryBudget(session.Budget);
        session.Document.Frames.Add(new AnimationFrame([layer]));
        var raw = grid.RawPixels;
        for (int i = 0; i < raw.Length; i++) raw[i] = 0x40000000 | i;
        var before = grid.Snapshot();
        var stroke = new StrokeSnapshot();
        int end = dense ? grid.Height : 8;
        for (int y = 0; y < end; y += 8)
            for (int x = 0; x < grid.Width; x += 8)
                PaintOps.ApplyBrush(grid, x, y, 8, 0, false, false, stroke);
        session.History.Commit(layer, stroke);
        var after = grid.Snapshot();
        long budget = session.Budget.RetainedBytes;
        Assert.Equal(dense ? raw.Length * 4L : 8L * 8 * grid.Width, budget);
        for (int i = 0; i < 3; i++)
        {
            Assert.True(session.History.Step(false));
            Assert.Equal(before, raw);
            Assert.True(session.History.Step(true));
            Assert.Equal(after, raw);
        }

        var undo = Assert.Single(UndoJournal.Capture(session.Document.Frames)[0][0].Undo);
        var savedUndo = undo.Pixels.ToArray();
        Assert.True(session.History.Step(false));
        var redo = Assert.Single(UndoJournal.Capture(session.Document.Frames)[0][0].Redo);
        var savedRedo = redo.Pixels.ToArray();
        Assert.True(session.History.Step(true));
        Assert.True(session.History.Step(false));
        Assert.Equal(before, raw);
        Assert.Same(raw, grid.RawPixels);
        Assert.Equal(savedUndo, undo.Pixels);
        Assert.Equal(savedRedo, redo.Pixels);
        Assert.Equal(undo.Seq, redo.Seq);
        Assert.Equal(budget, session.Budget.RetainedBytes);
    }

    [Fact]
    public void SwitchingBrushSizeKeepsOriginalValuesAcrossBlockAndTailBoundaries()
    {
        var grid = new PixelGrid(257, 135);
        var stroke = new StrokeSnapshot();
        foreach (int size in new[] { 1, 7, 8, 32, 2 })
        {
            foreach (int x in new[] { 63, 256 })
                PaintOps.ApplyBrush(grid, x, 134, size, size << 24, false, false, stroke);
        }
        Assert.Equal(new int[257 * 135], stroke.Materialize(grid.RawPixels));
        PaintOps.ApplyBrush(grid, 63, 134, 32, 0, false, false, stroke);
        PaintOps.ApplyBrush(grid, 256, 134, 1, 0, false, false, stroke);
        var history = new History();
        stroke.Commit(history, grid.RawPixels, History.NextSeq());
        Assert.False(history.CanUndo);
    }

    [Fact]
    public void MaterializedFullBrushSnapshotRemainsStableOnUndo()
    {
        var grid = new PixelGrid(32, 32);
        var layer = new Layer("test", grid);
        var session = new EditorSession();
        session.Document.Frames.Add(new AnimationFrame([layer]));
        var stroke = new StrokeSnapshot();
        PaintOps.ApplyBrush(grid, 0, 0, 32, 0x12456789, false, false, stroke);
        var original = stroke.Materialize(grid.RawPixels);
        session.History.Commit(layer, stroke);
        Assert.True(session.History.Step(false));
        Assert.Equal(new int[1024], original);
        Assert.True(session.History.Step(true));
        Assert.Equal(new int[1024], original);
    }

    [Fact]
    public void ReturningToOriginalColorDoesNotCreateAnUndoStep()
    {
        var history = new History();
        var pixels = new int[256];
        var stroke = new StrokeSnapshot();
        stroke.Record(pixels, 3);
        pixels[3] = 0x71234567;
        stroke.Record(pixels, 3);
        pixels[3] = 0;
        stroke.Commit(history, pixels, History.NextSeq());
        Assert.False(history.CanUndo);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void MonotoneAndReversingStrokesProduceSortedUniqueHistory(bool descending, bool turn)
    {
        var grid = new PixelGrid(131, 97);
        var raw = grid.RawPixels;
        for (int i = 0; i < raw.Length; i++) raw[i] = i | 0x42000000;
        var before = grid.Snapshot();
        var stroke = new StrokeSnapshot();
        var history = new History();
        int Index(int i) => 7 + 19 * (descending ? 120 - i : i);
        for (int i = 0; i <= 120; i++)
        {
            int k = Index(i);
            stroke.Record(raw, k);
            raw[k] = 0;
            stroke.Record(raw, k);
            if (i % 3 == 0) raw[k] = before[k];
        }
        if (turn)
            for (int i = 119; i >= 10; i--)
            {
                int k = Index(i);
                stroke.Record(raw, k);
                raw[k] = 0x31415926;
            }
        Assert.Equal(before, stroke.Materialize(raw));
        var after = grid.Snapshot();
        stroke.Commit(history, raw, History.NextSeq());
        var patch = Assert.Single(history.UndoEntries()).Pixels;
        Assert.Equal(Enumerable.Range(0, raw.Length).Where(i => before[i] != after[i])
            .SelectMany(i => new[] { i, before[i] }).ToArray(), patch);
        history.ApplyTo(grid, false);
        Assert.Equal(before, raw);
        history.ApplyTo(grid, true);
        Assert.Equal(after, raw);
    }

    [Fact]
    public void ReusedBlocksPreservePartialTailAndDoNotAliasUndo()
    {
        var grid = new PixelGrid(257, 257);
        var scratch = new StrokeSnapshot.Scratch();
        var history = new History();
        var pixels = grid.RawPixels;
        var states = new List<int[]>();
        for (int i = 0; i < 10; i++)
        {
            states.Add(grid.Snapshot());
            var stroke = new StrokeSnapshot(scratch);
            foreach (int offset in new[] { i * 67, pixels.Length - 97, 16350 })
            {
                stroke.RecordRun(pixels, offset, 97);
                pixels.AsSpan(offset, 97).Fill(0x40123456 + i);
            }
            Assert.Equal(states[i], stroke.Materialize(pixels));
            stroke.Commit(history, pixels, History.NextSeq());
            stroke.ReleaseBlocks();
        }
        for (int i = states.Count - 1; i >= 0; i--)
        {
            history.ApplyTo(grid, false);
            Assert.Equal(states[i], pixels);
        }
    }

    [Fact]
    public void OnlyExclusiveEvictedPatchesOfExactLengthCanBeBorrowedOnce()
    {
        const int size = 24000;
        var budget = new HistoryBudget(size * sizeof(int));
        var history = new History(budget);
        var first = new int[size];
        var second = new int[size];
        history.CommitPatch(first, History.NextSeq());
        var shared = Assert.Single(history.UndoEntries()).Pixels;
        history.CommitPatch(second, History.NextSeq());
        Assert.NotSame(shared, history.AllocatePatch(size));
        history.CommitPatch(new int[size], History.NextSeq());
        Assert.NotSame(second, history.AllocatePatch(size - 2));
        Assert.Same(second, history.AllocatePatch(size));
        Assert.NotSame(second, history.AllocatePatch(size));
        Assert.Equal(size * sizeof(int), budget.RetainedBytes);
    }

    [Fact]
    public void EvictedPatchesOfDifferentLengthsRemainExclusiveAcrossLayers()
    {
        var budget = new HistoryBudget(100000);
        var a = new History(budget);
        var b = new History(budget);
        int[] first = new int[22000], second = new int[23000], third = new int[24000];
        a.CommitPatch(first, History.NextSeq());
        b.CommitPatch(second, History.NextSeq());
        a.CommitPatch(third, History.NextSeq());
        Assert.Equal(96000, budget.RetainedBytes);
        Assert.False(b.CanUndo);
        Assert.Same(first, b.AllocatePatch(first.Length));
        Assert.Same(second, a.AllocatePatch(second.Length));
        Assert.NotSame(first, a.AllocatePatch(first.Length));
        Assert.NotSame(third, b.AllocatePatch(third.Length));
    }

    [Fact]
    public void VariableLengthReusePreservesHistoryAndPublishedUndo()
    {
        var grid = new PixelGrid(512, 256);
        var layer = new Layer("alpha", grid);
        layer.SetHistoryBudget(new HistoryBudget(300000));
        var history = layer.History;
        var pixels = grid.RawPixels;
        void Edit(int i)
        {
            var stroke = new StrokeSnapshot();
            int length = 11000 + (i % 4) * 400;
            stroke.RecordRun(pixels, 0, length);
            pixels.AsSpan(0, length).Fill(0x45000000 + i);
            stroke.Commit(history, pixels, History.NextSeq());
        }
        Edit(1);
        var saved = UndoJournal.Capture([new AnimationFrame([layer])])[0][0];
        var originalPatch = (int[])saved.Undo[0].Pixels.Clone();
        for (int i = 2; i <= 80; i++) Edit(i);
        var states = new List<int[]> { grid.Snapshot() };
        for (int i = 81; i <= 83; i++)
        {
            Edit(i);
            states.Add(grid.Snapshot());
        }
        for (int i = 2; i >= 0; i--)
        {
            history.ApplyTo(grid, false);
            Assert.True(states[i].AsSpan().SequenceEqual(pixels));
        }
        Assert.False(history.CanUndo);
        for (int i = 1; i <= 3; i++)
        {
            history.ApplyTo(grid, true);
            Assert.True(states[i].AsSpan().SequenceEqual(pixels));
        }
        Assert.True(originalPatch.AsSpan().SequenceEqual(saved.Undo[0].Pixels));
    }

    [Fact]
    public void ChangedBitsPreserveOrderAcrossHolesPagesAndShortTail()
    {
        var grid = new PixelGrid(513, 129);
        var pixels = grid.RawPixels;
        var random = new Random(1216);
        for (int i = 0; i < pixels.Length; i++) pixels[i] = random.Next();
        var before = grid.Snapshot();
        var stroke = new StrokeSnapshot();
        foreach (int start in new[] { pixels.Length - 98, 16321, 0, 32765, 62 })
        {
            stroke.RecordRun(pixels, start, 98);
            for (int i = start; i < start + 98; i++)
                if (i % 3 != 1 || i % 64 == 63) pixels[i] ^= unchecked((int)0xff335577);
        }
        pixels[^1] = ~before[^1];
        var expected = Enumerable.Range(0, pixels.Length).Where(i => pixels[i] != before[i])
            .SelectMany(i => new[] { i, before[i] }).ToArray();
        var after = grid.Snapshot();
        var history = new History();
        stroke.Commit(history, pixels, History.NextSeq());
        Assert.Equal(expected, Assert.Single(history.UndoEntries()).Pixels);
        history.ApplyTo(grid, false);
        Assert.True(before.AsSpan().SequenceEqual(pixels));
        history.ApplyTo(grid, true);
        Assert.True(after.AsSpan().SequenceEqual(pixels));
    }
}
