using System.ComponentModel;
using System.Numerics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace PixelCanvas;

// 在非输入桌面上并发绘制时，源缓冲正确但窗口 DC 偶尔保留旧像素。
// 只给这类桌面创建的绘图控件增加系统合成，普通交互窗口保留原提交路径。
internal static class CanvasWindowStyle
{
    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll")]
    private static extern nint GetThreadDesktop(uint threadId);

    [DllImport("user32.dll")]
    private static extern bool GetUserObjectInformationW(nint handle, int index, out int value, uint size, out uint needed);

    [DllImport("user32.dll")]
    private static extern int GetWindowLongW(nint window, int index);

    internal static bool IsComposited(nint handle) => (GetWindowLongW(handle, -20) & 0x02000000) != 0;

    internal static bool IsBackgroundDesktop()
    {
        const int UoiIo = 6;
        var desktop = GetThreadDesktop(GetCurrentThreadId());
        return desktop != 0 && GetUserObjectInformationW(desktop, UoiIo, out int input, sizeof(int), out _) && input == 0;
    }

    internal static CreateParams ForDesktop(CreateParams parameters, bool background)
    {
        const int WsExComposited = 0x02000000;
        if (background) parameters.ExStyle |= WsExComposited;
        return parameters;
    }
}

internal static class CanvasScanlines
{
    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapHeader
    {
        public uint Size;
        public int Width, Height;
        public ushort Planes, Bits;
        public uint Compression, ImageSize;
        public int XResolution, YResolution;
        public uint Colors, Important;
    }

    [DllImport("gdi32.dll")]
    private static extern int SetDIBitsToDevice(nint dc, int x, int y, int width, int height,
        int srcX, int srcY, int start, int lines, [In] int[] bits, in BitmapHeader info, uint usage);

    internal static int OverChecker(int argb, bool dark)
    {
        int alpha = argb >>> 24;
        if (alpha == 255) return argb;
        int bg = dark ? 204 : 255;
        if (alpha == 0) return unchecked((int)0xff000000) | bg * 0x010101;
        // GDI+ 对前景预乘和背景衰减分别取整。
        int background = (bg * (255 - alpha) + 127) / 255;
        int red = ((argb >> 16 & 255) * alpha + 127) / 255;
        int green = ((argb >> 8 & 255) * alpha + 127) / 255;
        int blue = ((argb & 255) * alpha + 127) / 255;
        return unchecked((int)0xff000000) | (((red << 16) | (green << 8) | blue) + background * 0x010101);
    }

    internal static bool Submit(nint dc, Rectangle dirty, int[] buffer)
    {
        var header = new BitmapHeader { Size = 40, Width = dirty.Width, Height = -dirty.Height, Planes = 1, Bits = 32 };
        return SetDIBitsToDevice(dc, dirty.X, dirty.Y, dirty.Width, dirty.Height, 0, 0,
            0, dirty.Height, buffer, header, 0) == dirty.Height;
    }
}

/// <summary>
/// 渲染与交互层：把 PixelGrid 按整数倍放大绘制（棋盘格 + 网格线 + 悬停高亮叠加），
/// 并处理鼠标绘制（左键当前工具 / 右键快速取色）。
/// </summary>
public sealed class CanvasControl : Control
{
    protected override CreateParams CreateParams =>
        CanvasWindowStyle.ForDesktop(base.CreateParams, CanvasWindowStyle.IsBackgroundDesktop());

    private PixelGrid _grid;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public IReadOnlyList<Layer>? Layers { get; set; }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool Editable { get; set; } = true;
    private Bitmap _bitmap = null!;      // 与画布同分辨率的原生位图（导出 PNG 也用它，不含网格线）
    private int[] _compositePixels = Array.Empty<int>();
    private int[] _compositeRow = Array.Empty<int>();
    private int _zoom = 1;
    private Brush _checkerBrush = null!;
    private Bitmap? _checkerBmp;         // 棋盘格纹理源图（与画刷同生命周期）
    private int _checkerCell = -1;
    private Image? _referenceImage;
    private string? _referenceSourcePath;
    private Bitmap? _onionPrevious, _onionNext;
    private float _referenceOpacity = 0.35f;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool ShowReference { get; set; } = true;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public float ReferenceOpacity
    {
        get => _referenceOpacity;
        set { _referenceOpacity = Math.Clamp(value, 0f, 1f); Invalidate(); }
    }

    public void SetReferenceImage(Image? image, string? sourcePath = null)
    {
        Image? previous = _referenceImage;
        _referenceImage = image;
        _referenceSourcePath = image is null ? null : sourcePath;
        previous?.Dispose();
        Invalidate();
    }

    internal void SetOnionFrames(AnimationFrame? previous, AnimationFrame? next)
    {
        _onionPrevious?.Dispose(); _onionNext?.Dispose();
        _onionPrevious = MakeOnionBitmap(previous, Color.FromArgb(80, 255, 95, 95));
        _onionNext = MakeOnionBitmap(next, Color.FromArgb(80, 80, 180, 255));
        Invalidate();
    }

