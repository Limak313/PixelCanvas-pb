using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;

namespace PixelCanvas;

public sealed partial class MainForm
{
    private readonly System.Windows.Forms.Timer _animationTimer = new();
    private readonly System.Windows.Forms.Timer _previewTimer = new();
    private readonly Stopwatch _previewPlayClock = new();
    private FrameTimeline? _timeline;
    private CheckBox? _onionCheck;
    private NumericUpDown _fpsControl = null!;
    private Button _playButton = null!;
    private Control _animationBar = null!;
    private CanvasPreviewControl? _previewControl;
    private PreviewWindow? _previewWindow;
    private Label? _previewInfoLabel;
    private Button? _previewModeButton;
    private Button? _previewPlayButton;
    private bool _previewPlaying;
    private int _previewPlayStartFrame;
    private int _previewFrameIndex;

    private bool CanAddFrame(int layerCount)
    {
        long pixels = _frames.Sum(f => (long)f.Layers.Count * ActiveGrid.Width * ActiveGrid.Height);
        return _frames.Count < ProjectFile.MaxFrames && pixels + (long)layerCount * ActiveGrid.Width * ActiveGrid.Height <= ProjectFile.MaxAnimationPixels;
    }

    /// <summary>记录一次结构改动之前的快照；结构改动属于新动作，所有重做同时失效。</summary>
    private void RecordStructure() => RecordStructureChange(false);

    private void RecordStructureChange(bool includeFps)
    {
        Session.History.RecordStructure(includeFps);
        UpdateUndoButtons();
    }

