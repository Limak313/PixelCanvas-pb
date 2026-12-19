namespace PixelCanvas;

public sealed partial class MainForm
{
    private static ProjectStorage Storage => new(UiText.ProjectChangedExternally,
        UiText.ProjectVerifyAfterSaveFailed, UiText.ProjectFileTooLarge(ProjectFile.MaxFileBytes / 1024 / 1024),
        UiText.ProjectChangedWhileReading);

    // ---------- 工程保存 / 载入 ----------

    private void SaveProject() => TrySaveProject();

    private void SaveProjectAs() => TrySaveProject(saveAs: true);

    private bool TrySaveProject(bool saveAs = false)
    {
        string? path = _projectPath;
        byte[]? expected = _projectFingerprint;
        if (saveAs || path is null)
        {
            using var dialog = new SaveFileDialog
            {
                Filter = UiText.ProjectFileFilter,
                InitialDirectory = OutputPaths.DirectoryPath(".pxproj", _frames.Count > 1),
                FileName = path is null ? UiText.DefaultProjectFileName : Path.GetFileName(path),
            };
            if (dialog.ShowDialog(this) != DialogResult.OK) return false;
            path = dialog.FileName;
            try { expected = Storage.Fingerprint(path); }
            catch (Exception ex)
            {
                MessageBox.Show(this, UiText.CannotCheckTargetFile(ex.Message), UiText.SaveProjectTitle, MessageBoxButtons.OK, MessageBoxIcon.Error);
                return false;
            }
        }
        try
        {
            SaveBoundProject(path, expected);
            return true;
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, UiText.SaveFailed(ex.Message), UiText.SaveProjectTitle, MessageBoxButtons.OK, MessageBoxIcon.Error);
            return false;
        }
    }

    private void SaveBoundProject(string path, byte[]? expected)
    {
        if (string.Equals(Path.GetFullPath(path), Path.GetFullPath(RecoveryPath), StringComparison.OrdinalIgnoreCase))
            throw new IOException(UiText.RecoveryTargetConflict);
        var digest = Storage.PublishProject(path, expected, stage => WriteDocument(stage, overwrite: false));
        Session.Bind(path, digest);
        DeleteOwnRecovery();
        UpdateTitle();
        RecordRecentProject(path);
    }

    private void WriteDocument(string path, bool overwrite) =>
        Document.Write(path, overwrite);

    private void OpenProject()
    {
        using var dlg = new OpenFileDialog
        {
            Filter = UiText.ProjectFileFilter,
        };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        OpenProjectFromPath(dlg.FileName, confirmDiscard: true, showErrors: true);
    }

    internal bool OpenProjectFromPath(string path, bool confirmDiscard = true, bool showErrors = true)
    {
        if (ActorProject.IsActor(path))
        {
            try { new ActorStudio(path).Show(this); return true; }
            catch (Exception e) { if (showErrors) MessageBox.Show(this, e.Message); return false; }
        }
        if (confirmDiscard && _dirty)
        {
            var choice = MessageBox.Show(this, UiText.UnsavedChangesPrompt, UiText.OpenProjectTitle,
                MessageBoxButtons.YesNoCancel, MessageBoxIcon.Warning);
            if (choice == DialogResult.Cancel) return false;
            if (choice == DialogResult.Yes && !TrySaveProject()) return false;
        }

        string fullPath = Path.GetFullPath(path);
        (ProjectFile.LoadResult Project, byte[] Fingerprint) loaded;
        try { loaded = Storage.ReadProjectChecked(fullPath); }
        catch (Exception ex)
        {
            if (showErrors)
            {
                var (message, icon) = ex switch
                {
                    ProjectStorage.ProjectChangedWhileReadingException => (ex.Message, MessageBoxIcon.Warning),
                    InvalidDataException => (UiText.CannotOpenProject(ex.Message), MessageBoxIcon.Error),
                    _ => (UiText.CannotInspectProject(ex.Message), MessageBoxIcon.Error),
                };
                MessageBox.Show(this, message, UiText.OpenProjectTitle, MessageBoxButtons.OK, icon);
            }
            return false;
        }
        ApplyLoadedProject(loaded.Project, fullPath, loaded.Fingerprint);
        return true;
    }

    private void ApplyLoadedProject(ProjectFile.LoadResult result, string path, byte[] fingerprint)
    {
        DeleteOwnRecovery();
        ApplyDocument(result, path, fingerprint);
        RecordRecentProject(path);
    }

    private void ApplyDocument(ProjectFile.LoadResult result, string? path, byte[]? fingerprint, string? undoPath = null)
    {
        StopPreviewPlayback();
        Session.Load(result, path, fingerprint);
        _previewFrameIndex = _previewPlayStartFrame = _activeFrame;
        _animationTimer.Interval = AnimationClock.PollIntervalMs(_fps, _frames);
        if (undoPath is not null && result.RecoveryGeneration is { } generation)
            UndoJournal.TryLoad(undoPath, _frames, out _, generation);
        _manualZoom = false;
        SetCurrentColor(Argb.FromRgbHex(_palette[0]));
        RebuildPaletteUi();
        RefreshCanvasSize();
        UpdateTitle();
    }
}
