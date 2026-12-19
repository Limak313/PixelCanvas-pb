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
        SetStyle(ControlStyles.Selectable | ControlStyles.Opaque, true); TabStop = true;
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

    private int _pendingCell = -1;
    private bool _thumbnailOnly;

    private static Size ThumbnailSize(int width, int height)
    {
        int longest = Math.Max(width, height);
        return new Size(Math.Max(1, 48 * width / longest), Math.Max(1, 48 * height / longest));
    }

    // 与 GetThumbnail 的向下取整采样对应，左右边界都用向上取整反求。
    private static Rectangle SampleBounds(int width, int height, Size size, Rectangle region)
    {
        static int Start(int value, int length, int count) => (value * count + length - 1) / length;
        region.Intersect(new Rectangle(0, 0, width, height));
        int left = Start(region.Left, width, size.Width), top = Start(region.Top, height, size.Height);
        int right = Start(region.Right, width, size.Width), bottom = Start(region.Bottom, height, size.Height);
        return left >= right || top >= bottom ? Rectangle.Empty : Rectangle.FromLTRB(left, top, right, bottom);
    }

    internal static bool SamplesRegion(int width, int height, Rectangle region) =>
        !SampleBounds(width, height, ThumbnailSize(width, height), region).IsEmpty;

    private static Rectangle ThumbnailBounds(int index, Size size) =>
        new(index * CellWidth + (CellWidth - size.Width) / 2, 10 + (52 - size.Height) / 2, size.Width, size.Height);

    internal void InvalidateSelected(Rectangle region = default)
    {
        int index = SelectedFrame;
        if ((uint)index >= (uint)Frames.Count) return;
        if (!region.IsEmpty)
        {
            var frame = Frames[index];
            var grid = frame.Layers[0].Grid;
            var size = ThumbnailSize(grid.Width, grid.Height);
            var samples = SampleBounds(grid.Width, grid.Height, size, region);
            if (samples.IsEmpty) return;
            // 少量采样点直接更新已有位图。大面积修改仍合并到下次绘制统一重建。
            if (samples.Width * samples.Height <= 4 && _thumbnails.TryGetValue(frame, out var cached) &&
                cached.Size == size)
            {
                for (int y = samples.Top; y < samples.Bottom; y++)
                for (int x = samples.Left; x < samples.Right; x++)
                {
                    int source = y * grid.Height / size.Height * grid.Width + x * grid.Width / size.Width;
                    int color = CheckerColor(x, y);
                    foreach (var layer in frame.Layers)
                        if (layer.Visible) color = Argb.Over(layer.Grid.RawPixels[source], color);
                    cached.SetPixel(x, y, Color.FromArgb(color));
                }
                // 同一帧只请求一次缩略图重绘，仍允许后续修改扩大到整张卡片。
                if (_pendingCell == index) return;
                if (IsHandleCreated && Visible)
                {
                    _pendingCell = index;
                    _thumbnailOnly = true;
                }
                Invalidate(ThumbnailBounds(index, size));
                return;
            }
        }
        // 完整刷新时淘汰缩略图，包括重绘前被其他调用方重新生成的缓存。
        if (_thumbnails.Remove(Frames[index], out var image)) image.Dispose();
        if (_pendingCell == index && !_thumbnailOnly) return;
        if (IsHandleCreated && Visible)
        {
            _pendingCell = index;
            _thumbnailOnly = false;
        }
        InvalidateCell(index);
    }

    protected override void OnHandleDestroyed(EventArgs e)
    {
        _pendingCell = -1;
        base.OnHandleDestroyed(e);
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
        _pendingCell = -1;
        base.OnVisibleChanged(e);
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

    private static readonly int Light = Color.White.ToArgb(), Dark = Color.LightGray.ToArgb();

    private static int CheckerColor(int x, int y) =>
        (x / 5 + y / 5) % 2 == 0 ? Light : Dark;

    internal Bitmap GetThumbnail(AnimationFrame frame)
    {
        if (_thumbnails.TryGetValue(frame, out var image)) return image;

        var grid = frame.Layers[0].Grid;
        var size = ThumbnailSize(grid.Width, grid.Height);
        int width = size.Width, height = size.Height;
        int[] pixels = new int[width * height];
        Span<int> columns = stackalloc int[width]; // 缩略图最长边为 48
        for (int x = 0; x < width; x++) columns[x] = x * grid.Width / width;
        var visible = frame.Layers.Where(layer => layer.Visible).ToArray();
        for (int y = 0; y < height; y++)
        {
            int row = y * grid.Height / height * grid.Width;
            for (int x = 0; x < width; x++)
            {
                int source = row + columns[x];
                int color = CheckerColor(x, y);
                foreach (var layer in visible)
                    if (layer.Grid.RawPixels[source] != Argb.Transparent) color = Argb.Over(layer.Grid.RawPixels[source], color);
                pixels[y * width + x] = color;
            }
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
        // 绘制回调内也可能发生编辑，先允许下一次失效通知。
        _pendingCell = -1;
        base.OnPaint(e);
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.None;
        g.PixelOffsetMode = PixelOffsetMode.None;
        // 缩略图已合成不透明棋盘底色，完全覆盖该裁剪区时无需重画卡片及文字。
        int current = SelectedFrame;
        if (e.ClipRectangle.Width <= 48 && e.ClipRectangle.Height <= 48 &&
            (uint)current < (uint)Frames.Count && _thumbnails.TryGetValue(Frames[current], out var thumbnail))
        {
            var bounds = ThumbnailBounds(current, thumbnail.Size);
            if (bounds.Contains(e.ClipRectangle))
            {
                g.InterpolationMode = InterpolationMode.NearestNeighbor;
                g.DrawImageUnscaled(thumbnail, bounds.Location);
                return;
            }
        }
        g.Clear(PixelTheme.ChromeBg);

        int first = Math.Max(0, e.ClipRectangle.Left / CellWidth);
        int last = Math.Min(Frames.Count - 1, (e.ClipRectangle.Right - 1) / CellWidth);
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
            g.DrawImageUnscaled(image, ThumbnailBounds(i, image.Size).Location);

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
