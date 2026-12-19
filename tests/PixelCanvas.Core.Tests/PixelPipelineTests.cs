using System.Runtime.InteropServices;
using Xunit;

namespace PixelCanvas.Tests;

public sealed class PixelPipelineTests
{
    [Fact]
    public void EveryAlphaPairMatchesScalarSourceOver()
    {
        var bottom = new Layer("bottom", new PixelGrid(256, 256));
        var top = new Layer("top", new PixelGrid(256, 256));
        var expected = new int[65536];
        var actual = new int[65536];
        var random = new Random(911);
        for (int pass = 0; pass < 8; pass++)
        {
            for (int i = 0; i < expected.Length; i++)
            {
                int rgb1 = pass == 0 ? 0xffffff : pass == 1 ? 0 : random.Next(1 << 24);
                int rgb2 = pass == 0 ? 0 : pass == 1 ? 0xffffff : random.Next(1 << 24);
                int a = bottom.Grid.RawPixels[i] = (i >> 8 << 24) | rgb1;
                int b = top.Grid.RawPixels[i] = (i << 24) | rgb2;
                expected[i] = Argb.Over(b, Argb.Over(a, 0));
            }
            FrameComposite.Flatten([bottom, top], actual);
            Assert.Equal(expected, actual);
        }
    }

    [Fact]
    public void PartialRunsHandleOffsetsTailsHiddenLayersAndReusedBuffers()
    {
        var random = new Random(122);
        var layers = Enumerable.Range(0, 6).Select(i => new Layer(i.ToString(), new PixelGrid(137, 1))).ToArray();
        foreach (var layer in layers) random.NextBytes(MemoryMarshal.AsBytes(layer.Grid.RawPixels.AsSpan()));
        var actual = new int[137];
        var expected = new int[137];
        for (int mask = 0; mask < 64; mask++)
        {
            for (int k = 0; k < layers.Length; k++) layers[k].Visible = (mask & (1 << k)) != 0;
            int offset = mask % 11, width = mask * 2 + 1;
            Array.Fill(actual, -1);
            Array.Fill(expected, -1);
            for (int i = 0; i < width; i++)
            {
                int pixel = 0;
                foreach (var layer in layers)
                    if (layer.Visible) pixel = Argb.Over(layer.Grid.RawPixels[offset + i], pixel);
                expected[i + 3] = pixel;
            }
            FrameComposite.FlattenRun(layers, offset, actual.AsSpan(3, width));
            Assert.Equal(expected, actual);
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(8191)]
    [InlineData(8192)]
    [InlineData(8193)]
    [InlineData(16383)]
    [InlineData(16384)]
    [InlineData(32768)]
    public void HistoryPreservesPatchThresholdAndJournalRoundTrip(int changes)
    {
        using var temp = new TempDir();
        var layer = new Layer("test", new PixelGrid(256, 128));
        var frames = new List<AnimationFrame> { new([layer]) };
        var before = layer.Grid.Snapshot();
        var random = new Random(712);
        random.NextBytes(MemoryMarshal.AsBytes(before.AsSpan()));
        var after = layer.Grid.RawPixels;
        layer.Grid.Restore(before);
        for (int i = 0; i < changes; i++) after[(i * 37 + 11) % after.Length] ^= 0x7f010203;
        long sequence = History.NextSeq();
        layer.History.CommitChange(before, after, sequence);
        var entry = Assert.Single(layer.History.UndoEntries());
        Assert.Equal(sequence, entry.Seq);
        Assert.Equal(Math.Min(changes * 2, after.Length), entry.Pixels.Length);
        // 内存历史必须保留全部位，包括完全透明像素的 RGB。
        Assert.Equal(before, layer.History.Undo(after));
        Assert.Equal(after, layer.History.Redo(before));
        Assert.Equal(sequence, layer.History.UndoSeq);
        var path = temp.File("history.undo");
        UndoJournal.Save(path, frames);
        layer.History.Clear();
        Assert.True(UndoJournal.TryLoad(path, frames, out int steps));
        Assert.Equal(1, steps);
        Assert.Equal(sequence, layer.History.UndoSeq);
        // 完整快照遵循工程行编码的 AA=00 归零规则；稀疏日志存的是原始整数。
        var persisted = before.ToArray();
        if (changes * 2 >= after.Length)
            for (int i = 0; i < persisted.Length; i++)
                if ((persisted[i] >>> 24) == 0) persisted[i] = 0;
        Assert.Equal(persisted, layer.History.Undo(after));
        layer.History.CommitChange(before, before.ToArray(), History.NextSeq());
        Assert.False(layer.History.CanUndo);
        Assert.Equal(after, layer.History.Redo(persisted));
    }
}
