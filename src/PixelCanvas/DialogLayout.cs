namespace PixelCanvas;

internal static class DialogLayout
{
    // Fixed dialogs use 125% design coordinates. Recompute from those coordinates
    // instead of multiplying the last monitor's rounded pixel positions.
    internal static void Fixed(Form dialog, int? minimumContentHeight = null)
    {
        var design = dialog.ClientSize;
        var items = dialog.Controls.Cast<Control>()
            .SelectMany(c => c is Panel ? c.Controls.Cast<Control>().Prepend(c) : [c])
            .Select(c => (Control: c, Bounds: c.Bounds, Padding: c.Padding)).ToArray();

        void Fit()
        {
            int Px(int n) => (int)Math.Round(n * Math.Max(1, dialog.DeviceDpi / 120d));
            var area = Screen.FromControl(dialog).WorkingArea;
            dialog.SuspendLayout();
            dialog.AutoScrollPosition = Point.Empty;
            dialog.AutoScrollMinSize = Size.Empty;
            dialog.AutoScroll = false;
            var desired = new Size(Px(design.Width), Px(design.Height));
            var frame = dialog.Size - dialog.ClientSize;
            dialog.Size = new Size(Math.Min(desired.Width + frame.Width, area.Width),
                Math.Min(desired.Height + frame.Height, area.Height));
            // Docked release notes can shrink and scroll independently of the footer.
            var content = new Size(desired.Width, Px(minimumContentHeight ?? design.Height));
            if (dialog.ClientSize.Height < content.Height)
                dialog.Width = Math.Min(area.Width, dialog.Width + SystemInformation.VerticalScrollBarWidth);
            if (dialog.ClientSize.Width < content.Width || dialog.ClientSize.Height < content.Height)
            {
                dialog.AutoScroll = true;
                dialog.AutoScrollMinSize = content;
            }
            foreach (var (control, rect, pad) in items)
            {
                control.Padding = new Padding(Px(pad.Left), Px(pad.Top), Px(pad.Right), Px(pad.Bottom));
                if (control is PixelComboBox combo) combo.ItemHeight = combo.Font.Height + 2;
                if (control is PixelListBox list) list.ItemHeight = list.Font.Height + 5;
                if (control is Label { AutoSize: true } label)
                {
                    label.Location = new Point(Px(rect.X), Px(rect.Y));
                    label.MinimumSize = new Size(0, label.Font.Height);
                }
                else if (control.Dock == DockStyle.None)
                    control.Bounds = new Rectangle(Px(rect.X), Px(rect.Y), Px(rect.Width), Px(rect.Height));
                else if (control.Dock is DockStyle.Top or DockStyle.Bottom)
                    control.Height = Px(rect.Height);
            }
            dialog.ResumeLayout(true);
            dialog.Location = new Point(
                Math.Clamp(dialog.Left, area.Left, Math.Max(area.Left, area.Right - dialog.Width)),
                Math.Clamp(dialog.Top, area.Top, Math.Max(area.Top, area.Bottom - dialog.Height)));
        }

        dialog.Load += (_, _) => Fit();
        dialog.DpiChanged += (_, _) => dialog.BeginInvoke(() =>
        {
            if (!dialog.IsDisposed) Fit();
        });
    }

    internal static void Resizable(Form dialog, Size minimum, Action? layout = null)
    {
        dialog.StartPosition = FormStartPosition.CenterParent;
        var original = dialog.Size;
        dialog.Size = new Size(original.Width * dialog.DeviceDpi / 144, original.Height * dialog.DeviceDpi / 144);
        WindowRequest.Track(dialog, (dpi, area) =>
        {
            var limit = dialog.MaximumSize.IsEmpty ? area : dialog.MaximumSize;
            return new Size(
                Math.Min(Math.Min(area.Width, limit.Width), Math.Max(360, minimum.Width * dpi / 144)),
                Math.Min(Math.Min(area.Height, limit.Height), Math.Max(220, minimum.Height * dpi / 144)));
        }, layout ?? (() => { }));
    }
}
