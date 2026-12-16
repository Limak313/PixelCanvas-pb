using System.Buffers;

namespace PixelCanvas;

/// <summary>各图层共享的历史内存预算，按快照进入历史的先后顺序淘汰。</summary>
public sealed class HistoryBudget
{
    public const long DefaultMaxBytes = 64L * 1024 * 1024;
    private readonly long _maxBytes;
    private long _bytes;
    // 只缓存已淘汰且从未共享的增量。多个弱引用允许变长笔迹复用不同尺寸，不阻止 GC 回收。
    private WeakReference<int[]>?[]? _discarded;
    private int _nextDiscard;

    internal int[] AllocatePatch(int length)
    {
        if (_discarded is not null)
        {
            foreach (var slot in _discarded)
            {
                if (slot is null || !slot.TryGetTarget(out var patch) || patch.Length != length) continue;
                slot.SetTarget(null!);
                return patch;
            }
        }
        return GC.AllocateUninitializedArray<int>(length);
    }

    internal void Recycle(History.Entry entry)
    {
        if (!entry.Delta || !entry.Exclusive || entry.Pixels.Length < 22000) return;
        _discarded ??= new WeakReference<int[]>?[32];
        ref var slot = ref _discarded[_nextDiscard];
        if (slot is null) slot = new(entry.Pixels);
        else slot.SetTarget(entry.Pixels);
        _nextDiscard = (_nextDiscard + 1) % _discarded.Length;
    }

    internal long RetainedBytes => _bytes;
    private readonly LinkedList<History.Entry> _entries = new();

    public HistoryBudget(long maxBytes = DefaultMaxBytes)
    {
        if (maxBytes < 1) throw new ArgumentOutOfRangeException(nameof(maxBytes));
        _maxBytes = maxBytes;
    }

    internal void Add(History.Entry entry)
    {
        entry.Node = _entries.AddLast(entry);
        _bytes += (long)entry.Pixels.Length * sizeof(int);
        while (_bytes > _maxBytes && _entries.First is { } first)
            first.Value.Owner.Evict(first.Value);
    }

    internal void Remove(History.Entry entry)
    {
        if (entry.Node is null) return;
        _entries.Remove(entry.Node);
        entry.Node = null;
        _bytes -= (long)entry.Pixels.Length * sizeof(int);
    }
}

/// <summary>每层最多 100 步，所有图层的撤销和重做快照共享内存预算。</summary>
public sealed class History
{
    internal sealed class Entry
    {
        internal readonly History Owner;
        internal readonly int[] Pixels;
        internal readonly long Seq;
        internal bool Delta { get; init; }
        // 仅由历史独占的数组可用于反向操作。向后台日志提供引用后永久停止复用。
        internal bool Exclusive;
        internal (int[] Pixels, long Seq) Share()
        {
            Exclusive = false;
            return (Pixels, Seq);
        }
        internal LinkedListNode<Entry>? Node;
        internal Entry(History owner, int[] pixels, long seq) { Owner = owner; Pixels = pixels; Seq = seq; }
    }

    private static long _seqCounter;

    /// <summary>全局动作序号：图层像素提交与帧结构改动共用同一计数器，用于决定撤销/重做的先后。</summary>
    public static long NextSeq() => Interlocked.Increment(ref _seqCounter);

    private readonly List<Entry> _undo = new();
    private readonly List<Entry> _redo = new();
    private readonly HistoryBudget _budget;
    private const int MaxSteps = 100;

    public History(HistoryBudget? budget = null) => _budget = budget ?? new HistoryBudget();
    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;

    /// <summary>栈顶待撤销动作的序号；为空时返回 <see cref="long.MinValue"/>。</summary>
    public long UndoSeq => _undo.Count > 0 ? _undo[^1].Seq : long.MinValue;

    /// <summary>栈顶待重做动作的序号；为空时返回 <see cref="long.MaxValue"/>。</summary>
    public long RedoSeq => _redo.Count > 0 ? _redo[^1].Seq : long.MaxValue;

