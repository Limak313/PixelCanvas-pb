using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace PixelCanvas;

/// <summary>
/// 「暗夜像素工坊 (Pixel Atelier)」主题配色与 Windows 深色原生外观（标题栏 / 滚动条 / 菜单渲染器）。
/// 所有绘制坚持整数像素对齐与 1px 立体像素边缘，呼应像素画编辑器的核心视觉语言。
/// </summary>
internal static class PixelTheme
{
    // ---------- 表面层级（从最深画布槽到浮起控件） ----------
    internal static readonly Color CanvasWell = Color.FromArgb(20, 23, 32);
    internal static readonly Color CanvasWellDot = Color.FromArgb(34, 40, 56);
    internal static readonly Color CanvasFrameOuter = Color.FromArgb(11, 13, 18);
    internal static readonly Color CanvasFrameInner = Color.FromArgb(62, 73, 98);

    internal static readonly Color ChromeBg = Color.FromArgb(26, 30, 41);
    internal static readonly Color ChromeDivider = Color.FromArgb(46, 54, 74);
    internal static readonly Color SidebarBg = Color.FromArgb(31, 36, 49);
    internal static readonly Color CardBg = Color.FromArgb(37, 43, 59);
    internal static readonly Color CardBorderDark = Color.FromArgb(19, 22, 31);
    internal static readonly Color CardBorderLight = Color.FromArgb(56, 66, 89);

    internal static readonly Color ControlBg = Color.FromArgb(46, 53, 72);
    internal static readonly Color ControlHover = Color.FromArgb(58, 67, 90);
    internal static readonly Color ControlPressed = Color.FromArgb(34, 39, 54);
    internal static readonly Color ControlDisabledBg = Color.FromArgb(36, 41, 55);
    internal static readonly Color ControlBorder = Color.FromArgb(72, 83, 110);
    internal static readonly Color ControlHighlight = Color.FromArgb(88, 102, 134);
    internal static readonly Color InputBg = Color.FromArgb(27, 31, 43);

    // ---------- 像素强调色 ----------
    internal static readonly Color Accent = Color.FromArgb(76, 194, 255);          // 像素青蓝
    internal static readonly Color AccentBright = Color.FromArgb(132, 220, 255);   // 亮高光
    internal static readonly Color AccentBg = Color.FromArgb(34, 92, 148);         // 激活按钮底
    internal static readonly Color AccentBgHover = Color.FromArgb(43, 112, 178);
    internal static readonly Color AccentBgPressed = Color.FromArgb(26, 72, 118);

    internal static readonly Color MintAccent = Color.FromArgb(72, 214, 168);      // 像素薄荷（播放/正面）
    internal static readonly Color MintBg = Color.FromArgb(32, 102, 86);
    internal static readonly Color MintBgHover = Color.FromArgb(40, 124, 104);

    internal static readonly Color CoralAccent = Color.FromArgb(245, 110, 130);    // 珊瑚红（停止/警示）
    internal static readonly Color CoralBg = Color.FromArgb(148, 48, 66);
    internal static readonly Color CoralBgHover = Color.FromArgb(174, 58, 78);

    internal static readonly Color GoldAccent = Color.FromArgb(248, 198, 92);      // 琥珀金（像素装饰）
    internal static readonly Color VioletAccent = Color.FromArgb(172, 130, 255);   // 紫晶（像素装饰）

    // ---------- 文字层级 ----------
    internal static readonly Color TextPrimary = Color.FromArgb(236, 241, 249);
    internal static readonly Color TextSecondary = Color.FromArgb(164, 178, 202);
    internal static readonly Color TextDisabled = Color.FromArgb(148, 161, 184);
    internal static readonly Color TextMuted = Color.FromArgb(116, 129, 154);

    // ---------- Win32 DWM 深色标题栏 & 深色滚动条 ----------
    private const int DwmwaUseImmersiveDarkModeBefore20H1 = 19;
    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaCaptionColor = 35;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
    private static extern int SetWindowTheme(IntPtr hwnd, string? subAppName, string? subIdList);

