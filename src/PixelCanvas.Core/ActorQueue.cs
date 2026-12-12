using System.Diagnostics;
using System.Text.Json;

namespace PixelCanvas;

internal sealed record ActorOptions(
    string Background = "Auto",
    string Layout = "Free",
    int Cols = 1,
    int Rows = 1,
    int Gap = 1,
    int Threshold = 32,
    int Tolerance = 24,
    string Group = "Smart",
    int Template = 0,
    string Mode = "Smart",
    string Preset = "Auto",
    int Width = 0,
    int Height = 0,
    bool Preview = false,
    int AnchorX = 0,
    int AnchorY = 0
);

internal sealed record ActorJob(
    Guid Id,
    string Input,
    string Digest,
    string Destination,
    ActorOptions Options,
    string State = "Queued",
    string[]? Report = null
);

internal static class ActorQueue
{
    static string Root => Path.Combine(AppPaths.SettingsRoot, "actor-jobs");

    static string FileOf(Guid id) => Path.Combine(Root, id.ToString("N") + ".json");

    static ActorJob Read(string file)
    {
        using var s = new FileStream(
            file,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete
        );
        return JsonSerializer.Deserialize<ActorJob>(s) ?? throw new InvalidDataException();
    }

    static ActorJob? TryRead(string file)
    {
        try
        {
            return Read(file);
        }
        catch (Exception e) when (e is IOException or JsonException or InvalidDataException)
        {
            Trace.WriteLine(e);
            return null;
        }
    }

