using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using System.Runtime.InteropServices;

namespace PixelCanvas;

// PAINTSTRUCT。BeginPaint 返回的 DC 已包含系统裁剪区，必须与 EndPaint 成对使用。
[StructLayout(LayoutKind.Sequential)]
internal struct WindowPaint
{
    private nint _dc;
    private int _erase, _left, _top, _right, _bottom, _restore, _update;
    private long _reserved0, _reserved1, _reserved2, _reserved3;

    internal readonly Rectangle Bounds => Rectangle.FromLTRB(_left, _top, _right, _bottom);

    [DllImport("user32.dll")]
    internal static extern nint BeginPaint(nint window, out WindowPaint info);

    [DllImport("user32.dll")]
    internal static extern bool EndPaint(nint window, in WindowPaint info);
}

internal abstract class PixelFlatButton : Button
{
    protected override void WndProc(ref Message m)
    {
        const int WmNcPaint = 0x0085;
        // 窗口恢复会给每个按钮发送非客户区绘制消息。无非客户区时，边框和焦点框均由客户区绘制。
        if (m.Msg == WmNcPaint && FlatStyle == FlatStyle.Flat && ClientSize == Size)
        {
            m.Result = 0;
            return;
        }
        base.WndProc(ref m);
    }
}

// 调色板会同时重绘几十个纯色色块。交互状态仍由 WinForms 绘制。
internal sealed class PaletteSwatch : PixelFlatButton
{
    private bool _hovered;

    protected override void OnMouseEnter(EventArgs e)
    {
        _hovered = true;
        base.OnMouseEnter(e);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        _hovered = false;
        base.OnMouseLeave(e);
    }

    private bool CanPaintSolid(int border, Color edge) =>
        !_hovered && Enabled && !Focused && !Capture && !IsDefault && !SystemInformation.HighContrast &&
        FlatStyle == FlatStyle.Flat && Text.Length == 0 && Image is null && BackgroundImage is null &&
        edge.A == 255 && BackColor.A == 255 && border > 0 && border * 2 < Math.Min(Width, Height);

    protected override void WndProc(ref Message m)
    {
        const int WmPaint = 0x000F;
        if (m.Msg == WmPaint && m.WParam == 0 && ClientSize == Size &&
            Width <= 128 && Height <= 128 && CanPaintSolid(FlatAppearance.BorderSize, FlatAppearance.BorderColor) &&
            TryPaintSwatch(m.HWnd))
        {
            m.Result = 0;
            return;
        }
        base.WndProc(ref m);
    }

    private bool TryPaintSwatch(nint window)
    {
        var dc = WindowPaint.BeginPaint(window, out var info);
        if (dc == 0) return false;
        try
        {
            var area = info.Bounds;
            if (area.Width <= 0 || area.Height <= 0) return true;

            // 恢复时几十个小色块共用池中的临时像素行，单次提交边框和填充，不缓存选中色。
            int w = Width, h = Height, border = FlatAppearance.BorderSize;
            var tile = System.Buffers.ArrayPool<int>.Shared.Rent(w * h);
            try
            {
                var pixels = tile.AsSpan(0, w * h);
                pixels.Fill(FlatAppearance.BorderColor.ToArgb());
                int color = BackColor.ToArgb();
                for (int y = border; y < h - border; y++)
                    pixels.Slice(y * w + border, w - 2 * border).Fill(color);
                if (CanvasScanlines.Submit(dc, ClientRectangle, tile)) return true;
            }
            finally { System.Buffers.ArrayPool<int>.Shared.Return(tile); }

            using var graphics = Graphics.FromHdc(dc);
            using var args = new PaintEventArgs(graphics, area);
            OnPaint(args);
            return true;
        }
        finally { WindowPaint.EndPaint(window, in info); }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        int border = FlatAppearance.BorderSize;
        Color edge = FlatAppearance.BorderColor;
        if (!CanPaintSolid(border, edge))
        {
            base.OnPaint(e);
            return;
        }

        using var frame = new SolidBrush(edge);
        using var fill = new SolidBrush(BackColor);
        e.Graphics.FillRectangle(frame, ClientRectangle);
        e.Graphics.FillRectangle(fill, Rectangle.Inflate(ClientRectangle, -border, -border));
    }
}

internal enum PixelButtonTone
{
    Default = 0,
    Primary = 1,
    Success = 2,
    Danger = 3,
    Subtle = 4,
}

/// <summary>像素键帽风自绘按钮：1px 像素切角、顶部微高光、按下微沉与激活指示条。</summary>
internal sealed class PixelButton : PixelFlatButton
{
    private bool _hovered;
    private bool _pressed;
    private bool _active;
    private PixelButtonTone _tone = PixelButtonTone.Default;

    // 仅复用小型纯文字按钮最后一次完整屏幕绘制。屏幕字体栅格化可能与离屏绘制不同。
    private readonly record struct FaceKey(Size Size, int Dpi, string Text, Font Font, Color Background,
        PixelButtonTone Tone, bool Active);
    private FaceKey _faceKey;
    private int[]? _face;
    private bool _captureFace;

    protected override void OnHandleDestroyed(EventArgs e)
    {
        _face = null;
        _faceKey = default;
        base.OnHandleDestroyed(e);
    }

