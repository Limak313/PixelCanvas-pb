namespace PixelCanvas;

/// <summary>无损扩边或裁剪画布时的 9 宫格内容对齐锚点。</summary>
public enum CanvasAnchor
{
    TopLeft,
    TopCenter,
    TopRight,
    MiddleLeft,
    Center,
    MiddleRight,
    BottomLeft,
    BottomCenter,
    BottomRight,
}

/// <summary>
/// 无损扩边 / 裁剪画布的纯数据操作（跨平台，不依赖 System.Drawing）。
/// </summary>
public static class CanvasResize
{
    public const int MinSize = 1;
    public const int MaxSize = ProjectFile.MaxSide;
    public const int MinOffset = -1024;
    public const int MaxOffset = 1024;

    /// <summary>计算按 <paramref name="anchor"/> 对齐时，旧画布原点 (0, 0) 在新画布中的坐标偏移。</summary>
    public static (int OffsetX, int OffsetY) ComputeOffset(int oldWidth, int oldHeight, int newWidth, int newHeight, CanvasAnchor anchor)
    {
        if (oldWidth < 1 || oldHeight < 1)
            throw new ArgumentOutOfRangeException(nameof(oldWidth), "原画布尺寸必须为正整数。");
        ValidateTargetSize(newWidth, newHeight);

        int offsetX = anchor switch
        {
            CanvasAnchor.TopLeft or CanvasAnchor.MiddleLeft or CanvasAnchor.BottomLeft => 0,
            CanvasAnchor.TopCenter or CanvasAnchor.Center or CanvasAnchor.BottomCenter => (newWidth - oldWidth) / 2,
            CanvasAnchor.TopRight or CanvasAnchor.MiddleRight or CanvasAnchor.BottomRight => newWidth - oldWidth,
            _ => throw new ArgumentOutOfRangeException(nameof(anchor)),
        };

        int offsetY = anchor switch
        {
            CanvasAnchor.TopLeft or CanvasAnchor.TopCenter or CanvasAnchor.TopRight => 0,
            CanvasAnchor.MiddleLeft or CanvasAnchor.Center or CanvasAnchor.MiddleRight => (newHeight - oldHeight) / 2,
            CanvasAnchor.BottomLeft or CanvasAnchor.BottomCenter or CanvasAnchor.BottomRight => newHeight - oldHeight,
            _ => throw new ArgumentOutOfRangeException(nameof(anchor)),
        };

        return (offsetX, offsetY);
    }

    /// <summary>解析锚点名称（支持 snake_case 与无下划线形式，拒绝数字字符串）。</summary>
    public static bool TryParseAnchor(string? value, out CanvasAnchor anchor)
    {
        anchor = CanvasAnchor.Center;
        if (string.IsNullOrWhiteSpace(value)) return false;

        string normalized = value.Trim().Replace("_", string.Empty, StringComparison.Ordinal).ToLowerInvariant();
        switch (normalized)
        {
            case "topleft": anchor = CanvasAnchor.TopLeft; return true;
            case "topcenter": anchor = CanvasAnchor.TopCenter; return true;
            case "topright": anchor = CanvasAnchor.TopRight; return true;
            case "middleleft": anchor = CanvasAnchor.MiddleLeft; return true;
            case "center": anchor = CanvasAnchor.Center; return true;
            case "middleright": anchor = CanvasAnchor.MiddleRight; return true;
            case "bottomleft": anchor = CanvasAnchor.BottomLeft; return true;
            case "bottomcenter": anchor = CanvasAnchor.BottomCenter; return true;
            case "bottomright": anchor = CanvasAnchor.BottomRight; return true;
            default: return false;
        }
    }

    /// <summary>返回规范蛇形锚点名称。</summary>
    public static string FormatAnchor(CanvasAnchor anchor) => anchor switch
    {
        CanvasAnchor.TopLeft => "top_left",
        CanvasAnchor.TopCenter => "top_center",
        CanvasAnchor.TopRight => "top_right",
        CanvasAnchor.MiddleLeft => "middle_left",
        CanvasAnchor.Center => "center",
        CanvasAnchor.MiddleRight => "middle_right",
        CanvasAnchor.BottomLeft => "bottom_left",
        CanvasAnchor.BottomCenter => "bottom_center",
        CanvasAnchor.BottomRight => "bottom_right",
        _ => throw new ArgumentOutOfRangeException(nameof(anchor)),
    };

    /// <summary>计算四边变化像素数（正数表示扩边，负数表示裁剪）。</summary>
    public static (int Left, int Right, int Top, int Bottom) ComputeMarginDeltas(
        int oldWidth, int oldHeight, int newWidth, int newHeight, int offsetX, int offsetY)
    {
        int left = offsetX;
        int right = newWidth - oldWidth - offsetX;
        int top = offsetY;
        int bottom = newHeight - oldHeight - offsetY;
        return (left, right, top, bottom);
    }

