using System.Drawing;
using System.Windows.Forms;

namespace PixelCanvas;

public sealed partial class MainForm
{
    private readonly System.Windows.Forms.Timer _animationTimer = new();
    private readonly StructureUndo _structureUndo = new();
    private FrameTimeline? _timeline;
    private CheckBox? _onionCheck;
    private NumericUpDown _fpsControl = null!;
    private Button _playButton = null!;
    private Control _animationBar = null!;

    private void SyncCurrentFrame()
    {
        if (_frames.Count == 0) return;
        _frames[_activeFrame].Layers = _layers;
        _frames[_activeFrame].ActiveLayer = _activeLayer;
    }

    private bool CanAddFrame(int layerCount)
    {
        long pixels = _frames.Sum(f => (long)f.Layers.Count * _grid.Width * _grid.Height);
        return _frames.Count < ProjectFile.MaxFrames && pixels + (long)layerCount * _grid.Width * _grid.Height <= ProjectFile.MaxAnimationPixels;
    }

    /// <summary>当前结构（帧与图层）的快照（先把正在编辑的图层引用同步回当前帧）。</summary>
    private StructureUndo.Snapshot CaptureStructure()
    {
        SyncCurrentFrame();
        return _structureUndo.Capture(_frames, _activeFrame);
    }

    /// <summary>记录一次结构改动之前的快照；结构改动属于新动作，所有重做同时失效。</summary>
    private void RecordStructure() => CommitStructure(CaptureStructure());

    private void CommitStructure(StructureUndo.Snapshot before)
    {
        _structureUndo.Commit(before);
        foreach (var frame in _frames) foreach (var layer in frame.Layers) layer.History.ClearRedo();
        UpdateUndoButtons();
    }

    /// <summary>把帧与图层结构恢复到快照状态，并重建画布、图层列表与时间轴绑定。</summary>
    private void RestoreStructureSnapshot(StructureUndo.Snapshot snapshot)
    {
        var frames = _structureUndo.Restore(snapshot);
        _frames = frames.ToList();
        _activeFrame = Math.Clamp(snapshot.ActiveFrame, 0, _frames.Count - 1);
        _layers = _frames[_activeFrame].Layers;
        _activeLayer = Math.Clamp(_frames[_activeFrame].ActiveLayer, 0, _layers.Count - 1);
        _grid = _layers[_activeLayer].Grid;
        _canvas.Layers = _layers;
        _canvas.Editable = !_playing && _layers[_activeLayer].Visible;
        _canvas.SetGrid(_grid);
        _canvas.RefreshFromData();
        RefreshLayerList(); UpdateUndoButtons(); UpdateStatus(); RefreshAnimationControls(); SetDirty();
    }

