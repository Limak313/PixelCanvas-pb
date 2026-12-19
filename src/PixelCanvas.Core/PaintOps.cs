using System.Runtime.CompilerServices;

namespace PixelCanvas;

/// <summary>绘制算法（纯数据操作，与界面无关）：画笔 / 橡皮 / 油漆桶 + 镜像对称。</summary>
public static class PaintOps
{
    public const int MaxBrushSize = 32;

    /// <summary>计算 Shift 约束下的形状终点（直线锁 0°/45°/90°，矩形锁正方形，椭圆锁正圆）。</summary>
    public static (int X, int Y) ConstrainShapeEnd(ToolKind tool, int x0, int y0, int x1, int y1, int width, int height)
    {
        if (width < 1 || height < 1) return (x0, y0);
        int dx = x1 - x0, dy = y1 - y0, adx = Math.Abs(dx), ady = Math.Abs(dy);
        if (adx == 0 && ady == 0) return (x0, y0);

        if (tool == ToolKind.Line)
        {
            const double Tan22_5 = 0.41421356237309505;
            if (ady <= adx * Tan22_5) return (Math.Clamp(x1, 0, width - 1), y0);
            if (adx <= ady * Tan22_5) return (x0, Math.Clamp(y1, 0, height - 1));
            int sx = dx >= 0 ? 1 : -1, sy = dy >= 0 ? 1 : -1;
            int maxX = sx > 0 ? width - 1 - x0 : x0;
            int maxY = sy > 0 ? height - 1 - y0 : y0;
            int side = Math.Min(Math.Max(adx, ady), Math.Min(maxX, maxY));
            return (x0 + sx * side, y0 + sy * side);
        }

        if (tool is ToolKind.Rectangle or ToolKind.Ellipse)
        {
            int sx = dx != 0 ? (dx > 0 ? 1 : -1) : (width - 1 - x0 >= x0 ? 1 : -1);
            int sy = dy != 0 ? (dy > 0 ? 1 : -1) : (height - 1 - y0 >= y0 ? 1 : -1);
            int maxX = sx > 0 ? width - 1 - x0 : x0;
            int maxY = sy > 0 ? height - 1 - y0 : y0;
            int side = Math.Min(Math.Max(adx, ady), Math.Min(maxX, maxY));
            return (x0 + sx * side, y0 + sy * side);
        }

        return (Math.Clamp(x1, 0, width - 1), Math.Clamp(y1, 0, height - 1));
    }
    /// <summary>在起点所在的连续同色区域中绘制线性渐变；镜像使用原始像素判定区域。</summary>
    public static bool GradientFill(PixelGrid grid, int x0, int y0, int x1, int y1,
        int startColor, int endColor, bool mirrorH, bool mirrorV)
    {
        int width = grid.Width, height = grid.Height;
        int ColorAt(double t)
        {
            int Blend(int shift)
            {
                int a = (int)((uint)startColor >> shift) & 255, b = (int)((uint)endColor >> shift) & 255;
                return (int)Math.Round(a + (b - a) * t, MidpointRounding.AwayFromZero);
            }
            return (Blend(24) << 24) | (Blend(16) << 16) | (Blend(8) << 8) | Blend(0);
        }

        // 单起点没有镜像竞争，无需复制原图或为每个像素记录最近距离。
        if (!mirrorH && !mirrorV && grid.InBounds(x0, y0))
        {
            double dx = x1 - x0, dy = y1 - y0, length = dx * dx + dy * dy;
            if (length == 0 || startColor == endColor)
                return FillOne(grid, x0, y0, grid.Get(x0, y0), startColor);

            bool painted = false;
            VisitRuns(grid, x0, y0, PaintRow);
            return painted;

            // 一次拖动就可能处理数百万像素，首笔即使用优化后的行循环。
            [MethodImpl(MethodImplOptions.AggressiveOptimization)]
            void PaintRow(int y, int left, int right)
            {
                double vertical = (y - y0) * dy;
                int row = y * width;
                for (int x = left; x <= right; x++)
                {
                    int color = ColorAt(Math.Clamp(((x - x0) * dx + vertical) / length, 0, 1));
                    painted |= grid.RawPixels[row + x] != color;
                    grid.RawPixels[row + x] = color;
                }
            }
        }

        int[] original = grid.Snapshot();
        var visited = new bool[original.Length];
        var bestDistance = new int[original.Length];
        Array.Fill(bestDistance, int.MaxValue);
        var queue = new Queue<int>();
        bool changed = false;
        var mirrors = new List<(bool H, bool V)> { (false, false) };
        if (mirrorH) mirrors.Add((true, false));
        if (mirrorV) mirrors.Add((false, true));
        if (mirrorH && mirrorV) mirrors.Add((true, true));

        foreach (var (horizontal, vertical) in mirrors)
        {
            Array.Clear(visited);
            int sx = horizontal ? width - 1 - x0 : x0, sy = vertical ? height - 1 - y0 : y0;
            int ex = horizontal ? width - 1 - x1 : x1, ey = vertical ? height - 1 - y1 : y1;
            int originIndex = sy * width + sx;
            int target = original[originIndex];
            double vx = ex - sx, vy = ey - sy, lengthSquared = vx * vx + vy * vy;
            queue.Enqueue(originIndex);
            visited[originIndex] = true;
            while (queue.Count > 0)
            {
                int index = queue.Dequeue(), x = index % width, y = index / width;
                int distance = (x - sx) * (x - sx) + (y - sy) * (y - sy);
                if (distance < bestDistance[index])
                {
                    bestDistance[index] = distance;
                    double t = lengthSquared == 0 ? 0 : Math.Clamp(((x - sx) * vx + (y - sy) * vy) / lengthSquared, 0, 1);
                    grid.Set(x, y, ColorAt(t));
                }
                void Visit(int nx, int ny)
                {
                    if ((uint)nx >= (uint)width || (uint)ny >= (uint)height) return;
                    int neighbor = ny * width + nx;
                    if (visited[neighbor] || original[neighbor] != target) return;
                    visited[neighbor] = true;
                    queue.Enqueue(neighbor);
                }
                Visit(x + 1, y); Visit(x - 1, y); Visit(x, y + 1); Visit(x, y - 1);
            }
        }
        for (int i = 0; i < original.Length; i++)
            if (original[i] != grid.RawPixels[i]) { changed = true; break; }
        return changed;
    }
    private static bool FillShape(PixelGrid grid, ToolKind tool, int x0, int y0, int x1, int y1,
        int color, bool mirrorH, bool mirrorV)
    {
        int left = Math.Min(x0, x1), right = Math.Max(x0, x1);
        int top = Math.Min(y0, y1), bottom = Math.Max(y0, y1);
        bool ellipse = tool == ToolKind.Ellipse && left != right && top != bottom;
        double cx = (left + (double)right) / 2, cy = (top + (double)bottom) / 2;
        double a = cx - left + 0.35, b = cy - top + 0.35;
        double invA2 = 1 / (a * a), invB2 = 1 / (b * b);
        bool changed = false;

        void FillRun(int y, int start, int end)
        {
            var run = grid.RawPixels.AsSpan(y * grid.Width + start, end - start + 1);
            if (!changed && !run.ContainsAnyExcept(color)) return;
            run.Fill(color);
            changed = true;
        }

        for (int y = Math.Max(0, top); y <= Math.Min(bottom, grid.Height - 1); y++)
        {
            int start = left, end = right;
            if (ellipse)
            {
                // 每行只有一个连续区间。用原判定式二分左边界，保持边缘像素一致。
                double dy = y - cy, dyTerm = dy * dy * invB2;
                int hi = (int)Math.Floor(cx);
                while (start < hi)
                {
                    int mid = start + (hi - start) / 2;
                    double dx = mid - cx;
                    if (dx * dx * invA2 + dyTerm <= 1) hi = mid;
                    else start = mid + 1;
                }
                double edge = start - cx;
                if (edge * edge * invA2 + dyTerm > 1) continue;
                end = right - (start - left);
            }
            start = Math.Max(0, start);
            end = Math.Min(grid.Width - 1, end);
            if (start > end) continue;
            int mx = grid.Width - 1 - end, my = grid.Height - 1 - y;
            FillRun(y, start, end);
            if (mirrorH && mx != start) FillRun(y, mx, grid.Width - 1 - start);
            if (mirrorV && my != y)
            {
                FillRun(my, start, end);
                if (mirrorH && mx != start) FillRun(my, mx, grid.Width - 1 - start);
            }
        }
        return changed;
    }

