namespace PixelCanvas;

/// <summary>Orders structural and pixel actions. A batch shares one sequence across its participants.</summary>
internal sealed class EditorHistory(CanvasDocument document)
{
    internal StructureUndo Structure { get; } = new();

    private void Branch()
    {
        Structure.ClearRedo();
        foreach (var frame in document.Frames)
            foreach (var layer in frame.Layers) layer.History.ClearRedo();
    }

    internal void RecordStructure(bool includeFps)
    {
        var before = Structure.Capture(document.Frames, document.ActiveFrame, includeFps ? document.Fps : null);
        Branch();
        Structure.Commit(before);
    }

    internal void Commit(Layer layer, int[] before)
    {
        Branch();
        layer.History.CommitChange(before, layer.Grid.RawPixels, History.NextSeq());
    }

    internal void Commit(Layer layer, StrokeSnapshot before)
    {
        Branch();
        before.Commit(layer.History, layer.Grid.RawPixels, History.NextSeq());
    }

    internal Action<Layer, int[]> Transaction()
    {
        long? sequence = null;
        return (layer, before) =>
        {
            if (sequence is null) { Branch(); sequence = History.NextSeq(); }
            layer.History.CommitChange(before, layer.Grid.RawPixels, sequence.Value);
        };
    }

    internal bool CanStep(bool redo) => (redo ? Structure.CanRedo : Structure.CanUndo) || BestPixelHistory(redo) is not null;

    internal bool Step(bool redo, Layer? only = null)
    {
        if (only is not null) return Apply(only, redo);
        var pixel = BestPixelHistory(redo);
        if ((redo ? Structure.CanRedo : Structure.CanUndo) &&
            (pixel is null || (redo ? Structure.RedoSeq < pixel.Value.Seq : Structure.UndoSeq > pixel.Value.Seq)))
        {
            var current = Structure.Capture(document.Frames, document.ActiveFrame, document.Fps);
            var snapshot = redo ? Structure.Redo(current) : Structure.Undo(current);
            document.Frames = Structure.Restore(snapshot).ToList();
            document.ActiveFrame = snapshot.ActiveFrame;
            if (snapshot.Fps is int rate) document.Fps = rate;
            return true;
        }
        if (pixel is not { } action) return false;
        document.ActiveFrame = action.Frame;
        document.Current.ActiveLayer = action.Layer;
        foreach (var layer in document.Current.Layers)
            if ((redo ? layer.History.RedoSeq : layer.History.UndoSeq) == action.Seq)
                Apply(layer, redo);
        return true;
    }

    private static bool Apply(Layer layer, bool redo)
    {
        var history = layer.History;
        if (redo ? !history.CanRedo : !history.CanUndo) return false;
        history.ApplyTo(layer.Grid, redo);
        return true;
    }

    private (int Frame, int Layer, long Seq)? BestPixelHistory(bool redo)
    {
        (int Frame, int Layer, long Seq)? best = null;
        long sideEdge = redo ? long.MaxValue : long.MinValue;
        for (int f = 0; f < document.Frames.Count; f++)
        {
            var layers = document.Frames[f].Layers;
            for (int l = 0; l < layers.Count; l++)
            {
                long seq = redo ? layers[l].History.RedoSeq : layers[l].History.UndoSeq;
                if (seq == sideEdge) continue;
                if (best is null || (redo ? seq < best.Value.Seq : seq > best.Value.Seq)) best = (f, l, seq);
            }
        }
        return best;
    }
}