    protected override void OnSystemColorsChanged(EventArgs e)
    {
        _face = null;
        base.OnSystemColorsChanged(e);
    }

    [DllImport("gdi32.dll")]
    private static extern bool BitBlt(nint target, int x, int y, int w, int h, nint source, int sx, int sy, uint op);

    private FaceKey CurrentFace =>
        new(ClientSize, DeviceDpi, Text, Font, Parent?.BackColor ?? PixelTheme.SidebarBg, _tone, _active);

    protected override void WndProc(ref Message m)
    {
        const int WmPaint = 0x000F, WmSettingChange = 0x001A, WmThemeChanged = 0x031A;
        if (m.Msg is WmSettingChange or WmThemeChanged) _face = null;
        if (m.Msg == WmPaint && m.WParam == 0 && !_hovered && !_pressed && Enabled &&
            !Focused && !Capture && Image is null && BackgroundImage is null &&
            Width is >= 4 and <= 256 && Height is >= 4 and <= 64 && ClientSize == Size &&
            !SystemInformation.HighContrast)
        {
            if (_face is not null && _faceKey == CurrentFace && TryPaintFace(m.HWnd, _face))
            {
                m.Result = 0;
                return;
            }
            _captureFace = true;
            try { base.WndProc(ref m); }
            finally { _captureFace = false; }
            return;
        }
        base.WndProc(ref m);
    }

    private void CaptureFace(Graphics graphics)
    {
        const uint SrcCopy = 0x00CC0020;
        using var image = new Bitmap(Width, Height, System.Drawing.Imaging.PixelFormat.Format32bppRgb);
        using (var g = Graphics.FromImage(image))
        {
            var src = graphics.GetHdc();
            try
            {
                var dst = g.GetHdc();
                try { if (!BitBlt(dst, 0, 0, Width, Height, src, 0, 0, SrcCopy)) return; }
                finally { g.ReleaseHdc(dst); }
            }
            finally { graphics.ReleaseHdc(src); }
        }
        var data = image.LockBits(ClientRectangle, System.Drawing.Imaging.ImageLockMode.ReadOnly, image.PixelFormat);
        try
        {
            var pixels = new int[Width * Height];
            Marshal.Copy(data.Scan0, pixels, 0, pixels.Length);
            _face = pixels;
            _faceKey = CurrentFace;
        }
        finally { image.UnlockBits(data); }
    }