    private void Push(List<Entry> stack, int[] pixels, long seq, bool delta = false, bool exclusive = false)
    {
        var entry = new Entry(this, pixels, seq) { Delta = delta, Exclusive = exclusive };
        stack.Add(entry);
        _budget.Add(entry);
    }

    private Entry Pop(List<Entry> stack)
    {
        var entry = stack[^1];
        stack.RemoveAt(stack.Count - 1);
        _budget.Remove(entry);
        return entry;
    }

    internal int[] AllocatePatch(int length) => _budget.AllocatePatch(length);

    internal void Evict(Entry entry)
    {
        _budget.Recycle(entry);
        _undo.Remove(entry);
        _redo.Remove(entry);
        _budget.Remove(entry);
    }

    private void ClearStack(List<Entry> stack)
    {
        foreach (var entry in stack) _budget.Remove(entry);
        stack.Clear();
    }

    public void Commit(int[] beforeSnapshot) => Commit(beforeSnapshot, NextSeq());

    internal void Commit(int[] beforeSnapshot, long sequence, bool exclusive = false)
    {
        ClearStack(_redo);
        Push(_undo, beforeSnapshot, sequence, exclusive: exclusive);
        if (_undo.Count > MaxSteps) Evict(_undo[0]);
    }

    // Short arrays are (index, previous value) pairs. Dense edits keep their original buffer.
    internal void CommitChange(int[] before, int[] after, long seq, bool exclusive = false)
    {
        if (before.Length != after.Length) throw new ArgumentException("History dimensions differ.");
        // 笔迹通常只改动少量像素。先跳过相同的连续区间，缓存索引以免二次扫描大图。
        int start = before.AsSpan().CommonPrefixLength(after);
        if (start == before.Length) return;
        int[] patch;
        const int maxIndices = 8192;
        var indices = ArrayPool<int>.Shared.Rent(Math.Min(before.Length, maxIndices));
        try
        {
            int count = 0, cursor = start;
            while (cursor < before.Length && count < maxIndices)
            {
                indices[count++] = cursor++;
                if (count * 2 >= before.Length)
                {
                    Commit(before, seq, exclusive);
                    return;
                }
                if (cursor < before.Length && before[cursor] == after[cursor])
                    cursor += before.AsSpan(cursor).CommonPrefixLength(after.AsSpan(cursor));
            }

            // 密集修改沿用原有的快照阈值，限制临时索引占用。
            int cached = count;
            for (int i = cursor; i < before.Length; i++)
                if (before[i] != after[i] && ++count * 2 >= before.Length)
                {
                    Commit(before, seq, exclusive);
                    return;
                }

            patch = new int[count * 2];
            int p = 0;
            for (int i = 0; i < cached; i++)
            {
                int index = indices[i];
                patch[p++] = index;
                patch[p++] = before[index];
            }
            for (int i = cursor; i < before.Length; i++)
            {
                if (before[i] == after[i]) continue;
                patch[p++] = i;
                patch[p++] = before[i];
            }
        }
        finally
        {
            ArrayPool<int>.Shared.Return(indices);
        }
        CommitPatch(patch, seq);
    }

    internal void CommitPatch(int[] patch, long seq)
    {
        ClearRedo();
        Push(_undo, patch, seq, true, exclusive: true);
        if (_undo.Count > MaxSteps) Evict(_undo[0]);
    }

    public int[] Undo(int[] currentSnapshot) => Transfer(_undo, _redo, currentSnapshot);
    public int[] Redo(int[] currentSnapshot) => Transfer(_redo, _undo, currentSnapshot);

    // 编辑器保持网格数组身份不变。公共 Undo/Redo 仍保留传入快照的值。
    internal void ApplyTo(PixelGrid grid, bool redo)
    {
        var from = redo ? _redo : _undo;
        var to = redo ? _undo : _redo;
        if (from[^1].Delta)
        {
            Transfer(from, to, grid.RawPixels, inPlace: true);
            return;
        }
        var entry = Pop(from);
        var inverse = entry.Exclusive ? entry.Pixels : grid.Snapshot();
        if (entry.Exclusive) SwapBuffers(grid.RawPixels, inverse);
        else grid.Restore(entry.Pixels);
        Push(to, inverse, entry.Seq, exclusive: true);
    }