    private Bitmap? MakeOnionBitmap(AnimationFrame? frame, Color tint)
    {
        if (frame is null || frame.Layers.Count == 0 || frame.Layers[0].Grid.Width != _grid.Width || frame.Layers[0].Grid.Height != _grid.Height) return null;
        var pixels = new int[_grid.Width * _grid.Height];
        foreach (var layer in frame.Layers) if (layer.Visible)
            for (int i = 0; i < pixels.Length; i++) if (layer.Grid.RawPixels[i] != Argb.Transparent) pixels[i] = tint.ToArgb();
        var bitmap = new Bitmap(_grid.Width, _grid.Height, PixelFormat.Format32bppArgb);
        var data = bitmap.LockBits(new Rectangle(0, 0, bitmap.Width, bitmap.Height), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
        try { Marshal.Copy(pixels, 0, data.Scan0, pixels.Length); } finally { bitmap.UnlockBits(data); }
        return bitmap;
    }

    internal object ReferenceInfo() => new
    {
        loaded = _referenceImage is not null,
        width = _referenceImage?.Width,
        height = _referenceImage?.Height,
        sourcePath = _referenceSourcePath,
        visible = ShowReference,
        opacity = _referenceOpacity,
    };

    internal object ReferenceImage(int maxSide)
    {
        if (_referenceImage is null) throw new InvalidOperationException("当前画布没有加载参考图。");
        if (maxSide is < 1 or > 512) throw new ArgumentException("max_side 必须为 1–512。 ");
        int sourceWidth = _referenceImage.Width, sourceHeight = _referenceImage.Height;
        double scale = Math.Min(1.0, (double)maxSide / Math.Max(sourceWidth, sourceHeight));
        int width = Math.Max(1, (int)Math.Round(sourceWidth * scale));
        int height = Math.Max(1, (int)Math.Round(sourceHeight * scale));
        using var bitmap = new Bitmap(width, height, PixelFormat.Format32bppArgb);
        using (var graphics = Graphics.FromImage(bitmap))
        {
            graphics.CompositingMode = CompositingMode.SourceCopy;
            graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
            graphics.DrawImage(_referenceImage, new Rectangle(0, 0, width, height), 0, 0, sourceWidth, sourceHeight, GraphicsUnit.Pixel);
        }
        using var stream = new MemoryStream();
        bitmap.Save(stream, ImageFormat.Png);
        return new { loaded = true, sourceWidth, sourceHeight, width, height, visible = ShowReference, opacity = _referenceOpacity, imageBase64 = Convert.ToBase64String(stream.ToArray()) };
    }

    // 当前绘制状态（由 MainForm 注入）
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public ToolKind Tool { get; set; } = ToolKind.Pencil;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int BrushSize { get; set; } = 1;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int CurrentColor { get; set; } = Argb.FromRgb(0x000000);
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int GradientEndColor { get; set; } = Argb.FromRgb(0xFFFFFF);
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool MirrorH { get; set; }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool MirrorV { get; set; }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool ShowGrid { get; set; } = true;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool ShapeFilled { get; set; }

    /// <summary>取色器取到颜色（左键或右键）。</summary>
    public event Action<int>? ColorPicked;
    /// <summary>像素发生变化（用于未保存标记）。</summary>
    public event Action? PixelsChanged;
    // 空矩形表示影响范围未知或包含多个镜像区域，调用方需要完整失效。
    internal event Action<Rectangle>? PixelRegionChanged;

    private void NotifyPixelsChanged(Rectangle region = default)
    {
        PixelRegionChanged?.Invoke(region);
        PixelsChanged?.Invoke();
    }
    /// <summary>一笔结束；参数为这一笔之前的画布快照（供撤销历史）。</summary>
    public event Action<int[]>? StrokeCommitted;
    internal event Action<StrokeSnapshot>? EditCommitted;
    /// <summary>选区范围发生变化（创建、移动、清除或变换）。</summary>
    public event Action? SelectionChanged;
    /// <summary>画布合成位图已刷新（供 1:1 实时预览同步）。</summary>
    public event Action? CompositeUpdated;
    internal event Action<Rectangle>? CompositeRegionUpdated;
    internal event Action? ImageAlphaQuantized;

    /// <summary>最近一笔是否实际改变了像素（MainForm 据此决定是否入历史）。</summary>
    public bool LastStrokeChanged { get; private set; }

    private bool _drawing;
    private bool _strokeChanged;
    private int[]? _strokeBefore;
    private readonly StrokeSnapshot.Scratch _brushScratch = new();
    private StrokeSnapshot? _brushBefore;
    internal long GridVersion { get; private set; }
    private (int X, int Y)? _lastPaintCell;
    private (int X, int Y)? _hover;
    private (int X, int Y) _shapeStart;
    private (int X, int Y)? _lastPreviewCell;
    private (int X, int Y)? _lastRawPreviewCell;
    private (int X, int Y)? _pendingPreviewCell;
    private bool _shapeConstrainModifier;
    private bool _lastPreviewConstrained;
    private long _lastGradientPreviewAt;
    private bool _strokeUsesPreview;
    private ToolKind _strokeTool;
    private int _interactionGeneration;
    private bool _captureLossPending;
    private Rectangle? _selection;
    private Rectangle _selectionOrigin;
    private bool _selecting, _movingSelection;
    private int[]? _copiedPixels;
    private Size _copiedSize;
    private uint _clipboardSequence;
    [DllImport("user32.dll")]
    private static extern uint GetClipboardSequenceNumber();
    private bool IsShape => Tool is ToolKind.Line or ToolKind.Rectangle or ToolKind.Ellipse or ToolKind.Gradient;
    private bool _panModifier;
    private bool _panning;
    public bool InteractionInProgress => _drawing || _selecting || _movingSelection || _panning;
    private MouseButtons _panButton;
    private Point _panStart;
    private Point _panScrollStart;

    public void SetPanModifier(bool active)
    {
        _panModifier = active;
        if (!active && _panButton == MouseButtons.Left) _panning = false;
        Cursor = active || _panning ? Cursors.Hand : Cursors.Cross;
    }

    public void SetShapeConstrain(bool active)
    {
        if (_shapeConstrainModifier == active) return;
        _shapeConstrainModifier = active;
        if (_drawing && _strokeUsesPreview && _lastRawPreviewCell is { } raw)
            PreviewShape(raw);
    }

    private static int _brushPrepared;

    // 每进程一次，后台只编译方法并操作独立数据，不调用控件或占用真实编辑序号。
    private static void PrepareBrush()
    {
        const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        foreach (string name in new[] { nameof(OnMouseDown), nameof(ApplyTool), nameof(PaintStroke),
            nameof(TrySubmitViewport), nameof(TrySubmitBrush), nameof(SubmitBrushTile), nameof(RenderBrushTile),
            nameof(SetHover), nameof(InvalidateCells), nameof(WriteCompositeRun), nameof(GetCheckerBrush),
            nameof(RefreshBitmapRegion), nameof(OnMouseMove), nameof(OnMouseUp), nameof(EndStroke), nameof(NotifyCommitted) })
        {
            var method = typeof(CanvasControl).GetMethod(name, flags);
            if (method is not null) System.Runtime.CompilerServices.RuntimeHelpers.PrepareMethod(method.MethodHandle);
        }
        const System.Reflection.BindingFlags shared = System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic;
        foreach (string name in new[] { nameof(CanvasScanlines.OverChecker), nameof(CanvasScanlines.Submit) })
        {
            var method = typeof(CanvasScanlines).GetMethod(name, shared);
            if (method is not null) System.Runtime.CompilerServices.RuntimeHelpers.PrepareMethod(method.MethodHandle);
        }
        // 只编译历史入口，不在预热时执行实际提交或递增全局编辑序号。
        var commit = typeof(EditorHistory).GetMethod(nameof(EditorHistory.Commit), flags,
            [typeof(Layer), typeof(StrokeSnapshot)]);
        if (commit is not null) System.Runtime.CompilerServices.RuntimeHelpers.PrepareMethod(commit.MethodHandle);
        CanvasPreviewControl.PrepareBrushPreview();
        var grid = new PixelGrid(16, 16);
        // 首次移动会从单色盖印转入逐行合成。只用独立的像素行触发向量方法编译。
        FrameComposite.FlattenRun([new Layer("Preview", grid)], 0, stackalloc int[16]);
        var stroke = new StrokeSnapshot();
        PaintOps.ApplyBrush(grid, 0, 0, 2, 1, false, false, stroke);
        stroke.Commit(new History(), grid.RawPixels, 0);
        stroke.ReleaseBlocks();
        new StructureUndo().ClearRedo();

        // 覆盖大笔刷的行写入、分页快照和提交路径，避免首次拖动时才编译。
        var large = new PixelGrid(256, 256);
        var stamp = new StrokeSnapshot();
        PaintOps.PaintSegment(large, (1, 1), (12, 7), 32, 1, false, false, stamp);
        stamp.Commit(new History(), large.RawPixels, 0);
    }

    public CanvasControl(PixelGrid grid)
    {
        if (Interlocked.Exchange(ref _brushPrepared, 1) == 0)
            _ = Task.Run(PrepareBrush);
        _grid = grid;
        // 自行按失效区域双缓冲，避免 WinForms 按放大后的整个控件申请位图。
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.Opaque | ControlStyles.ResizeRedraw, true);
        Cursor = Cursors.Cross;
        RecreateBitmap();
    }

    /// <summary>替换数据网格（切换尺寸 / 载入工程后调用）。</summary>
    public void SetGrid(PixelGrid grid)
    {
        GridVersion++;
        _grid = grid;
        _drawing = false;
        _strokeChanged = false;
        _strokeBefore = null;
        _brushBefore = null;
        _lastPaintCell = null;
        _hover = null;
        UpdateSelection(null);
        _selecting = _movingSelection = false;
        _lastPreviewCell = _lastRawPreviewCell = _pendingPreviewCell = null;
        _lastPreviewConstrained = false;
        RecreateBitmap();
        Invalidate();
    }

    /// <summary>整体刷新显示（撤销 / 重做 / 清空等数据整体变化后调用）。</summary>
    public void RefreshFromData()
    {
        UpdateSelection(null);
        RefreshBitmapFull();
        Invalidate();
    }

    /// <summary>导出用原生位图（无网格线、保留透明）。</summary>
    public Bitmap NativeBitmap => _bitmap;

    public int Zoom => _zoom;
    public event Action? ZoomChanged;

    // ---------- 缩放 ----------

    /// <summary>根据可用区域重新计算整数缩放倍数（至少 1 倍；1 倍仍超出时由外层面板滚动）。</summary>
    public void UpdateZoom(Size available)
    {
        int zoom = Math.Clamp(Math.Min(available.Width / _grid.Width, available.Height / _grid.Height), 1, 128);
        SetZoom(zoom);
    }

    public void SetZoom(int zoom)
    {
        zoom = Math.Clamp(zoom, 1, 128);
        var want = new Size(_grid.Width * zoom, _grid.Height * zoom);
        if (zoom != _zoom || Size != want)
        {
            _zoom = zoom;
            Size = want;
            Invalidate();
            ZoomChanged?.Invoke();
        }
    }