    private bool TryPaintFace(nint window, int[] pixels)
    {
        var dc = WindowPaint.BeginPaint(window, out var info);
        if (dc == 0) return false;
        try
        {
            if (info.Bounds.IsEmpty || CanvasScanlines.Submit(dc, ClientRectangle, pixels)) return true;
            using var graphics = Graphics.FromHdc(dc);
            using var args = new PaintEventArgs(graphics, info.Bounds);
            OnPaint(args);
            return true;
        }
        finally { WindowPaint.EndPaint(window, in info); }
    }


    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal bool Active
    {
        get => _active;
        set { if (_active == value) return; _active = value; Invalidate(); }
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal PixelButtonTone Tone
    {
        get => _tone;
        set { if (_tone == value) return; _tone = value; Invalidate(); }
    }

    internal PixelButton()
    {
        FlatStyle = FlatStyle.Flat;
        UseVisualStyleBackColor = false;
        SetStyle(ControlStyles.Opaque, true); // OnPaint 已完整清底，包括切角。
        DoubleBuffered = true;
        Cursor = Cursors.Hand;
        ForeColor = PixelTheme.TextPrimary;
        BackColor = PixelTheme.ControlBg;
        FlatAppearance.BorderSize = 0;
    }

    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hovered = true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hovered = false; _pressed = false; Invalidate(); }
    protected override void OnMouseDown(MouseEventArgs mevent) { base.OnMouseDown(mevent); if (mevent.Button == MouseButtons.Left) { _pressed = true; Invalidate(); } }
    protected override void OnMouseUp(MouseEventArgs mevent) { base.OnMouseUp(mevent); _pressed = false; Invalidate(); }
    protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Invalidate(); }

    protected override void OnPaint(PaintEventArgs pevent)
    {
        var g = pevent.Graphics;
        g.SmoothingMode = SmoothingMode.None;
        g.PixelOffsetMode = PixelOffsetMode.None;

        Color parentBg = Parent?.BackColor ?? PixelTheme.SidebarBg;
        g.Clear(parentBg);

        var rect = new Rectangle(0, 0, Width, Height);
        if (rect.Width < 2 || rect.Height < 2) return;

        (Color bg, Color border, Color? hi, Color? sh, Color textColor) = ResolveColors();

        // 填充内部（保留 1px 切角透出父底色）
        using (var fill = new SolidBrush(bg))
        {
            g.FillRectangle(fill, rect.X + 1, rect.Y + 1, rect.Width - 2, rect.Height - 2);
        }

        PixelTheme.DrawPixelFrame(g, rect, border, hi, sh);

        // 激活工具/状态：左侧 3px 像素青蓝指示条
        if (_active && Enabled && rect.Height >= 10)
        {
            using var bar = new SolidBrush(PixelTheme.AccentBright);
            g.FillRectangle(bar, 2, 4, 3, rect.Height - 8);
        }

        if (Focused && ShowFocusCues && rect.Width >= 8 && rect.Height >= 8)
        {
            using var focusPen = new Pen(PixelTheme.Accent) { DashStyle = DashStyle.Dot };
            g.DrawRectangle(focusPen, 3, 3, rect.Width - 7, rect.Height - 7);
        }

        int pressShift = _pressed && Enabled ? 1 : 0;
        if (Image is not null)
        {
            int iconX = (_active ? 8 : 6);
            int iconY = (Height - Image.Height) / 2 + pressShift;
            g.InterpolationMode = InterpolationMode.NearestNeighbor;
            g.DrawImageUnscaled(Image, iconX, iconY);

            var textRect = new Rectangle(iconX + Image.Width + 2, pressShift, Math.Max(1, Width - iconX - Image.Width - 6), Height - pressShift);
            TextRenderer.DrawText(g, Text, Font, textRect, textColor,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }
        else
        {
            int pad = Text.Length <= 1 ? 0 : 4;
            var textRect = new Rectangle(pad, pressShift, Math.Max(1, Width - pad * 2), Height - pressShift);
            var flags = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix;
            if (Text.Length > 1) flags |= TextFormatFlags.EndEllipsis;
            TextRenderer.DrawText(g, Text, Font, textRect, textColor, flags);
        }
        if (_captureFace && pevent.ClipRectangle == ClientRectangle)
        {
            // 此时 WinForms 双缓冲已绘制完成。读取失败时仍正常提交本次绘制。
            try { CaptureFace(g); }
            catch (ExternalException) { _face = null; }
        }
    }

    private (Color Bg, Color Border, Color? Highlight, Color? Shadow, Color Text) ResolveColors()
    {
        if (!Enabled)
            return (PixelTheme.ControlDisabledBg, PixelTheme.ChromeDivider, null, null, PixelTheme.TextDisabled);

        if (_active)
        {
            Color bg = _pressed ? PixelTheme.AccentBgPressed : _hovered ? PixelTheme.AccentBgHover : PixelTheme.AccentBg;
            return (bg, PixelTheme.Accent, PixelTheme.AccentBright, PixelTheme.CardBorderDark, Color.White);
        }

        return _tone switch
        {
            PixelButtonTone.Primary => (
                _pressed ? PixelTheme.AccentBgPressed : _hovered ? PixelTheme.AccentBgHover : PixelTheme.AccentBg,
                _hovered ? PixelTheme.AccentBright : PixelTheme.Accent,
                _pressed ? null : PixelTheme.AccentBright,
                PixelTheme.CardBorderDark,
                Color.White),
            PixelButtonTone.Success => (
                _pressed ? PixelTheme.ControlPressed : _hovered ? PixelTheme.MintBgHover : PixelTheme.MintBg,
                PixelTheme.MintAccent,
                _pressed ? null : PixelTheme.MintAccent,
                PixelTheme.CardBorderDark,
                Color.White),
            PixelButtonTone.Danger => (
                _pressed ? PixelTheme.ControlPressed : _hovered ? PixelTheme.CoralBgHover : PixelTheme.CoralBg,
                PixelTheme.CoralAccent,
                _pressed ? null : PixelTheme.CoralAccent,
                PixelTheme.CardBorderDark,
                Color.White),
            PixelButtonTone.Subtle => (
                _pressed ? PixelTheme.ControlPressed : _hovered ? PixelTheme.ControlBg : PixelTheme.ChromeBg,
                _hovered ? PixelTheme.ControlBorder : PixelTheme.ChromeDivider,
                null,
                null,
                PixelTheme.TextSecondary),
            _ => (
                _pressed ? PixelTheme.ControlPressed : _hovered ? PixelTheme.ControlHover : PixelTheme.ControlBg,
                _hovered ? PixelTheme.Accent : PixelTheme.ControlBorder,
                _pressed ? null : PixelTheme.ControlHighlight,
                PixelTheme.CardBorderDark,
                PixelTheme.TextPrimary),
        };
    }
}

/// <summary>像素工坊分组卡片：替代原始 WinForms 细白框，配 4×4 彩色像素徽标与 1px 立体像素边框。</summary>
internal sealed class PixelGroupBox : GroupBox
{
    private Color _accentColor = PixelTheme.Accent;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal Color AccentColor
    {
        get => _accentColor;
        set { _accentColor = value; Invalidate(); }
    }

