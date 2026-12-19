namespace PixelCanvas;

internal sealed class RecoveryStore
{
    internal sealed record Candidate(string Path, DateTime SavedAt)
    {
        public override string ToString() => $"{SavedAt:yyyy-MM-dd HH:mm:ss}  ·  {System.IO.Path.GetFileNameWithoutExtension(Path)}";
    }

    internal sealed record Snapshot(AnimationFrame[] Frames, string[] Palette, int ActiveFrame, int Fps, UndoJournal.LayerStacks[][] History);

    private readonly object _publishLock = new();
    private long _epoch;

    internal bool JournalUnavailable { get; private set; }
    internal long Epoch => Volatile.Read(ref _epoch);

    // Once this returns, an earlier worker can only finish and clean up its staging files.
    internal void InvalidatePendingWrite()
    {
        lock (_publishLock) _epoch++;
    }

    internal static Snapshot Capture(IReadOnlyList<AnimationFrame> frames, IReadOnlyList<string> palette, int activeFrame, int fps)
    {
        var copy = frames.Select(frame => new AnimationFrame(frame.Layers.Select(layer =>
        {
            var grid = new PixelGrid(layer.Grid.Width, layer.Grid.Height);
            grid.Restore(layer.Grid.RawPixels);
            return new Layer(layer.Name, grid, layer.Visible);
        }).ToList(), frame.ActiveLayer)
        {
            Tag = frame.Tag,
            DurationMs = frame.DurationMs,
        }).ToArray();
        return new Snapshot(copy, palette.ToArray(), activeFrame, fps, UndoJournal.Capture(frames));
    }

    // Copy on the owning UI thread in small slices. Revalidate before touching a live list again.
    internal static async Task<Snapshot?> CaptureAsync(IReadOnlyList<AnimationFrame> frames,
        IReadOnlyList<string> palette, int activeFrame, int fps, Func<bool> stillCurrent)
    {
        var buffers = await PrepareAsync(frames);
        if (!stillCurrent()) return null;
        return await CopyAsync(frames, palette, activeFrame, fps, stillCurrent, buffers, allowYield: true);
    }

    internal static Task<PixelGrid[]?> PrepareAsync(IReadOnlyList<AnimationFrame> frames)
    {
        // 只把尺寸交给后台。大工程先分配并触及目标页，避免 UI 线程在复制时承担首次缺页。
        var sizes = new List<(int Width, int Height)>();
        long pixelCount = 0;
        foreach (var frame in frames)
            foreach (var layer in frame.Layers)
            {
                sizes.Add((layer.Grid.Width, layer.Grid.Height));
                pixelCount += layer.Grid.RawPixels.Length;
            }

        return pixelCount >= 2 * 1024 * 1024
            ? Task.Run<PixelGrid[]?>(() => PrepareBuffers(sizes))
            : Task.FromResult<PixelGrid[]?>(null);
    }

    // 预分配期间可继续编辑。复制开始时才固定文档版本，尺寸变化则放弃本轮。
    internal static async Task<Snapshot?> CopyAsync(IReadOnlyList<AnimationFrame> frames,
        IReadOnlyList<string> palette, int activeFrame, int fps, Func<bool> stillCurrent,
        PixelGrid[]? buffers, bool allowYield, PixelGrid? freeze = null)
    {
        var copies = new AnimationFrame[frames.Count];
        int next = 0;
        var timer = System.Diagnostics.Stopwatch.StartNew();
        // 在第一次让出 UI 前固定活动层、元数据和历史，随后只读取其余图层。
        bool parallel = !allowYield && freeze is null && buffers is { Length: >= 4 } && Environment.ProcessorCount > 1;
        var pending = freeze is null && !parallel ? null : new List<(PixelGrid Source, PixelGrid Target)>();
        for (int f = 0; f < frames.Count; f++)
        {
            var source = frames[f];
            var layers = new List<Layer>(source.Layers.Count);
            copies[f] = new AnimationFrame(layers, source.ActiveLayer) { Tag = source.Tag, DurationMs = source.DurationMs };
            foreach (var layer in source.Layers)
            {
                if (buffers is not null && (next >= buffers.Length || buffers[next].Width != layer.Grid.Width ||
                    buffers[next].Height != layer.Grid.Height)) return null;
                var grid = buffers is null ? new PixelGrid(layer.Grid.Width, layer.Grid.Height) : buffers[next++];
                if (pending is not null && layer.Grid != freeze) pending.Add((layer.Grid, grid));
                else grid.Restore(layer.Grid.RawPixels);
                layers.Add(new Layer(layer.Name, grid, layer.Visible));
                if (pending is null && allowYield && timer.Elapsed.TotalMilliseconds >= 1.4 && (f + 1 < frames.Count || layers.Count < source.Layers.Count))
                {
                    await Task.Delay(1);
                    if (!stillCurrent()) return null;
                    timer.Restart();
                }
            }
        }
        if (!stillCurrent()) return null;
        var snapshot = new Snapshot(copies, palette.ToArray(), activeFrame, fps, UndoJournal.Capture(frames));
        if (parallel)
        {
            // 连续结构冲突的兜底仍在同一个 UI 回调内完成。工作线程只读固定的源数组，
            // 各自写入独立目标，等待全部结束后才向消息循环交还控制权。
            ForBuffers(pending!.Count, i =>
            {
                var pair = pending[i];
                pair.Target.Restore(pair.Source.RawPixels);
            });
        }
        else if (pending is not null)
        {
            foreach (var (source, target) in pending)
            {
                if (timer.Elapsed.TotalMilliseconds >= 1.5)
                {
                    await Task.Delay(1);
                    if (!stillCurrent()) return null;
                    timer.Restart();
                }
                target.Restore(source.RawPixels);
            }
        }
        return snapshot;
    }

