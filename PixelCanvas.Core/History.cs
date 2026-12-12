namespace PixelCanvas;

/// <summary>各图层共享的历史内存预算，按快照进入历史的先后顺序淘汰。</summary>
public sealed class HistoryBudget
{
    public const long DefaultMaxBytes = 64L * 1024 * 1024;
    private readonly long _maxBytes;
    private long _bytes;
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

    private void Push(List<Entry> stack, int[] pixels, long seq, bool delta = false)
    {
        var entry = new Entry(this, pixels, seq) { Delta = delta };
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

    internal void Evict(Entry entry)
    {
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

    internal void Commit(int[] beforeSnapshot, long sequence)
    {
        ClearStack(_redo);
        Push(_undo, beforeSnapshot, sequence);
        if (_undo.Count > MaxSteps) Evict(_undo[0]);
    }

    // Short arrays are (index, previous value) pairs. Dense edits keep their original buffer.
    internal void CommitChange(int[] before, int[] after, long seq)
    {
        if (before.Length != after.Length) throw new ArgumentException("History dimensions differ.");
        int count = 0;
        for (int i = 0; i < before.Length; i++)
            if (before[i] != after[i] && ++count * 2 >= before.Length)
            {
                Commit(before, seq);
                return;
            }
        if (count == 0) return;
        var patch = new int[count * 2];
        for (int i = 0, p = 0; i < before.Length; i++)
        {
            if (before[i] == after[i]) continue;
            patch[p++] = i;
            patch[p++] = before[i];
        }
        ClearRedo();
        Push(_undo, patch, seq, true);
        if (_undo.Count > MaxSteps) Evict(_undo[0]);
    }

    public int[] Undo(int[] currentSnapshot) => Transfer(_undo, _redo, currentSnapshot);
    public int[] Redo(int[] currentSnapshot) => Transfer(_redo, _undo, currentSnapshot);

    private int[] Transfer(List<Entry> from, List<Entry> to, int[] current)
    {
        if (from.Count == 0) throw new InvalidOperationException("没有可用的历史。");
        var entry = Pop(from);
        if (!entry.Delta)
        {
            Push(to, current, entry.Seq);
            return entry.Pixels;
        }
        var inverse = (int[])entry.Pixels.Clone();
        var result = (int[])current.Clone();
        for (int p = 0; p < inverse.Length; p += 2)
        {
            int index = inverse[p];
            inverse[p + 1] = current[index];
            result[index] = entry.Pixels[p + 1];
        }
        Push(to, inverse, entry.Seq, true);
        return result;
    }

    /// <summary>清空重做栈：结构改动等新动作发生后，重做不再可用。</summary>
    public void ClearRedo() => ClearStack(_redo);

    public void Clear() { ClearStack(_undo); ClearStack(_redo); }

    /// <summary>撤销栈内容（旧 → 新），供撤销历史落盘使用。</summary>
    internal (int[] Pixels, long Seq)[] UndoEntries() => _undo.Select(entry => (entry.Pixels, entry.Seq)).ToArray();

    /// <summary>重做栈内容（旧 → 新），供撤销历史落盘使用。</summary>
    internal (int[] Pixels, long Seq)[] RedoEntries() => _redo.Select(entry => (entry.Pixels, entry.Seq)).ToArray();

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
