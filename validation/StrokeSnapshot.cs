using System.Buffers;
using System.Numerics;
using System.Runtime.Intrinsics;

namespace PixelCanvas;

/// <summary>逐点笔迹只记首次改写前的值。需要随机恢复的操作仍直接使用整图快照。</summary>
internal sealed class StrokeSnapshot
{
    private Dictionary<int, int>? _original;
    private int[]? _full;
    private bool _ownsFull;
    private const int BlockSize = 64;
    // 每页只索引 256 个块。单次落笔无需创建整幅图的块索引，拖笔时仍可直接按下标访问。
    private const int BlocksPerPage = 256;
    private int[]?[]?[]? _pages;
    private int[]? _ordered;
    private int _used;
    private int _covered;

    // 仅 CanvasControl 在同步提交结束后收回临时块。历史补丁和完整快照不进入此缓存。
    internal sealed class Scratch
    {
        internal readonly Stack<int[]> Blocks = new();
        internal readonly Stack<int[]?[]> Pages = new();
    }

    private readonly Scratch? _scratch;
    internal StrokeSnapshot(Scratch? scratch = null) => _scratch = scratch;
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveOptimization)]
    internal void ReleaseBlocks()
    {
        if (_scratch is null || _pages is null) return;
        foreach (var page in _pages)
        {
            if (page is null) continue;
            foreach (var block in page)
                if (block is { Length: BlockSize } && _scratch.Blocks.Count < 4096)
                    _scratch.Blocks.Push(block);
            if (_scratch.Pages.Count >= 256) continue;
            Array.Clear(page);
            _scratch.Pages.Push(page);
        }
        _pages = null;
    }
    internal StrokeSnapshot(int[] before) => _full = before;

    internal void Record(int[] pixels, int index)
    {
        if (_pages is not null)
        {
            RecordRun(pixels, index, 1);
            return;
        }
        if (_full is not null) return;

        // 单向笔迹只记录连续的索引和值。折返时再建立首次写入索引。
        if (_used > 0 && index == _ordered![_used - 2]) return;
        if (_original is null && (_used < 4 || (index > _ordered![_used - 2]) == (_ordered[2] > _ordered[0])))
        {
            if (_ordered is null) _ordered = new int[16];
            else if (_used == _ordered.Length) Array.Resize(ref _ordered, _used * 2);
            _ordered[_used++] = index;
            _ordered[_used++] = pixels[index];
            if (_used / 2 >= Math.Min(65536, pixels.Length / 8)) RecordRun(pixels, index, 1);
            return;
        }

        if (_original is null)
        {
            _original = new Dictionary<int, int>(_used / 2);
            for (int i = 0; i < _used; i += 2)
                _original.Add(_ordered![i], _ordered[i + 1]);
            _ordered = null;
            _used = 0;
        }
        if (_original.TryAdd(index, pixels[index]) && _original.Count >= Math.Min(65536, pixels.Length / 8))
            RecordRun(pixels, index, 1);
    }

    // 大笔刷按行记录，块边界与行边界不必重合。中途改变笔宽时保留之前的稀疏原值。
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveOptimization)]
    internal void RecordRun(int[] pixels, int start, int length)
    {
        if (_full is not null) return;
        if (_pages is null)
        {
            _pages = new int[(pixels.Length - 1) / (BlockSize * BlocksPerPage) + 1][][];
            for (int p = 0; p < _used; p += 2)
            {
                int i = _ordered![p];
                CaptureBlock(pixels, i)[i % BlockSize] = _ordered[p + 1];
            }
            _ordered = null;
            _used = 0;
            if (_original is not null)
                foreach (var (i, value) in _original)
                    CaptureBlock(pixels, i)[i % BlockSize] = value;
            _original = null;
        }
        for (int b = start / BlockSize; b <= (start + length - 1) / BlockSize; b++)
            CaptureBlock(pixels, b * BlockSize);

        // 大面积涂改时限制分块临时内存，后续写入无需再记账。
        if (_covered > pixels.Length / 8)
        {
            _full = Materialize(pixels);
            _ownsFull = true;
            _pages = null;
        }
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveOptimization)]
    private int[] CaptureBlock(int[] pixels, int index)
    {
        int b = index / BlockSize;
        var page = _pages![b / BlocksPerPage] ??=
            _scratch is not null && _scratch.Pages.TryPop(out var cached) ? cached : new int[BlocksPerPage][];
        ref var block = ref page[b % BlocksPerPage];
        if (block is null)
        {
            int start = index / BlockSize * BlockSize;
            var source = pixels.AsSpan(start, Math.Min(BlockSize, pixels.Length - start));
            if (source.Length == BlockSize && _scratch is not null && _scratch.Blocks.TryPop(out var spare))
            {
                source.CopyTo(spare);
                block = spare;
            }
            else block = source.ToArray();
            _covered += block.Length;
        }
        return block;
    }

    private IEnumerable<(int Start, int[] Block)> CapturedBlocks()
    {
        for (int p = 0; p < _pages!.Length; p++)
        {
            if (_pages[p] is not { } page) continue;
            for (int i = 0; i < page.Length; i++)
                if (page[i] is { } block)
                    yield return ((p * BlocksPerPage + i) * BlockSize, block);
        }
    }

    internal int[] Materialize(int[] pixels)
    {
        if (_full is not null)
        {
            _ownsFull = false;
            return _full;
        }
        var before = GC.AllocateUninitializedArray<int>(pixels.Length);
        pixels.CopyTo(before, 0);
        if (_pages is null)
        {
            for (int i = 0; i < _used; i += 2) before[_ordered![i]] = _ordered[i + 1];
            if (_original is not null)
                foreach (var (index, value) in _original) before[index] = value;
        }
        else
        {
            foreach (var (start, block) in CapturedBlocks()) block.CopyTo(before, start);
        }
        return before;
    }

    internal void Commit(History history, int[] pixels, long sequence)
    {
        if (_full is not null)
        {
            history.CommitChange(_full, pixels, sequence, exclusive: _ownsFull);
            return;
        }

        if (_pages is not null)
        {
            CommitBlocks(history, pixels, sequence);
            return;
        }
        if (_original is not null) CommitSparse(history, pixels, sequence);
        else if (_used > 0) CommitOrdered(history, pixels, sequence);
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveOptimization)]
    private void CommitOrdered(History history, int[] pixels, long sequence)
    {
        var patch = _ordered!;
        if (_used >= 4 && patch[2] < patch[0])
        {
            for (int l = 0, r = _used - 2; l < r; l += 2, r -= 2)
            {
                (patch[l], patch[r]) = (patch[r], patch[l]);
                (patch[l + 1], patch[r + 1]) = (patch[r + 1], patch[l + 1]);
            }
        }
        int end = 0;
        for (int i = 0; i < _used; i += 2)
        {
            int index = patch[i];
            if (pixels[index] == patch[i + 1]) continue;
            patch[end++] = index;
            patch[end++] = patch[i + 1];
        }
        if (end == 0) return;
        Array.Resize(ref patch, end);
        history.CommitPatch(patch, sequence);
    }

    // 长笔迹容易在第一次连续绘制期间触发循环内重新编译。
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveOptimization)]
    private void CommitSparse(History history, int[] pixels, long sequence)
    {
        // 日志要求递增索引。排除同一笔中又恢复为原色的像素。
        var indices = _original!.Keys.ToArray();
        Array.Sort(indices);
        int count = 0;
        foreach (int index in indices)
            if (_original[index] != pixels[index]) indices[count++] = index;
        if (count == 0) return;

        var patch = new int[count * 2];
        for (int i = 0; i < count; i++)
        {
            int index = indices[i];
            patch[i * 2] = index;
            patch[i * 2 + 1] = _original[index];
        }
        history.CommitPatch(patch, sequence);
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveOptimization)]
    private void CommitBlocks(History history, int[] pixels, long sequence)
    {
        // 每块最多 64 个像素，只有末块可能不足。统计时保留变化位，写补丁时不再读取当前网格。
        var pool = ArrayPool<(int Start, ulong Bits)>.Shared;
        var masks = pool.Rent((_covered + BlockSize - 1) / BlockSize);
        try
        {
            int count = 0, n = 0;
            foreach (var (start, block) in CapturedBlocks())
            {
                ulong changed = 0;
                int i = 0;
                if (Vector256.IsHardwareAccelerated)
                {
                    for (; i <= block.Length - 8; i += 8)
                    {
                        var a = Vector256.Create(block, i);
                        var b = Vector256.Create(pixels, start + i);
                        changed |= (ulong)Vector256.ExtractMostSignificantBits(~Vector256.Equals(a, b)) << i;
                    }
                }
                else if (Vector128.IsHardwareAccelerated)
                {
                    for (; i <= block.Length - 4; i += 4)
                    {
                        var a = Vector128.Create(block, i);
                        var b = Vector128.Create(pixels, start + i);
                        changed |= (ulong)Vector128.ExtractMostSignificantBits(~Vector128.Equals(a, b)) << i;
                    }
                }
                for (; i < block.Length; i++)
                    if (block[i] != pixels[start + i]) changed |= 1UL << i;
                if (changed == 0) continue;
                masks[n++] = (start, changed);
                count += BitOperations.PopCount(changed);
            }
            if (count == 0) return;
            var patch = history.AllocatePatch(count * 2);
            int p = 0;
            foreach (var (start, bits) in masks.AsSpan(0, n))
            {
                int b = start / BlockSize;
                var block = _pages![b / BlocksPerPage]![b % BlocksPerPage]!;
                // 方笔通常只改变块内的一段。连续区间可直接写出，避免逐像素分支。
                int first = BitOperations.TrailingZeroCount(bits);
                int end = BlockSize - BitOperations.LeadingZeroCount(bits);
                if (end - first == BitOperations.PopCount(bits))
                {
                    for (int i = first; i < end; i++)
                    {
                        patch[p++] = start + i;
                        patch[p++] = block[i];
                    }
                }
                else
                {
                    for (ulong remaining = bits; remaining != 0; remaining &= remaining - 1)
                    {
                        int i = BitOperations.TrailingZeroCount(remaining);
                        patch[p++] = start + i;
                        patch[p++] = block[i];
                    }
                }
            }
            history.CommitPatch(patch, sequence);
        }
        finally { pool.Return(masks); }
    }
}
