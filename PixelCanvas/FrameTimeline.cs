using System.Drawing.Drawing2D;

namespace PixelCanvas;

/// <summary>横向像素帧缩略图时间轴；仅绘制滚动区域中可见的帧。</summary>
internal sealed class FrameTimeline : Control
{
    internal const int CellWidth = 84;
    internal readonly record struct FrameDrop(int Pressed, int Target, bool Move);
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal IReadOnlyList<AnimationFrame> Frames { get; set; } = Array.Empty<AnimationFrame>();
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal int SelectedFrame { get; set; }
    internal event Action<int>? FrameSelected;
    internal event Action<int, int>? FrameMoved;
    private int _pressed = -1;
    private int _hovered = -1;
    private Point _down;

    internal FrameTimeline()
    {
        DoubleBuffered = true; Height = 92; AccessibleName = UiText.FrameTimelineControlAccessible;
        SetStyle(ControlStyles.Selectable, true); TabStop = true;
        Cursor = Cursors.Hand;
    }

    internal void ApplyLocalization()
    {
        AccessibleName = UiText.FrameTimelineControlAccessible;
        Invalidate();
    }

    internal void UpdateFrames(IReadOnlyList<AnimationFrame> frames, int selected)
    {
        Frames = frames; SelectedFrame = selected; Width = Math.Max(1, frames.Count * CellWidth); Invalidate();
    }

    internal void InvalidateSelected() => Invalidate(new Rectangle(SelectedFrame * CellWidth, 0, CellWidth, Height));

    protected override bool IsInputKey(Keys keyData) => (keyData & Keys.KeyCode) is Keys.Left or Keys.Right || base.IsInputKey(keyData);
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        int delta = e.KeyCode == Keys.Left ? -1 : e.KeyCode == Keys.Right ? 1 : 0;
        int target = SelectedFrame + delta;
        if (delta == 0 || target < 0 || target >= Frames.Count) return;
        if (e.Control) FrameMoved?.Invoke(SelectedFrame, target); else FrameSelected?.Invoke(target);
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        int index = e.X >= 0 ? e.X / CellWidth : -1;
        if (index >= Frames.Count) index = -1;
        if (index != _hovered)
        {
            _hovered = index;
            Invalidate();
        }
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (_hovered != -1) { _hovered = -1; Invalidate(); }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.None;
        g.PixelOffsetMode = PixelOffsetMode.None;
        g.Clear(PixelTheme.ChromeBg);

        int first = Math.Max(0, e.ClipRectangle.Left / CellWidth);
        int last = Math.Min(Frames.Count - 1, e.ClipRectangle.Right / CellWidth);
        for (int i = first; i <= last; i++)
        {
            var frame = Frames[i];
            var grid = frame.Layers[0].Grid;
            bool selected = i == SelectedFrame;
            bool hovered = i == _hovered && !selected;

            var cell = new Rectangle(i * CellWidth + 4, 4, CellWidth - 8, Height - 8);
            Color cardBg = selected ? PixelTheme.AccentBg : hovered ? PixelTheme.ControlHover : PixelTheme.CardBg;
            Color border = selected ? PixelTheme.Accent : hovered ? PixelTheme.ControlHighlight : PixelTheme.ControlBorder;

            using (var background = new SolidBrush(cardBg))
                g.FillRectangle(background, cell.X + 1, cell.Y + 1, cell.Width - 2, cell.Height - 2);
            PixelTheme.DrawPixelFrame(g, cell, border, selected ? PixelTheme.AccentBright : null);

            // 选中帧顶部 2px 霓虹青指示条
            if (selected)
            {
                using var bar = new SolidBrush(PixelTheme.AccentBright);
                g.FillRectangle(bar, cell.X + 2, cell.Y + 1, cell.Width - 4, 2);
            }

            // 缩略图嵌槽（52×52）
            const int thumbBox = 52;
            var slot = new Rectangle(cell.X + (cell.Width - thumbBox) / 2, cell.Y + 6, thumbBox, thumbBox);
            using (var slotBg = new SolidBrush(PixelTheme.CanvasWell))
                g.FillRectangle(slotBg, slot);

            int w = Math.Max(1, 48 * grid.Width / Math.Max(grid.Width, grid.Height));
            int h = Math.Max(1, 48 * grid.Height / Math.Max(grid.Width, grid.Height));
            using var image = new Bitmap(w, h);
            for (int y = 0; y < h; y++) for (int x = 0; x < w; x++)
            {
                int source = (y * grid.Height / h) * grid.Width + x * grid.Width / w;
                int color = ((x / 5 + y / 5) % 2 == 0 ? Color.White : Color.LightGray).ToArgb();
                foreach (var layer in frame.Layers) if (layer.Visible && layer.Grid.RawPixels[source] != Argb.Transparent) color = layer.Grid.RawPixels[source];
                image.SetPixel(x, y, Color.FromArgb(color));
            }
            g.InterpolationMode = InterpolationMode.NearestNeighbor;
            g.DrawImageUnscaled(image, slot.X + (slot.Width - w) / 2, slot.Y + (slot.Height - h) / 2);

            using (var slotBorder = new Pen(selected ? PixelTheme.AccentBright : PixelTheme.CardBorderDark))
                g.DrawRectangle(slotBorder, slot.X, slot.Y, slot.Width - 1, slot.Height - 1);

            var labelRect = new Rectangle(cell.X + 2, slot.Bottom + 2, cell.Width - 4, Math.Max(18, cell.Bottom - slot.Bottom - 3));
            TextRenderer.DrawText(g, UiText.FrameThumbnailLabel(i + 1), Font, labelRect,
                selected ? Color.White : PixelTheme.TextSecondary,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        }
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left) return;
        _pressed = e.X / CellWidth; _down = e.Location;
        if (_pressed >= Frames.Count) _pressed = -1;
    }

    /// <summary>
    /// 根据按下/松开坐标决定“移动帧”还是“选中帧”。抽成纯函数，避免测试依赖真实鼠标捕获与屏幕拖拽阈值。
    /// </summary>
    internal static FrameDrop ResolveDrop(int pressed, int downX, int upX, int frameCount, int dragThreshold)
    {
        if (pressed < 0 || pressed >= frameCount) return new(-1, -1, false);
        int target = Math.Clamp(upX / CellWidth, 0, frameCount - 1);
        bool move = Math.Abs(upX - downX) >= Math.Max(1, dragThreshold) / 2 && target != pressed;
        return new(pressed, target, move);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        var drop = ResolveDrop(_pressed, _down.X, e.X, Frames.Count, SystemInformation.DragSize.Width);
        _pressed = -1;
        if (e.Button != MouseButtons.Left || drop.Pressed < 0) return;
        if (drop.Move) FrameMoved?.Invoke(drop.Pressed, drop.Target);
        else FrameSelected?.Invoke(drop.Pressed);
    }

    protected override void OnMouseCaptureChanged(EventArgs e) { base.OnMouseCaptureChanged(e); if (!Capture) _pressed = -1; }
}