    internal PixelGroupBox()
    {
        SetStyle(ControlStyles.Opaque, true); // OnPaint 已完整清底，包括切角。
        DoubleBuffered = true;
        BackColor = PixelTheme.CardBg;
        ForeColor = PixelTheme.TextPrimary;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.None;
        g.PixelOffsetMode = PixelOffsetMode.None;

        Color parentBg = Parent?.BackColor ?? PixelTheme.SidebarBg;
        g.Clear(parentBg);

        var cardRect = new Rectangle(0, 0, Width, Height);
        if (cardRect.Width < 4 || cardRect.Height < 4) return;

        using (var bg = new SolidBrush(PixelTheme.CardBg))
            g.FillRectangle(bg, 1, 1, Width - 2, Height - 2);

        // 顶部柔和标题条底色，让结构层次一目了然
        int headerHeight = Math.Min(Height - 2, Math.Max(21, Font.Height + 3));
        using (var headerBrush = new SolidBrush(Color.FromArgb(43, 50, 68)))
            g.FillRectangle(headerBrush, 1, 1, Width - 2, headerHeight);
        using (var sep = new Pen(PixelTheme.ChromeDivider))
            g.DrawLine(sep, 1, headerHeight, Width - 2, headerHeight);

        PixelTheme.DrawPixelFrame(g, cardRect, PixelTheme.CardBorderDark, PixelTheme.CardBorderLight);

        // 标题左侧 5×5 彩色像素方块标记
        int dotY = 1 + (headerHeight - 6) / 2;
        using (var dot = new SolidBrush(_accentColor))
            g.FillRectangle(dot, 10, dotY, 5, 5);
        using (var dotHi = new SolidBrush(Color.FromArgb(140, Color.White)))
            g.FillRectangle(dotHi, 10, dotY, 2, 2);

        var titleRect = new Rectangle(21, 1, Math.Max(1, Width - 28), headerHeight - 1);
        TextRenderer.DrawText(g, Text, Font, titleRect, PixelTheme.TextPrimary,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
    }
}

/// <summary>暗色像素风下拉框：彻底替代刺眼的白底系统 ComboBox，保持 ComboBox 类型完全兼容。</summary>
internal sealed class PixelComboBox : ComboBox
{
    private bool _hovered;

