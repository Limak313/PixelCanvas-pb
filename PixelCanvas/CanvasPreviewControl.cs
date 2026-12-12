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
    private Func<Bitmap?>? _liveSourceProvider;
    private Bitmap? _cachedFrameBitmap;
    private Bitmap? _checkerBmp;
    private TextureBrush? _checkerBrush;
    private bool _useCachedFrame;

    internal CanvasPreviewControl()
    {
        DoubleBuffered = true;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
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

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(PixelTheme.InputBg);

        Bitmap? source = CurrentBitmap;
        if (source is not null)
        {
            var (dest, _) = ComputeDrawRect(source.Size, ClientRectangle, FitMode);
            if (!dest.IsEmpty)
            {
                g.FillRectangle(GetCheckerBrush(), dest);
                g.InterpolationMode = InterpolationMode.NearestNeighbor;
                g.PixelOffsetMode = PixelOffsetMode.Half;
                g.DrawImage(source, dest, new Rectangle(0, 0, source.Width, source.Height), GraphicsUnit.Pixel);
                g.PixelOffsetMode = PixelOffsetMode.None;
                using var imgBorder = new Pen(PixelTheme.ControlBorder);
                g.DrawRectangle(imgBorder, dest.X - 1, dest.Y - 1, dest.Width + 1, dest.Height + 1);
            }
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
            _cachedFrameBitmap?.Dispose();
            _checkerBrush?.Dispose();
            _checkerBmp?.Dispose();
        }
        base.Dispose(disposing);
    }
}
