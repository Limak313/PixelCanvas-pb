namespace PixelCanvas;

/// <summary>Typed operations shared by the desktop, live bridge and offline project editor.</summary>
internal static class EditorService
{
    internal static int Insert(List<Layer> layers, int index, Layer layer, Action? beforeChange = null)
    {
        if (layers.Count >= 32 || (uint)index >= layers.Count) throw new ArgumentException("无法添加图层。");
        var grid = layers[index].Grid;
        if (layer.Grid.Width != grid.Width || layer.Grid.Height != grid.Height)
            throw new ArgumentException("图层尺寸不一致。");
        beforeChange?.Invoke();
        layers.Insert(index + 1, layer);
        return index + 1;
    }

    internal static (int Active, bool Changed) Delete(List<Layer> layers, int active, int index, Action? beforeChange)
    {
        if (layers.Count == 1) throw new ArgumentException("至少保留一个图层。");
        beforeChange?.Invoke();
        layers.RemoveAt(index);
        return (index < active ? active - 1 : Math.Min(active, layers.Count - 1), true);
    }

    internal static (int Active, bool Changed) Visibility(List<Layer> layers, int active, int index, bool visible, Action? beforeChange)
    {
        if (layers[index].Visible == visible) return (active, false);
        beforeChange?.Invoke();
        layers[index].Visible = visible;
        return (active, true);
    }

    internal static (int Active, bool Changed) Move(List<Layer> layers, int active, int index, int target, Action? beforeChange)
    {
        if (target < 0 || target >= layers.Count) throw new ArgumentException("目标图层索引超出范围。");
        if (target == index) return (active, false);
        beforeChange?.Invoke();
        var selected = layers[active];
        var layer = layers[index];
        layers.RemoveAt(index);
        layers.Insert(target, layer);
        return (layers.IndexOf(selected), true);
    }
}
