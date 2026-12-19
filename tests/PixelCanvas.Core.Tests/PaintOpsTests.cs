using System.Text.Json.Nodes;
using PixelCanvas;
using Xunit;

namespace PixelCanvas.Tests;

public class PaintOpsTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ConnectedRunsMatchFourNeighborReference(bool gradient)
    {
        var random = new Random(71215);
        for (int trial = 0; trial < 240; trial++)
        {
            int w = random.Next(1, 42), h = random.Next(1, 35);
            var grid = new PixelGrid(w, h);
            int start = (int)random.NextInt64(1L << 32);
            int end = trial % 7 == 0 ? start : (int)random.NextInt64(1L << 32);
            for (int i = 0; i < grid.RawPixels.Length; i++)
                grid.RawPixels[i] = trial % 5 == 0 || random.Next(4) != 0 ? start : 0;

            int x = random.Next(w), y = random.Next(h);
            int x1 = trial % 6 == 0 ? x : random.Next(w), y1 = trial % 6 == 0 ? y : random.Next(h);
            bool mirrorH = !gradient && (trial & 1) != 0, mirrorV = !gradient && (trial & 2) != 0;
            if (trial % 3 == 0) start = 0;
            var expected = grid.Snapshot();
            var seen = new bool[w * h];
            foreach (var (sx, sy) in PaintOps.MirrorPoints(grid, x, y, mirrorH, mirrorV))
            {
                int target = grid.Get(sx, sy);
                var queue = new Queue<(int X, int Y)>();
                queue.Enqueue((sx, sy));
                while (queue.TryDequeue(out var point))
                {
                    var (px, py) = point;
                    int index = py * w + px;
                    if (!grid.InBounds(px, py) || seen[index] || grid.Get(px, py) != target) continue;
                    seen[index] = true;
                    double dx = x1 - x, dy = y1 - y;
                    double t = !gradient || (dx == 0 && dy == 0) ? 0
                        : Math.Clamp(((px - x) * dx + (py - y) * dy) / (dx * dx + dy * dy), 0, 1);
                    int color = 0;
                    for (int shift = 0; shift <= 24; shift += 8)
                    {
                        int a = (start >> shift) & 255, b = (end >> shift) & 255;
                        color |= (int)Math.Round(a + (b - a) * t, MidpointRounding.AwayFromZero) << shift;
                    }
                    expected[index] = color;
                    queue.Enqueue((px + 1, py));
                    queue.Enqueue((px - 1, py));
                    queue.Enqueue((px, py + 1));
                    queue.Enqueue((px, py - 1));
                }
            }

            bool changed = !grid.RawPixels.SequenceEqual(expected);
            bool result = gradient
                ? PaintOps.GradientFill(grid, x, y, x1, y1, start, end, false, false)
                : PaintOps.FloodFill(grid, x, y, start, mirrorH, mirrorV);
            Assert.Equal(changed, result);
            Assert.Equal(expected, grid.RawPixels);
        }
    }

    [Theory]
    [InlineData(ToolKind.Rectangle)]
    [InlineData(ToolKind.Ellipse)]
    public void FilledRunsMatchPerPixelCoverage(ToolKind tool)
    {
        var random = new Random(171);
        const int color = 0x60446688;
        for (int test = 0; test < 400; test++)
        {
            var actual = new PixelGrid(37, 29);
            var expected = new PixelGrid(37, 29);
            int x0 = random.Next(-5, 42), y0 = random.Next(-5, 34);
            int x1 = random.Next(-5, 42), y1 = random.Next(-5, 34);
            bool h = (test & 1) != 0, v = (test & 2) != 0;
            double cx = (x0 + x1) / 2.0, cy = (y0 + y1) / 2.0;
            double a = Math.Abs(x1 - x0) / 2.0 + 0.35, b = Math.Abs(y1 - y0) / 2.0 + 0.35;
            bool changed = false;
            for (int y = Math.Min(y0, y1); y <= Math.Max(y0, y1); y++)
                for (int x = Math.Min(x0, x1); x <= Math.Max(x0, x1); x++)
                {
                    double dx = x - cx, dy = y - cy;
                    if (tool == ToolKind.Ellipse && x0 != x1 && y0 != y1 &&
                        dx * dx * (1 / (a * a)) + dy * dy * (1 / (b * b)) > 1) continue;
                    changed |= PaintOps.ApplyBrush(expected, x, y, 1, color, h, v);
                }
            Assert.Equal(changed, PaintOps.DrawShape(actual, tool, x0, y0, x1, y1, 32, color, h, v, true));
            Assert.Equal(expected.RawPixels, actual.RawPixels);
            Assert.False(PaintOps.DrawShape(actual, tool, x1, y1, x0, y0, 1, color, h, v, true));
        }
    }

    [Fact]
    public void LargeFilledShapesAvoidPerPixelAllocations()
    {
        var grid = new PixelGrid(1024, 1024);
        PaintOps.DrawShape(grid, ToolKind.Ellipse, 0, 0, 4, 4, 1, 0, true, true, true);
        long before = GC.GetAllocatedBytesForCurrentThread();
        PaintOps.DrawShape(grid, ToolKind.Rectangle, 0, 0, 1023, 1023, 1, 0x70123456, false, false, true);
        PaintOps.DrawShape(grid, ToolKind.Ellipse, 0, 0, 990, 980, 1, 0, true, true, true);
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 4096);
    }

    [Fact]
    public void MirrorPoints_DualAxis_ProducesFourSymmetricPoints()
    {
        var grid = new PixelGrid(5, 5);
        var points = PaintOps.MirrorPoints(grid, 0, 1, mirrorH: true, mirrorV: true);

        Assert.Equal(4, points.Count);
        Assert.Contains((0, 1), points);
        Assert.Contains((4, 1), points);
        Assert.Contains((0, 3), points);
        Assert.Contains((4, 3), points);
    }

    [Fact]
    public void MirrorPoints_SingleAxis_DeduplicatesCenter()
    {
        var grid = new PixelGrid(5, 5);
        var points = PaintOps.MirrorPoints(grid, 2, 0, mirrorH: true, mirrorV: false);

        Assert.Single(points);
        Assert.Contains((2, 0), points);
    }

    [Fact]
    public void ApplyBrush_PaintsBrushSizeAndIgnoresOutOfBounds()
    {
        var grid = new PixelGrid(4, 4);
        var color = Argb.FromRgb(0xFF0000);

        Assert.True(PaintOps.ApplyBrush(grid, -1, -1, 2, color, false, false));
        Assert.Equal(color, grid.Get(0, 0));
        Assert.Equal(Argb.Transparent, grid.Get(3, 3));
    }

    [Fact]
    public void FloodFill_FillsConnectedSameColorRegion()
    {
        var grid = new PixelGrid(3, 3);
        PaintOps.ApplyBrush(grid, 0, 0, 1, Argb.FromRgb(0xFFFFFF), false, false);
        PaintOps.ApplyBrush(grid, 2, 2, 1, Argb.FromRgb(0x000000), false, false);

        Assert.True(PaintOps.FloodFill(grid, 0, 0, Argb.FromRgb(0xFF0000), false, false));
        Assert.Equal(Argb.FromRgb(0xFF0000), grid.Get(0, 0));
        Assert.Equal(Argb.Transparent, grid.Get(1, 1));
        Assert.Equal(Argb.FromRgb(0x000000), grid.Get(2, 2));
    }

    [Fact]
    public void FloodFill_MirrorFillsSymmetricRegions()
    {
        var grid = new PixelGrid(5, 1);
        PaintOps.ApplyBrush(grid, 0, 0, 1, Argb.FromRgb(0xFFFFFF), false, false);
        PaintOps.ApplyBrush(grid, 4, 0, 1, Argb.FromRgb(0xFFFFFF), false, false);

        PaintOps.FloodFill(grid, 0, 0, Argb.FromRgb(0x00FF00), mirrorH: true, false);
        Assert.Equal(Argb.FromRgb(0x00FF00), grid.Get(0, 0));
        Assert.Equal(Argb.FromRgb(0x00FF00), grid.Get(4, 0));
    }

    [Fact]
    public void DrawShape_Line_IncludesBothEndpoints()
    {
        var grid = new PixelGrid(4, 1);
        var color = Argb.FromRgb(0x0000FF);

        Assert.True(PaintOps.DrawShape(grid, ToolKind.Line, 0, 0, 3, 0, 1, color, false, false));
        Assert.Equal(color, grid.Get(0, 0));
        Assert.Equal(color, grid.Get(3, 0));
    }

    [Fact]
    public void DrawShape_FilledRectangleAndEllipse_FillInteriorAndRespectMirrors()
    {
        var rectGrid = new PixelGrid(6, 6);
        int red = Argb.FromRgb(0xFF0000);
        Assert.True(PaintOps.DrawShape(rectGrid, ToolKind.Rectangle, 0, 0, 1, 1, 1, red, mirrorH: true, mirrorV: false, filled: true));
        Assert.Equal(red, rectGrid.Get(0, 0));
        Assert.Equal(red, rectGrid.Get(1, 1));
        Assert.Equal(red, rectGrid.Get(4, 0));
        Assert.Equal(red, rectGrid.Get(5, 1));
        Assert.Equal(Argb.Transparent, rectGrid.Get(2, 0));

        var ellipseGrid = new PixelGrid(5, 5);
        int blue = Argb.FromRgb(0x0000FF);
        Assert.True(PaintOps.DrawShape(ellipseGrid, ToolKind.Ellipse, 1, 1, 3, 3, 1, blue, mirrorH: false, mirrorV: false, filled: true));
        // 3x3 实心圆应填满中心与四向边缘，四角留空
        Assert.Equal(blue, ellipseGrid.Get(2, 2));
        Assert.Equal(blue, ellipseGrid.Get(2, 1));
        Assert.Equal(blue, ellipseGrid.Get(1, 2));
        Assert.Equal(Argb.Transparent, ellipseGrid.Get(1, 1));
        Assert.Equal(Argb.Transparent, ellipseGrid.Get(3, 3));

        // 退化 1x4 实心椭圆退化为线段填充
        var thinGrid = new PixelGrid(5, 5);
        Assert.True(PaintOps.DrawShape(thinGrid, ToolKind.Ellipse, 2, 0, 2, 3, 1, blue, false, false, filled: true));
        for (int y = 0; y <= 3; y++) Assert.Equal(blue, thinGrid.Get(2, y));
    }

    [Fact]
    public void ConstrainShapeEnd_LocksLineAnglesAndSquareCircleBounds()
    {
        // 接近水平 -> 锁 0°
        Assert.Equal((15, 5), PaintOps.ConstrainShapeEnd(ToolKind.Line, 5, 5, 15, 7, 32, 32));
        // 接近垂直 -> 锁 90°
        Assert.Equal((5, 18), PaintOps.ConstrainShapeEnd(ToolKind.Line, 5, 5, 7, 18, 32, 32));
        // 45° 对角线
        Assert.Equal((13, 13), PaintOps.ConstrainShapeEnd(ToolKind.Line, 5, 5, 13, 11, 32, 32));
        // 矩形与椭圆锁正方形/正圆并防越界
        Assert.Equal((12, 12), PaintOps.ConstrainShapeEnd(ToolKind.Rectangle, 4, 4, 12, 7, 16, 16));
        Assert.Equal((15, 15), PaintOps.ConstrainShapeEnd(ToolKind.Ellipse, 10, 10, 20, 12, 16, 16));
    }

    [Fact]
    public void ApplyBrush_SupportsUpToMaxBrushSize32_AndMcpShapeValidatesFilledAndSize()
    {
        var grid = new PixelGrid(40, 40);
        int green = Argb.FromRgb(0x00FF00);
        Assert.True(PaintOps.ApplyBrush(grid, 2, 2, PaintOps.MaxBrushSize, green, false, false));
        Assert.Equal(green, grid.Get(2, 2));
        Assert.Equal(green, grid.Get(33, 33));
        Assert.Equal(Argb.Transparent, grid.Get(34, 34));

        var layer = new Layer("L1", new PixelGrid(16, 16));
        var layers = new List<Layer> { layer };
        Assert.True(McpCanvas.Shape(new JsonObject
        {
            ["shape"] = "rectangle",
            ["x1"] = 1,
            ["y1"] = 1,
            ["x2"] = 3,
            ["y2"] = 3,
            ["color"] = "#FF00FF",
            ["size"] = 12,
            ["filled"] = true,
        }, layers, 0));
        Assert.Equal(Argb.FromRgb(0xFF00FF), layer.Grid.Get(2, 2));

        Assert.Throws<ArgumentException>(() => McpCanvas.Shape(new JsonObject
        {
            ["shape"] = "line",
            ["x1"] = 0,
            ["y1"] = 0,
            ["x2"] = 3,
            ["y2"] = 3,
            ["color"] = "#FF0000",
            ["filled"] = true,
        }, layers, 0));

        Assert.Throws<ArgumentException>(() => McpCanvas.Shape(new JsonObject
        {
            ["shape"] = "line",
            ["x1"] = 0,
            ["y1"] = 0,
            ["x2"] = 3,
            ["y2"] = 3,
            ["color"] = "#FF0000",
            ["size"] = 33,
        }, layers, 0));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void MergedBrushMatchesPointStampsAndUndo(bool horizontal, bool vertical)
    {
        var random = new Random(121617);
        var actual = new PixelGrid(79, 273);
        var expected = new PixelGrid(79, 273);
        var history = new History();
        int[] sizes = [1, 7, 8, 13, 32];
        for (int i = 0; i < 100; i++)
        {
            int x = random.Next(actual.Width), y = random.Next(actual.Height);
            int tx = random.Next(actual.Width), ty = random.Next(actual.Height);
            switch (i % 10)
            {
                case 0: tx = x; break;
                case 1: ty = y; break;
                case 2: y = 255; ty = 0; break;
                case 3: y = 0; ty = 256; break;
                case 4: tx = 78; ty = 272; break;
                case 5: tx = x; ty = y; break;
            }
            int size = sizes[(i / 10 + i) % sizes.Length];
            int color = i % 3 == 0 ? 0 : 0x40102030 + i;
            int[] before = actual.Snapshot();
            var stroke = new StrokeSnapshot();
            bool changed = PaintOps.PaintSegment(actual, (x, y), (tx, ty), size, color, horizontal, vertical, stroke);
            int dx = Math.Abs(tx - x), dy = Math.Abs(ty - y);
            int sx = Math.Sign(tx - x), sy = Math.Sign(ty - y), error = dx - dy;
            bool reference = false;
            while (true)
            {
                reference |= PaintOps.ApplyBrush(expected, x, y, size, color, horizontal, vertical);
                if (x == tx && y == ty) break;
                int twice = error * 2;
                if (twice > -dy) { error -= dy; x += sx; }
                if (twice < dx) { error += dx; y += sy; }
            }
            Assert.Equal(reference, changed);
            Assert.True(expected.RawPixels.AsSpan().SequenceEqual(actual.RawPixels));
            Assert.True(before.AsSpan().SequenceEqual(stroke.Materialize(actual.RawPixels)));
            history.Clear();
            stroke.Commit(history, actual.RawPixels, History.NextSeq());
            Assert.Equal(changed, history.CanUndo);
            if (!changed) continue;
            history.ApplyTo(actual, false);
            Assert.True(before.AsSpan().SequenceEqual(actual.RawPixels));
            history.ApplyTo(actual, true);
            Assert.True(expected.RawPixels.AsSpan().SequenceEqual(actual.RawPixels));
        }
    }
}