    /// <summary>按指定偏移将单个像素网格无损扩边或裁剪到目标尺寸，越界区域截断，新增区域透明。</summary>
    public static PixelGrid ResizeGrid(PixelGrid source, int newWidth, int newHeight, int offsetX, int offsetY)
    {
        ArgumentNullException.ThrowIfNull(source);
        ValidateTargetSize(newWidth, newHeight);
        ValidateOffset(offsetX, offsetY);

        var dest = new PixelGrid(newWidth, newHeight);
        int srcStartX = Math.Max(0, -offsetX);
        int srcStartY = Math.Max(0, -offsetY);
        int destStartX = Math.Max(0, offsetX);
        int destStartY = Math.Max(0, offsetY);

        int copyWidth = Math.Min(source.Width - srcStartX, newWidth - destStartX);
        int copyHeight = Math.Min(source.Height - srcStartY, newHeight - destStartY);
        if (copyWidth <= 0 || copyHeight <= 0)
            return dest;

        int[] srcPixels = source.RawPixels;
        int[] destPixels = dest.RawPixels;
        for (int y = 0; y < copyHeight; y++)
        {
            int srcIndex = (srcStartY + y) * source.Width + srcStartX;
            int destIndex = (destStartY + y) * newWidth + destStartX;
            Array.Copy(srcPixels, srcIndex, destPixels, destIndex, copyWidth);
        }
        return dest;
    }

    /// <summary>按 9 宫格锚点对全部动画帧和图层执行不可变无损扩边 / 裁剪。</summary>
    public static List<AnimationFrame> ResizeFrames(
        IReadOnlyList<AnimationFrame> frames, int newWidth, int newHeight, CanvasAnchor anchor, HistoryBudget? budget = null)
    {
        ArgumentNullException.ThrowIfNull(frames);
        if (frames.Count == 0 || frames[0].Layers.Count == 0)
            throw new ArgumentException("至少需要一帧和一个图层。", nameof(frames));
        var firstGrid = frames[0].Layers[0].Grid;
        var (offsetX, offsetY) = ComputeOffset(firstGrid.Width, firstGrid.Height, newWidth, newHeight, anchor);
        return ResizeFrames(frames, newWidth, newHeight, offsetX, offsetY, budget);
    }

    /// <summary>
    /// 按显式偏移对全部动画帧和图层执行不可变无损扩边 / 裁剪：
    /// 始终返回全新的 <see cref="AnimationFrame"/> 与 <see cref="Layer"/> 实例，绝不修改输入对象，
    /// 确保 <see cref="StructureUndo"/> 撤销时能无损恢复旧尺寸与旧像素历史。
    /// </summary>
    public static List<AnimationFrame> ResizeFrames(
        IReadOnlyList<AnimationFrame> frames, int newWidth, int newHeight, int offsetX, int offsetY, HistoryBudget? budget = null)
    {
        ArgumentNullException.ThrowIfNull(frames);
        if (frames.Count == 0 || frames[0].Layers.Count == 0)
            throw new ArgumentException("至少需要一帧和一个图层。", nameof(frames));
        ValidateTargetSize(newWidth, newHeight);
        ValidateOffset(offsetX, offsetY);

        int expectedWidth = frames[0].Layers[0].Grid.Width;
        int expectedHeight = frames[0].Layers[0].Grid.Height;
        long totalTargetPixels = 0;

        foreach (var frame in frames)
        {
            if (frame.Layers.Count == 0)
                throw new ArgumentException("每一帧至少需要一个图层。", nameof(frames));
            foreach (var layer in frame.Layers)
            {
                if (layer.Grid.Width != expectedWidth || layer.Grid.Height != expectedHeight)
                    throw new ArgumentException("所有帧和图层的画布尺寸必须一致。", nameof(frames));
            }
            totalTargetPixels += (long)frame.Layers.Count * newWidth * newHeight;
        }

        if (frames.Count > 1 && totalTargetPixels > ProjectFile.MaxAnimationPixels)
            throw new InvalidOperationException("动画帧总像素超过上限。");

        var result = new List<AnimationFrame>(frames.Count);
        foreach (var frame in frames)
        {
            var newLayers = new List<Layer>(frame.Layers.Count);
            foreach (var layer in frame.Layers)
            {
                var newGrid = ResizeGrid(layer.Grid, newWidth, newHeight, offsetX, offsetY);
                var newLayer = new Layer(layer.Name, newGrid, layer.Visible);
                if (budget is not null) newLayer.SetHistoryBudget(budget);
                newLayers.Add(newLayer);
            }
            int activeLayer = Math.Clamp(frame.ActiveLayer, 0, newLayers.Count - 1);
            result.Add(new AnimationFrame(newLayers, activeLayer) { Tag = frame.Tag, DurationMs = frame.DurationMs });
        }

        return result;
    }

    private static void ValidateTargetSize(int newWidth, int newHeight)
    {
        if (newWidth is < MinSize or > MaxSize || newHeight is < MinSize or > MaxSize)
            throw new ArgumentOutOfRangeException(nameof(newWidth), $"画布宽高必须为 {MinSize}–{MaxSize}。");
    }

    private static void ValidateOffset(int offsetX, int offsetY)
    {
        if (offsetX is < MinOffset or > MaxOffset || offsetY is < MinOffset or > MaxOffset)
            throw new ArgumentOutOfRangeException(nameof(offsetX), $"偏移量必须为 {MinOffset}–{MaxOffset}。");
    }
}