    private static void SwapBuffers(Span<int> pixels, Span<int> snapshot)
    {
        Span<int> scratch = stackalloc int[1024];
        while (!pixels.IsEmpty)
        {
            int n = Math.Min(pixels.Length, scratch.Length);
            pixels[..n].CopyTo(scratch);
            snapshot[..n].CopyTo(pixels);
            scratch[..n].CopyTo(snapshot);
            pixels = pixels[n..];
            snapshot = snapshot[n..];
        }
    }

    private int[] Transfer(List<Entry> from, List<Entry> to, int[] current, bool inPlace = false)
    {
        if (from.Count == 0) throw new InvalidOperationException("没有可用的历史。");
        var entry = Pop(from);
        if (!entry.Delta)
        {
            Push(to, current, entry.Seq);
            return entry.Pixels;
        }
        var inverse = inPlace && entry.Exclusive ? entry.Pixels : GC.AllocateUninitializedArray<int>(entry.Pixels.Length);
        var result = inPlace ? current : (int[])current.Clone();
        for (int p = 0; p < inverse.Length; p += 2)
        {
            int index = inverse[p] = entry.Pixels[p];
            int previous = entry.Pixels[p + 1];
            inverse[p + 1] = current[index];
            result[index] = previous;
        }
        Push(to, inverse, entry.Seq, true, exclusive: true);
        return result;
    }

    /// <summary>清空重做栈：结构改动等新动作发生后，重做不再可用。</summary>
    public void ClearRedo() => ClearStack(_redo);

    public void Clear() { ClearStack(_undo); ClearStack(_redo); }

    private static (int[] Pixels, long Seq)[] ShareTail(List<Entry> stack, int limit)
    {
        int count = Math.Min(stack.Count, limit);
        if (count == 0) return [];
        var entries = new (int[] Pixels, long Seq)[count];
        for (int i = 0; i < count; i++)
            entries[i] = stack[stack.Count - count + i].Share();
        return entries;
    }

    /// <summary>撤销栈内容（旧 → 新），供撤销历史落盘使用。</summary>
    internal (int[] Pixels, long Seq)[] UndoEntries(int limit = MaxSteps) => ShareTail(_undo, limit);

    /// <summary>重做栈内容（旧 → 新），供撤销历史落盘使用。</summary>
    internal (int[] Pixels, long Seq)[] RedoEntries(int limit = MaxSteps) => ShareTail(_redo, limit);

    /// <summary>
    /// 用磁盘内容重建两个栈（顺序与内存一致：旧 → 新），并把全局动作序号推进到已见的最大值，
    /// 避免恢复出的旧序号大于后续新动作、导致撤销顺序错乱。
    /// </summary>
    internal void Restore(IReadOnlyList<(int[] Pixels, long Seq)> undo, IReadOnlyList<(int[] Pixels, long Seq)> redo, int pixelCount = 0)
    {
        Clear();
        foreach (var entry in undo) { Push(_undo, entry.Pixels, entry.Seq, entry.Pixels.Length < pixelCount); ReserveSeq(entry.Seq); }
        while (_undo.Count > MaxSteps) Evict(_undo[0]);
        foreach (var entry in redo) { Push(_redo, entry.Pixels, entry.Seq, entry.Pixels.Length < pixelCount); ReserveSeq(entry.Seq); }
        while (_redo.Count > MaxSteps) Evict(_redo[0]);
    }

    /// <summary>把全局序号推进到至少 <paramref name="seq"/>。</summary>
    internal static void ReserveSeq(long seq)
    {
        long current = Interlocked.Read(ref _seqCounter);
        while (seq > current)
        {
            long seen = Interlocked.CompareExchange(ref _seqCounter, seq, current);
            if (seen == current) return;
            current = seen;
        }
    }
}
