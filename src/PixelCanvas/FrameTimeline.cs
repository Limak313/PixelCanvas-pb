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
    private readonly Dictionary<AnimationFrame, Bitmap> _thumbnails = new();
    private AnimationFrame[] _frameOrder = [];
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
        // The same mutable list is reused for inserts, deletes and moves.
        bool orderChanged = !_frameOrder.SequenceEqual(frames);
        int previous = SelectedFrame;
        Frames = frames;
        SelectedFrame = selected;
        if (orderChanged)
        {
            var retained = frames.ToHashSet();
            foreach (var frame in _thumbnails.Keys.Where(frame => !retained.Contains(frame)).ToArray())
                if (_thumbnails.Remove(frame, out var image)) image.Dispose();
            _frameOrder = frames.ToArray();
            Width = Math.Max(1, frames.Count * CellWidth);
            Invalidate();
        }
        else if (previous != selected)
        {
            InvalidateCell(previous);
            InvalidateCell(selected);
        }
    }

    internal void InvalidateSelected()
    {
        if ((uint)SelectedFrame < (uint)Frames.Count && _thumbnails.Remove(Frames[SelectedFrame], out var image)) image.Dispose();
        InvalidateCell(SelectedFrame);
    }

    private void InvalidateCell(int index)
    {
        if ((uint)index < (uint)Frames.Count) Invalidate(new Rectangle(index * CellWidth, 0, CellWidth, Height));
    }

    internal void ClearThumbnails()
    {
        foreach (var image in _thumbnails.Values) image.Dispose();
        _thumbnails.Clear();
        Invalidate();
    }

    internal Bitmap GetThumbnail(AnimationFrame frame)
    {
        if (_thumbnails.TryGetValue(frame, out var image)) return image;

        var grid = frame.Layers[0].Grid;
        int maxSide = Math.Max(grid.Width, grid.Height);
        int width = Math.Max(1, 48 * grid.Width / maxSide);
        int height = Math.Max(1, 48 * grid.Height / maxSide);
        int[] pixels = new int[width * height];
        var visible = frame.Layers.Where(layer => layer.Visible).ToArray();
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                int source = (y * grid.Height / height) * grid.Width + x * grid.Width / width;
                int color = ((x / 5 + y / 5) % 2 == 0 ? Color.White : Color.LightGray).ToArgb();
                foreach (var layer in visible)
                    if (layer.Grid.RawPixels[source] != Argb.Transparent) color = Argb.Over(layer.Grid.RawPixels[source], color);
                pixels[y * width + x] = color;
            }
        image = ImageImport.BitmapFromPixels(pixels, new Size(width, height));
        _thumbnails.Add(frame, image);
        return image;
    }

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
            InvalidateCell(_hovered);
            _hovered = index;
            InvalidateCell(_hovered);
        }
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        InvalidateCell(_hovered);
        _hovered = -1;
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

            var image = GetThumbnail(frame);
            g.InterpolationMode = InterpolationMode.NearestNeighbor;
            g.DrawImageUnscaled(image, slot.X + (slot.Width - image.Width) / 2, slot.Y + (slot.Height - image.Height) / 2);

            using (var slotBorder = new Pen(selected ? PixelTheme.AccentBright : PixelTheme.CardBorderDark))
                g.DrawRectangle(slotBorder, slot.X, slot.Y, slot.Width - 1, slot.Height - 1);

            var labelRect = new Rectangle(cell.X + 2, slot.Bottom + 2, cell.Width - 4, Math.Max(18, cell.Bottom - slot.Bottom - 3));
            string label = UiText.FrameThumbnailLabel(i + 1);
            if (frame.Tag is { } tag) label += $" · {tag}";
            TextRenderer.DrawText(g, label, Font, labelRect,
                selected ? Color.White : PixelTheme.TextSecondary,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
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

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            foreach (var image in _thumbnails.Values) image.Dispose();
            _thumbnails.Clear();
        }
        base.Dispose(disposing);
    }
}
