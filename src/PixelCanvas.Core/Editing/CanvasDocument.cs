namespace PixelCanvas;

/// <summary>Persistent content and active selection, independent of any view.</summary>
internal sealed class CanvasDocument
{
    internal List<AnimationFrame> Frames { get; set; } = [];
    internal List<string> Palette { get; set; } = [];
    internal int ActiveFrame { get; set; }
    internal int Fps { get; set; } = 8;
    internal AnimationFrame Current => Frames[ActiveFrame];
    internal byte[] Digest() => DocumentContent.Digest(Frames, Palette, Fps);

    internal void Write(string path, bool overwrite) =>
        ProjectFile.Save(path, Current.Layers, Current.ActiveLayer, Palette, overwrite, Frames, ActiveFrame, Fps);

    internal static CanvasDocument FromProject(ProjectFile.LoadResult source) => new()
    {
        Frames = source.Frames, Palette = source.Palette, ActiveFrame = source.ActiveFrame, Fps = source.FramesPerSecond
    };
}

/// <summary>One open document. File binding and history are not shared across windows.</summary>
internal sealed class EditorSession
{
    internal CanvasDocument Document { get; private set; } = new();
    internal HistoryBudget Budget { get; set; } = new();
    internal EditorHistory History { get; private set; }
    internal EditorSession() => History = new EditorHistory(Document);
    internal string? Path { get; private set; }
    internal byte[]? Fingerprint { get; private set; }
    internal bool Dirty { get; set; }
    internal long Revision { get; set; }
    private byte[]? _saved;

    internal bool AtSavePoint => _saved is not null && _saved.AsSpan().SequenceEqual(Document.Digest());

    internal void Bind(string? path, byte[]? fingerprint)
    {
        Path = path;
        Fingerprint = fingerprint;
        Dirty = path is null;
        _saved = Dirty ? null : Document.Digest();
    }

    internal void Load(ProjectFile.LoadResult source, string? path, byte[]? fingerprint)
    {
        Document = CanvasDocument.FromProject(source);
        Budget = new HistoryBudget();
        foreach (var frame in Document.Frames)
            foreach (var layer in frame.Layers) layer.SetHistoryBudget(Budget);
        History = new EditorHistory(Document);
        Bind(path, fingerprint);
        Revision++;
    }
}
