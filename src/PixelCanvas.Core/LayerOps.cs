namespace PixelCanvas;

/// <summary>图层重命名、复制与向下合并的纯数据操作（跨平台，不依赖 System.Drawing）。</summary>
public static class LayerOps
{
    public const int MaxLayerNameLength = 100;

    /// <summary>校验并规范化图层名称（去除首尾空白，长度 1–100）。</summary>
    public static string ValidateName(string? name)
    {
        string trimmed = (name ?? string.Empty).Trim();
        if (trimmed.Length == 0 || trimmed.Length > MaxLayerNameLength)
            throw new ArgumentException($"图层名称不能为空，且最多 {MaxLayerNameLength} 个字符。");
        return trimmed;
    }

    /// <summary>生成复制图层名称并确保总长度不超过 <see cref="MaxLayerNameLength"/>。</summary>
    public static string MakeCopyName(string sourceName, string suffix)
    {
        string baseName = (sourceName ?? string.Empty).Trim();
        string safeSuffix = suffix ?? string.Empty;
        if (safeSuffix.Length >= MaxLayerNameLength)
            return safeSuffix[..MaxLayerNameLength];
        int maxBase = MaxLayerNameLength - safeSuffix.Length;
        if (baseName.Length > maxBase)
            baseName = baseName[..maxBase].TrimEnd();
        return baseName + safeSuffix;
    }

    /// <summary>深拷贝单个图层（新网格、新撤销历史并绑定内存预算）。</summary>
    public static Layer CloneLayer(Layer source, string name, HistoryBudget? budget = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        string validName = ValidateName(name);
        var grid = new PixelGrid(source.Grid.Width, source.Grid.Height);
        grid.Restore(source.Grid.Snapshot());
        var layer = new Layer(validName, grid, source.Visible);
        if (budget is not null) layer.SetHistoryBudget(budget);
        return layer;
    }

    /// <summary>
    /// 将 <paramref name="top"/> 向下合并到 <paramref name="bottom"/>，返回全新图层实例；
    /// 不修改两个源图层的像素网格，确保 <see cref="StructureUndo"/> 撤销时能无损恢复原状。
    /// </summary>
    public static Layer MergeOver(Layer bottom, Layer top, HistoryBudget? budget = null)
    {
        ArgumentNullException.ThrowIfNull(bottom);
        ArgumentNullException.ThrowIfNull(top);
        if (bottom.Grid.Width != top.Grid.Width || bottom.Grid.Height != top.Grid.Height)
            throw new ArgumentException("合并图层的画布尺寸必须一致。");

        var mergedGrid = new PixelGrid(bottom.Grid.Width, bottom.Grid.Height);
        mergedGrid.Restore(bottom.Grid.RawPixels);
        int[] topPixels = top.Grid.RawPixels;
        int[] destPixels = mergedGrid.RawPixels;
        for (int i = 0; i < topPixels.Length; i++)
        {
            if (topPixels[i] != Argb.Transparent)
                destPixels[i] = Argb.Over(topPixels[i], destPixels[i]);
        }

        var merged = new Layer(bottom.Name, mergedGrid, bottom.Visible);
        if (budget is not null) merged.SetHistoryBudget(budget);
        return merged;
    }
}