    internal PixelComboBox()
    {
        // 折叠区只绘制一次，展开列表仍走原生 OwnerDrawFixed。
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
            ControlStyles.Opaque | ControlStyles.ResizeRedraw, true);
        DropDownStyle = ComboBoxStyle.DropDownList;
        DrawMode = DrawMode.OwnerDrawFixed;
        FlatStyle = FlatStyle.Flat;
        BackColor = PixelTheme.InputBg;
        ForeColor = PixelTheme.TextPrimary;
        ItemHeight = 22;
        DropDown += (_, _) => PopupLayout.FitList(this);
    }

    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hovered = true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hovered = false; Invalidate(); }
    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        PixelTheme.ApplyDarkScrollbars(this);
    }

    protected override void OnDrawItem(DrawItemEventArgs e)
    {
        if (e.Index < 0 || e.Index >= Items.Count)
        {
            using var emptyBg = new SolidBrush(PixelTheme.InputBg);
            e.Graphics.FillRectangle(emptyBg, e.Bounds);
            return;
        }

        bool selected = (e.State & DrawItemState.Selected) != 0 && (e.State & DrawItemState.ComboBoxEdit) == 0;
        Color bg = selected ? PixelTheme.AccentBg : PixelTheme.InputBg;
        Color fg = Enabled ? (selected ? Color.White : PixelTheme.TextPrimary) : PixelTheme.TextDisabled;

        using (var fill = new SolidBrush(bg))
            e.Graphics.FillRectangle(fill, e.Bounds);

        if (selected)
            PixelTheme.DrawPixelFrame(e.Graphics, e.Bounds, PixelTheme.Accent);

        string text = GetItemText(Items[e.Index]) ?? "";
        int pad = PopupLayout.PaddingFor(Font);
        var textRect = Rectangle.Inflate(e.Bounds, -pad, 0);
        TextRenderer.DrawText(e.Graphics, text, Font, textRect, fg,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        if (Width == 0 || Height == 0) return;
        // 边框和箭头合并提交。文字仍在目标设备上绘制，保持原有字形抗锯齿。
        using var buffer = BufferedGraphicsManager.Current.Allocate(e.Graphics, ClientRectangle);
        int arrowLeft = PaintComboChrome(buffer.Graphics);
        buffer.Render();
        string text = SelectedIndex >= 0 && SelectedIndex < Items.Count ? (GetItemText(Items[SelectedIndex]) ?? "") : "";
        var textRect = new Rectangle(7, 1, Math.Max(1, arrowLeft - 9), Math.Max(1, Height - 2));
        TextRenderer.DrawText(e.Graphics, text, Font, textRect, Enabled ? PixelTheme.TextPrimary : PixelTheme.TextDisabled,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
    }

    private int PaintComboChrome(Graphics g)
    {
        g.SmoothingMode = SmoothingMode.None;
        g.PixelOffsetMode = PixelOffsetMode.None;

        var rect = new Rectangle(0, 0, Width, Height);
        using (var bg = new SolidBrush(Enabled ? PixelTheme.InputBg : PixelTheme.ControlDisabledBg))
            g.FillRectangle(bg, rect);

        Color border = !Enabled ? PixelTheme.ChromeDivider : (Focused || DroppedDown || _hovered) ? PixelTheme.Accent : PixelTheme.ControlBorder;
        PixelTheme.DrawPixelFrame(g, rect, border);

        // 右侧下拉按钮槽
        int arrowWidth = Math.Min(Width / 3, Math.Max(14, Font.Height));
        var arrowArea = new Rectangle(Math.Max(1, Width - arrowWidth - 1), 1, Math.Min(arrowWidth, Math.Max(1, Width - 2)), Math.Max(1, Height - 2));
        using (var arrowBg = new SolidBrush(_hovered || DroppedDown ? PixelTheme.ControlHover : PixelTheme.ControlBg))
            g.FillRectangle(arrowBg, arrowArea);
        using (var divider = new Pen(PixelTheme.ChromeDivider))
            g.DrawLine(divider, arrowArea.Left, 2, arrowArea.Left, Height - 3);

        // 像素阶梯倒三角箭头 (7px -> 5px -> 3px -> 1px)
        int cx = arrowArea.Left + arrowArea.Width / 2;
        int unit = Math.Max(1, arrowArea.Width / 12);
        int cy = arrowArea.Top + arrowArea.Height / 2 - 2 * unit;
        using (var arrowBrush = new SolidBrush(Enabled ? PixelTheme.AccentBright : PixelTheme.TextMuted))
        {
            for (int row = 0; row < 4; row++)
                g.FillRectangle(arrowBrush, cx - (3 - row) * unit, cy + row * unit, (7 - 2 * row) * unit, unit);
        }

        return arrowArea.Left;
    }
}

/// <summary>暗色像素风复选框：14×14 锐利像素方框与亮青勾选标记，彻底替代白底系统 CheckBox。</summary>
internal sealed class PixelCheckBox : CheckBox
{
    private bool _hovered;

    internal PixelCheckBox()
    {
        SetStyle(ControlStyles.Opaque, true); // OnPaint 已完整清底，包括切角。
        DoubleBuffered = true;
        Cursor = Cursors.Hand;
        ForeColor = PixelTheme.TextPrimary;
    }

    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hovered = true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hovered = false; Invalidate(); }

    protected override void OnPaint(PaintEventArgs pevent)
    {
        var g = pevent.Graphics;
        g.SmoothingMode = SmoothingMode.None;
        g.PixelOffsetMode = PixelOffsetMode.None;
        g.Clear(Parent?.BackColor ?? PixelTheme.CardBg);

        const int boxSize = 14;
        int boxY = (Height - boxSize) / 2;
        var box = new Rectangle(1, boxY, boxSize, boxSize);

        Color boxBg = !Enabled ? PixelTheme.ControlDisabledBg : Checked ? PixelTheme.AccentBg : PixelTheme.InputBg;
        Color boxBorder = !Enabled ? PixelTheme.ChromeDivider : (Checked || _hovered) ? PixelTheme.Accent : PixelTheme.ControlBorder;

        using (var fill = new SolidBrush(boxBg))
            g.FillRectangle(fill, box.X + 1, box.Y + 1, box.Width - 2, box.Height - 2);
        PixelTheme.DrawPixelFrame(g, box, boxBorder);

        if (Checked)
        {
            // 像素风小对勾
            using var check = new SolidBrush(Enabled ? Color.White : PixelTheme.TextMuted);
            g.FillRectangle(check, box.X + 3, box.Y + 7, 2, 2);
            g.FillRectangle(check, box.X + 5, box.Y + 9, 2, 2);
            g.FillRectangle(check, box.X + 7, box.Y + 7, 2, 2);
            g.FillRectangle(check, box.X + 9, box.Y + 5, 2, 2);
            g.FillRectangle(check, box.X + 10, box.Y + 4, 2, 2);
        }

        var textRect = new Rectangle(box.Right + 6, 0, Math.Max(1, Width - box.Right - 6), Height);
        TextRenderer.DrawText(g, Text, Font, textRect, Enabled ? ForeColor : PixelTheme.TextDisabled,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
    }
}

/// <summary>像素图层列表：每行绘制像素眼睛图标 + 清晰层次高亮，告别刺眼原生 ListBox。</summary>
internal sealed class PixelListBox : ListBox
{
    internal PixelListBox()
    {
        DrawMode = DrawMode.OwnerDrawFixed;
        BorderStyle = BorderStyle.FixedSingle;
        IntegralHeight = false;
        BackColor = PixelTheme.InputBg;
        ForeColor = PixelTheme.TextPrimary;
        ItemHeight = 24;
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        PixelTheme.ApplyDarkScrollbars(this);
    }

    protected override void OnDrawItem(DrawItemEventArgs e)
    {
        if (e.Index < 0 || e.Index >= Items.Count)
        {
            using var empty = new SolidBrush(PixelTheme.InputBg);
            e.Graphics.FillRectangle(empty, e.Bounds);
            return;
        }

        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.None;
        g.PixelOffsetMode = PixelOffsetMode.None;

        bool selected = (e.State & DrawItemState.Selected) != 0;
        Color rowBg = selected
            ? PixelTheme.AccentBg
            : (e.Index % 2 == 0 ? PixelTheme.InputBg : Color.FromArgb(31, 36, 49));
        using (var fill = new SolidBrush(rowBg))
            g.FillRectangle(fill, e.Bounds);

        if (selected)
        {
            using var bar = new SolidBrush(PixelTheme.AccentBright);
            g.FillRectangle(bar, e.Bounds.Left, e.Bounds.Top + 1, 3, e.Bounds.Height - 2);
            using var bottom = new Pen(PixelTheme.Accent);
            g.DrawLine(bottom, e.Bounds.Left, e.Bounds.Bottom - 1, e.Bounds.Right - 1, e.Bounds.Bottom - 1);
        }

        string raw = Items[e.Index]?.ToString() ?? "";
        bool isLayerEntry = raw.StartsWith("● ", StringComparison.Ordinal) || raw.StartsWith("○ ", StringComparison.Ordinal);
        bool visible = raw.StartsWith("● ", StringComparison.Ordinal);
        string display = isLayerEntry ? raw[2..] : raw;

        int textLeft = e.Bounds.Left + 8;
        if (isLayerEntry)
        {
            DrawPixelEye(g, e.Bounds.Left + 8, e.Bounds.Top + (e.Bounds.Height - 8) / 2, visible);
            textLeft = e.Bounds.Left + 26;
        }

        Color textColor = selected
            ? Color.White
            : (!isLayerEntry || visible ? PixelTheme.TextPrimary : PixelTheme.TextMuted);
        var textRect = new Rectangle(textLeft, e.Bounds.Top, Math.Max(1, e.Bounds.Right - textLeft - 4), e.Bounds.Height);
        TextRenderer.DrawText(g, display, Font, textRect, textColor,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
    }

    private static void DrawPixelEye(Graphics g, int x, int y, bool visible)
    {
        if (visible)
        {
            using var outline = new SolidBrush(PixelTheme.AccentBright);
            g.FillRectangle(outline, x + 3, y, 6, 1);
            g.FillRectangle(outline, x + 1, y + 1, 2, 1);
            g.FillRectangle(outline, x + 9, y + 1, 2, 1);
            g.FillRectangle(outline, x, y + 2, 1, 3);
            g.FillRectangle(outline, x + 11, y + 2, 1, 3);
            g.FillRectangle(outline, x + 1, y + 5, 2, 1);
            g.FillRectangle(outline, x + 9, y + 5, 2, 1);
            g.FillRectangle(outline, x + 3, y + 6, 6, 1);
            using var pupil = new SolidBrush(Color.White);
            g.FillRectangle(pupil, x + 5, y + 2, 2, 3);
        }
        else
        {
            using var muted = new SolidBrush(PixelTheme.TextMuted);
            g.FillRectangle(muted, x + 1, y + 3, 10, 1);
            g.FillRectangle(muted, x + 2, y + 4, 2, 1);
            g.FillRectangle(muted, x + 8, y + 4, 2, 1);
        }
    }
}

/// <summary>双缓冲画布工作台面板：绘制极淡像素点阵暗纹，并为画布四周加上精致双线画框阴影。</summary>
internal sealed class PixelWorkspacePanel : Panel
{
    internal PixelWorkspacePanel()
    {
        DoubleBuffered = true;
        ResizeRedraw = true;
        BorderStyle = BorderStyle.None;
        BackColor = PixelTheme.CanvasWell;
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        PixelTheme.ApplyDarkScrollbars(this);
    }

    protected override void OnScroll(ScrollEventArgs se)
    {
        base.OnScroll(se);
        Invalidate();
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        PixelTheme.PaintCanvasWellBackground(e.Graphics, e.ClipRectangle, AutoScrollPosition);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.None;
        g.PixelOffsetMode = PixelOffsetMode.None;

        // 顶部和四周极细暗分隔线
        using (var topDivider = new Pen(PixelTheme.ChromeDivider))
            g.DrawLine(topDivider, 0, 0, Width, 0);

        if (Controls.Count > 0 && Controls[0] is { Visible: true } canvas)
        {
            var b = canvas.Bounds;
            // 像素投影 + 双层精致画框，让画布作品成为绝对焦点
            using (var shadow = new SolidBrush(Color.FromArgb(140, 8, 10, 16)))
                g.FillRectangle(shadow, b.X + 4, b.Y + 4, b.Width + 2, b.Height + 2);

            var innerFrame = new Rectangle(b.X - 1, b.Y - 1, b.Width + 2, b.Height + 2);
            var outerFrame = new Rectangle(b.X - 2, b.Y - 2, b.Width + 4, b.Height + 4);
            using (var innerPen = new Pen(PixelTheme.CanvasFrameInner))
                g.DrawRectangle(innerPen, innerFrame.X, innerFrame.Y, innerFrame.Width - 1, innerFrame.Height - 1);
            using (var outerPen = new Pen(PixelTheme.CanvasFrameOuter))
                g.DrawRectangle(outerPen, outerFrame.X, outerFrame.Y, outerFrame.Width - 1, outerFrame.Height - 1);
        }
    }
}

internal enum PixelToggleEdge
{
    Left = 0,
    Right = 1,
    Bottom = 2,
}

/// <summary>
/// 镶嵌在左/右/下边栏框线内的 14px 纤薄像素折叠条：展开时融于各自框体，收起时面板收缩为该细条，绝不遮挡画布。
/// </summary>
internal sealed class PixelEdgeToggle : PixelFlatButton
{
    private readonly PixelToggleEdge _edge;
    private bool _panelVisible = true;
    private bool _hovered;
    private bool _pressed;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal bool PanelVisible
    {
        get => _panelVisible;
        set { if (_panelVisible == value) return; _panelVisible = value; Invalidate(); }
    }

    internal PixelEdgeToggle(PixelToggleEdge edge)
    {
        _edge = edge;
        FlatStyle = FlatStyle.Flat;
        FlatAppearance.BorderSize = 0;
        UseVisualStyleBackColor = false;
        SetStyle(ControlStyles.Opaque, true); // OnPaint 已完整清底，包括切角。
        DoubleBuffered = true;
        Cursor = Cursors.Hand;
        TabStop = true;
        Dock = edge switch
        {
            PixelToggleEdge.Left => DockStyle.Right,
            PixelToggleEdge.Right => DockStyle.Left,
            _ => DockStyle.Top,
        };
        if (edge == PixelToggleEdge.Bottom) Height = 14;
        else Width = 14;
    }

    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hovered = true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hovered = false; _pressed = false; Invalidate(); }
    protected override void OnMouseDown(MouseEventArgs mevent) { base.OnMouseDown(mevent); if (mevent.Button == MouseButtons.Left) { _pressed = true; Invalidate(); } }
    protected override void OnMouseUp(MouseEventArgs mevent) { base.OnMouseUp(mevent); _pressed = false; Invalidate(); }
    protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Invalidate(); }

    protected override void OnPaint(PaintEventArgs pevent)
    {
        var g = pevent.Graphics;
        g.SmoothingMode = SmoothingMode.None;
        g.PixelOffsetMode = PixelOffsetMode.None;

        int w = Width, h = Height;
        // 整条内嵌框边底色与所属面板一致，悬停时轻微提亮提示整条可点击
        Color stripBg = !Enabled
            ? PixelTheme.ChromeBg
            : _hovered ? Color.FromArgb(38, 45, 62) : PixelTheme.SidebarBg;
        g.Clear(stripBg);

        // 外侧贴近画布工作台的 1px 清晰框线
        using (var divider = new Pen(_hovered && Enabled ? PixelTheme.Accent : PixelTheme.ChromeDivider))
        {
            if (_edge == PixelToggleEdge.Left) g.DrawLine(divider, w - 1, 0, w - 1, h - 1);
            else if (_edge == PixelToggleEdge.Right) g.DrawLine(divider, 0, 0, 0, h - 1);
            else g.DrawLine(divider, 0, 0, w - 1, 0);
        }

        // 中央镶嵌的精致像素胶囊手柄（左右 10×52，底部 56×10）
        Color pillBg = !Enabled
            ? PixelTheme.ControlDisabledBg
            : _pressed ? PixelTheme.AccentBgPressed
            : _hovered ? PixelTheme.AccentBg : PixelTheme.CardBg;
        Color pillBorder = !Enabled
            ? PixelTheme.ChromeDivider
            : _hovered ? PixelTheme.AccentBright : PixelTheme.ControlBorder;
        Color arrowColor = !Enabled
            ? PixelTheme.TextMuted
            : _hovered ? Color.White : PixelTheme.AccentBright;

        Rectangle pill = _edge == PixelToggleEdge.Bottom
            ? new Rectangle((w - Math.Min(64, Math.Max(24, w - 8))) / 2, 2, Math.Min(64, Math.Max(24, w - 8)), Math.Max(8, h - 4))
            : new Rectangle(2, (h - Math.Min(56, Math.Max(24, h - 8))) / 2, Math.Max(8, w - 4), Math.Min(56, Math.Max(24, h - 8)));

        using (var fillBrush = new SolidBrush(pillBg))
            g.FillRectangle(fillBrush, pill.X + 1, pill.Y + 1, Math.Max(1, pill.Width - 2), Math.Max(1, pill.Height - 2));
        PixelTheme.DrawPixelFrame(g, pill, pillBorder);

        int cx = pill.X + pill.Width / 2;
        int cy = pill.Y + pill.Height / 2;
        if (_edge == PixelToggleEdge.Left)
            DrawHorizontalArrow(g, cx, cy, pointLeft: _panelVisible, arrowColor);
        else if (_edge == PixelToggleEdge.Right)
            DrawHorizontalArrow(g, cx, cy, pointLeft: !_panelVisible, arrowColor);
        else
            DrawVerticalArrow(g, cx, cy, pointDown: _panelVisible, arrowColor);
    }

    private static void DrawHorizontalArrow(Graphics g, int cx, int cy, bool pointLeft, Color color)
    {
        using var brush = new SolidBrush(color);
        if (pointLeft)
        {
            g.FillRectangle(brush, cx - 2, cy, 1, 1);
            g.FillRectangle(brush, cx - 1, cy - 1, 1, 3);
            g.FillRectangle(brush, cx, cy - 2, 1, 5);
            g.FillRectangle(brush, cx + 1, cy - 3, 1, 7);
        }
        else
        {
            g.FillRectangle(brush, cx + 2, cy, 1, 1);
            g.FillRectangle(brush, cx + 1, cy - 1, 1, 3);
            g.FillRectangle(brush, cx, cy - 2, 1, 5);
            g.FillRectangle(brush, cx - 1, cy - 3, 1, 7);
        }
    }

    private static void DrawVerticalArrow(Graphics g, int cx, int cy, bool pointDown, Color color)
    {
        using var brush = new SolidBrush(color);
        if (pointDown)
        {
            g.FillRectangle(brush, cx - 3, cy - 1, 7, 1);
            g.FillRectangle(brush, cx - 2, cy, 5, 1);
            g.FillRectangle(brush, cx - 1, cy + 1, 3, 1);
            g.FillRectangle(brush, cx, cy + 2, 1, 1);
        }
        else
        {
            g.FillRectangle(brush, cx, cy - 2, 1, 1);
            g.FillRectangle(brush, cx - 1, cy - 1, 3, 1);
            g.FillRectangle(brush, cx - 2, cy, 5, 1);
            g.FillRectangle(brush, cx - 3, cy + 1, 7, 1);
        }
    }
}

