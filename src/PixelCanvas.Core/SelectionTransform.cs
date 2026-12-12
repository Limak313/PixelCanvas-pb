namespace PixelCanvas;

/// <summary>像素坐标系中的矩形选区（不依赖 System.Drawing，跨平台可用）。</summary>
public readonly record struct PixelRect(int X, int Y, int Width, int Height);

/// <summary>选区原地几何变换类型。</summary>
public enum SelectionTransformKind
{
    FlipHorizontal,
    FlipVertical,
    Rotate90Cw,
    Rotate90Ccw,
    Rotate180,
}

/// <summary>选区变换结果：变换后的有效选区范围以及像素是否发生变化。</summary>
public readonly record struct SelectionTransformResult(PixelRect Bounds, bool PixelsChanged);

/// <summary>选区翻转、旋转与最近邻缩放（纯数据操作，与界面无关）。</summary>
public static class SelectionTransform
{
    /// <summary>对选区内的像素执行翻转或 90°/180° 旋转，并尽量以原选区中心为基准放回画布。</summary>
    public static SelectionTransformResult Apply(PixelGrid grid, PixelRect selection, SelectionTransformKind kind)
    {
        ArgumentNullException.ThrowIfNull(grid);
        ValidateSelection(grid, selection);

        int w = selection.Width;
        int h = selection.Height;
        int[] src = ReadSelection(grid, selection);
        (int newW, int newH) = kind is SelectionTransformKind.Rotate90Cw or SelectionTransformKind.Rotate90Ccw
            ? (h, w)
            : (w, h);
        var transformed = new int[newW * newH];

        for (int dy = 0; dy < h; dy++)
        {
            for (int dx = 0; dx < w; dx++)
            {
                int color = src[dy * w + dx];
                switch (kind)
                {
                    case SelectionTransformKind.FlipHorizontal:
                        transformed[dy * newW + (w - 1 - dx)] = color;
                        break;
                    case SelectionTransformKind.FlipVertical:
                        transformed[(h - 1 - dy) * newW + dx] = color;
                        break;
                    case SelectionTransformKind.Rotate90Cw:
                        transformed[dx * newW + (h - 1 - dy)] = color;
                        break;
                    case SelectionTransformKind.Rotate90Ccw:
                        transformed[(w - 1 - dx) * newW + dy] = color;
                        break;
                    case SelectionTransformKind.Rotate180:
                        transformed[(h - 1 - dy) * newW + (w - 1 - dx)] = color;
                        break;
                    default:
                        throw new ArgumentOutOfRangeException(nameof(kind), kind, "不支持的选区变换类型。");
                }
            }
        }

        return WriteTransformed(grid, selection, transformed, newW, newH);
    }

    /// <summary>使用最近邻插值将选区内容缩放到指定尺寸，并尽量以原选区中心为基准放回画布。</summary>
    public static SelectionTransformResult Scale(PixelGrid grid, PixelRect selection, int targetWidth, int targetHeight)
    {
        ArgumentNullException.ThrowIfNull(grid);
        ValidateSelection(grid, selection);
        if (targetWidth < 1 || targetWidth > grid.Width)
            throw new ArgumentOutOfRangeException(nameof(targetWidth), targetWidth, $"目标宽度必须为 1–{grid.Width}。");
        if (targetHeight < 1 || targetHeight > grid.Height)
            throw new ArgumentOutOfRangeException(nameof(targetHeight), targetHeight, $"目标高度必须为 1–{grid.Height}。");

        int w = selection.Width;
        int h = selection.Height;
        int[] src = ReadSelection(grid, selection);
        var transformed = new int[targetWidth * targetHeight];

        for (int dy = 0; dy < targetHeight; dy++)
        {
            int srcY = (int)((long)dy * h / targetHeight);
            for (int dx = 0; dx < targetWidth; dx++)
            {
                int srcX = (int)((long)dx * w / targetWidth);
                transformed[dy * targetWidth + dx] = src[srcY * w + srcX];
            }
        }

        return WriteTransformed(grid, selection, transformed, targetWidth, targetHeight);
    }

    private static void ValidateSelection(PixelGrid grid, PixelRect selection)
    {
        if (selection.Width < 1 || selection.Height < 1
            || selection.X < 0 || selection.Y < 0
            || selection.Width > grid.Width || selection.Height > grid.Height
            || selection.X > grid.Width - selection.Width || selection.Y > grid.Height - selection.Height)
        {
            throw new ArgumentOutOfRangeException(nameof(selection), selection, "选区必须完整位于画布内。");
        }
    }

    private static int[] ReadSelection(PixelGrid grid, PixelRect selection)
    {
        var src = new int[selection.Width * selection.Height];
        for (int dy = 0; dy < selection.Height; dy++)
            for (int dx = 0; dx < selection.Width; dx++)
                src[dy * selection.Width + dx] = grid.Get(selection.X + dx, selection.Y + dy);
        return src;
    }

    private static SelectionTransformResult WriteTransformed(
        PixelGrid grid,
        PixelRect selection,
        int[] transformed,
        int newW,
        int newH)
    {
        int w = selection.Width;
        int h = selection.Height;
        int[] before = grid.Snapshot();

        int idealX = newW <= grid.Width ? Math.Clamp(selection.X + (w - newW) / 2, 0, grid.Width - newW) : (grid.Width - newW) / 2;
        int idealY = newH <= grid.Height ? Math.Clamp(selection.Y + (h - newH) / 2, 0, grid.Height - newH) : (grid.Height - newH) / 2;

        for (int dy = 0; dy < h; dy++)
            for (int dx = 0; dx < w; dx++)
                grid.Set(selection.X + dx, selection.Y + dy, Argb.Transparent);

        for (int dy = 0; dy < newH; dy++)
        {
            int py = idealY + dy;
            if ((uint)py >= (uint)grid.Height) continue;
            for (int dx = 0; dx < newW; dx++)
            {
                int px = idealX + dx;
                if ((uint)px >= (uint)grid.Width) continue;
                int color = transformed[dy * newW + dx];
                if (color != Argb.Transparent) grid.Set(px, py, color);
            }
        }

        int left = Math.Max(0, idealX);
        int top = Math.Max(0, idealY);
        int right = Math.Min(grid.Width, idealX + newW);
        int bottom = Math.Min(grid.Height, idealY + newH);
        var newBounds = new PixelRect(left, top, right - left, bottom - top);
        bool changed = !grid.RawPixels.AsSpan().SequenceEqual(before);
        return new SelectionTransformResult(newBounds, changed);
    }
}
