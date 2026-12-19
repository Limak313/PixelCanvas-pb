using System.Runtime.InteropServices;

namespace PixelCanvas;

internal static class PopupLayout
{
    private const TextFormatFlags TipFlags = TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix;

    internal static ToolTip CreateTip(bool active = true)
    {
        var tip = new ToolTip { Active = active, OwnerDraw = true, UseFading = false, UseAnimation = false };
        tip.Popup += (_, e) =>
        {
            if (e.AssociatedControl is not { } owner) return;
            var text = tip.GetToolTip(owner);
            if (string.IsNullOrEmpty(text)) return;
            int pad = PaddingFor(owner.Font);
            int width = Math.Min(20 * owner.Font.Height, Screen.GetWorkingArea(owner).Width - 4 * pad);
            var size = TextRenderer.MeasureText(text, owner.Font, new Size(Math.Max(1, width), int.MaxValue), TipFlags);
            e.ToolTipSize = new Size(size.Width + 2 * pad, size.Height + 2 * pad);
        };
        tip.Draw += (_, e) =>
        {
            Font font = e.AssociatedControl?.Font ?? Control.DefaultFont;
            int pad = PaddingFor(font);
            e.Graphics.Clear(PixelTheme.CardBg);
            PixelTheme.DrawPixelFrame(e.Graphics, e.Bounds, PixelTheme.ControlBorder);
            TextRenderer.DrawText(e.Graphics, e.ToolTipText, font, Rectangle.Inflate(e.Bounds, -pad, -pad),
                PixelTheme.TextPrimary, TipFlags);
        };
        return tip;
    }

    internal static int PaddingFor(Font font) => Math.Max(3, font.Height / 4);

    internal static void FitList(ComboBox combo)
    {
        int width = combo.Width;
        int extra = 2 * PaddingFor(combo.Font) + SystemInformation.GetVerticalScrollBarWidthForDpi(combo.DeviceDpi) + 4;
        foreach (object item in combo.Items)
        {
            int text = TextRenderer.MeasureText(combo.GetItemText(item), combo.Font, Size.Empty, TextFormatFlags.NoPrefix).Width;
            width = Math.Max(width, text + extra);
        }
        var area = Screen.GetWorkingArea(combo);
        combo.DropDownWidth = Math.Min(width, area.Width);

        // Windows positions the native list after DropDown and can let it extend past the right edge.
        if (!combo.IsHandleCreated) return;
        int left = combo.PointToScreen(Point.Empty).X;
        if (left < area.Left || left + combo.DropDownWidth > area.Right)
            combo.BeginInvoke(() => KeepListOnScreen(combo));
    }

    private static void KeepListOnScreen(ComboBox combo)
    {
        if (combo.IsDisposed || !combo.IsHandleCreated || !combo.DroppedDown) return;
        var info = new ComboInfo { Size = Marshal.SizeOf<ComboInfo>() };
        if (!GetComboBoxInfo(combo.Handle, ref info) || !GetWindowRect(info.List, out var rect)) return;
        var area = Screen.GetWorkingArea(combo);
        int x = Math.Max(area.Left, rect.Left - Math.Max(0, rect.Right - area.Right));
        if (x != rect.Left)
            SetWindowPos(info.List, 0, x, rect.Top, 0, 0, 0x0015); // NOSIZE | NOZORDER | NOACTIVATE
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ComboInfo
    {
        public int Size;
        public NativeRect Item, Button;
        public uint State;
        public nint Combo, Edit, List;
    }

    [DllImport("user32.dll")]
    private static extern bool GetComboBoxInfo(nint combo, ref ComboInfo info);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(nint window, out NativeRect rect);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);

    internal static string RecentLabel(int index, IReadOnlyList<string> paths, Font font, int screenWidth)
    {
        int budget = Math.Max(1, Math.Min(screenWidth - 5 * font.Height, screenWidth * 2 / 3));
        for (int limit = 36; ; limit -= 2)
        {
            string label = RecentProjects.FormatMenuLabel(index, paths[index], paths, limit, Math.Min(limit, 28));
            if (limit <= 2 || TextRenderer.MeasureText(label, font).Width <= budget) return label;
        }
    }
}