    /// <summary>绘制线段、空心或实心形状，端点包含在内。</summary>
    public static bool DrawShape(PixelGrid grid, ToolKind tool, int x0, int y0, int x1, int y1,
        int size, int color, bool mirrorH, bool mirrorV, bool filled = false)
    {
        bool changed = false;
        void Plot(int x, int y) => changed |= ApplyBrush(grid, x, y, size, color, mirrorH, mirrorV);
        void Line(int ax, int ay, int bx, int by)
        {
            int dx = Math.Abs(bx - ax), dy = Math.Abs(by - ay);
            int sx = ax < bx ? 1 : -1, sy = ay < by ? 1 : -1, error = dx - dy;
            while (true)
            {
                Plot(ax, ay);
                if (ax == bx && ay == by) break;
                int twice = 2 * error;
                if (twice > -dy) { error -= dy; ax += sx; }
                if (twice < dx) { error += dx; ay += sy; }
            }
        }

        if (filled && tool is ToolKind.Rectangle or ToolKind.Ellipse)
            return FillShape(grid, tool, x0, y0, x1, y1, color, mirrorH, mirrorV);

        if (tool == ToolKind.Line) Line(x0, y0, x1, y1);
        else if (tool == ToolKind.Rectangle)
        {
            Line(x0, y0, x1, y0); Line(x1, y0, x1, y1);
            Line(x1, y1, x0, y1); Line(x0, y1, x0, y0);
        }
        else if (tool == ToolKind.Ellipse)
        {
            if (x0 == x1 || y0 == y1) Line(x0, y0, x1, y1);
            else
            {
                double cx = (x0 + x1) / 2.0, cy = (y0 + y1) / 2.0;
                double rx = Math.Abs(x1 - x0) / 2.0, ry = Math.Abs(y1 - y0) / 2.0;
                int steps = Math.Max(16, 8 * Math.Max(Math.Abs(x1 - x0), Math.Abs(y1 - y0)));
                for (int i = 0; i < steps; i++)
                {
                    double angle = 2 * Math.PI * i / steps;
                    Plot((int)Math.Round(cx + rx * Math.Cos(angle), MidpointRounding.AwayFromZero),
                         (int)Math.Round(cy + ry * Math.Sin(angle), MidpointRounding.AwayFromZero));
                }
            }
        }
        return changed;
    }
    /// <summary>
    /// 计算 (x, y) 在镜像开关下的全部落点：水平镜像 → (宽-1-x, y)，垂直镜像 → (x, 高-1-y)，
    /// 双开共 4 点；去重并仅保留界内点。
    /// </summary>
    public static List<(int X, int Y)> MirrorPoints(PixelGrid grid, int x, int y, bool mirrorH, bool mirrorV)
    {
        var points = new List<(int, int)>(4);
        void Add(int px, int py)
        {
            if (!grid.InBounds(px, py)) return;
            if (!points.Contains((px, py))) points.Add((px, py));
        }
        int mx = grid.Width - 1 - x;
        int my = grid.Height - 1 - y;
        Add(x, y);
        if (mirrorH) Add(mx, y);
        if (mirrorV) Add(x, my);
        if (mirrorH && mirrorV) Add(mx, my);
        return points;
    }