    private Control BuildAnimationBar()
    {
        var root = new Panel { Dock = DockStyle.Bottom, Height = 144, BackColor = PixelTheme.ChromeBg };
        var bar = _frameCommands = new PixelPaintFlowPanel { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, BackColor = PixelTheme.SidebarBg, Padding = new Padding(10, 6, 6, 4), WrapContents = true };
        bar.Paint += (_, e) =>
        {
            using var top = new Pen(PixelTheme.ChromeDivider);
            e.Graphics.DrawLine(top, 0, 0, bar.Width, 0);
            using var bottom = new Pen(PixelTheme.CardBorderDark);
            e.Graphics.DrawLine(bottom, 0, bar.Height - 1, bar.Width, bar.Height - 1);
        };
        PixelTheme.ApplyDarkScrollbars(bar);
        var label = new Label { ForeColor = PixelTheme.AccentBright, AutoSize = true, MinimumSize = new Size(0, 30), Margin = new Padding(0, 0, 8, 0), TextAlign = ContentAlignment.MiddleLeft };
        bar.Controls.Add(label);
        PixelButton Add(Func<string> text, Func<string> tip, Action action, int width = 66, PixelButtonTone tone = PixelButtonTone.Default)
        {
            var button = new PixelButton { Width = width, Height = 30, Margin = new Padding(0, 0, 5, 0), Tone = tone };
            button.Click += (_, _) => action();
            bar.Controls.Add(button);
            RegisterLocalizer(() =>
            {
                button.Text = text();
                _toolTip.SetToolTip(button, tip());
            });
            return button;
        }
        Add(() => UiText.FrameAdd, () => UiText.FrameAddTip, () => AddAnimationFrame(false));
        Add(() => UiText.FrameDuplicate, () => UiText.FrameDuplicateTip, () => AddAnimationFrame(true));
        Add(() => UiText.FrameDelete, () => UiText.FrameDeleteTip, DeleteAnimationFrame, 76);
        Add(() => UiText.FrameImport, () => UiText.FrameImportTip, ImportAnimationFrame, 78);
        Add(() => UiText.FrameDetails, () => UiText.FrameDetailsTip, EditFrameDetails, 105);
        Add(() => UiText.FrameSpriteSheet, () => UiText.FrameSpriteSheetTip, ExportSpriteSheet, 76);
        Add(() => UiText.FrameSequence, () => UiText.FrameSequenceTip, ExportFrameSequence, 98);
        Add(() => "←", () => UiText.FrameMoveLeftTip, () => MoveAnimationFrame(_activeFrame, _activeFrame - 1), 36);
        Add(() => "→", () => UiText.FrameMoveRightTip, () => MoveAnimationFrame(_activeFrame, _activeFrame + 1), 36);
        _playButton = Add(() => _playing ? UiText.FrameStop : UiText.FramePlay, () => UiText.FramePlayTip, ToggleAnimation, 72, PixelButtonTone.Success);
        _onionCheck = new PixelCheckBox { AutoSize = true, MinimumSize = new Size(0, 30), Margin = new Padding(8, 0, 10, 0), ForeColor = PixelTheme.TextPrimary };
        _onionCheck.CheckedChanged += (_, _) => UpdateOnionSkin();
        bar.Controls.Add(_onionCheck);
        var fpsLabel = new Label { AutoSize = true, MinimumSize = new Size(0, 30), Margin = new Padding(0, 0, 6, 0), ForeColor = PixelTheme.TextSecondary, TextAlign = ContentAlignment.MiddleLeft };
        _fpsControl = new NumericUpDown
        {
            Minimum = 1, Maximum = ProjectFile.MaxFps, Value = 8, Width = 58,
            Margin = new Padding(0, 3, 0, 0),
            BackColor = PixelTheme.InputBg, ForeColor = PixelTheme.TextPrimary, BorderStyle = BorderStyle.FixedSingle,
        };
        PixelTheme.ApplyDarkScrollbars(_fpsControl);
        _fpsControl.ValueChanged += (_, _) =>
        {
            if (_updatingFrames) return;
            _fps = (int)_fpsControl.Value;
            _animationTimer.Interval = AnimationClock.PollIntervalMs(_fps, _frames);
            if (_playing) { _playStartFrame = _activeFrame; _playClock.Restart(); }   // 播放中改帧率：从当前帧重新计时，避免按旧速率跳到远处
            RestartPreviewClock();
            SetDirty();
        };
        bar.Controls.Add(FieldPair(fpsLabel, _fpsControl));
        _animationTimer.Interval = AnimationClock.PollIntervalMs(_fps);
        _animationTimer.Tick += (_, _) => AdvancePlayback(_playClock.ElapsedMilliseconds);
        var strip = new Panel { Dock = DockStyle.Fill, AutoScroll = true, Padding = new Padding(6, 0, 6, 0), BackColor = PixelTheme.ChromeBg };
        PixelTheme.ApplyDarkScrollbars(strip);
        _timeline = new FrameTimeline { Location = new Point(6, 0) };
        _timeline.FrameSelected += index => { if (!_playing) SwitchFrame(index); };
        _timeline.FrameMoved += MoveAnimationFrame;
        strip.Controls.Add(_timeline);
        root.Controls.Add(strip); root.Controls.Add(bar);

        RegisterLocalizer(() =>
        {
            root.AccessibleName = UiText.AnimationTimelineAccessible;
            label.Text = UiText.AnimationFramesLabel;
            _onionCheck.Text = UiText.OnionSkin;
            _onionCheck.AccessibleName = UiText.OnionSkinAccessible;
            _toolTip.SetToolTip(_onionCheck, UiText.OnionSkinTip);
            fpsLabel.Text = UiText.FpsLabel;
            _fpsControl.AccessibleName = UiText.FpsAccessible;
            strip.AccessibleName = UiText.FrameStripAccessible;
        });

        RefreshAnimationControls();
        return root;
    }

    private void RefreshAnimationControls()
    {
        if (_timeline is null || _fpsControl is null) return;
        _updatingFrames = true;
        _timeline.UpdateFrames(_frames, _activeFrame);
        _fpsControl.Value = _fps;
        _updatingFrames = false;
        if (_previewPlaying) _previewTimer.Interval = AnimationClock.PollIntervalMs(_fps, _frames);
        UpdateOnionSkin();
        RefreshLivePreview();
    }