    static ActorJob Save(ActorJob j)
    {
        // File viewers on Windows can briefly block atomic replacement.
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                AtomicFile.Write(FileOf(j.Id), s => JsonSerializer.Serialize(s, j));
                return j;
            }
            catch (Exception ex)
                when (attempt < 6
                    && (
                        ex is UnauthorizedAccessException
                        || ex is IOException && (ex.HResult & 65535) == 32
                    )
                )
            {
                Thread.Sleep(15 << attempt);
            }
        }
    }

    internal static List<ActorJob> All()
    {
        List<ActorJob> result = [];
        if (Directory.Exists(Root))
            foreach (var p in Directory.GetFiles(Root, "*.json"))
            {
                if (TryRead(p) is ActorJob item)
                    result.Add(item);
            }
        return result;
    }

    static T Locked<T>(Func<T> run)
    {
        using var m = new Mutex(false, @"Local\PixelCanvas.ActorJobs");
        try
        {
            if (!m.WaitOne(10000))
                throw new TimeoutException();
        }
        catch (AbandonedMutexException) { }
        try
        {
            return run();
        }
        finally
        {
            m.ReleaseMutex();
        }
    }

    internal static ActorJob Submit(string input, string destination, ActorOptions options)
    {
        if (
            !Path.IsPathFullyQualified(input)
            || !Path.IsPathFullyQualified(destination)
            || !File.Exists(input)
            || new FileInfo(input).Length > ProjectFile.MaxFileBytes
        )
            throw new ArgumentException("请输入有效绝对路径");
        if (
            options.AnchorX is < 0 or > 16384
            || options.AnchorY is < 0 or > 16384
            || options.Width is < 0 or > 1024
            || options.Height is < 0 or > 1024
            || options.Threshold is < 1 or > 255
            || options.Template is < 0 or > 3
            || options.Gap is < 0 or > 1024
            || options.Tolerance is < 0 or > 255
        )
            throw new ArgumentException("参数超限");
        var job = new ActorJob(
            Guid.NewGuid(),
            input,
            ActorExport.Hash(input),
            Path.GetFullPath(destination),
            options
        );
        return Locked(() =>
        {
            Directory.CreateDirectory(Root);
            var prev = All()
                .FirstOrDefault(j =>
                    (j.State is "Queued" or "Running" or "Paused" or "Writing")
                    && string.Equals(
                        j.Destination,
                        job.Destination,
                        StringComparison.OrdinalIgnoreCase
                    )
                );
            if (prev != null)
                return prev.Input == input && prev.Digest == job.Digest && prev.Options == options
                    ? prev
                    : throw new IOException("输出目录正在使用");
            return Save(job);
        });
    }

    internal static ActorJob Control(Guid id, string command) =>
        Locked(() =>
        {
            var j = Read(FileOf(id));
            return command switch
            {
                "pause" when j.State is "Running" or "Queued" => Save(j with { State = "Paused" }),
                "cancel" when j.State is "Queued" or "Running" or "Paused" or "Review" => Save(
                    j with
                    {
                        State = "Cancelled",
                    }
                ),
                "retry" when j.State is "Failed" or "Paused" or "Review" => Save(
                    j with
                    {
                        State = "Queued",
                        Report = null,
                    }
                ),
                "status" => j,
                _ => throw new InvalidOperationException("当前状态无法执行该操作"),
            };
        });

    static bool Pending(ActorJob j) => j.State is "Queued" or "Running" or "Writing";

    internal static void Start(bool desktop)
    {
        if (!OperatingSystem.IsWindows() || !All().Any(Pending))
            return;
        string path = Path.GetFullPath(
            Path.Combine(AppContext.BaseDirectory, "..", "app", "PixelCanvas.exe")
        );
        if (desktop || !File.Exists(path))
            path = Path.Combine(AppContext.BaseDirectory, "PixelCanvas.exe");
        using var child = Process.Start(
            new ProcessStartInfo(path, "--actor-worker")
            {
                UseShellExecute = true,
                WindowStyle = ProcessWindowStyle.Hidden,
            }
        );
    }

    internal static void Resume(bool desktop)
    {
        try
        {
            Start(desktop);
        }
        catch (Exception e)
        {
            Trace.WriteLine(e);
        }
    }

    internal static void Drain(Func<ActorJob, ActorProject> process)
    {
        Directory.CreateDirectory(Root);
        using var mutex = new Mutex(false, @"Local\PixelCanvas.ActorWorker");
        try
        {
            if (!mutex.WaitOne(0))
                return;
        }
        catch (AbandonedMutexException) { }
        bool owns = true;
        try
        {
            while (true)
            {
                var job = Locked(() =>
                {
                    var j = Directory
                        .EnumerateFiles(Root, "*.json")
                        .Select(TryRead)
                        .FirstOrDefault(x => x != null && Pending(x));
                    if (j == null)
                    {
                        mutex.ReleaseMutex();
                        owns = false;
                        return null;
                    }
                    return Save(j with { State = "Running" });
                });
                if (job == null)
                    return;
                bool Transition(string state, string[]? report = null) =>
                    Locked(() =>
                    {
                        if (Read(FileOf(job.Id)).State is not ("Running" or "Writing"))
                            return false;
                        Save(job with { State = state, Report = report });
                        return true;
                    });
                try
                {
                    void Check()
                    {
                        if (ActorExport.Hash(job.Input) != job.Digest)
                            throw new IOException("源文件已修改，请重新提交");
                    }
                    Check();
                    var a = process(job);
                    Check();
                    var issues = a.Inspect();
                    bool review =
                        job.Options.Preview
                        || a.MaskWarning != null
                        || issues.Any(s =>
                            s.Contains("主体越界")
                            || s.Contains("空帧")
                            || s.Contains("面积突变")
                            || s.Contains("背景残留")
                        );
                    if (!Transition("Writing"))
                        continue;
                    string draft = Path.Combine(Root, job.Id + ".pxproj");
                    a.Save(draft);
                    if (!review)
                    {
                        a.Export(job.Destination);
                        a.Save(draft);
                    }
                    Transition(review ? "Review" : "Done", [draft, .. issues]);
                }
                catch (Exception e)
                {
                    Transition("Failed", [e.Message]);
                }
            }
        }
        finally
        {
            if (owns)
                mutex.ReleaseMutex();
        }
    }
}
