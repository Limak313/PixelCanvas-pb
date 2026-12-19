using System.Text.Json.Nodes;

namespace PixelCanvas;

public sealed partial class MainForm
{
    private object ExportUsingPreset(ExportPreset preset)
    {
        if (_playing || _canvas.InteractionInProgress) throw new InvalidOperationException(UiText.PresetsBusyError);
        string path = ExportPresets.NewOutputPath(preset);
        SpriteSheetExport.Layout? sheet = null;
        if (preset.Format == "png") McpCanvas.ExportPng(path, ActiveLayers, preset.Scale);
        else if (preset.Format == "gif") GifExport.Save(path, _frames, preset.Fps, preset.Scale);
        else sheet = SpriteSheetExport.Save(path, _frames, preset.Columns, preset.Scale, writeMetadata: preset.Metadata, fps: _fps);
        return new { path, format = preset.Format, scale = preset.Scale, fps = preset.Format == "gif" ? (int?)preset.Fps : null, layout = sheet?.ToData(), metadataPath = sheet?.MetadataPath };
    }

    private void ShowExportPresets()
    {
        using var dialog = new Form
        {
            Text = UiText.PresetsTitle,
            ClientSize = new Size(496, 365),
            StartPosition = FormStartPosition.CenterParent,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            MinimizeBox = false,
            MaximizeBox = false,
            Font = UiText.CreateUiFont(9F),
        };
        var existing = new PixelComboBox { Left = 190, Top = 14, Width = 282, AccessibleName = UiText.PresetsSavedAccessible };
        var name = new TextBox { Left = 190, Top = 48, Width = 282, AccessibleName = UiText.PresetsNameAccessible };
        var format = new PixelComboBox { Left = 190, Top = 82, Width = 282, AccessibleName = UiText.PresetsFormatAccessible };
        format.Items.AddRange(new object[] { UiText.PresetsFormatPng, UiText.PresetsFormatGif, UiText.PresetsFormatSheet });
        format.SelectedIndex = 0;
        var scale = new NumericUpDown { Left = 190, Top = 116, Width = 130, Minimum = 1, Maximum = 16, Value = _scaleCombo.SelectedIndex >= 0 ? ExportScales[_scaleCombo.SelectedIndex] : 1, AccessibleName = UiText.PresetsScaleAccessible };
        var fps = new NumericUpDown { Left = 190, Top = 150, Width = 130, Minimum = 1, Maximum = ProjectFile.MaxFps, Value = _fps, AccessibleName = UiText.PresetsFpsAccessible };
        var columns = new NumericUpDown { Left = 190, Top = 184, Width = 130, Minimum = 1, Maximum = 64, Value = Math.Max(1, (int)Math.Ceiling(Math.Sqrt(_frames.Count))), AccessibleName = UiText.PresetsColumnsAccessible };
        var directory = new TextBox { Left = 190, Top = 218, Width = 202, AccessibleName = UiText.PresetsDirectoryAccessible };
        var browse = new PixelButton { Text = UiText.PresetsBrowse, Left = 398, Top = 216, Width = 74, Height = 26 };
        browse.Click += (_, _) => { using var picker = new FolderBrowserDialog { Description = UiText.PresetsBrowseDescription }; if (picker.ShowDialog(dialog) == DialogResult.OK) directory.Text = picker.SelectedPath; };
        var labels = UiText.PresetsFormLabels();
        for (int i = 0; i < labels.Length; i++) dialog.Controls.Add(new Label { Text = labels[i], Left = 12, Top = 18 + i * 34, Width = 174, Height = 25, ForeColor = PixelTheme.TextSecondary });
        var metadata = new PixelCheckBox { Text = UiText.SpriteSheetMetadata, Left = 190, Top = 253, AutoSize = true, Enabled = false };
        format.SelectedIndexChanged += (_, _) => metadata.Enabled = format.SelectedIndex == 2;
        var save = new PixelButton { Text = UiText.PresetsSave, Left = 12, Top = 301, Width = 108, Height = 32 };
        var delete = new PixelButton { Text = UiText.PresetsDelete, Left = 128, Top = 301, Width = 108, Height = 32 };
        var export = new PixelButton { Text = UiText.PresetsExport, Left = 244, Top = 301, Width = 114, Height = 32, Tone = PixelButtonTone.Primary };
        var close = new PixelButton { Text = UiText.Close, Left = 366, Top = 301, Width = 106, Height = 32, DialogResult = DialogResult.Cancel };
        List<ExportPreset> presets = new();
        void LoadList(string? select = null)
        {
            presets = ExportPresets.List(); existing.Items.Clear();
            foreach (var p in presets) existing.Items.Add(p.Name);
            if (select is not null) { int i = presets.FindIndex(p => p.Name.Equals(select, StringComparison.OrdinalIgnoreCase)); if (i >= 0) existing.SelectedIndex = i; }
        }
        existing.SelectedIndexChanged += (_, _) =>
        {
            if (existing.SelectedIndex < 0) return;
            var p = presets[existing.SelectedIndex]; name.Text = p.Name; format.SelectedIndex = p.Format == "png" ? 0 : p.Format == "gif" ? 1 : 2;
            scale.Value = p.Scale; fps.Value = p.Fps; columns.Value = p.Columns; directory.Text = p.Directory;
            metadata.Checked = p.Metadata;
        };
        ExportPreset Current() => new(name.Text.Trim(), format.SelectedIndex == 0 ? "png" : format.SelectedIndex == 1 ? "gif" : "sheet", (int)scale.Value, (int)fps.Value, (int)columns.Value, directory.Text.Trim(), metadata.Enabled && metadata.Checked);
        void Report(Action action) { try { action(); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or System.Text.Json.JsonException or System.Runtime.InteropServices.ExternalException) { MessageBox.Show(dialog, ex.Message, UiText.PresetsTitle, MessageBoxButtons.OK, MessageBoxIcon.Warning); } }
        save.Click += (_, _) => Report(() => { var p = Current(); bool exists = presets.Any(x => x.Name.Equals(p.Name, StringComparison.OrdinalIgnoreCase)); if (exists && MessageBox.Show(dialog, UiText.PresetsReplaceConfirm, UiText.PresetsTitle, MessageBoxButtons.YesNo) != DialogResult.Yes) return; ExportPresets.Put(p, exists); LoadList(p.Name); });
        delete.Click += (_, _) => Report(() => { if (existing.SelectedIndex < 0) throw new ArgumentException(UiText.PresetsSelectToDelete); string selected = presets[existing.SelectedIndex].Name; if (MessageBox.Show(dialog, UiText.PresetsDeleteConfirm(selected), UiText.PresetsTitle, MessageBoxButtons.YesNo) != DialogResult.Yes) return; ExportPresets.Delete(selected); LoadList(); });
        export.Click += (_, _) => Report(() =>
        {
            var result = JsonSerializerNode(ExportUsingPreset(Current()));
            string path = result["path"]!.GetValue<string>();
            if (result["metadataPath"] is { } sidecar) path += "\n" + sidecar.GetValue<string>();
            MessageBox.Show(dialog, UiText.PresetsExportedMessage(path), UiText.PresetsExportedTitle);
        });
        dialog.Controls.AddRange(new Control[] { existing, name, format, scale, fps, columns, directory, browse, metadata, save, delete, export, close });
        dialog.CancelButton = close;
        PixelTheme.ApplyThemeTree(dialog);
        DialogLayout.Fixed(dialog);
        try { LoadList(); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or System.Text.Json.JsonException) { MessageBox.Show(this, UiText.PresetsLoadFailed(ex.Message), UiText.PresetsTitle, MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
        dialog.ShowDialog(this);
    }

    private static JsonNode JsonSerializerNode(object value) => System.Text.Json.JsonSerializer.SerializeToNode(value)!;
}