    /// <summary>为窗体启用 Windows 10/11 原生深色标题栏，不支持时静默忽略。</summary>
    internal static void ApplyDarkTitleBar(Form form)
    {
        void Apply()
        {
            if (form.IsDisposed || !form.IsHandleCreated) return;
            try
            {
                int dark = 1;
                _ = DwmSetWindowAttribute(form.Handle, DwmwaUseImmersiveDarkMode, ref dark, sizeof(int));
                _ = DwmSetWindowAttribute(form.Handle, DwmwaUseImmersiveDarkModeBefore20H1, ref dark, sizeof(int));
                // Windows 11 原生标题栏着色（COLORREF 格式 0x00BBGGRR），与 ChromeBg 融为一体。
                int captionColor = ChromeBg.R | (ChromeBg.G << 8) | (ChromeBg.B << 16);
                _ = DwmSetWindowAttribute(form.Handle, DwmwaCaptionColor, ref captionColor, sizeof(int));
            }
            catch { /* 旧版 Windows 或精简环境不支持该属性时保留系统默认标题栏 */ }
        }

        if (form.IsHandleCreated) Apply();
        else form.HandleCreated += (_, _) => Apply();
    }

    /// <summary>为支持滚动条的 Win32 控件启用 DarkMode_Explorer 深色滚动条。</summary>
    internal static void ApplyDarkScrollbars(Control control)
    {
        void Apply()
        {
            if (control.IsDisposed || !control.IsHandleCreated) return;
            try { _ = SetWindowTheme(control.Handle, "DarkMode_Explorer", null); }
            catch { }
        }

        if (control.IsHandleCreated) Apply();
        else control.HandleCreated += (_, _) => Apply();
    }

    /// <summary>递归为窗体及子容器应用深色滚动条与统一输入框配色。</summary>
    internal static void ApplyThemeTree(Control root)
    {
        if (root is Form form)
        {
            form.BackColor = ChromeBg;
            form.ForeColor = TextPrimary;
            ApplyDarkTitleBar(form);
        }

        foreach (Control child in root.Controls)
        {
            if (child is ScrollableControl or ListBox) ApplyDarkScrollbars(child);

            if (child is TextBoxBase textBox)
            {
                textBox.BackColor = InputBg;
                textBox.ForeColor = TextPrimary;
                textBox.BorderStyle = BorderStyle.FixedSingle;
            }
            else if (child is NumericUpDown nud)
            {
                nud.BackColor = InputBg;
                nud.ForeColor = TextPrimary;
                nud.BorderStyle = BorderStyle.FixedSingle;
                ApplyDarkScrollbars(nud);
            }
            else if (child is ListBox listBox && listBox is not PixelListBox)
            {
                listBox.BackColor = InputBg;
                listBox.ForeColor = TextPrimary;
                listBox.BorderStyle = BorderStyle.FixedSingle;
            }
            else if (child is ComboBox combo && combo is not PixelComboBox)
            {
                combo.BackColor = InputBg;
                combo.ForeColor = TextPrimary;
            }
            else if (child is LinkLabel link)
            {
                link.LinkColor = Accent;
                link.ActiveLinkColor = Color.White;
                link.VisitedLinkColor = Accent;
            }
            else if (child is RadioButton radio)
            {
                radio.ForeColor = TextPrimary;
            }

            if (child.HasChildren) ApplyThemeTree(child);
        }
    }

    /// <summary>绘制 1px 像素切角边框（去掉 4 个 1×1 顶点，经典像素 UI 锐利轮廓）。</summary>
    internal static void DrawPixelFrame(Graphics g, Rectangle rect, Color border, Color? topHighlight = null, Color? bottomShadow = null)
    {
        if (rect.Width < 3 || rect.Height < 3) return;
        int l = rect.Left, t = rect.Top, r = rect.Right - 1, b = rect.Bottom - 1;
        using var borderPen = new Pen(border);
        g.DrawLine(borderPen, l + 1, t, r - 1, t);
        g.DrawLine(borderPen, l + 1, b, r - 1, b);
        g.DrawLine(borderPen, l, t + 1, l, b - 1);
        g.DrawLine(borderPen, r, t + 1, r, b - 1);

        if (topHighlight is { } hi && rect.Width >= 5 && rect.Height >= 5)
        {
            using var hiPen = new Pen(hi);
            g.DrawLine(hiPen, l + 1, t + 1, r - 1, t + 1);
        }
        if (bottomShadow is { } sh && rect.Width >= 5 && rect.Height >= 5)
        {
            using var shPen = new Pen(sh);
            g.DrawLine(shPen, l + 1, b - 1, r - 1, b - 1);
        }
    }