    private void UpdateOnionSkin()
    {
        if (_canvas is null) return;
        bool show = !_playing && _onionCheck?.Checked == true;
        _canvas.SetOnionFrames(show && _activeFrame > 0 ? _frames[_activeFrame - 1] : null,
            show && _activeFrame + 1 < _frames.Count ? _frames[_activeFrame + 1] : null);
    }

    private void MoveAnimationFrame(int source, int target)
    {
        if (_playing || _canvas.InteractionInProgress || source < 0 || source >= _frames.Count || target < 0 || target >= _frames.Count || source == target) return;
        RecordStructure();
        var active = _frames[_activeFrame]; var moved = _frames[source];
        _frames.RemoveAt(source); _frames.Insert(target, moved); _activeFrame = _frames.IndexOf(active);
        RefreshAnimationControls(); SetDirty();
    }

    private void SwitchFrame(int index)
    {
        if (index < 0 || index >= _frames.Count || _canvas.InteractionInProgress) return;
        _activeFrame = index;
        RefreshFrame();
    }

    private void RefreshFrame()
    {
        RefreshLayerList();
        ActivateLayer();
        RefreshAnimationControls();
    }

    private void AddAnimationFrame(bool copy)
    {
        if (_playing || _canvas.InteractionInProgress) return;
        int count = copy ? ActiveLayers.Count : 1;
        if (!CanAddFrame(count)) { MessageBox.Show(this, UiText.AnimationLimitReached, UiText.AnimationFramesLabel); return; }
        AnimationFrame frame;
        if (copy)
        {
            var layers = new List<Layer>(ActiveLayers.Count);
            foreach (var source in ActiveLayers)
            {
                var grid = new PixelGrid(ActiveGrid.Width, ActiveGrid.Height);
                grid.Restore(source.Grid.RawPixels);
                var layer = new Layer(source.Name, grid, source.Visible);
                layer.SetHistoryBudget(_historyBudget);
                layers.Add(layer);
            }
            frame = new AnimationFrame(layers, ActiveLayerIndex) { Tag = CurrentFrame.Tag, DurationMs = CurrentFrame.DurationMs };
        }
        else
        {
            frame = CreateBlankFrame(ActiveGrid.Width, ActiveGrid.Height);
        }
        RecordStructure();
        int next = _activeFrame + 1;
        _frames.Insert(next, frame);
        SwitchFrame(next); SetDirty();
    }

    private void DeleteAnimationFrame()
    {
        if (_playing || _canvas.InteractionInProgress) return;
        if (_frames.Count == 1) { MessageBox.Show(this, UiText.AnimationMinOneFrame, UiText.AnimationFramesLabel); return; }
        if (MessageBox.Show(this, UiText.DeleteFrameConfirm, UiText.DeleteFrameTitle, MessageBoxButtons.OKCancel, MessageBoxIcon.Warning) != DialogResult.OK) return;
        DeleteCurrentAnimationFrame();
    }

