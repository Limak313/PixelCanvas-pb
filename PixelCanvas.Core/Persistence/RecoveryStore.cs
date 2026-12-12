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
        var copies = new AnimationFrame[frames.Count];
        var timer = System.Diagnostics.Stopwatch.StartNew();
        for (int f = 0; f < frames.Count; f++)
        {
            var source = frames[f];
            var layers = new List<Layer>(source.Layers.Count);
            copies[f] = new AnimationFrame(layers, source.ActiveLayer) { Tag = source.Tag, DurationMs = source.DurationMs };
            foreach (var layer in source.Layers)
            {
                var grid = new PixelGrid(layer.Grid.Width, layer.Grid.Height);
                grid.Restore(layer.Grid.RawPixels);
                layers.Add(new Layer(layer.Name, grid, layer.Visible));
                if (timer.ElapsedMilliseconds >= 4)
                {
                    await Task.Delay(1);
                    if (!stillCurrent()) return null;
                    timer.Restart();
                }
            }
        }
        return stillCurrent() ? new Snapshot(copies, palette.ToArray(), activeFrame, fps, UndoJournal.Capture(frames)) : null;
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
