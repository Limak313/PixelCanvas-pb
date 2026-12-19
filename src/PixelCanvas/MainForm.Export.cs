namespace PixelCanvas;

public sealed partial class MainForm
{
    // ---------- 导出 PNG ----------

    private void ExportPng()
    {
        int scale = _scaleCombo.SelectedIndex >= 0 ? ExportScales[_scaleCombo.SelectedIndex] : 1;
        bool animation = _frames.Count > 1;
        using var dlg = new SaveFileDialog
        {
            Filter = animation ? UiText.ExportFilterAnimation : UiText.ExportFilterStatic,
            InitialDirectory = OutputPaths.DirectoryPath(animation ? ".gif" : ".png", animation),
            FileName = $"pixel-art-{ActiveGrid.Width}x{ActiveGrid.Height}" + (animation ? ".gif" : ".png"),
        };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;

        try
        {
            if (string.Equals(Path.GetExtension(dlg.FileName), ".svg", StringComparison.OrdinalIgnoreCase))
            {
                // SVG 是矢量的，不需要放大倍数；导出当前帧的可见图层
                SvgExport.Save(dlg.FileName, FrameComposite.Flatten(ActiveLayers, ActiveGrid.Width, ActiveGrid.Height), ActiveGrid.Width, ActiveGrid.Height, overwrite: true);
                return;
            }
            if (string.Equals(Path.GetExtension(dlg.FileName), ".gif", StringComparison.OrdinalIgnoreCase))
            {
                if (!AskGifPalette(out var gifPalette, out int threshold, out int? background)) return;
                GifExport.Save(dlg.FileName, _frames, _fps, scale, overwrite: true, palette: gifPalette, threshold: threshold, background: background);
                return;
            }
            PngExport.Save(dlg.FileName, FrameComposite.Flatten(ActiveLayers, ActiveGrid.Width, ActiveGrid.Height),
                ActiveGrid.Width, ActiveGrid.Height, scale, overwrite: true);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, UiText.ExportFailed(ex.Message), UiText.ExportFailedTitle,
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    /// <summary>GIF 导出前选择调色板；返回 false 表示取消导出。</summary>
    private bool AskGifPalette(out IReadOnlyList<int>? palette, out int threshold, out int? background)
    {
        threshold = 128;
        background = null;
        palette = null;
        int count = _palette.Count;
        bool projectUsable = count is >= 1 and <= 255;
        using var dialog = new Form
        {
            Text = UiText.GifPaletteTitle,
            ClientSize = new Size(550, 294),
            StartPosition = FormStartPosition.CenterParent,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            MinimizeBox = false,
            MaximizeBox = false,
            ShowInTaskbar = false,
            Font = UiText.CreateUiFont(9F),
        };
        var auto = new RadioButton
        {
            Text = UiText.GifPaletteAuto,
            Left = 18, Top = 18, Width = 510, Height = 24, Checked = true,
            AccessibleName = UiText.GifPaletteAutoAccessible
        };
        var project = new RadioButton
        {
            Text = projectUsable
                ? UiText.GifPaletteProjectUsable(count)
                : UiText.GifPaletteProjectTooMany(count),
            Left = 18, Top = 52, Width = 510, Height = 48,
            Enabled = projectUsable,
            AccessibleName = UiText.GifPaletteProjectAccessible
        };
        var hint = new Label
        {
            Text = UiText.GifPaletteHint,
            Left = 18, Top = 104, Width = 510, Height = 62, ForeColor = PixelTheme.TextSecondary
        };
        var ok = new PixelButton { Text = UiText.ExportButton, Left = 352, Top = 250, Width = 84, Height = 30, DialogResult = DialogResult.OK, Tone = PixelButtonTone.Primary };
        var cancel = new PixelButton { Text = UiText.Cancel, Left = 446, Top = 250, Width = 84, Height = 30, DialogResult = DialogResult.Cancel };
        var mode = new CheckBox { Text = UiText.IsEnglish ? "Use background" : "使用背景色", Left = 18, Top = 206, Width = 180, Height = 28 };
        var picker = new PixelButton { Text = "#FFFFFF", Left = 220, Top = 203, Width = 112, Height = 28, Enabled = false };
        var label = new Label { Text = UiText.IsEnglish ? "Alpha threshold" : "透明阈值", Left = 18, Top = 174, Width = 180, Height = 28 };
        var cutoff = new NumericUpDown { Minimum = 1, Maximum = 255, Value = 128, Left = 220, Top = 170, Width = 112, AccessibleName = label.Text };
        int matte = Color.White.ToArgb();
        picker.Click += (_, _) =>
        {
            using var colors = new ColorDialog { Color = Color.FromArgb(matte), FullOpen = true };
            if (colors.ShowDialog(dialog) != DialogResult.OK) return;
            matte = colors.Color.ToArgb();
            picker.Text = "#" + Argb.ToRgbHex(matte);
        };
        mode.CheckedChanged += (_, _) => { picker.Enabled = mode.Checked; cutoff.Enabled = !mode.Checked; };
        dialog.Controls.AddRange([auto, project, hint, label, cutoff, mode, picker, ok, cancel]);
        dialog.AcceptButton = ok; dialog.CancelButton = cancel;
        PixelTheme.ApplyThemeTree(dialog);
        DialogLayout.Fixed(dialog);
        if (dialog.ShowDialog(this) != DialogResult.OK) return false;
        threshold = (int)cutoff.Value;
        if (mode.Checked) background = matte;
        if (project.Checked) palette = _palette.Select(PaletteFile.ToArgb).ToArray();
        return true;
    }
}
