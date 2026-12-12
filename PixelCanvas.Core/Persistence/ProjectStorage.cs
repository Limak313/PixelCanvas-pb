using System.Security.Cryptography;

namespace PixelCanvas;

/// <summary>Optimistic file binding, checked reads and conflict-preserving publication.</summary>
internal sealed class ProjectStorage(string conflict, string verifyFailed, string tooLarge, string changedReading)
{
    internal byte[] PublishProject(string path, byte[]? expected, Action<string> write)
    {
        string key = Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(Path.GetFullPath(path).ToUpperInvariant())));
        using var gate = new Mutex(false, "PixelCanvas.Save." + key);
        string stage = path + "." + Guid.NewGuid().ToString("N") + ".pending";
        string backup = stage + ".pxproj";
        try
        {
            write(stage);
            var digest = Fingerprint(stage) ?? throw new IOException(verifyFailed);
            try { if (!gate.WaitOne(TimeSpan.FromSeconds(5))) throw new IOException(conflict); }
            catch (AbandonedMutexException) { /* Ownership transferred. Recheck the target below. */ }
            try
            {
                if (!SameFingerprint(expected, Fingerprint(path))) throw new IOException(conflict);
                if (expected is null) File.Move(stage, path);
                else
                {
                    // An external writer need not observe the mutex. Keep the exact file displaced by Replace.
                    File.Replace(stage, path, backup);
                    if (!SameFingerprint(expected, Fingerprint(backup)))
                        throw new IOException(conflict + Environment.NewLine + backup);
                }
                if (!SameFingerprint(digest, Fingerprint(path))) throw new IOException(verifyFailed);
                if (expected is not null) AtomicFile.TryDelete(backup);
                return digest;
            }
            finally { gate.ReleaseMutex(); }
        }
        finally { AtomicFile.TryDelete(stage); }
    }

    internal byte[]? Fingerprint(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (stream.Length > ProjectFile.MaxFileBytes) throw new IOException(tooLarge);
            return SHA256.HashData(stream);
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    private static bool SameFingerprint(byte[]? a, byte[]? b) =>
        a is null ? b is null : b is not null && CryptographicOperations.FixedTimeEquals(a, b);

    internal sealed class ProjectChangedWhileReadingException : IOException
    {
        public ProjectChangedWhileReadingException(string message) : base(message) { }
    }

    internal (ProjectFile.LoadResult Project, byte[] Fingerprint) ReadProjectChecked(string path)
    {
        byte[]? before = Fingerprint(path);
        var project = ProjectFile.TryLoad(path, out string error) ?? throw new InvalidDataException(error);
        byte[]? after = Fingerprint(path);
        if (before is null || after is null || !SameFingerprint(before, after))
            throw new ProjectChangedWhileReadingException(changedReading);
        return (project, after);
    }
}