    /// <summary>
    /// 画笔/橡皮：以 (cx, cy) 为左上角的 size×size 方块（越界部分忽略），
    /// 每个被覆盖格子按镜像规则同时作用于对称位置。返回是否有像素变化。
    /// </summary>
    public static bool ApplyBrush(PixelGrid grid, int cx, int cy, int size, int argb, bool mirrorH, bool mirrorV)
        => ApplyBrush(grid, cx, cy, size, argb, mirrorH, mirrorV, null);

    // Bresenham 在一段内的 X、Y 均单调。方笔覆盖同一行的连续印记可以合成一个区间。
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    internal static bool PaintSegment(PixelGrid grid, (int X, int Y) from, (int X, int Y) to,
        int size, int argb, bool mirrorH, bool mirrorV, StrokeSnapshot? stroke)
    {
        int x = from.X, y = from.Y;
        int dx = Math.Abs(to.X - x), dy = Math.Abs(to.Y - y);
        int sx = x < to.X ? 1 : -1, sy = y < to.Y ? 1 : -1;
        int err = dx - dy;
        bool changed = false;
        // 限制栈空间。短距离、细笔和超长跨行跳跃仍走逐点路径。
        bool merge = stroke is not null && size is >= 8 and <= MaxBrushSize && Math.Max(dx, dy) >= 4 && dy < 256;
        Span<(int First, int Last)> rows = stackalloc (int, int)[merge ? dy + 1 : 0];
        int top = Math.Min(from.Y, to.Y);
        int firstX = x;
        while (true)
        {
            if (!merge) changed |= ApplyBrush(grid, x, y, size, argb, mirrorH, mirrorV, stroke);
            int twice = 2 * err;
            bool end = x == to.X && y == to.Y;
            bool nextRow = twice < dx;
            if (merge && (end || nextRow)) rows[y - top] = (firstX, x);
            if (end) break;
            if (twice > -dy) { err -= dy; x += sx; }
            if (nextRow) { err += dx; y += sy; firstX = x; }
        }
        if (!merge) return changed;

        var pixels = grid.RawPixels;
        for (int row = 0; row < dy + size && top + row < grid.Height; row++)
        {
            int lo = Math.Max(0, row - size + 1), hi = Math.Min(dy, row);
            int a = rows[sy > 0 ? lo : hi].First, b = rows[sy > 0 ? hi : lo].Last;
            int left = Math.Min(a, b), right = Math.Min(grid.Width, Math.Max(a, b) + size);
            int offset = (top + row) * grid.Width;
            int width = right - left;
            changed |= WriteRun(pixels, offset + left, width, argb, stroke!);
            if (mirrorH) changed |= WriteRun(pixels, offset + grid.Width - right, width, argb, stroke!);
            if (!mirrorV) continue;
            offset = (grid.Height - 1 - top - row) * grid.Width;
            changed |= WriteRun(pixels, offset + left, width, argb, stroke!);
            if (mirrorH) changed |= WriteRun(pixels, offset + grid.Width - right, width, argb, stroke!);
        }
        return changed;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool WriteRun(int[] pixels, int offset, int width, int color, StrokeSnapshot stroke)
    {
        var run = pixels.AsSpan(offset, width);
        if (!run.ContainsAnyExcept(color)) return false;
        stroke.RecordRun(pixels, offset, width);
        run.Fill(color);
        return true;
    }

    internal static bool ApplyBrush(PixelGrid grid, int cx, int cy, int size, int argb, bool mirrorH, bool mirrorV,
        StrokeSnapshot? stroke)
    {
        if (size != 1 || mirrorH || mirrorV)
            return ApplyBrushArea(grid, cx, cy, size, argb, mirrorH, mirrorV, stroke);

        if (!grid.InBounds(cx, cy)) return false;
        int index = cy * grid.Width + cx;
        var pixels = grid.RawPixels;
        if (pixels[index] == argb) return false;
        stroke?.Record(pixels, index);
        pixels[index] = argb;
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static bool ApplyBrushArea(PixelGrid grid, int cx, int cy, int size, int argb, bool mirrorH, bool mirrorV,
        StrokeSnapshot? stroke)
    {
        bool changed = false;
        var pixels = grid.RawPixels;
        if (stroke is not null && size is >= 8 and <= MaxBrushSize)
        {
            int left = Math.Max(cx, 0), right = Math.Min(cx + size, grid.Width);
            if (left >= right) return false;
            int width = right - left;
            [MethodImpl(MethodImplOptions.AggressiveOptimization)]
            void PaintRun(int x, int y)
            {
                int offset = y * grid.Width + x;
                changed |= WriteRun(pixels, offset, width, argb, stroke);
            }
            for (int y = Math.Max(cy, 0); y < Math.Min(cy + size, grid.Height); y++)
            {
                PaintRun(left, y);
                if (mirrorH) PaintRun(grid.Width - right, y);
                if (mirrorV) PaintRun(left, grid.Height - 1 - y);
                if (mirrorH && mirrorV) PaintRun(grid.Width - right, grid.Height - 1 - y);
            }
            return changed;
        }

        void Paint(int x, int y)
        {
            int index = y * grid.Width + x;
            if (pixels[index] == argb) return;
            stroke?.Record(pixels, index);
            pixels[index] = argb;
            changed = true;
        }

        for (int dy = 0; dy < size; dy++)
        {
            for (int dx = 0; dx < size; dx++)
            {
                int px = cx + dx, py = cy + dy;
                if (!grid.InBounds(px, py)) continue;
                // 热路径直接写入镜像点。对称轴上的重复点由同色检查去重。
                Paint(px, py);
                if (mirrorH) Paint(grid.Width - 1 - px, py);
                if (mirrorV) Paint(px, grid.Height - 1 - py);
                if (mirrorH && mirrorV) Paint(grid.Width - 1 - px, grid.Height - 1 - py);
            }
        }
        return changed;
    }

    /// <summary>
    /// 油漆桶：从 (x, y) 及其各镜像起点分别做一次 4 连通泛洪填充；
    /// 透明视为一种颜色；某起点被填充颜色与目标相同时该次不执行。返回是否有像素变化。
    /// </summary>
    public static bool FloodFill(PixelGrid grid, int x, int y, int argb, bool mirrorH, bool mirrorV)
    {
        var starts = MirrorPoints(grid, x, y, mirrorH, mirrorV);
        // 先记录各起点原始颜色：前面的填充可能覆盖到后面的起点区域
        var originals = new List<int>(starts.Count);
        foreach (var (sx, sy) in starts)
            originals.Add(grid.Get(sx, sy));

        bool changed = false;
        for (int i = 0; i < starts.Count; i++)
        {
            if (FillOne(grid, starts[i].X, starts[i].Y, originals[i], argb))
                changed = true;
        }
        return changed;
    }

    private static bool FillOne(PixelGrid grid, int x, int y, int original, int argb)
    {
        // 前一个镜像起点可能已经填完整个连通区域。
        if (original == argb || grid.Get(x, y) != original) return false;
        VisitRuns(grid, x, y, (row, left, right) =>
            grid.RawPixels.AsSpan(row * grid.Width + left, right - left + 1).Fill(argb));
        return true;
    }

    /// <summary>按水平连续段遍历四连通区域。渐变可能写回原色，不能用颜色代替访问标记。</summary>
    private static void VisitRuns(PixelGrid grid, int x, int y, Action<int, int, int> paint)
    {
        int width = grid.Width, target = grid.Get(x, y);
        var pixels = grid.RawPixels;
        if (!pixels.AsSpan().ContainsAnyExcept(target))
        {
            for (int row = 0; row < grid.Height; row++) paint(row, 0, width - 1);
            return;
        }

        var visited = new bool[pixels.Length];
        var queue = new Queue<(int Row, int Left, int Right)>();
        Scan(y, x, x);
        while (queue.TryDequeue(out var run))
        {
            if (run.Row > 0) Scan(run.Row - 1, run.Left, run.Right);
            if (run.Row + 1 < grid.Height) Scan(run.Row + 1, run.Left, run.Right);
        }

        // 不规则边界会产生大量短段，避免前几笔在未优化的扫描循环中阻塞。
        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        void Scan(int row, int from, int to)
        {
            int offset = row * width;
            bool Available(int col) => !visited[offset + col] && pixels[offset + col] == target;
            for (int col = from; col <= to; col++)
            {
                if (!Available(col)) continue;
                int left = col;
                while (left > 0 && Available(left - 1)) left--;
                while (col + 1 < width && Available(col + 1)) col++;
                visited.AsSpan(offset + left, col - left + 1).Fill(true);
                paint(row, left, col);
                queue.Enqueue((row, left, col));
            }
        }
    }
}