/// <summary>
/// 无原生滚动条的侧边栏视口：彻底隐藏滚动条与滚动槽，通过鼠标滚轮平滑上下滚动内部卡片流。
/// </summary>
internal sealed class PixelSidebarViewport : Panel
{
    private readonly FlowLayoutPanel _content;
    private int _scrollY;

    internal FlowLayoutPanel Content => _content;
    internal int ScrollOffset => _scrollY;
    internal int MaxScroll => Math.Max(0, _content.Height - ClientSize.Height);

    internal PixelSidebarViewport()
    {
        AutoScroll = false;
        DoubleBuffered = true;
        BackColor = PixelTheme.SidebarBg;
        _content = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoScroll = false,
            Location = Point.Empty,
            Padding = new Padding(7, 8, 7, 8),
            BackColor = PixelTheme.SidebarBg,
        };
        Controls.Add(_content);
    }

    internal void SyncContentLayout()
    {
        int totalHeight = _content.Padding.Top + _content.Padding.Bottom;
        foreach (Control child in _content.Controls)
            totalHeight += child.Height + child.Margin.Top + child.Margin.Bottom;
        int contentHeight = Math.Max(ClientSize.Height, totalHeight);
        _content.Bounds = new Rectangle(0, -_scrollY, Math.Max(1, ClientSize.Width), contentHeight);
        ScrollTo(_scrollY);
    }

    internal void ScrollBy(int deltaPixels) => ScrollTo(_scrollY + deltaPixels);

    internal void ScrollTo(int offset)
    {
        int clamped = Math.Clamp(offset, 0, MaxScroll);
        _scrollY = clamped;
        if (_content.Top != -clamped) _content.Top = -clamped;
    }

    protected override void OnResize(EventArgs eventargs)
    {
        base.OnResize(eventargs);
        SyncContentLayout();
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        if (MaxScroll > 0 && e.Delta != 0)
        {
            ScrollBy(-Math.Sign(e.Delta) * 48);
            if (e is HandledMouseEventArgs handled) handled.Handled = true;
            return;
        }
        base.OnMouseWheel(e);
    }
}