    // 后台预触页与同步兜底共用并行度上限。内存不足仍由原有的自动恢复错误处理接管。
    private static void ForBuffers(int count, Action<int> copy)
    {
        if (count < 4 || Environment.ProcessorCount == 1)
        {
            for (int i = 0; i < count; i++) copy(i);
            return;
        }
        try
        {
            Parallel.For(0, count, new ParallelOptions { MaxDegreeOfParallelism = 4 }, copy);
        }
        catch (AggregateException ex) when (ex.InnerExceptions.All(e => e is OutOfMemoryException))
        {
            throw new OutOfMemoryException(ex.InnerExceptions[0].Message, ex);
        }
    }

    private static PixelGrid[] PrepareBuffers(List<(int Width, int Height)> sizes)
    {
        var grids = new PixelGrid[sizes.Count];
        ForBuffers(grids.Length, i =>
        {
            var grid = new PixelGrid(sizes[i].Width, sizes[i].Height);
            grid.Clear(); // 主动写入新页，实际像素仍由 UI 线程复制。
            grids[i] = grid;
        });
        return grids;
    }

    internal bool Write(string path, Snapshot snapshot, long epoch)
    {
        if (Epoch != epoch) return false;
        Guid generation = Guid.NewGuid();
        string projectStage = path + "." + generation.ToString("N") + ".stage";
        string journalStage = projectStage + ".undo";
        try
        {
            ProjectFile.SaveRecovery(projectStage, snapshot.Frames, snapshot.Palette, snapshot.ActiveFrame, snapshot.Fps, generation);
            if (Epoch != epoch) return false;

            var grid = snapshot.Frames[0].Layers[0].Grid;
            try { UndoJournal.Save(journalStage, snapshot.History, grid.Width, grid.Height, generation); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }

            lock (_publishLock)
            {
                if (_epoch != epoch) return false;
                File.Move(projectStage, path, overwrite: true);
                // A journal left behind after a failed replace will have a different generation.
                try
                {
                    File.Move(journalStage, Path.ChangeExtension(path, ".undo"), overwrite: true);
                    JournalUnavailable = false;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    JournalUnavailable = true;
                }
            }
            return true;
        }
        finally
        {
            AtomicFile.TryDelete(projectStage);
            AtomicFile.TryDelete(journalStage);
        }
    }

    internal static IEnumerable<Candidate> FindCandidates(string directory, string currentPath)
    {
        foreach (string path in Directory.EnumerateFiles(directory, "*.pxproj").Where(path =>
                     !string.Equals(path, currentPath, StringComparison.OrdinalIgnoreCase)).OrderByDescending(File.GetLastWriteTimeUtc))
        {
            using var lease = TryLock(path);
            if (lease is not null && File.Exists(path)) yield return new Candidate(path, File.GetLastWriteTime(path));
        }
    }

    internal static FileStream? TryLock(string projectPath)
    {
        try { return new FileStream(Path.ChangeExtension(projectPath, ".lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    internal static void RemoveInterruptedStages(string directory)
    {
        foreach (string stage in Directory.EnumerateFiles(directory, "*.pxproj.*.stage*"))
        {
            string name = Path.GetFileName(stage);
            string[] parts = name.Split('.');
            if (parts.Length < 4 || parts[1] != "pxproj" || parts[3] != "stage" ||
                !Guid.TryParseExact(parts[0], "N", out _) || !Guid.TryParseExact(parts[2], "N", out _)) continue;

            string project = Path.Combine(directory, parts[0] + ".pxproj");
            using (var lease = TryLock(project))
            {
                if (lease is null) continue;
                AtomicFile.TryDelete(stage);
            }
            if (!File.Exists(project)) AtomicFile.TryDelete(Path.ChangeExtension(project, ".lock"));
        }
    }
}