    private void EditFrameDetails()
    {
        if (_playing || _canvas.InteractionInProgress) return;
        var frame = CurrentFrame;
        using var dialog = new Form
        {
            Text = $"{UiText.FrameDetails} · {UiText.FrameThumbnailLabel(_activeFrame + 1)}", ClientSize = new Size(375, 165),
            FormBorderStyle = FormBorderStyle.FixedDialog, StartPosition = FormStartPosition.CenterParent,
            MaximizeBox = false, MinimizeBox = false, Font = UiText.CreateUiFont(9F),
        };
        var tagLabel = new Label { Text = UiText.FrameTag, AutoSize = true, Location = new Point(13, 16) };
        var tag = new TextBox { Text = frame.Tag ?? string.Empty, MaxLength = AnimationFrame.MaxTagLength, Location = new Point(145, 13), Width = 214, AccessibleName = UiText.FrameTag };
        var useProjectRate = new PixelCheckBox { Text = UiText.FrameUseProjectRate, AutoSize = true, Location = new Point(13, 50), Checked = !frame.DurationMs.HasValue };
        var durationLabel = new Label { Text = UiText.FrameDuration, AutoSize = true, Location = new Point(13, 85) };
        var duration = new NumericUpDown
        {
            Minimum = AnimationFrame.MinDurationMs, Maximum = AnimationFrame.MaxDurationMs,
            Value = frame.DurationMs ?? (int)Math.Round(1000.0 / _fps), Location = new Point(145, 82), Width = 120,
            AccessibleName = UiText.FrameDuration, Enabled = !useProjectRate.Checked,
        };
        useProjectRate.CheckedChanged += (_, _) => duration.Enabled = !useProjectRate.Checked;
        var ok = new PixelButton { Text = UiText.Ok, DialogResult = DialogResult.OK, Location = new Point(178, 122), Size = new Size(86, 30), Tone = PixelButtonTone.Primary };
        var cancel = new PixelButton { Text = UiText.Cancel, DialogResult = DialogResult.Cancel, Location = new Point(273, 122), Size = new Size(86, 30) };
        dialog.Controls.AddRange([tagLabel, tag, useProjectRate, durationLabel, duration, ok, cancel]);
        dialog.AcceptButton = ok;
        dialog.CancelButton = cancel;
        PixelTheme.ApplyThemeTree(dialog);
        DialogLayout.Fixed(dialog);
        if (dialog.ShowDialog(this) == DialogResult.OK && ReferenceEquals(frame, CurrentFrame))
        {
            try { SetCurrentFrameDetails(tag.Text, useProjectRate.Checked ? null : (int)duration.Value); }
            catch (ArgumentException ex) { MessageBox.Show(this, ex.Message, UiText.FrameDetails, MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        }
    }

    internal bool SetCurrentFrameDetails(string? tag, int? durationMs)
    {
        if (_playing || _canvas.InteractionInProgress) return false;
        tag = string.IsNullOrWhiteSpace(tag) ? null : tag.Trim();
        if (!AnimationFrame.ValidDetails(tag, durationMs)) throw new ArgumentException(UiText.FrameDetailsInvalid);
        var frame = CurrentFrame;
        if (frame.Tag == tag && frame.DurationMs == durationMs) return false;
        RecordStructure();
        frame.Tag = tag;
        frame.DurationMs = durationMs;
        RestartPreviewClock();
        SetDirty();
        return true;
    }

    private void DeleteCurrentAnimationFrame()
    {
        RecordStructure();
        foreach (var layer in ActiveLayers) layer.History.Clear();
        _frames.RemoveAt(_activeFrame);
        SwitchFrame(Math.Min(_activeFrame, _frames.Count - 1));
        SetDirty();
    }

    private void ImportAnimationFrame()
    {
        if (_playing || _canvas.InteractionInProgress) return;
        if (!CanAddFrame(1)) { MessageBox.Show(this, UiText.AnimationLimitReached, UiText.AnimationFramesLabel); return; }
        using var dialog = new OpenFileDialog { Filter = UiText.ImportFrameFilter, Title = UiText.ImportFrameDialogTitle };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            if (ImportAnimationFrameFromPath(dialog.FileName)) ShowAlphaNotice();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or OutOfMemoryException or System.Runtime.InteropServices.ExternalException)
        { MessageBox.Show(this, UiText.ImportFrameFailed(ex.Message), UiText.ImportFrameTitle, MessageBoxButtons.OK, MessageBoxIcon.Error); }
    }

    private void ExportSpriteSheet()
    {
        if (_playing || _canvas.InteractionInProgress) return;
        using var options = new Form
        {
            Text = UiText.ExportSpriteSheetTitle,
            ClientSize = new Size(330, 148),
            FormBorderStyle = FormBorderStyle.FixedDialog,
            StartPosition = FormStartPosition.CenterParent,
            MinimizeBox = false,
            MaximizeBox = false,
            Font = UiText.CreateUiFont(9F),
        };
        var label = new Label { Text = UiText.SpriteSheetColumnsLabel, AutoSize = true, Location = new Point(14, 20) };
        var columns = new NumericUpDown { Minimum = 1, Maximum = 64, Value = (int)Math.Ceiling(Math.Sqrt(_frames.Count)), Location = new Point(130, 16), Width = 125, AccessibleName = UiText.SpriteSheetColumnsAccessible };
        var metadata = new PixelCheckBox { Text = UiText.SpriteSheetMetadata, AutoSize = true, Location = new Point(14, 54) };
        var ok = new PixelButton { Text = UiText.Ok, DialogResult = DialogResult.OK, Location = new Point(140, 102), Width = 80, Height = 30, Tone = PixelButtonTone.Primary };
        var cancel = new PixelButton { Text = UiText.Cancel, DialogResult = DialogResult.Cancel, Location = new Point(234, 102), Width = 80, Height = 30 };
        options.Controls.AddRange(new Control[] { label, columns, metadata, ok, cancel }); options.AcceptButton = ok; options.CancelButton = cancel;
        PixelTheme.ApplyThemeTree(options);
        DialogLayout.Fixed(options);
        if (options.ShowDialog(this) != DialogResult.OK) return;
        using var dialog = new SaveFileDialog { Filter = UiText.SpriteSheetFilter, InitialDirectory = OutputPaths.DirectoryPath(".png", animation: true), FileName = "sprite-sheet.png" };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            string metadataPath = SpriteSheetExport.GetMetadataPath(dialog.FileName);
            bool replaceMetadata = metadata.Checked && File.Exists(metadataPath);
            if (replaceMetadata && MessageBox.Show(this, UiText.SpriteSheetMetadataOverwrite(metadataPath),
                UiText.ExportSpriteSheetTitle, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            int scale = _scaleCombo.SelectedIndex >= 0 ? ExportScales[_scaleCombo.SelectedIndex] : 1;
            SpriteSheetExport.Save(dialog.FileName, _frames, (int)columns.Value, scale, overwrite: true,
                writeMetadata: metadata.Checked, fps: _fps, overwriteMetadata: replaceMetadata);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or OverflowException or System.Runtime.InteropServices.ExternalException)
        { MessageBox.Show(this, UiText.SpriteSheetExportFailed(ex.Message), UiText.ExportSpriteSheetTitle, MessageBoxButtons.OK, MessageBoxIcon.Error); }
    }

    /// <summary>逐帧导出 PNG 序列：自动在动画目录下新建唯一子目录，不覆盖既有文件。</summary>
    private void ExportFrameSequence()
    {
        if (_playing || _canvas.InteractionInProgress) return;
        try
        {
            int scale = _scaleCombo.SelectedIndex >= 0 ? ExportScales[_scaleCombo.SelectedIndex] : 1;
            string baseName = Path.GetFileNameWithoutExtension(_projectPath) ?? "pixel-art";
            if (string.IsNullOrWhiteSpace(baseName)) baseName = "pixel-art";
            string root = OutputPaths.DirectoryPath(".png", animation: true);
            string directory = Path.Combine(root, $"{Sanitize(baseName)}-{UiText.SequenceFolderSuffix}-{DateTime.Now:HHmmss}");
            int suffix = 2;
            while (Directory.Exists(directory)) directory = Path.Combine(root, $"{Sanitize(baseName)}-{UiText.SequenceFolderSuffix}-{DateTime.Now:HHmmss}-{suffix++}");
            var result = FrameSequenceExport.Save(directory, "frame", _frames, scale);
            MessageBox.Show(this, UiText.SequenceExportDone(result.FrameCount, result.Width, result.Height, scale, directory), UiText.ExportSequenceTitle, MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or OverflowException or System.Runtime.InteropServices.ExternalException)
        { MessageBox.Show(this, UiText.SequenceExportFailed(ex.Message), UiText.ExportSequenceTitle, MessageBoxButtons.OK, MessageBoxIcon.Error); }

        static string Sanitize(string name)
        {
            foreach (char c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '-');
            return name.Trim().Length == 0 ? "pixel-art" : name.Trim();
        }
    }

    private bool ImportAnimationFrameFromPath(string path)
    {
        if (!Path.IsPathFullyQualified(path)) throw new ArgumentException(UiText.ImportFramePathMustBeAbsolute);
        string ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext is not (".png" or ".jpg" or ".jpeg" or ".bmp")) throw new ArgumentException(UiText.ImportFrameUnsupportedExt);
        if (!CanAddFrame(1)) throw new InvalidOperationException(UiText.AnimationLimitReached);
        using var source = Image.FromFile(path);
        var frame = ImageImport.FrameFromImage(source, ActiveGrid.Width, ActiveGrid.Height, out bool alphaQuantized);
        frame.Layers[0].SetHistoryBudget(_historyBudget);
        RecordStructure();
        int next = _activeFrame + 1; _frames.Insert(next, frame);
        SwitchFrame(next); SetDirty();
        return alphaQuantized;
    }

    /// <summary>
    /// 按累计耗时推进播放帧。定时器只提供时间戳，测试可直接传入固定耗时验证帧切换，
    /// 不依赖 WinForms 定时器与消息泵。
    /// </summary>
    internal void AdvancePlayback(long elapsedMs)
    {
        if (!_playing || elapsedMs <= 0 || _canvas.InteractionInProgress || _frames.Count <= 1) return;
        int index = AnimationClock.FrameIndex(elapsedMs, _fps, _frames, _playStartFrame);
        if (index != _activeFrame) SwitchFrame(index);
    }

    private void ToggleAnimation()
    {
        if (_canvas.InteractionInProgress) return;
        StopPreviewPlayback();
        _playing = !_playing;
        _playButton.Text = _playing ? UiText.FrameStop : UiText.FramePlay;
        if (_playButton is PixelButton pb) pb.Tone = _playing ? PixelButtonTone.Danger : PixelButtonTone.Success;
        _leftSidebar.Enabled = _rightSidebar.Enabled = _commandBar.Enabled = !_playing;
        if (_bottomHandle is not null) _bottomHandle.Enabled = !_playing;
        if (_timeline is not null) _timeline.Enabled = !_playing;
        UpdateOnionSkin();
        _canvas.Editable = !_playing && ActiveLayers[ActiveLayerIndex].Visible;
        UpdateSelectionButtons();
        UpdateLayerButtons();
        if (_playing)
        {
            _playStartFrame = _activeFrame;
            _playClock.Restart();
            _animationTimer.Interval = AnimationClock.PollIntervalMs(_fps, _frames);
            _animationTimer.Start();
        }
        else
        {
            _animationTimer.Stop();
            _playClock.Reset();
        }
        RefreshLivePreview();
    }

    private void TogglePreviewPlayback()
    {
        if (_playing || _frames.Count <= 1)
        {
            StopPreviewPlayback();
            return;
        }
        if (_previewPlaying)
        {
            StopPreviewPlayback();
            return;
        }
        _previewPlaying = true;
        _previewPlayStartFrame = _activeFrame;
        _previewFrameIndex = _activeFrame;
        _previewPlayClock.Restart();
        _previewTimer.Interval = AnimationClock.PollIntervalMs(_fps, _frames);
        _previewTimer.Start();
        RefreshLivePreview();
    }

    private void StopPreviewPlayback()
    {
        if (!_previewPlaying) return;
        _previewPlaying = false;
        _previewTimer.Stop();
        _previewPlayClock.Reset();
        _previewFrameIndex = _activeFrame;
        RefreshLivePreview();
    }

    private void RestartPreviewClock()
    {
        if (!_previewPlaying) return;
        _previewPlayStartFrame = Math.Clamp(_previewFrameIndex, 0, _frames.Count - 1);
        _previewTimer.Interval = AnimationClock.PollIntervalMs(_fps, _frames);
        _previewPlayClock.Restart();
    }

    internal void AdvancePreviewPlayback(long elapsedMs)
    {
        if (!_previewPlaying || _playing || _frames.Count <= 1 || elapsedMs <= 0) return;
        int next = AnimationClock.FrameIndex(elapsedMs, _fps, _frames, _previewPlayStartFrame);
        if (next != _previewFrameIndex)
        {
            _previewFrameIndex = next;
            RefreshLivePreview();
        }
    }

    private bool PreviewUsesOtherFrame => _previewPlaying && !_playing && _previewFrameIndex >= 0 &&
        _previewFrameIndex < _frames.Count && _previewFrameIndex != _activeFrame;

    private void ShowPreviewWindow()
    {
        if (_previewWindow is { IsDisposed: false } existing)
        {
            if (existing.WindowState == FormWindowState.Minimized) existing.WindowState = FormWindowState.Normal;
            existing.Activate();
            return;
        }

        var source = _previewControl!;
        var window = new PreviewWindow(() => source.CurrentBitmap, TogglePreviewPlayback) { Icon = Icon };
        _previewWindow = window;
        window.Disposed += (_, _) => _previewWindow = null;
        window.ApplyLocalization(Font);
        RefreshLivePreview();
        window.Show(this);
    }

    private void RefreshLivePreviewPixels(Rectangle region)
    {
        if (PreviewUsesOtherFrame) return;
        _previewControl?.InvalidatePixels(region);
        _previewWindow?.RefreshPixels(region);
    }

    internal void RefreshLivePreview()
    {
        if (_previewControl is null || _previewInfoLabel is null || _previewModeButton is null || _previewPlayButton is null) return;
        if (_frames.Count <= 1 && _previewPlaying)
        {
            _previewPlaying = false;
            _previewTimer.Stop();
            _previewPlayClock.Reset();
        }

        if (_previewPlaying && _previewFrameIndex >= _frames.Count)
        {
            _previewFrameIndex = _activeFrame;
            RestartPreviewClock();
        }
        if (PreviewUsesOtherFrame)
            _previewControl.ShowFrame(_frames[_previewFrameIndex], ActiveGrid.Width, ActiveGrid.Height);
        else
            _previewControl.ShowLiveFrame();

        string badge = _previewControl.GetScaleBadge(new Size(ActiveGrid.Width, ActiveGrid.Height));
        if (_previewPlaying && !_playing && _frames.Count > 1)
            _previewInfoLabel.Text = $"{badge} · {_previewFrameIndex + 1}/{_frames.Count}";
        else
            _previewInfoLabel.Text = $"{badge} · {ActiveGrid.Width}×{ActiveGrid.Height}";

        _previewModeButton.Text = _previewControl.FitMode ? UiText.PreviewModeFit : UiText.PreviewModeOneToOne;
        if (_previewModeButton is PixelButton modeBtn) modeBtn.Active = _previewControl.FitMode;

        _previewPlayButton.Enabled = _frames.Count > 1 && !_playing;
        _previewWindow?.Sync(new Size(ActiveGrid.Width, ActiveGrid.Height),
            _previewPlaying ? _previewFrameIndex : _activeFrame, _frames.Count, _previewPlaying, _playing);
        _previewPlayButton.Text = _previewPlaying ? "■" : "▶";
        if (_previewPlayButton is PixelButton playBtn)
            playBtn.Tone = _previewPlaying ? PixelButtonTone.Danger : PixelButtonTone.Success;
    }
}