    private Control BuildAnimationBar()
    {
        var root = new Panel { Dock = DockStyle.Bottom, Height = 144, BackColor = PixelTheme.ChromeBg };
        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 44, BackColor = PixelTheme.SidebarBg, Padding = new Padding(10, 6, 6, 4), WrapContents = false, AutoScroll = true };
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
        Add(() => UiText.FrameSpriteSheet, () => UiText.FrameSpriteSheetTip, ExportSpriteSheet, 76);
        Add(() => UiText.FrameSequence, () => UiText.FrameSequenceTip, ExportFrameSequence, 98);
        Add(() => "←", () => UiText.FrameMoveLeftTip, () => MoveAnimationFrame(_activeFrame, _activeFrame - 1), 36);
        Add(() => "→", () => UiText.FrameMoveRightTip, () => MoveAnimationFrame(_activeFrame, _activeFrame + 1), 36);
        _playButton = Add(() => _playing ? UiText.FrameStop : UiText.FramePlay, () => UiText.FramePlayTip, ToggleAnimation, 72, PixelButtonTone.Success);
        _onionCheck = new PixelCheckBox { AutoSize = true, MinimumSize = new Size(0, 30), Margin = new Padding(8, 0, 10, 0), ForeColor = PixelTheme.TextPrimary };
        _onionCheck.CheckedChanged += (_, _) => UpdateOnionSkin();
        bar.Controls.Add(_onionCheck);
        var fpsLabel = new Label { AutoSize = true, MinimumSize = new Size(0, 30), Margin = new Padding(0, 0, 6, 0), ForeColor = PixelTheme.TextSecondary, TextAlign = ContentAlignment.MiddleLeft };
        bar.Controls.Add(fpsLabel);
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
            _animationTimer.Interval = AnimationClock.PollIntervalMs(_fps);
            if (_playing) { _playStartFrame = _activeFrame; _playClock.Restart(); }   // 播放中改帧率：从当前帧重新计时，避免按旧速率跳到远处
            SetDirty();
        };
        bar.Controls.Add(_fpsControl);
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
        UpdateOnionSkin();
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
        SyncCurrentFrame();
        _activeFrame = index;
        _layers = _frames[index].Layers;
        _activeLayer = _frames[index].ActiveLayer;
        _grid = _layers[_activeLayer].Grid;
        _canvas.Layers = _layers;
        _canvas.Editable = !_playing && _layers[_activeLayer].Visible;
        _canvas.SetGrid(_grid);
        RefreshLayerList(); UpdateUndoButtons(); UpdateStatus(); RefreshAnimationControls();
    }

    private void AddAnimationFrame(bool copy)
    {
        if (_playing || _canvas.InteractionInProgress) return;
        SyncCurrentFrame();
        int count = copy ? _layers.Count : 1;
        if (!CanAddFrame(count)) { MessageBox.Show(this, UiText.AnimationLimitReached, UiText.AnimationFramesLabel); return; }
        var layers = new List<Layer>();
        if (copy)
        {
            foreach (var source in _layers)
            {
                var grid = new PixelGrid(_grid.Width, _grid.Height); grid.Restore(source.Grid.Snapshot());
                var layer = new Layer(source.Name, grid, source.Visible); layer.SetHistoryBudget(_historyBudget); layers.Add(layer);
            }
        }
        else { var layer = new Layer(UiText.DefaultLayerName(1), new PixelGrid(_grid.Width, _grid.Height)); layer.SetHistoryBudget(_historyBudget); layers.Add(layer); }
        RecordStructure();
        int next = _activeFrame + 1;
        _frames.Insert(next, new AnimationFrame(layers, copy ? _activeLayer : 0));
        SwitchFrame(next); SetDirty();
    }

    private void DeleteAnimationFrame()
    {
        if (_playing || _canvas.InteractionInProgress) return;
        if (_frames.Count == 1) { MessageBox.Show(this, UiText.AnimationMinOneFrame, UiText.AnimationFramesLabel); return; }
        if (MessageBox.Show(this, UiText.DeleteFrameConfirm, UiText.DeleteFrameTitle, MessageBoxButtons.OKCancel, MessageBoxIcon.Warning) != DialogResult.OK) return;
        DeleteCurrentAnimationFrame();
    }

    private void DeleteCurrentAnimationFrame()
    {
        RecordStructure();
        foreach (var layer in _layers) layer.History.Clear();
        _frames.RemoveAt(_activeFrame);
        int next = Math.Min(_activeFrame, _frames.Count - 1);
        // 当前帧已删除，不能再将旧图层同步到新位置。
        _activeFrame = next; _layers = _frames[next].Layers; _activeLayer = _frames[next].ActiveLayer;
        _grid = _layers[_activeLayer].Grid; _canvas.Layers = _layers; _canvas.Editable = _layers[_activeLayer].Visible;
        _canvas.SetGrid(_grid); RefreshLayerList(); UpdateUndoButtons(); UpdateStatus(); RefreshAnimationControls(); SetDirty();
    }

    private void ImportAnimationFrame()
    {
        if (_playing || _canvas.InteractionInProgress) return;
        if (!CanAddFrame(1)) { MessageBox.Show(this, UiText.AnimationLimitReached, UiText.AnimationFramesLabel); return; }
        using var dialog = new OpenFileDialog { Filter = UiText.ImportFrameFilter, Title = UiText.ImportFrameDialogTitle };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            ImportAnimationFrameFromPath(dialog.FileName);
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
            ClientSize = new Size(300, 115),
            FormBorderStyle = FormBorderStyle.FixedDialog,
            StartPosition = FormStartPosition.CenterParent,
            MinimizeBox = false,
            MaximizeBox = false,
            Font = UiText.CreateUiFont(9F),
        };
        var label = new Label { Text = UiText.SpriteSheetColumnsLabel, AutoSize = true, Location = new Point(14, 20) };
        var columns = new NumericUpDown { Minimum = 1, Maximum = 64, Value = (int)Math.Ceiling(Math.Sqrt(_frames.Count)), Location = new Point(130, 16), Width = 125, AccessibleName = UiText.SpriteSheetColumnsAccessible };
        var ok = new PixelButton { Text = UiText.Ok, DialogResult = DialogResult.OK, Location = new Point(84, 66), Width = 80, Height = 30, Tone = PixelButtonTone.Primary };
        var cancel = new PixelButton { Text = UiText.Cancel, DialogResult = DialogResult.Cancel, Location = new Point(178, 66), Width = 80, Height = 30 };
        options.Controls.AddRange(new Control[] { label, columns, ok, cancel }); options.AcceptButton = ok; options.CancelButton = cancel;
        PixelTheme.ApplyThemeTree(options);
        if (options.ShowDialog(this) != DialogResult.OK) return;
        using var dialog = new SaveFileDialog { Filter = UiText.SpriteSheetFilter, InitialDirectory = OutputPaths.DirectoryPath(".png", animation: true), FileName = "sprite-sheet.png" };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            SyncCurrentFrame();
            int scale = _scaleCombo.SelectedIndex >= 0 ? ExportScales[_scaleCombo.SelectedIndex] : 1;
            SpriteSheetExport.Save(dialog.FileName, _frames, (int)columns.Value, scale, overwrite: true);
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
            SyncCurrentFrame();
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

    private void ImportAnimationFrameFromPath(string path)
    {
        if (!Path.IsPathFullyQualified(path)) throw new ArgumentException(UiText.ImportFramePathMustBeAbsolute);
        string ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext is not (".png" or ".jpg" or ".jpeg" or ".bmp")) throw new ArgumentException(UiText.ImportFrameUnsupportedExt);
        if (!CanAddFrame(1)) throw new InvalidOperationException(UiText.AnimationLimitReached);
        using var source = Image.FromFile(path);
        var frame = ImageImport.FrameFromImage(source, _grid.Width, _grid.Height);
        SyncCurrentFrame();
        frame.Layers[0].SetHistoryBudget(_historyBudget);
        RecordStructure();
        int next = _activeFrame + 1; _frames.Insert(next, frame);
        SwitchFrame(next); SetDirty();
    }

    /// <summary>
    /// 按累计耗时推进播放帧。定时器只提供时间戳，测试可直接传入固定耗时验证帧切换，
    /// 不依赖 WinForms 定时器与消息泵。
    /// </summary>
    internal void AdvancePlayback(long elapsedMs)
    {
        if (!_playing || elapsedMs <= 0 || _canvas.InteractionInProgress || _frames.Count <= 1) return;
        int index = AnimationClock.FrameIndex(elapsedMs, _fps, _frames.Count, _playStartFrame);
        if (index != _activeFrame) SwitchFrame(index);
    }

    private void ToggleAnimation()
    {
        if (_canvas.InteractionInProgress) return;
        _playing = !_playing;
        _playButton.Text = _playing ? UiText.FrameStop : UiText.FramePlay;
        if (_playButton is PixelButton pb) pb.Tone = _playing ? PixelButtonTone.Danger : PixelButtonTone.Success;
        _leftSidebar.Enabled = _rightSidebar.Enabled = _commandBar.Enabled = !_playing;
        if (_bottomHandle is not null) _bottomHandle.Enabled = !_playing;
        if (_timeline is not null) _timeline.Enabled = !_playing;
        UpdateOnionSkin();
        _canvas.Editable = !_playing && _layers[_activeLayer].Visible;
        if (_playing)
        {
            _playStartFrame = _activeFrame;
            _playClock.Restart();
            _animationTimer.Interval = AnimationClock.PollIntervalMs(_fps);
            _animationTimer.Start();
        }
        else
        {
            _animationTimer.Stop();
            _playClock.Reset();
        }
    }
}