    /// <summary>绘制像素工作台暗纹（极淡的 12px 像素十字/点阵，强化像素创作氛围而不干扰色彩判断）。</summary>
    internal static void PaintCanvasWellBackground(Graphics g, Rectangle clip, Point scrollOffset)
    {
        g.Clear(CanvasWell);
        const int step = 16;
        int offsetX = ((scrollOffset.X % step) + step) % step;
        int offsetY = ((scrollOffset.Y % step) + step) % step;
        int startX = clip.Left - ((clip.Left - offsetX) % step + step) % step;
        int startY = clip.Top - ((clip.Top - offsetY) % step + step) % step;
        using var dotBrush = new SolidBrush(CanvasWellDot);
        for (int y = startY; y <= clip.Bottom; y += step)
            for (int x = startX; x <= clip.Right; x += step)
                g.FillRectangle(dotBrush, x, y, 2, 2);
    }

    /// <summary>生成 4 色马赛克像素品牌图标（16×16），用于顶部命令栏。</summary>
    internal static Bitmap CreateBrandMosaicIcon()
    {
        var bmp = new Bitmap(18, 18);
        using var g = Graphics.FromImage(bmp);
        g.Clear(Color.Transparent);
        Color[,] cells =
        {
            { Accent, AccentBright, GoldAccent },
            { AccentBg, Accent, CoralAccent },
            { VioletAccent, MintAccent, GoldAccent },
        };
        for (int row = 0; row < 3; row++)
        {
            for (int col = 0; col < 3; col++)
            {
                using var brush = new SolidBrush(cells[row, col]);
                g.FillRectangle(brush, col * 6, row * 6, 5, 5);
            }
        }
        return bmp;
    }

    /// <summary>深色像素风右键/下拉菜单渲染器。</summary>
    internal sealed class PixelMenuRenderer : ToolStripProfessionalRenderer
    {
        internal PixelMenuRenderer() : base(new PixelMenuColorTable())
        {
            RoundedEdges = false;
        }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            if (!e.Item.Enabled)
            {
                // 默认渲染器会将禁用项替换为系统灰色，在深色菜单上过暗。
                TextRenderer.DrawText(e.Graphics, e.Text, e.TextFont, e.TextRectangle, TextDisabled, e.TextFormat);
                return;
            }
            e.TextColor = TextPrimary;
            base.OnRenderItemText(e);
        }

        protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
        {
            var rect = new Rectangle(2, 1, e.Item.Width - 4, e.Item.Height - 2);
            if (e.Item.Selected && e.Item.Enabled)
            {
                using var fill = new SolidBrush(AccentBg);
                e.Graphics.FillRectangle(fill, rect);
                DrawPixelFrame(e.Graphics, rect, Accent);
            }
            else
            {
                using var fill = new SolidBrush(CardBg);
                e.Graphics.FillRectangle(fill, e.Item.ContentRectangle);
            }
        }

        protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
        {
            var area = e.ImageRectangle;
            int side = Math.Max(1, Math.Min(area.Width, area.Height) * 2 / 3);
            var box = new Rectangle(area.X + (area.Width - side) / 2, area.Y + (area.Height - side) / 2, side, side);
            using var fill = new SolidBrush(Accent);
            e.Graphics.FillRectangle(fill, box);
            using var inner = new SolidBrush(AccentBright);
            e.Graphics.FillRectangle(inner, Rectangle.Inflate(box, -side / 4, -side / 4));
        }

        protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
        {
            DrawPixelFrame(e.Graphics, new Rectangle(0, 0, e.AffectedBounds.Width, e.AffectedBounds.Height), ControlBorder);
        }

        private sealed class PixelMenuColorTable : ProfessionalColorTable
        {
            public override Color ToolStripDropDownBackground => CardBg;
            public override Color ImageMarginGradientBegin => CardBg;
            public override Color ImageMarginGradientMiddle => CardBg;
            public override Color ImageMarginGradientEnd => CardBg;
            public override Color MenuBorder => ControlBorder;
            public override Color MenuItemBorder => Accent;
            public override Color MenuItemSelected => AccentBg;
            public override Color SeparatorDark => ChromeDivider;
            public override Color SeparatorLight => ChromeDivider;
        }
    }
}