    // ---------- 渲染 ----------

    private void RecreateBitmap()
    {
        _bitmap?.Dispose();
        _bitmap = new Bitmap(_grid.Width, _grid.Height, PixelFormat.Format32bppArgb);
        _compositePixels = new int[_grid.Width * _grid.Height];
        _compositeRow = new int[_grid.Width];
        RefreshBitmapFull();
    }

    /// <summary>把像素数组整块写入原生位图（一次 LockBits + Marshal.Copy，最大约 1MB）。</summary>
    private void RefreshBitmapFull()
    {
        var rect = new Rectangle(0, 0, _grid.Width, _grid.Height);
        BitmapData data = _bitmap.LockBits(rect, ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
        try
        {
            if (Layers is null)
                Marshal.Copy(_grid.RawPixels, 0, data.Scan0, _grid.RawPixels.Length);
            else
            {
                var pixels = _compositePixels;
                FrameComposite.Flatten(Layers, pixels);
                Marshal.Copy(pixels, 0, data.Scan0, pixels.Length);
            }
        }
        finally
        {
            _bitmap.UnlockBits(data);
        }
        CompositeRegionUpdated?.Invoke(Rectangle.Empty);
        CompositeUpdated?.Invoke();
    }

    private void RefreshBitmapRegion(Rectangle region, int[]? previous = null, int? stamp = null)
    {
        region = Rectangle.Intersect(region, new Rectangle(0, 0, _grid.Width, _grid.Height));
        if (region.IsEmpty) return;
        var mode = previous is null ? ImageLockMode.WriteOnly : ImageLockMode.ReadWrite;
        BitmapData data = _bitmap.LockBits(region, mode, PixelFormat.Format32bppArgb);
        try
        {
            // 单层单次落笔覆盖整个裁剪矩形，可复用同一合成行。透明底上的隐藏 RGB 仍归零。
            bool solid = stamp.HasValue && Layers is { Count: 1 } && Layers[0].Visible && Layers[0].Grid == _grid;
            if (solid)
            {
                int color = stamp.GetValueOrDefault();
                _compositeRow.AsSpan(0, region.Width).Fill(Argb.AlphaOf(color) == 0 ? 0 : color);
            }
            for (int y = 0; y < region.Height; y++)
            {
                int offset = (region.Y + y) * _grid.Width + region.X;
                var row = IntPtr.Add(data.Scan0, y * data.Stride);
                if (previous is null)
                {
                    if (solid) Marshal.Copy(_compositeRow, 0, row, region.Width);
                    else WriteCompositeRun(offset, region.Width, row);
                    continue;
                }
                // 拖动时大部分内部像素不变。跳过相同块，合并相邻变化块后再做图层混合。
                const int block = 32;
                var oldRow = previous.AsSpan(offset, region.Width);
                var newRow = _grid.RawPixels.AsSpan(offset, region.Width);
                int x = 0;
                while (x < region.Width)
                {
                    x += oldRow[x..].CommonPrefixLength(newRow[x..]);
                    if (x == region.Width) break;
                    int start = x;
                    do { x += Math.Min(block, region.Width - x); }
                    while (x < region.Width && !oldRow.Slice(x, Math.Min(block, region.Width - x))
                        .SequenceEqual(newRow.Slice(x, Math.Min(block, region.Width - x))));
                    WriteCompositeRun(offset + start, x - start, IntPtr.Add(row, start * sizeof(int)));
                }
            }
        }
        finally { _bitmap.UnlockBits(data); }
        CompositeRegionUpdated?.Invoke(region);
        CompositeUpdated?.Invoke();
    }

    private void WriteCompositeRun(int offset, int width, IntPtr target)
    {
        if (Layers is null)
        {
            Marshal.Copy(_grid.RawPixels, offset, target, width);
            return;
        }
        FrameComposite.FlattenRun(Layers, offset, _compositeRow.AsSpan(0, width));
        Marshal.Copy(_compositeRow, 0, target, width);
    }

    /// <summary>棋盘格纹理画刷（透明格指示，浅灰/白相间；按格子显示尺寸缓存）。</summary>
    private Brush GetCheckerBrush()
    {
        int cell = _zoom;
        if (_checkerCell == cell && _checkerBrush is TextureBrush) return _checkerBrush;

        _checkerBrush?.Dispose();
        _checkerBmp?.Dispose();
        _checkerBmp = new Bitmap(cell * 2, cell * 2);
        using (var g = Graphics.FromImage(_checkerBmp))
        {
            g.Clear(Color.White);                                       // 白
            using var dark = new SolidBrush(Color.FromArgb(0xCC, 0xCC, 0xCC)); // 浅灰
            g.FillRectangle(dark, 0, 0, cell, cell);
            g.FillRectangle(dark, cell, cell, cell, cell);
        }
        // 1× 和 2× 时预铺较大的重复纹理，减少大画布上每次重绘的平铺开销。
        if (cell is 1 or 2)
        {
            using var small = _checkerBmp;
            using var tile = new TextureBrush(small, WrapMode.Tile);
            _checkerBmp = new Bitmap(64, 64);
            using var g = Graphics.FromImage(_checkerBmp);
            g.FillRectangle(tile, 0, 0, 64, 64);
        }
        _checkerCell = cell;
        _checkerBrush = new TextureBrush(_checkerBmp) { WrapMode = WrapMode.Tile };
        return _checkerBrush;
    }

    // 与标量路径一致，各通道独立按 255 四舍五入。棋盘相位取绝对坐标。
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveOptimization)]
    private static int BlendCheckerVectors(Span<int> row, int phase)
    {
        var mask = new Vector<int>(255);
        var rbMask = new Vector<int>(0x00ff00ff);
        var opaque = new Vector<int>(unchecked((int)0xff000000));
        var odd = (Vector<int>.Indices + new Vector<int>(phase)) & Vector<int>.One;
        var checker = new Vector<int>(204) + odd * 51;
        var background = opaque | checker * 0x010101;
        int i = 0;
        for (; i <= row.Length - Vector<int>.Count; i += Vector<int>.Count)
        {
            var color = new Vector<int>(row[i..]);
            var alpha = color >>> 24;
            if (alpha == mask) continue;
            if (alpha == Vector<int>.Zero)
            {
                background.CopyTo(row[i..]);
                continue;
            }
            var rb = (color & rbMask) * alpha + new Vector<int>(0x00800080);
            rb = ((rb + ((rb >>> 8) & rbMask)) >>> 8) & rbMask;
            var green = ((color >>> 8) & mask) * alpha + new Vector<int>(128);
            green = (green + (green >>> 8)) & new Vector<int>(0xff00);
            var bg = (mask - alpha) * checker + new Vector<int>(128);
            bg = (bg + (bg >>> 8)) >>> 8;
            (opaque | ((rb | green) + bg * 0x010101)).CopyTo(row[i..]);
        }
        return i;
    }

    private const int TileSize = 512; // 每个控件按需复用 1 MiB，与工程尺寸无关。
    private Bitmap? _displayTile;

    private int[]? _doubleRow;

    // 先按源像素合成不透明棋盘，再按整数倍率复制。绝不回写原生像素。
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveOptimization)]
    private void PaintDisplayTile(Graphics g, Rectangle dirty, Rectangle clip)
    {
        var tile = _displayTile ??= new Bitmap(TileSize, TileSize, PixelFormat.Format32bppPArgb);
        var scaled = new Rectangle(dirty.X * _zoom, dirty.Y * _zoom, dirty.Width * _zoom, dirty.Height * _zoom);
        var source = _bitmap.LockBits(dirty, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            var target = tile.LockBits(new Rectangle(Point.Empty, scaled.Size), ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
            try
            {
                var row = _compositeRow;
                for (int y = 0; y < dirty.Height; y++)
                {
                    Marshal.Copy(source.Scan0 + y * source.Stride, row, 0, dirty.Width);
                    int first = Vector.IsHardwareAccelerated
                        ? BlendCheckerVectors(row.AsSpan(0, dirty.Width), (dirty.X + dirty.Y + y) & 1) : 0;
                    for (int x = first; x < dirty.Width; x++)
                    {
                        int color = row[x], a = color >>> 24;
                        if (a == 255) continue;
                        bool dark = ((dirty.X + dirty.Y + x + y) & 1) == 0;
                        if (a == 0) row[x] = dark ? unchecked((int)0xffcccccc) : -1;
                        else
                        {
                            // 与 GDI+ 一致，前景预乘和背景衰减分别舍入，再相加。
                            int background = dark ? (204 * (255 - a) + 127) / 255 : 255 - a;
                            // 红蓝各占 16 位，(t + (t >> 8)) >> 8 等价于按 255 四舍五入。
                            const int mask = 0x00ff00ff;
                            int t = unchecked((color & mask) * a + 0x00800080);
                            int rb = (unchecked(t + ((t >>> 8) & mask)) >>> 8) & mask;
                            int green = ((color >> 8 & 255) * a + 127) / 255;
                            row[x] = unchecked((int)0xff000000) | (rb | green << 8) + background * 0x010101;
                        }
                    }
                    if (_zoom == 1)
                    {
                        Marshal.Copy(row, 0, target.Scan0 + y * target.Stride, dirty.Width);
                    }
                    else
                    {
                        var expanded = _doubleRow ??= new int[TileSize];
                        for (int x = 0; x < dirty.Width; x++)
                            expanded[2 * x] = expanded[2 * x + 1] = row[x];
                        var output = target.Scan0 + y * 2 * target.Stride;
                        Marshal.Copy(expanded, 0, output, scaled.Width);
                        Marshal.Copy(expanded, 0, output + target.Stride, scaled.Width);
                    }
                }
            }
            finally { tile.UnlockBits(target); }
        }
        finally { _bitmap.UnlockBits(source); }
        var visible = Rectangle.Intersect(scaled, clip);
        var sample = new Rectangle(visible.X - scaled.X, visible.Y - scaled.Y, visible.Width, visible.Height);
        g.DrawImage(tile, visible.X, visible.Y, sample, GraphicsUnit.Pixel);
    }

    private const int BrushTileSide = 128;
    private int[]? _brushTile;
    private bool _composited;

    protected override void OnHandleCreated(EventArgs e)
    {
        _composited = CanvasWindowStyle.IsComposited(Handle);
        base.OnHandleCreated(e);
    }

    private bool TrySubmitBrush(Graphics target, Rectangle clip)
    {
        var dc = target.GetHdc();
        try
        {
            // 旧悬停框和新笔迹可相隔很远。沿用系统裁剪区，分别提交紧凑的扫描行。
            if (clip.Width <= BrushTileSide && clip.Height <= BrushTileSide)
                return SubmitBrushTile(dc, clip);
            return (long)clip.Width * clip.Height >= 32768 &&
                TrySplitPaintBounds(dc, clip, out var a, out var b) &&
                a.Width <= BrushTileSide && a.Height <= BrushTileSide &&
                b.Width <= BrushTileSide && b.Height <= BrushTileSide &&
                SubmitBrushTile(dc, a) && SubmitBrushTile(dc, b);
        }
        finally { target.ReleaseHdc(dc); }
    }

    private bool SubmitBrushTile(nint dc, Rectangle clip)
    {
        var tile = _brushTile ??= new int[BrushTileSide * BrushTileSide];
        RenderBrushTile(clip, tile);
        return CanvasScanlines.Submit(dc, clip, tile);
    }

    // 系统合成窗口恢复时分带提交可见区域，限制临时缓冲大小。任一带失败则整区重绘。
    private bool TrySubmitViewport(Graphics target, Rectangle clip)
    {
        const int capacity = 128 * 1024;
        var tile = System.Buffers.ArrayPool<int>.Shared.Rent(capacity);
        try
        {
            int rows = capacity / clip.Width;
            var dc = target.GetHdc();
            try
            {
                for (int y = clip.Top; y < clip.Bottom; y += rows)
                {
                    var band = new Rectangle(clip.Left, y, clip.Width, Math.Min(rows, clip.Bottom - y));
                    RenderBrushTile(band, tile);
                    if (!CanvasScanlines.Submit(dc, band, tile)) return false;
                }
                return true;
            }
            finally { target.ReleaseHdc(dc); }
        }
        finally { System.Buffers.ArrayPool<int>.Shared.Return(tile); }
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveOptimization)]
    internal void RenderBrushTile(Rectangle clip, Span<int> tile)
    {
        if (clip.Width <= 0 || clip.Height <= 0 || clip.Left < 0 || clip.Top < 0 ||
            (long)clip.X + clip.Width > (long)_bitmap.Width * _zoom ||
            (long)clip.Y + clip.Height > (long)_bitmap.Height * _zoom)
            throw new ArgumentOutOfRangeException(nameof(clip));
        int z = _zoom;
        const int line = unchecked((int)0xffaaaaaa);
        var pixels = _bitmap.LockBits(new Rectangle(Point.Empty, _bitmap.Size), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            for (int y = clip.Top; y < clip.Bottom; y++)
            {
                var row = tile.Slice((y - clip.Top) * clip.Width, clip.Width);
                int cy = y / z;
                if (ShowGrid && y != 0 && y == cy * z)
                {
                    row.Fill(line);
                    continue;
                }
                // 同一源行内除网格线外颜色完全相同。悬停边框在全部行完成后再叠加。
                if (y > clip.Top && y % z > (ShowGrid ? 1 : 0))
                {
                    tile.Slice((y - clip.Top - 1) * clip.Width, clip.Width).CopyTo(row);
                    continue;
                }
                var source = pixels.Scan0 + cy * pixels.Stride;
                for (int x = clip.Left; x < clip.Right;)
                {
                    int cx = x / z;
                    int next = Math.Min(clip.Right, (cx + 1) * z);
                    int color = CanvasScanlines.OverChecker(Marshal.ReadInt32(source, cx * 4), ((cx ^ cy) & 1) == 0);
                    row.Slice(x - clip.Left, next - x).Fill(color);
                    if (ShowGrid && x != 0 && x == cx * z) row[x - clip.Left] = line;
                    x = next;
                }
            }
        }
        finally { _bitmap.UnlockBits(pixels); }

        if (_hover is not { } h) return;
        int size = EffectiveBrushSize();
        _paintedHoverSize = Math.Max(_paintedHoverSize, size);
        int left = h.X * z, top = h.Y * z;
        int right = Math.Min(h.X + size, _grid.Width) * z - 1;
        int bottom = Math.Min(h.Y + size, _grid.Height) * z - 1;
        int start = Math.Max(left, clip.Left), end = Math.Min(right, clip.Right - 1);
        if (start > end) return;
        const int red = unchecked((int)0xffff0000);
        for (int y = Math.Max(top, clip.Top); y <= Math.Min(bottom, clip.Bottom - 1); y++)
        {
            var row = tile.Slice((y - clip.Top) * clip.Width, clip.Width);
            if (y == top || y == bottom) row.Slice(start - clip.Left, end - start + 1).Fill(red);
            else
            {
                if (left == start) row[left - clip.Left] = red;
                if (right == end) row[right - clip.Left] = red;
            }
        }
    }

    private BufferedGraphicsContext? _paintBuffers;
    private bool _screenPaint;

    protected override void WndProc(ref Message m)
    {
        const int WmPaint = 0x000F;
        // 只对系统发起的屏幕绘制使用局部缓冲。打印和离屏绘制保留调用方的坐标变换。
        bool previous = _screenPaint;
        _screenPaint = m.Msg == WmPaint && m.WParam == 0;
        try { base.WndProc(ref m); }
        finally { _screenPaint = previous; }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        if (_screenPaint) PaintBuffered(e.Graphics, e.ClipRectangle);
        else PaintCanvas(e.Graphics, e.ClipRectangle);
    }

    internal void PaintBuffered(Graphics target, Rectangle clip)
    {
        clip.Intersect(ClientRectangle);
        if (clip.Width <= 0 || clip.Height <= 0) return;

        // 图层叠加、选区和打印仍走原绘制路径。
        if (_screenPaint && _composited && _zoom >= 4 &&
            (!ShowReference || _referenceImage is null) && _onionPrevious is null && _onionNext is null &&
            clip.Right <= _grid.Width * _zoom && clip.Bottom <= _grid.Height * _zoom)
        {
            if (LocalBrushRepaint && TrySubmitBrush(target, clip)) return;
            if (!_drawing && Tool is ToolKind.Pencil or ToolKind.Eraser &&
                clip.Width <= 8192 && (long)clip.Width * clip.Height >= 131072 &&
                TrySubmitViewport(target, clip)) return;
        }

        // 分别限制宽高，避免交替出现狭长失效区时，缓存按两个方向的最大值扩张。
        var context = clip.Width <= 1024 && clip.Height <= 512
            ? _paintBuffers ??= new BufferedGraphicsContext { MaximumBuffer = new Size(1024, 512) }
            : BufferedGraphicsManager.Current;
        BufferedGraphics buffer;
        try { buffer = context.Allocate(target, clip); }
        catch (Exception ex) when (ex is OutOfMemoryException or ExternalException or ArgumentException)
        {
            PaintCanvas(target, clip);
            return;
        }
        using (buffer)
        {
            // Allocate 已将坐标原点平移到失效区域，棋盘相位和网格仍使用画布绝对坐标。
            if (_screenPaint && LocalBrushRepaint && _zoom >= 4 &&
                (long)clip.Width * clip.Height >= 32768 &&
                TrySplitPaintBounds(target, clip, out var first, out var second))
            {
                buffer.Graphics.SetClip(first);
                PaintCanvas(buffer.Graphics, first);
                buffer.Graphics.SetClip(second);
                PaintCanvas(buffer.Graphics, second);
            }
            else
            {
                buffer.Graphics.SetClip(clip);
                PaintCanvas(buffer.Graphics, clip);
            }
            buffer.Render();
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect { public int Left, Top, Right, Bottom; }

    [DllImport("gdi32.dll")]
    private static extern int GetClipBox(nint dc, out NativeRect bounds);

    [DllImport("gdi32.dll")]
    private static extern int SaveDC(nint dc);

    [DllImport("gdi32.dll")]
    private static extern bool RestoreDC(nint dc, int saved);

    [DllImport("gdi32.dll")]
    private static extern int IntersectClipRect(nint dc, int left, int top, int right, int bottom);

    // 首次移动时旧悬停框可能离笔迹很远。分别求窗口实际裁剪区在两半中的外接矩形，
    // 也覆盖同时失效的其他像素。恢复原始 DC 后仍只提交一次，空隙由窗口裁剪。
    private static bool TrySplitPaintBounds(Graphics target, Rectangle clip, out Rectangle first, out Rectangle second)
    {
        var dc = target.GetHdc();
        try { return TrySplitPaintBounds(dc, clip, out first, out second); }
        finally { target.ReleaseHdc(dc); }
    }

    internal static bool TrySplitPaintBounds(nint dc, Rectangle clip, out Rectangle first, out Rectangle second)
    {
        first = second = default;
        const int ComplexRegion = 3;
        if (GetClipBox(dc, out _) != ComplexRegion) return false;
        var a = clip;
        var b = clip;
        if (clip.Width >= clip.Height)
        {
            a.Width /= 2;
            b.X += a.Width;
            b.Width -= a.Width;
        }
        else
        {
            a.Height /= 2;
            b.Y += a.Height;
            b.Height -= a.Height;
        }
        // 仅在绘制面积至少减半时承担第二次绘制的开销。
        return TryGetBounds(dc, a, out first) && TryGetBounds(dc, b, out second) &&
            (long)first.Width * first.Height + (long)second.Width * second.Height <= (long)clip.Width * clip.Height / 2;
    }

    private static bool TryGetBounds(nint dc, Rectangle half, out Rectangle bounds)
    {
        bounds = default;
        int saved = SaveDC(dc);
        if (saved == 0) return false;
        try
        {
            if (IntersectClipRect(dc, half.Left, half.Top, half.Right, half.Bottom) <= 1 ||
                GetClipBox(dc, out var box) <= 1) return false;
            bounds = Rectangle.FromLTRB(box.Left, box.Top, box.Right, box.Bottom);
            return half.Contains(bounds);
        }
        finally { RestoreDC(dc, saved); }
    }

    private void PaintCanvas(Graphics g, Rectangle clip)
    {
        var dest = new Rectangle(0, 0, _grid.Width * _zoom, _grid.Height * _zoom);

        g.InterpolationMode = InterpolationMode.NearestNeighbor;   // 最近邻：像素锐利
        g.SmoothingMode = SmoothingMode.None;                      // 网格线/选区关闭抗锯齿

        // 1) 透明格棋盘格
        g.PixelOffsetMode = PixelOffsetMode.None;
        var dirty = Rectangle.Intersect(dest, clip);
        if (dirty.Width <= 0 || dirty.Height <= 0) return;
        if (_zoom <= 2 && (long)dirty.Width * dirty.Height >= 8192 &&
            (!ShowReference || _referenceImage is null) && _onionPrevious is null && _onionNext is null)
        {
            // 奇数设备坐标可能只覆盖源像素的一半，向外取整，输出再裁回原区。
            int side = TileSize / _zoom;
            int right = (dirty.Right + _zoom - 1) / _zoom;
            int bottom = (dirty.Bottom + _zoom - 1) / _zoom;
            for (int y = dirty.Top / _zoom; y < bottom; y += side)
                for (int x = dirty.Left / _zoom; x < right; x += side)
                    PaintDisplayTile(g, new Rectangle(x, y, Math.Min(side, right - x), Math.Min(side, bottom - y)), dirty);
        }
        else
        {
            g.FillRectangle(GetCheckerBrush(), dirty);

            // 2) 位图缩放必须使用 PixelOffsetMode.Half，避免最近邻放大向左上偏移半个缩放格（错位到网格十字中心）。
            g.PixelOffsetMode = PixelOffsetMode.Half;

            // 参考图只参与屏幕显示，不改变工程像素或导出位图。
            if (ShowReference && _referenceImage is not null && _referenceOpacity > 0)
            {
                using var attributes = new ImageAttributes();
                var matrix = new ColorMatrix { Matrix33 = _referenceOpacity };
                attributes.SetColorMatrix(matrix);
                g.DrawImage(_referenceImage, dest, 0, 0, _referenceImage.Width, _referenceImage.Height,
                    GraphicsUnit.Pixel, attributes);
            }

            // 洋葱皮只用于显示，位于当前帧下方，不写入合成位图或工程。
            if (_onionPrevious is not null) g.DrawImage(_onionPrevious, dest, 0, 0, _grid.Width, _grid.Height, GraphicsUnit.Pixel);
            if (_onionNext is not null) g.DrawImage(_onionNext, dest, 0, 0, _grid.Width, _grid.Height, GraphicsUnit.Pixel);
            // 像素数据（透明像素透出参考图和棋盘格）
            if (_zoom == 1) g.DrawImage(_bitmap, dirty.X, dirty.Y, dirty, GraphicsUnit.Pixel);
            else g.DrawImage(_bitmap, dest, 0, 0, _grid.Width, _grid.Height, GraphicsUnit.Pixel);
        }

        // 3) 网格线、选区与悬停框切回整数像素对齐，保持 1px 线条锐利不偏移
        g.PixelOffsetMode = PixelOffsetMode.None;
        if (ShowGrid && _zoom >= 4)
        {
            using var pen = new Pen(Color.FromArgb(170, 170, 170));
            for (int x = Math.Max(1, dirty.Left / _zoom); x < _grid.Width && x * _zoom < dirty.Right; x++)
                g.DrawLine(pen, x * _zoom, 0, x * _zoom, dest.Height - 1);
            for (int y = Math.Max(1, dirty.Top / _zoom); y < _grid.Height && y * _zoom < dirty.Bottom; y++)
                g.DrawLine(pen, 0, y * _zoom, dest.Width - 1, y * _zoom);
        }

        if (_selection is { } selection && Tool == ToolKind.Selection)
        {
            using var selectionPen = new Pen(Color.DodgerBlue, 2) { DashStyle = DashStyle.Dash };
            g.DrawRectangle(selectionPen, selection.X * _zoom, selection.Y * _zoom,
                Math.Max(1, selection.Width * _zoom - 1), Math.Max(1, selection.Height * _zoom - 1));
        }

        // 4) 悬停高亮：当前笔刷实际覆盖范围
        if (_hover is { } h && Tool != ToolKind.Selection)
        {
            int size = EffectiveBrushSize();
            _paintedHoverSize = Math.Max(_paintedHoverSize, size);
            int x1 = Math.Min(h.X + size - 1, _grid.Width - 1);
            int y1 = Math.Min(h.Y + size - 1, _grid.Height - 1);
            var r = Rectangle.FromLTRB(h.X * _zoom, h.Y * _zoom, (x1 + 1) * _zoom - 1, (y1 + 1) * _zoom - 1);
            using var pen = new Pen(Color.Red);
            g.DrawRectangle(pen, r);
        }
    }

    private int _paintedHoverSize;

    private int EffectiveBrushSize() => Tool == ToolKind.Eyedropper ? 1 : BrushSize;

    // ---------- 鼠标交互 ----------

    protected override void OnMouseDown(MouseEventArgs e)
    {
        // 失去捕获后，下一次按下可能早于延迟回调。先提交被打断的笔迹，避免覆盖快照。
        if (_captureLossPending)
        {
            _captureLossPending = false;
            if (InteractionInProgress) FinishInterruptedInteraction();
        }
        base.OnMouseDown(e);
        if (!Focused) Focus();

        if ((e.Button == MouseButtons.Middle || (_panModifier && e.Button == MouseButtons.Left))
            && Parent is ScrollableControl parent)
        {
            _interactionGeneration++;
            _panning = true;
            _panButton = e.Button;
            _panStart = PointToScreen(e.Location);
            _panScrollStart = parent.AutoScrollPosition;
            Cursor = Cursors.Hand;
            Capture = true;
            return;
        }

        var cell = PointToCell(e.Location);
        if (e.Button == MouseButtons.Right)
        {
            Eyedrop(cell);                       // 右键始终为快速取色（不附加右键菜单）
            return;
        }
        if (e.Button != MouseButtons.Left) return;
        if (!Editable) return;
        _interactionGeneration++;

        if (Tool == ToolKind.Selection)
        {
            _shapeStart = cell;
            if (_selection is { } selected && selected.Contains(cell.X, cell.Y))
            {
                _movingSelection = true;
                _selectionOrigin = selected;
                _strokeBefore = _grid.Snapshot();
                _strokeChanged = false;
            }
            else
            {
                _selecting = true;
                UpdateSelection(new Rectangle(cell.X, cell.Y, 1, 1));
                Invalidate();
            }
            return;
        }

        _brushBefore = Tool is ToolKind.Pencil or ToolKind.Eraser ? new StrokeSnapshot(_brushScratch) : null;
        _strokeBefore = _brushBefore is null ? _grid.Snapshot() : null;
        _strokeChanged = false;
        _lastPaintCell = null;
        _drawing = true;
        _strokeTool = Tool;
        _strokeUsesPreview = IsShape;
        if (_strokeUsesPreview)
        {
            _shapeStart = cell;
            _lastPreviewCell = _pendingPreviewCell = null;
            _lastGradientPreviewAt = 0;
            PreviewShape(cell);
            return;
        }
        ApplyTool(cell, isStart: true);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_panning && Parent is ScrollableControl parent)
        {
            Point current = PointToScreen(e.Location);
            parent.AutoScrollPosition = new Point(
                Math.Max(0, -_panScrollStart.X - (current.X - _panStart.X)),
                Math.Max(0, -_panScrollStart.Y - (current.Y - _panStart.Y)));
            return;
        }
        var cell = PointToCell(e.Location);
        var hoverBounds = SetHover(cell);
        if (_selecting && e.Button == MouseButtons.Left)
        {
            UpdateSelection(Rectangle.FromLTRB(Math.Min(_shapeStart.X, cell.X), Math.Min(_shapeStart.Y, cell.Y),
                Math.Max(_shapeStart.X, cell.X) + 1, Math.Max(_shapeStart.Y, cell.Y) + 1));
            Invalidate();
            return;
        }
        if (_movingSelection && e.Button == MouseButtons.Left)
        {
            PreviewSelectionMove(cell);
            return;
        }
        if (_drawing && e.Button == MouseButtons.Left)
        {
            if (_strokeUsesPreview)
            {
                if (_strokeTool == ToolKind.Gradient && Environment.TickCount64 - _lastGradientPreviewAt < 40)
                    _pendingPreviewCell = cell;
                else PreviewShape(cell);
            }
            else ApplyTool(cell, isStart: false, hoverBounds);
        }
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (_panning && e.Button == _panButton)
        {
            _panning = false;
            _panButton = MouseButtons.None;
            Cursor = _panModifier ? Cursors.Hand : Cursors.Cross;
            Capture = false;
            return;
        }
        if (e.Button == MouseButtons.Left && _selecting)
        {
            _selecting = false;
            return;
        }
        if (e.Button == MouseButtons.Left && _movingSelection)
        {
            PreviewSelectionMove(PointToCell(e.Location));
            _movingSelection = false;
            if (_strokeChanged) NotifyPixelsChanged();
            EndStroke();
            return;
        }
        if (e.Button == MouseButtons.Left && _drawing)
        {
            if (_strokeUsesPreview)
            {
                PreviewShape(PointToCell(e.Location));
                if (_strokeChanged) NotifyPixelsChanged();
            }
            EndStroke();
        }
    }

    private void PreviewSelectionMove((int X, int Y) cell)
    {
        if (_strokeBefore is null) return;
        Rectangle source = _selectionOrigin;
        int left = Math.Clamp(source.X + cell.X - _shapeStart.X, 0, _grid.Width - source.Width);
        int top = Math.Clamp(source.Y + cell.Y - _shapeStart.Y, 0, _grid.Height - source.Height);
        _grid.Restore(_strokeBefore);
        if (left != source.X || top != source.Y)
        {
            for (int y = 0; y < source.Height; y++)
                for (int x = 0; x < source.Width; x++) _grid.Set(source.X + x, source.Y + y, Argb.Transparent);
            for (int y = 0; y < source.Height; y++)
                for (int x = 0; x < source.Width; x++)
                {
                    int color = _strokeBefore[(source.Y + y) * _grid.Width + source.X + x];
                    if (color != Argb.Transparent) _grid.Set(left + x, top + y, color);
                }
        }
        UpdateSelection(new Rectangle(left, top, source.Width, source.Height));
        _strokeChanged = !_grid.RawPixels.AsSpan().SequenceEqual(_strokeBefore);
        RefreshBitmapFull();
        Invalidate();
    }

    public void SelectAll()
    {
        UpdateSelection(new Rectangle(0, 0, _grid.Width, _grid.Height));
        Invalidate();
    }

    public void ClearSelection()
    {
        UpdateSelection(null);
        Invalidate();
    }

    public bool DeleteSelection()
    {
        if (!Editable || InteractionInProgress || _selection is not { } selection)
        {
            LastStrokeChanged = false;
            return false;
        }
        int[] before = _grid.Snapshot();
        for (int y = 0; y < selection.Height; y++)
            for (int x = 0; x < selection.Width; x++)
                _grid.Set(selection.X + x, selection.Y + y, Argb.Transparent);
        LastStrokeChanged = !_grid.RawPixels.AsSpan().SequenceEqual(before);
        if (LastStrokeChanged)
        {
            RefreshBitmapFull();
            NotifyPixelsChanged();
            NotifyCommitted(new StrokeSnapshot(before));
        }
        Invalidate();
        return LastStrokeChanged;
    }

    public void CopySelection(bool syncSystemClipboard = false)
    {
        if (InteractionInProgress || _selection is not { } selection) return;
        _copiedSize = selection.Size;
        _copiedPixels = new int[selection.Width * selection.Height];
        for (int y = 0; y < selection.Height; y++)
            for (int x = 0; x < selection.Width; x++)
                _copiedPixels[y * selection.Width + x] = _grid.Get(selection.X + x, selection.Y + y);
        if (syncSystemClipboard)
            TryWriteSystemClipboard(_copiedPixels, _copiedSize);
    }

    public bool CutSelection(bool syncSystemClipboard = false)
    {
        if (!Editable || InteractionInProgress || _selection is null)
        {
            LastStrokeChanged = false;
            return false;
        }
        CopySelection(syncSystemClipboard);
        return DeleteSelection();
    }

    internal Rectangle? SelectionBounds => _selection;
    internal bool HasCopiedSelection => _copiedPixels is not null;
    internal void SetSelection(Rectangle? selection)
    {
        if (selection is { } r && (r.X < 0 || r.Y < 0 || r.Width < 1 || r.Height < 1 || r.Width > _grid.Width || r.Height > _grid.Height || r.X > _grid.Width - r.Width || r.Y > _grid.Height - r.Height))
            throw new ArgumentException("选区必须完整位于画布内。");
        UpdateSelection(selection);
        Invalidate();
    }

    public bool PasteSelection(bool allowSystemClipboard = false)
    {
        if (!Editable || InteractionInProgress)
        {
            LastStrokeChanged = false;
            return false;
        }

        int[]? sourcePixels = _copiedPixels;
        Size sourceSize = _copiedSize;
        bool alphaQuantized = false;
        if (allowSystemClipboard)
        {
            bool internalCurrent = sourcePixels is not null && _clipboardSequence != 0 && GetClipboardSequenceNumber() == _clipboardSequence;
            if (!internalCurrent && TryReadSystemClipboard(CanvasResize.MaxSize, CanvasResize.MaxSize,
                out int[] externalPixels, out Size externalSize, out alphaQuantized))
            {
                _copiedPixels = sourcePixels = externalPixels;
                _copiedSize = sourceSize = externalSize;
                _clipboardSequence = GetClipboardSequenceNumber();
            }
        }

        if (sourcePixels is null)
        {
            LastStrokeChanged = false;
            return false;
        }

        int width = Math.Min(sourceSize.Width, _grid.Width), height = Math.Min(sourceSize.Height, _grid.Height);
        int left = Math.Clamp((_selection?.X ?? -1) + 1, 0, _grid.Width - width);
        int top = Math.Clamp((_selection?.Y ?? -1) + 1, 0, _grid.Height - height);
        int[] before = _grid.Snapshot();
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                int color = sourcePixels[y * sourceSize.Width + x];
                if (color != Argb.Transparent) _grid.Set(left + x, top + y, color);
            }
        UpdateSelection(new Rectangle(left, top, width, height));
        LastStrokeChanged = !_grid.RawPixels.AsSpan().SequenceEqual(before);
        if (LastStrokeChanged)
        {
            RefreshBitmapFull();
            NotifyPixelsChanged();
            NotifyCommitted(new StrokeSnapshot(before));
        }
        Invalidate();
        if (alphaQuantized) ImageAlphaQuantized?.Invoke();
        return true;
    }

    private void TryWriteSystemClipboard(int[] pixels, Size size)
    {
        try
        {
            using var payload = ClipboardImageCodec.CreatePayload(pixels, size);
            Clipboard.SetDataObject(payload.DataObject, copy: true);
            _clipboardSequence = GetClipboardSequenceNumber();
        }
        catch (Exception ex) when (ex is ExternalException or ThreadStateException or InvalidOperationException) { }
    }

    private static bool TryReadSystemClipboard(int maxWidth, int maxHeight, out int[] pixels, out Size size, out bool alphaQuantized)
    {
        pixels = Array.Empty<int>();
        size = Size.Empty;
        alphaQuantized = false;
        try
        {
            if (ClipboardImageCodec.TryReadDataObject(Clipboard.GetDataObject(), maxWidth, maxHeight, out pixels, out size, out alphaQuantized, disposeRetrievedImages: true))
                return true;
            if (Clipboard.ContainsImage())
            {
                using var image = Clipboard.GetImage();
                if (image is not null)
                {
                    (pixels, size) = ImageImport.PixelsFromImage(image, maxWidth, maxHeight, out alphaQuantized);
                    return true;
                }
            }
        }
        catch (Exception ex) when (ex is ExternalException or ThreadStateException or InvalidOperationException or ArgumentException or OutOfMemoryException) { }
        return false;
    }

    /// <summary>对当前选区执行翻转或 90°/180° 旋转，返回是否改变了像素。</summary>
    public bool TransformSelection(SelectionTransformKind kind)
    {
        if (!Editable || InteractionInProgress || _selection is not { } selection)
        {
            LastStrokeChanged = false;
            return false;
        }
        int[] before = _grid.Snapshot();
        var rect = new PixelRect(selection.X, selection.Y, selection.Width, selection.Height);
        var result = SelectionTransform.Apply(_grid, rect, kind);
        return CommitSelectionTransform(before, result);
    }

    /// <summary>按最近邻将当前选区缩放到目标尺寸，返回是否改变了像素。</summary>
    public bool ScaleSelection(int targetWidth, int targetHeight)
    {
        if (!Editable || InteractionInProgress || _selection is not { } selection)
        {
            LastStrokeChanged = false;
            return false;
        }
        int[] before = _grid.Snapshot();
        var rect = new PixelRect(selection.X, selection.Y, selection.Width, selection.Height);
        var result = SelectionTransform.Scale(_grid, rect, targetWidth, targetHeight);
        return CommitSelectionTransform(before, result);
    }

    private bool CommitSelectionTransform(int[] before, SelectionTransformResult result)
    {
        var nextBounds = new Rectangle(result.Bounds.X, result.Bounds.Y, result.Bounds.Width, result.Bounds.Height);
        UpdateSelection(nextBounds);
        LastStrokeChanged = result.PixelsChanged;
        if (LastStrokeChanged)
        {
            RefreshBitmapFull();
            NotifyPixelsChanged();
            NotifyCommitted(new StrokeSnapshot(before));
        }
        Invalidate();
        return LastStrokeChanged;
    }

    private bool UpdateSelection(Rectangle? next)
    {
        if (_selection == next) return false;
        _selection = next;
        SelectionChanged?.Invoke();
        return true;
    }

    private void PreviewShape((int X, int Y) end)
    {
        if (_strokeBefore is null) return;
        _pendingPreviewCell = null;
        _lastRawPreviewCell = end;
        bool constrained = _shapeConstrainModifier || (Control.ModifierKeys & Keys.Shift) != 0;
        if (constrained && _strokeTool is ToolKind.Line or ToolKind.Rectangle or ToolKind.Ellipse)
            end = PaintOps.ConstrainShapeEnd(_strokeTool, _shapeStart.X, _shapeStart.Y, end.X, end.Y, _grid.Width, _grid.Height);
        if (_lastPreviewCell == end && _lastPreviewConstrained == constrained) return;
        _lastPreviewCell = end;
        _lastPreviewConstrained = constrained;
        if (_strokeTool == ToolKind.Gradient) _lastGradientPreviewAt = Environment.TickCount64;
        // 全量合成的临时数组在增量刷新期间空闲，借用它保存上一次预览。
        bool incremental = ShapeFilled && _strokeTool is ToolKind.Rectangle or ToolKind.Ellipse;
        if (incremental) _grid.RawPixels.CopyTo(_compositePixels, 0);
        _grid.Restore(_strokeBefore);
        _strokeChanged = _strokeTool == ToolKind.Gradient
            ? PaintOps.GradientFill(_grid, _shapeStart.X, _shapeStart.Y, end.X, end.Y, CurrentColor, GradientEndColor, MirrorH, MirrorV)
            : PaintOps.DrawShape(_grid, _strokeTool, _shapeStart.X, _shapeStart.Y, end.X, end.Y, BrushSize, CurrentColor, MirrorH, MirrorV, ShapeFilled);
        if (incremental)
            RefreshBitmapRegion(new Rectangle(0, 0, _grid.Width, _grid.Height), _compositePixels);
        else
            RefreshBitmapFull();
        Invalidate();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        SetHover(null);
    }

    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        base.OnMouseCaptureChanged(e);
        if (Capture || !InteractionInProgress || !IsHandleCreated || IsDisposed) return;

        // 鼠标正常松开时也可能先触发捕获变化；延后到该消息处理完再判断。
        _captureLossPending = true;
        int generation = _interactionGeneration;
        try
        {
            BeginInvoke((Action)(() =>
            {
                if (IsDisposed || !IsHandleCreated || generation != _interactionGeneration || !_captureLossPending) return;
                if (Capture) return;
                _captureLossPending = false;
                if (InteractionInProgress) FinishInterruptedInteraction();
            }));
        }
        catch (InvalidOperationException) { /* 控件正在销毁 */ }
    }

    private void FinishInterruptedInteraction()
    {
        _panning = false;
        _panButton = MouseButtons.None;
        Cursor = _panModifier ? Cursors.Hand : Cursors.Cross;
        if (_selecting)
        {
            _selecting = false;
            Invalidate();
        }
        if (_movingSelection)
        {
            _movingSelection = false;
            if (_strokeChanged) NotifyPixelsChanged();
            EndStroke();
        }
        else if (_drawing)
        {
            if (_strokeUsesPreview && _pendingPreviewCell is { } pending) PreviewShape(pending);
            if (_strokeUsesPreview && _strokeChanged) NotifyPixelsChanged();
            EndStroke();
        }
    }

    private void EndStroke()
    {
        _drawing = false;
        _strokeUsesPreview = false;
        _lastPaintCell = null;
        _lastPreviewCell = _lastRawPreviewCell = _pendingPreviewCell = null;
        _lastPreviewConstrained = false;
        int[]? before = _strokeBefore;
        _strokeBefore = null;
        LastStrokeChanged = _strokeChanged;
        _strokeChanged = false;
        var brush = _brushBefore;
        _brushBefore = null;
        if (brush is not null)
        {
            NotifyCommitted(brush);
            brush.ReleaseBlocks();
        }
        else if (before is not null) NotifyCommitted(new StrokeSnapshot(before));
    }

    private void NotifyCommitted(StrokeSnapshot before)
    {
        // 仅旧事件的订阅者需要完整数组，主窗口直接消费笔迹增量。
        var observer = StrokeCommitted;
        var snapshot = observer is null ? null : before.Materialize(_grid.RawPixels);
        EditCommitted?.Invoke(before);
        observer?.Invoke(snapshot!);
    }

    /// <summary>鼠标坐标 → 格子索引（按规范 clamp 到有效范围）。</summary>
    private (int X, int Y) PointToCell(Point p)
    {
        int x = Math.Clamp(p.X / _zoom, 0, _grid.Width - 1);
        int y = Math.Clamp(p.Y / _zoom, 0, _grid.Height - 1);
        return (x, y);
    }

    private void ApplyTool((int X, int Y) cell, bool isStart, Rectangle hoverBounds = default)
    {
        switch (Tool)
        {
            case ToolKind.Pencil:
                PaintStroke(cell, CurrentColor, hoverBounds);
                break;
            case ToolKind.Eraser:
                PaintStroke(cell, Argb.Transparent, hoverBounds);
                break;
            case ToolKind.Eyedropper:
                if (isStart) Eyedrop(cell);       // 取色器：单击生效
                break;
            case ToolKind.Fill:
                if (isStart && PaintOps.FloodFill(_grid, cell.X, cell.Y, CurrentColor, MirrorH, MirrorV))
                    OnPixelsChanged();            // 油漆桶：单击生效
                break;
        }
    }

    /// <summary>画笔/橡皮一笔：对上一格到当前格之间做 Bresenham 插值，快速拖动也保持连续。</summary>
    private void PaintStroke((int X, int Y) to, int argb, Rectangle hoverBounds)
    {
        var from = _lastPaintCell ?? to;
        _lastPaintCell = to;
        bool changed = PaintOps.PaintSegment(_grid, from, to, BrushSize, argb, MirrorH, MirrorV, _brushBefore);
        if (changed)
        {
            int left = Math.Min(from.X, to.X), top = Math.Min(from.Y, to.Y);
            int right = Math.Min(_grid.Width, Math.Max(from.X, to.X) + BrushSize);
            int bottom = Math.Min(_grid.Height, Math.Max(from.Y, to.Y) + BrushSize);
            var region = Rectangle.FromLTRB(left, top, right, bottom);
            RefreshBitmapRegion(region, stamp: from == to && BrushSize >= 8 ? argb : null);
            if (MirrorH) RefreshBitmapRegion(new Rectangle(_grid.Width - region.Right, region.Y, region.Width, region.Height));
            if (MirrorV) RefreshBitmapRegion(new Rectangle(region.X, _grid.Height - region.Bottom, region.Width, region.Height));
            if (MirrorH && MirrorV) RefreshBitmapRegion(new Rectangle(_grid.Width - region.Right, _grid.Height - region.Bottom, region.Width, region.Height));
            _strokeChanged = true;
            // 悬停框的失效范围通常已包含整段笔迹，避免向窗口重复提交同一区域。
            if (!LocalBrushRepaint) Invalidate();
            else if (!hoverBounds.Contains(region)) InvalidateCells(region);
            NotifyPixelsChanged(MirrorH || MirrorV ? Rectangle.Empty : region);
        }
    }

    /// <summary>取色：仅当格子有颜色时生效；透明格不改变当前颜色。</summary>
    private void Eyedrop((int X, int Y) cell)
    {
        // 合成位图与画布上可见的图层一致，不包含参考图和网格。
        int c = _bitmap.GetPixel(cell.X, cell.Y).ToArgb();
        if (c == Argb.Transparent) return;         // 透明格不改变当前颜色
        CurrentColor = c;
        ColorPicked?.Invoke(c);
    }

    private void OnPixelsChanged()
    {
        RefreshBitmapFull();
        _strokeChanged = true;
        Invalidate();
        NotifyPixelsChanged();
    }

    // 笔迹和悬停框使用格子坐标，失效区在提交到窗口时才转换为设备像素。
    private void InvalidateCells(Rectangle cells, int pixelMargin = 0)
    {
        var bounds = new Rectangle(cells.X * _zoom, cells.Y * _zoom, cells.Width * _zoom, cells.Height * _zoom);
        bounds.Inflate(pixelMargin, pixelMargin);
        Invalidate(bounds);
    }

    private bool LocalBrushRepaint => _drawing && !MirrorH && !MirrorV
        && _strokeTool is ToolKind.Pencil or ToolKind.Eraser && BrushSize is >= 1 and <= PaintOps.MaxBrushSize;

    private Rectangle SetHover((int X, int Y)? cell)
    {
        if (_hover == cell) return Rectangle.Empty;
        var previous = _hover;
        int span = Math.Max(_paintedHoverSize, BrushSize);
        _paintedHoverSize = 0;
        _hover = cell;
        if (LocalBrushRepaint && cell is { } current)
        {
            // 拖动时合并新旧框并外扩，覆盖旧笔宽和边缘像素，防止红框残留。
            var old = previous ?? current;
            // 悬停框为单设备像素线，边缘余量无需随画布放大。
            const int margin = 2;
            // 首次移动时旧悬停框可能在上一笔末端，单独清除，避免跨越整个视口。
            if (_lastPaintCell is { } start && start != old)
            {
                InvalidateCells(new Rectangle(old.X, old.Y, span, span), margin);
                old = start;
            }
            var bounds = Rectangle.FromLTRB(Math.Min(old.X, current.X), Math.Min(old.Y, current.Y),
                Math.Max(old.X, current.X) + span,
                Math.Max(old.Y, current.Y) + span);
            InvalidateCells(bounds, margin);
            return bounds;
        }
        // 悬停框用整块重绘：局部矩形失效无法可靠清除旧框线（实测移动悬停后旧框的
        // 部分边缘仍残留，累积成鼠标划过后的红色拖尾），整块重绘保证画布状态干净。
        Invalidate();
        return Rectangle.Empty;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _paintBuffers?.Dispose();
            _displayTile?.Dispose();
            _bitmap?.Dispose();
            _checkerBrush?.Dispose();
            _checkerBmp?.Dispose();
            _referenceImage?.Dispose();
            _onionPrevious?.Dispose();
            _onionNext?.Dispose();
        }
        base.Dispose(disposing);
    }
}
