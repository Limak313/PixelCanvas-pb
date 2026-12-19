namespace PixelCanvas;

// Retain the requested size across monitor changes, including temporary work-area limits.
internal readonly record struct WindowRequest(Size Pixels, int Dpi)
{
    public static WindowRequest Capture(Size current, Size minimum, int dpi) =>
        new(
            new Size(
                current.Width == minimum.Width ? 0 : current.Width,
                current.Height == minimum.Height ? 0 : current.Height
            ),
            dpi
        );

    public Size Fit(int dpi, Size minimum, Size area)
    {
        double factor = (double)dpi / Dpi;
        return new Size(
            Math.Clamp((int)Math.Round(Pixels.Width * factor), minimum.Width, area.Width),
            Math.Clamp((int)Math.Round(Pixels.Height * factor), minimum.Height, area.Height)
        );
    }

    internal static void Track(Form form, Func<int, Size, Size> minimumFor, Action layout)
    {
        Size lastFit = Size.Empty;
        var requested = new WindowRequest(form.Size, form.DeviceDpi);
        bool pending = false;
        void FitMonitor(bool opening)
        {
            var area = Screen.FromControl(form).WorkingArea;
            var minimum = minimumFor(form.DeviceDpi, area.Size);
            form.MinimumSize = minimum;
            if (form.WindowState == FormWindowState.Normal)
            {
                form.Size = requested.Fit(form.DeviceDpi, minimum, area.Size);
                // Preserve the OS position while dragging across a monitor boundary.
                if (opening)
                    form.Location = new Point(
                        Math.Clamp(form.Left, area.Left, area.Right - form.Width),
                        Math.Clamp(form.Top, area.Top, area.Bottom - form.Height)
                    );
                lastFit = form.Size;
            }
            layout();
        }
        form.DpiChanged += (_, e) =>
        {
            // WinForms applies its suggested bounds after this event.
            if (pending) return;
            if (form.WindowState == FormWindowState.Normal && form.Size != lastFit)
                requested = Capture(form.Size, form.MinimumSize, e.DeviceDpiOld);
            pending = true;
            form.BeginInvoke(() =>
            {
                pending = false;
                if (!form.IsDisposed) FitMonitor(false);
            });
        };
        form.Shown += (_, _) =>
        {
            if (!pending) requested = new WindowRequest(form.Size, form.DeviceDpi);
            FitMonitor(true);
        };
    }
}