/// <summary>将落在左右侧边栏任意子控件上的鼠标滚轮事件路由到对应无滚动条视口。</summary>
internal sealed class SidebarWheelFilter : IMessageFilter
{
    private const int WmMouseWheel = 0x020A;
    private readonly Form _owner;
    private readonly PixelSidebarViewport[] _viewports;

    internal SidebarWheelFilter(Form owner, params PixelSidebarViewport[] viewports)
    {
        _owner = owner;
        _viewports = viewports;
    }

    public bool PreFilterMessage(ref Message m)
    {
        if (m.Msg != WmMouseWheel || _owner.IsDisposed || !_owner.Visible) return false;
        var hovered = Control.FromHandle(m.HWnd);
        if (hovered is null) return false;

        // 保留具备自身滚轮交互的控件（已聚焦的数值框、展开的下拉框、可滚动列表框）
        if (hovered is NumericUpDown && hovered.Focused) return false;
        if (hovered.Parent is NumericUpDown nud && nud.Focused) return false;
        if (hovered is ComboBox combo && combo.DroppedDown) return false;
        if (hovered is ListBox) return false;

        foreach (var viewport in _viewports)
        {
            if (!viewport.Visible || viewport.MaxScroll <= 0) continue;
            if (hovered == viewport || viewport.Contains(hovered))
            {
                // 如果鼠标在调色板色块区内且色块区本身可滚动，则让色块区自己滚动
                if (IsInsideScrollableSubPanel(hovered, viewport)) return false;
                int delta = (short)((long)m.WParam >> 16);
                if (delta != 0)
                {
                    viewport.ScrollBy(-Math.Sign(delta) * 48);
                    return true;
                }
            }
        }
        return false;
    }

    private static bool IsInsideScrollableSubPanel(Control control, Control stopAt)
    {
        for (Control? cur = control; cur is not null && cur != stopAt; cur = cur.Parent)
        {
            if (cur is ScrollableControl sc && sc.AutoScroll && sc.VerticalScroll.Visible)
                return true;
        }
        return false;
    }
}

// 仅自绘面板使用缓冲，避免背景和装饰分别直接写入窗口。
internal sealed class PixelPaintPanel : Panel
{
    public PixelPaintPanel() => DoubleBuffered = true;
}

internal sealed class PixelPaintFlowPanel : FlowLayoutPanel
{
    public PixelPaintFlowPanel() => DoubleBuffered = true;
}
