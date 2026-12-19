using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace PixelCanvas;

/// <summary>右侧栏顶部 1:1 / 适应实时缩略图预览控件；支持独立预览动画帧而不锁定主画布编辑。</summary>
internal sealed class CanvasPreviewControl : Control
{
    protected override CreateParams CreateParams =>
        CanvasWindowStyle.ForDesktop(base.CreateParams, CanvasWindowStyle.IsBackgroundDesktop());

    private Func<Bitmap?>? _liveSourceProvider;
    private Bitmap? _cachedFrameBitmap;
    private Bitmap? _checkerBmp;
    private TextureBrush? _checkerBrush;
    private bool _useCachedFrame;

    internal CanvasPreviewControl()
    {
        DoubleBuffered = true;
        SetStyle(ControlStyles.Opaque | ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        BackColor = PixelTheme.InputBg;
        TabStop = false;
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal bool FitMode { get; set; }

    internal void SetLiveSource(Func<Bitmap?> provider)
    {
        _liveSourceProvider = provider;
        Invalidate();
    }

    internal void InvalidatePixels(Rectangle region)
    {
        if (region.IsEmpty || CurrentBitmap is not { } source)
        {
            Invalidate();
            return;
        }
        var (dest, _) = ComputeDrawRect(source.Size, ClientRectangle, FitMode);
        if (dest.IsEmpty) return;
        // 使用整图的比例向外取整，留一个设备像素覆盖最近邻采样边界。
        double sx = (double)dest.Width / source.Width, sy = (double)dest.Height / source.Height;
        var bounds = Rectangle.FromLTRB(dest.Left + (int)(region.Left * sx) - 1,
            dest.Top + (int)(region.Top * sy) - 1, dest.Left + (int)Math.Ceiling(region.Right * sx) + 1,
            dest.Top + (int)Math.Ceiling(region.Bottom * sy) + 1);
        Invalidate(Rectangle.Intersect(bounds, dest));
    }

    internal void ShowLiveFrame()
    {
        _useCachedFrame = false;
        Invalidate();
    }

    private int[] _framePixels = [];

    internal void ShowFrame(AnimationFrame frame, int width, int height)
    {
        if (_cachedFrameBitmap is null || _cachedFrameBitmap.Width != width || _cachedFrameBitmap.Height != height)
        {
            _cachedFrameBitmap?.Dispose();
            _cachedFrameBitmap = new Bitmap(width, height, PixelFormat.Format32bppArgb);
            _framePixels = new int[width * height];
        }
        FrameComposite.Flatten(frame.Layers, _framePixels);
        BitmapData data = _cachedFrameBitmap.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
        try
        {
            Marshal.Copy(_framePixels, 0, data.Scan0, _framePixels.Length);
        }
        finally
        {
            _cachedFrameBitmap.UnlockBits(data);
        }
        _useCachedFrame = true;
        Invalidate();
    }

    internal static (Rectangle Dest, string ScaleBadge) ComputeDrawRect(Size source, Rectangle viewport, bool fitMode)
    {
        if (source.Width < 1 || source.Height < 1 || viewport.Width < 10 || viewport.Height < 10)
            return (Rectangle.Empty, "1:1");

        var inner = new Rectangle(viewport.X + 4, viewport.Y + 4, viewport.Width - 8, viewport.Height - 8);
        if (!fitMode)
        {
            if (source.Width <= inner.Width && source.Height <= inner.Height)
            {
                int x = inner.X + (inner.Width - source.Width) / 2;
                int y = inner.Y + (inner.Height - source.Height) / 2;
                return (new Rectangle(x, y, source.Width, source.Height), "1:1");
            }
            double scale = Math.Min((double)inner.Width / source.Width, (double)inner.Height / source.Height);
            int w = Math.Max(1, (int)Math.Round(source.Width * scale));
            int h = Math.Max(1, (int)Math.Round(source.Height * scale));
            return (new Rectangle(inner.X + (inner.Width - w) / 2, inner.Y + (inner.Height - h) / 2, w, h),
                $"{Math.Max(1, (int)Math.Round(scale * 100))}%");
        }

        if (source.Width <= inner.Width && source.Height <= inner.Height)
        {
            int k = Math.Max(1, Math.Min(inner.Width / source.Width, inner.Height / source.Height));
            int w = source.Width * k;
            int h = source.Height * k;
            return (new Rectangle(inner.X + (inner.Width - w) / 2, inner.Y + (inner.Height - h) / 2, w, h), $"{k}×");
        }

        double downScale = Math.Min((double)inner.Width / source.Width, (double)inner.Height / source.Height);
        int dw = Math.Max(1, (int)Math.Round(source.Width * downScale));
        int dh = Math.Max(1, (int)Math.Round(source.Height * downScale));
        return (new Rectangle(inner.X + (inner.Width - dw) / 2, inner.Y + (inner.Height - dh) / 2, dw, dh),
            $"{Math.Max(1, (int)Math.Round(downScale * 100))}%");
    }

    internal string GetScaleBadge(Size sourceSize) => ComputeDrawRect(sourceSize, ClientRectangle, FitMode).ScaleBadge;

    // 借用当前合成图，所有权仍属于主画布或侧栏预览。
    internal Bitmap? CurrentBitmap => _useCachedFrame ? _cachedFrameBitmap : _liveSourceProvider?.Invoke();

    private (Size Source, Rectangle Dest) _sampleGeometry;
    private int[] _sampleX = [], _sampleY = [];
    private Bitmap? _sampleTile;
    private const int TileSide = 128;

    // GDI+ 最近邻缩小时，裁剪起点会改变恰好落在两像素之间的舍入。
    // 用同一渲染器整列、整行绘制索引，局部更新沿用完整绘制的采样位置。
    private void PrepareSamples(Size size, Rectangle dest)
    {
        // 只在缩略图几何变化后的首次局部绘制建立索引，不缓存工程图像。
        // 保留完整二维变换及目标偏移。只读取目标首行和首列，因此只需写入
        // 它们对应的源像素带。中心左右各多写一格，覆盖半像素边界舍入。
        using var ramp = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppPArgb);
        var data = ramp.LockBits(new Rectangle(Point.Empty, size), ImageLockMode.WriteOnly, ramp.PixelFormat);
        try
        {
            WriteSampleBands(data, size, dest);
        }
        finally { ramp.UnlockBits(data); }
        using var result = new Bitmap(Width, Height, PixelFormat.Format32bppRgb);
        using (var g = Graphics.FromImage(result))
        {
            g.InterpolationMode = InterpolationMode.NearestNeighbor;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            g.DrawImage(ramp, dest, new Rectangle(Point.Empty, size), GraphicsUnit.Pixel);
        }
        var xs = new int[dest.Width];
        var ys = new int[dest.Height];
        var map = result.LockBits(dest, ImageLockMode.ReadOnly, result.PixelFormat);
        try
        {
            Marshal.Copy(map.Scan0, xs, 0, xs.Length);
            for (int x = 0; x < xs.Length; x++) xs[x] = (xs[x] & 0xffffff) % size.Width;
            for (int y = 0; y < ys.Length; y++)
                ys[y] = (Marshal.ReadInt32(map.Scan0, y * map.Stride) & 0xffffff) / size.Width;
        }
        finally { result.UnlockBits(map); }
        _sampleX = xs;
        _sampleY = ys;
    }

    // 反复建表可能跨过分层编译的循环阈值，单独优化填充循环，避免在后续建表中途重新编译。
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveOptimization)]
    private static void WriteSampleBands(BitmapData data, Size size, Rectangle dest)
    {
        const int opaque = unchecked((int)0xff000000);
        int firstX = size.Width / (2 * dest.Width);
        int firstY = size.Height / (2 * dest.Height);
        var row = new int[size.Width];
        for (int y = 0; y < size.Height; y++)
        {
            var line = data.Scan0 + data.Stride * y;
            int start = opaque | (y * size.Width);
            if (Math.Abs(y - firstY) <= 1)
            {
                for (int x = 0; x < row.Length; x++) row[x] = start + x;
                Marshal.Copy(row, 0, line, row.Length);
            }
            else
            {
                for (int x = Math.Max(0, firstX - 1); x <= Math.Min(size.Width - 1, firstX + 1); x++)
                    Marshal.WriteInt32(line, x * sizeof(int), start + x);
            }
        }
    }

    private void DrawSampled(Graphics g, Bitmap source, Rectangle dest, Rectangle dirty)
    {
        var tile = _sampleTile ??= new Bitmap(TileSide, TileSide, PixelFormat.Format32bppArgb);
        var rect = new Rectangle(Point.Empty, dirty.Size);
        var pixels = source.LockBits(new Rectangle(Point.Empty, source.Size), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            var data = tile.LockBits(rect, ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            try
            {
                for (int y = 0; y < dirty.Height; y++)
                {
                    var src = pixels.Scan0 + _sampleY[dirty.Y - dest.Y + y] * pixels.Stride;
                    var dst = data.Scan0 + y * data.Stride;
                    for (int x = 0; x < dirty.Width; x++)
                        Marshal.WriteInt32(dst, x * 4, Marshal.ReadInt32(src, _sampleX[dirty.X - dest.X + x] * 4));
                }
            }
            finally { tile.UnlockBits(data); }
        }
        finally { source.UnlockBits(pixels); }
        g.DrawImage(tile, dirty.X, dirty.Y, rect, GraphicsUnit.Pixel);
    }

    private bool _composited;
    private int[]? _scanlines;

    [DllImport("user32.dll")]
    private static extern bool GetUpdateRect(nint window, out NativeRect rect, bool erase);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect { public int Left, Top, Right, Bottom; }

    protected override void OnHandleCreated(EventArgs e)
    {
        _composited = CanvasWindowStyle.IsComposited(Handle);
        base.OnHandleCreated(e);
    }

    protected override void WndProc(ref Message m)
    {
        // 仅在系统已合成的后台桌面上直接提交预览小块，避免为每次更新来回转换 Graphics 和 HDC。
        const int WmPaint = 0x000F;
        if (_composited && m.Msg == WmPaint && m.WParam == 0 && DoubleBuffered &&
            GetUpdateRect(m.HWnd, out var rect, false) &&
            rect.Right - rect.Left <= TileSide && rect.Bottom - rect.Top <= TileSide &&
            CurrentBitmap is { } source && TryPaintTile(m.HWnd, source))
        {
            m.Result = 0;
            return;
        }
        base.WndProc(ref m);
    }

    private bool TryPaintTile(nint window, Bitmap source)
    {
        var size = source.Size;
        var dest = ComputeDrawRect(size, ClientRectangle, FitMode).Dest;
        if (dest.IsEmpty || (dest.Width >= size.Width && dest.Height >= size.Height) ||
            (long)size.Width * size.Height > 0x1000000) return false;

        var dc = WindowPaint.BeginPaint(window, out var info);
        if (dc == 0) return false;
        try
        {
            // 以 BeginPaint 的实际裁剪区为准。边框、扩大后的区域或提交失败仍按完整绘制逻辑处理。
            var area = info.Bounds;
            if (area.Width <= 0 || area.Height <= 0) return true;
            if (area.Width <= TileSide && area.Height <= TileSide && dest.Contains(area) && area != dest &&
                TryDrawScanlines(dc, source, dest, area)) return true;

            using var graphics = Graphics.FromHdc(dc);
            using var args = new PaintEventArgs(graphics, area);
            OnPaint(args);
            return true;
        }
        finally { WindowPaint.EndPaint(window, in info); }
    }

    internal static int OverChecker(int argb, int x, int y) =>
        CanvasScanlines.OverChecker(argb, ((x ^ y) & 4) == 0);

    // 仅准备代码，不创建窗口、不访问当前帧，也不提前构建与尺寸相关的采样表。
    internal static void PrepareBrushPreview()
    {
        const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.NonPublic |
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Static;
        foreach (string name in new[] { nameof(TryDrawScanlines), nameof(EnsureSamples),
            nameof(PrepareSamples), nameof(WriteSampleBands) })
        {
            var method = typeof(CanvasPreviewControl).GetMethod(name, flags);
            if (method is not null) System.Runtime.CompilerServices.RuntimeHelpers.PrepareMethod(method.MethodHandle);
        }
    }

    private void EnsureSamples(Size size, Rectangle dest)
    {
        if (_sampleGeometry != (size, dest))
        {
            PrepareSamples(size, dest);
            _sampleGeometry = (size, dest);
        }
    }

    private bool TryDrawScanlines(nint dc, Bitmap source, Rectangle dest, Rectangle dirty)
    {
        EnsureSamples(source.Size, dest);
        var buffer = _scanlines ??= new int[TileSide * TileSide];
        var pixels = source.LockBits(new Rectangle(Point.Empty, source.Size), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            int i = 0;
            for (int y = dirty.Top; y < dirty.Bottom; y++)
            {
                var row = pixels.Scan0 + _sampleY[y - dest.Y] * pixels.Stride;
                for (int x = dirty.Left; x < dirty.Right; x++)
                    buffer[i++] = OverChecker(Marshal.ReadInt32(row, _sampleX[x - dest.X] * 4), x, y);
            }
        }
        finally { source.UnlockBits(pixels); }

        return CanvasScanlines.Submit(dc, dirty, buffer);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        Bitmap? source = CurrentBitmap;
        var size = source?.Size ?? Size.Empty;
        var dest = source is null ? Rectangle.Empty : ComputeDrawRect(size, ClientRectangle, FitMode).Dest;
        // 棋盘格完全覆盖图像区，只有露出外边距时才需要填充背景。
        if (!dest.Contains(e.ClipRectangle))
        {
            using var background = new SolidBrush(PixelTheme.InputBg);
            g.FillRectangle(background, e.ClipRectangle);
        }
        if (source is not null && !dest.IsEmpty)
        {
            g.FillRectangle(GetCheckerBrush(), Rectangle.Intersect(dest, e.ClipRectangle));
            g.InterpolationMode = InterpolationMode.NearestNeighbor;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            var dirty = Rectangle.Intersect(dest, e.ClipRectangle);
            if (dirty.Width > 0 && dirty.Height > 0)
            {
                // 大比例缩小时，恢复全窗也按目标像素采样，避免每次转换整张源图。
                // 只复用采样坐标，像素始终来自当前帧。
                bool useSamples = dirty != dest ||
                    ((long)dest.Width * dest.Height * 16 <= (long)size.Width * size.Height &&
                     _sampleGeometry == (size, dest));
                if (useSamples && (dest.Width < size.Width || dest.Height < size.Height) &&
                    (long)size.Width * size.Height <= 0x1000000)
                {
                    EnsureSamples(size, dest);
                    for (int y = dirty.Top; y < dirty.Bottom; y += TileSide)
                        for (int x = dirty.Left; x < dirty.Right; x += TileSide)
                            DrawSampled(g, source, dest, new Rectangle(x, y, Math.Min(TileSide, dirty.Right - x), Math.Min(TileSide, dirty.Bottom - y)));
                }
                else g.DrawImage(source, dest, new Rectangle(Point.Empty, size), GraphicsUnit.Pixel);
            }
            // 局部更新完全落在图像和控件边框以内时，两个描边都会被裁掉。
            var clip = e.ClipRectangle;
            if (dest.Contains(clip) && clip.Left > 0 && clip.Top > 0 &&
                clip.Right < Width && clip.Bottom < Height)
                return;

            g.PixelOffsetMode = PixelOffsetMode.None;
            using var imgBorder = new Pen(PixelTheme.ControlBorder);
            g.DrawRectangle(imgBorder, dest.X - 1, dest.Y - 1, dest.Width + 1, dest.Height + 1);
        }

        if (Width >= 2 && Height >= 2)
        {
            g.PixelOffsetMode = PixelOffsetMode.None;
            using var framePen = new Pen(PixelTheme.ControlBorder);
            g.DrawRectangle(framePen, 0, 0, Width - 1, Height - 1);
        }
    }

    private Brush GetCheckerBrush()
    {
        if (_checkerBrush is not null) return _checkerBrush;
        const int cell = 4;
        _checkerBmp = new Bitmap(cell * 2, cell * 2);
        using (var g = Graphics.FromImage(_checkerBmp))
        {
            g.Clear(Color.White);
            using var dark = new SolidBrush(Color.FromArgb(0xCC, 0xCC, 0xCC));
            g.FillRectangle(dark, 0, 0, cell, cell);
            g.FillRectangle(dark, cell, cell, cell, cell);
        }
        _checkerBrush = new TextureBrush(_checkerBmp) { WrapMode = WrapMode.Tile };
        return _checkerBrush;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _sampleTile?.Dispose();
            _cachedFrameBitmap?.Dispose();
            _checkerBrush?.Dispose();
            _checkerBmp?.Dispose();
        }
        base.Dispose(disposing);
    }
}
