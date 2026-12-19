namespace PixelCanvas;

public sealed partial class MainForm
{
    private const int AutosaveInterval = 60_000;
    private readonly System.Windows.Forms.Timer _autosaveTimer = new() { Interval = AutosaveInterval };
    private bool _saveAfterInteraction;
    private bool _captureInterrupted;
    private long _canvasChanges;
    private bool _forceCapture;
    private PixelGrid[]? _deferredBuffers;
    private static int _recoveryWarmed;

    private static async Task WarmRecoveryAsync()
    {
        // 只预热采集与历史枚举，不接触用户文档、编辑序号或磁盘。
        var frame = new AnimationFrame([new Layer("warmup", new PixelGrid(1, 1))]);
        frame.Layers[0].History.Commit([0], 0);
        await RecoveryStore.CaptureAsync([frame], ["000000"], 0, 8, static () => true);
    }
    private readonly RecoveryStore _recoveryStore = new();
    private readonly string _recoveryDirectory;
    private string _recoveryId = Guid.NewGuid().ToString("N");
    private string RecoveryPath => Path.Combine(_recoveryDirectory, _recoveryId + ".pxproj");
    private FileStream? _recoveryLock;
    private bool _autosaveRunning;
    private bool _journalWarningShown;

    private void ReportJournalStatus()
    {
        if (!_recoveryStore.JournalUnavailable) { _journalWarningShown = false; return; }
        if (_journalWarningShown || IsDisposed || Disposing) return;
        _journalWarningShown = true;
        MessageBox.Show(this, UiText.IsEnglish
            ? "Your backup was saved without undo history. Check disk space and folder permissions."
            : "恢复副本已保存，但未能保存撤销历史。请检查磁盘空间和目录权限。",
            UiText.AutosaveTitle, MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }
    private bool _autosaveErrorShown;
    private long _editRevision { get => Session.Revision; set => Session.Revision = value; }
    private long _savedRecoveryRevision = -1;

    private void InitializeRecovery()
    {
        try
        {
            Directory.CreateDirectory(_recoveryDirectory);
            _recoveryLock = RecoveryStore.TryLock(RecoveryPath) ?? throw new IOException(UiText.RecoveryUnavailable);
            RecoveryStore.RemoveInterruptedStages(_recoveryDirectory);
            if (_projectPath is null)
            {
                var candidates = RecoveryStore.FindCandidates(_recoveryDirectory, RecoveryPath).ToArray();
                if (candidates.Length > 0) ShowRecoveryList(candidates);
            }
            _autosaveTimer.Start();
            if (Interlocked.Exchange(ref _recoveryWarmed, 1) == 0)
                _ = Task.Run(WarmRecoveryAsync);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, UiText.AutosaveInitFailed(ex.Message), UiText.AutosaveTitle, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private void ShowRecoveryList(IReadOnlyList<RecoveryStore.Candidate> candidates)
    {
        using var dialog = new Form
        {
            Text = UiText.RecoveryPromptTitle, ClientSize = new Size(540, 305),
            FormBorderStyle = FormBorderStyle.FixedDialog, StartPosition = FormStartPosition.CenterParent,
            MaximizeBox = false, MinimizeBox = false, Font = UiText.CreateUiFont(9F),
        };
        var list = new PixelListBox
        {
            Location = new Point(12, 12), Size = new Size(516, 176), AccessibleName = UiText.RecoveryPromptTitle,
        };
        foreach (var candidate in candidates) list.Items.Add(candidate);
        list.SelectedIndex = 0;
        var status = new Label { Location = new Point(12, 195), Size = new Size(516, 57), Text = UiText.RecoveryChoose };
        var restore = new PixelButton { Text = UiText.RecoveryOpen, Location = new Point(313, 262), Size = new Size(103, 30), Tone = PixelButtonTone.Primary };
        var later = new PixelButton { Text = UiText.RecoveryLater, Location = new Point(425, 262), Size = new Size(103, 30), DialogResult = DialogResult.Cancel };
        list.SelectedIndexChanged += (_, _) => restore.Enabled = list.SelectedIndex >= 0;
        restore.Click += (_, _) =>
        {
            if (list.SelectedItem is not RecoveryStore.Candidate candidate) return;
            string? error = RestoreRecovery(candidate);
            if (error is null) { dialog.DialogResult = DialogResult.OK; return; }
            int index = list.SelectedIndex;
            list.Items.RemoveAt(index);
            list.SelectedIndex = Math.Min(index, list.Items.Count - 1);
            status.Text = UiText.RecoveryFailed(error);
        };
        dialog.Controls.AddRange([list, status, restore, later]);
        dialog.AcceptButton = restore;
        dialog.CancelButton = later;
        PixelTheme.ApplyThemeTree(dialog);
        DialogLayout.Fixed(dialog);
        dialog.ShowDialog(this);
    }

    private string? RestoreRecovery(RecoveryStore.Candidate candidate)
    {
        FileStream? lease = RecoveryStore.TryLock(candidate.Path);
        if (lease is null) return UiText.RecoveryUnavailable;
        try
        {
            var result = ProjectFile.TryLoad(candidate.Path, out string error);
            if (result is null) return error;

            ApplyDocument(result, path: null, fingerprint: null, undoPath: Path.ChangeExtension(candidate.Path, ".undo"));
            // Adopt the existing pair so it survives a second crash before the next autosave.
            _recoveryStore.InvalidatePendingWrite();
            ReleaseRecoveryLease();
            _recoveryId = Path.GetFileNameWithoutExtension(candidate.Path);
            _recoveryLock = lease;
            lease = null;
            _savedRecoveryRevision = _editRevision;
            return null;
        }
        finally { lease?.Dispose(); }
    }

    private void DeferAutosave()
    {
        _saveAfterInteraction = _canvas.InteractionInProgress;
        _autosaveTimer.Interval = 250; // 非绘制交互也能在结束后补存。
    }

    private async Task AutosaveAsync()
    {
        if (_autosaveRunning || IsDisposed || Disposing || _recoveryLock is null) return;
        bool catchUp = _autosaveTimer.Interval != AutosaveInterval;
        _autosaveTimer.Interval = AutosaveInterval;
        _saveAfterInteraction = false;
        if (!_dirty || _savedRecoveryRevision == _editRevision) return;
        if (_canvas.InteractionInProgress) { DeferAutosave(); return; }
        _autosaveRunning = true;
        long epoch = _recoveryStore.Epoch;
        bool Current() => !IsDisposed && !Disposing && _dirty && _recoveryStore.Epoch == epoch;
        try
        {
            string path = RecoveryPath;
            var buffers = _deferredBuffers ?? await RecoveryStore.PrepareAsync(_frames);
            _deferredBuffers = null;
            if (!Current()) return;
            if (_canvas.InteractionInProgress)
            {
                // 保留未发布的目标页。下次抬笔重新复制，不反复等待后台分配。
                _deferredBuffers = buffers;
                DeferAutosave();
                return;
            }

            long revision = _editRevision;
            // 补存先固定当前画布及历史。只容许同一画布上的像素事件，切换目标或其他编辑均作废。
            long changes = _canvasChanges, target = _canvas.GridVersion;
            bool retry = _captureInterrupted && !_forceCapture && buffers is not null;
            bool Valid() => Current() && (retry
                ? target == _canvas.GridVersion && _editRevision - revision == _canvasChanges - changes
                : !_canvas.InteractionInProgress && _editRevision == revision);
            var snapshot = await RecoveryStore.CopyAsync(_frames, _palette, _activeFrame, _fps,
                Valid, buffers, allowYield: !_captureInterrupted || retry, freeze: retry ? ActiveGrid : null);
            if (!Current()) return;
            if (snapshot is null)
            {
                // 连续切帧或结构编辑也打断补存时，保留一次不可分片的兜底，避免无限推迟。
                // 只有分片失效且画布未切换时才复用私有缓冲。下轮逐层验证尺寸并覆盖全部像素。
                if (!Valid() && target == _canvas.GridVersion && _editRevision - revision == _canvasChanges - changes)
                    _deferredBuffers = buffers;
                _forceCapture = retry;
                _captureInterrupted = true;
                DeferAutosave();
                return;
            }
            _captureInterrupted = _forceCapture = false;
            if (await Task.Run(() => _recoveryStore.Write(path, snapshot, epoch)) && _recoveryStore.Epoch == epoch)
            {
                ReportJournalStatus();
                _savedRecoveryRevision = revision;
                _autosaveErrorShown = false;
                // 写入中累积的新修改合并为一次后续保存，不逐笔启动后台任务。
                if (catchUp || _editRevision != revision) _autosaveTimer.Interval = 1000;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or OutOfMemoryException)
        {
            if (!IsDisposed && !Disposing && _recoveryStore.Epoch == epoch) ShowAutosaveError(ex);
        }
        finally { _autosaveRunning = false; }
    }

    // Installation needs a durable copy of the current edit before the process can exit.
    private bool SaveRecovery()
    {
        if (!_dirty) return true;
        if (_canvas.InteractionInProgress || _recoveryLock is null) return false;
        _recoveryStore.InvalidatePendingWrite();
        try
        {
            var snapshot = RecoveryStore.Capture(_frames, _palette, _activeFrame, _fps);
            if (!_recoveryStore.Write(RecoveryPath, snapshot, _recoveryStore.Epoch)) return false;
            ReportJournalStatus();
            _savedRecoveryRevision = _editRevision;
            _autosaveErrorShown = false;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or OutOfMemoryException)
        {
            ShowAutosaveError(ex);
            return false;
        }
    }

    private void ShowAutosaveError(Exception error)
    {
        if (_autosaveErrorShown) return;
        _autosaveErrorShown = true;
        MessageBox.Show(this, UiText.AutosaveFailed(error.Message), UiText.AutosaveTitle, MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }

    private void DeleteOwnRecovery()
    {
        _recoveryStore.InvalidatePendingWrite();
        _deferredBuffers = null;
        _saveAfterInteraction = _captureInterrupted = _forceCapture = false;
        _autosaveTimer.Interval = AutosaveInterval;
        _savedRecoveryRevision = -1;
        if (_recoveryLock is null) return;
        AtomicFile.TryDelete(RecoveryPath);
        AtomicFile.TryDelete(Path.ChangeExtension(RecoveryPath, ".undo"));
    }

    private void ReleaseRecoveryLease()
    {
        if (_recoveryLock is null) return;
        _recoveryLock.Dispose();
        _recoveryLock = null;
        AtomicFile.TryDelete(Path.ChangeExtension(RecoveryPath, ".lock"));
    }

    private void CloseRecovery()
    {
        DeleteOwnRecovery();
        ReleaseRecoveryLockOnly();
    }

    private void ReleaseRecoveryLockOnly()
    {
        _deferredBuffers = null;
        _autosaveTimer.Stop();
        _animationTimer.Stop();
        _recoveryStore.InvalidatePendingWrite();
        ReleaseRecoveryLease();
    }
}
