using System.Drawing;
using System.Windows.Forms;

namespace PixelCanvas;

/// <summary>主窗口界面偏好持久化与最近工程列表管理。</summary>
public sealed partial class MainForm
{
    private Rectangle _lastNormalBounds;
    private List<string> _recentProjects = new();

    private void TrackNormalWindowBounds()
    {
        if (!Visible || _immersive || WindowState != FormWindowState.Normal) return;
        if (Bounds.Width < MinimumSize.Width || Bounds.Height < MinimumSize.Height) return;
        _lastNormalBounds = Bounds;
    }

    private void LoadAndApplyPreferences()
    {
        if (_preferencesRoot is null) return;
        ApplyUiPreferences(UiPreferencesFile.Load(_preferencesRoot));
        _recentProjects = RecentProjectsFile.Load(_preferencesRoot);
    }

    internal void ApplyUiPreferences(UiPreferences prefs)
    {
        _placementCombo.SelectedIndex = prefs.CenterCanvas ? 1 : 0;
        _gridCheck.Checked = prefs.ShowGrid;

        int scaleIndex = Array.IndexOf(ExportScales, prefs.ExportScale);
        if (scaleIndex >= 0 && scaleIndex < _scaleCombo.Items.Count)
            _scaleCombo.SelectedIndex = scaleIndex;

        _referenceVisible.Checked = prefs.ShowReference;
        _referenceOpacity.Value = Math.Clamp(prefs.ReferenceOpacity, (int)_referenceOpacity.Minimum, (int)_referenceOpacity.Maximum);
        if (_onionCheck is not null) _onionCheck.Checked = prefs.OnionSkin;

        _setLeftVisible(prefs.LeftSidebarVisible);
        _setRightVisible(prefs.RightSidebarVisible);
        _setBottomVisible(prefs.BottomBarVisible);

        var workingAreas = Screen.AllScreens
            .Select(s => new ScreenRect(s.WorkingArea.X, s.WorkingArea.Y, s.WorkingArea.Width, s.WorkingArea.Height))
            .ToArray();
        UiWindowBounds? resolved = UiPreferencesFile.ResolveWindowBounds(
            prefs.WindowBounds,
            workingAreas,
            MinimumSize.Width,
            MinimumSize.Height);
        if (resolved is { } b)
        {
            StartPosition = FormStartPosition.Manual;
            Bounds = new Rectangle(b.X, b.Y, b.Width, b.Height);
            _lastNormalBounds = Bounds;
        }
        if (prefs.WindowMaximized) WindowState = FormWindowState.Maximized;
    }

    internal UiPreferences CaptureUiPreferences(UiLanguagePreference language)
    {
        bool maximized = _immersive
            ? _previousWindowState == FormWindowState.Maximized
            : WindowState == FormWindowState.Maximized;

        Rectangle candidate = Rectangle.Empty;
        if (!_immersive && WindowState == FormWindowState.Normal)
            candidate = Bounds;
        else if (_lastNormalBounds.Width >= MinimumSize.Width && _lastNormalBounds.Height >= MinimumSize.Height)
            candidate = _lastNormalBounds;
        else if (RestoreBounds.Width >= MinimumSize.Width && RestoreBounds.Height >= MinimumSize.Height)
            candidate = RestoreBounds;

        UiWindowBounds? windowBounds = candidate.Width >= MinimumSize.Width && candidate.Height >= MinimumSize.Height
            ? new UiWindowBounds(candidate.X, candidate.Y, candidate.Width, candidate.Height)
            : null;

        bool leftVisible = _immersive
            ? _leftWasVisible
            : (Visible ? _leftSidebar.Visible : (_leftHandle is PixelEdgeToggle lt && lt.PanelVisible));
        bool rightVisible = _immersive
            ? _rightWasVisible
            : (Visible ? _rightSidebar.Visible : (_rightHandle is PixelEdgeToggle rt && rt.PanelVisible));
        bool bottomVisible = _immersive
            ? _bottomWasVisible
            : (Visible ? _animationBar.Visible : (_bottomHandle is PixelEdgeToggle bt && bt.PanelVisible));

        int exportScale = _scaleCombo.SelectedIndex >= 0 && _scaleCombo.SelectedIndex < ExportScales.Length
            ? ExportScales[_scaleCombo.SelectedIndex]
            : UiPreferencesFile.DefaultExportScale;

        return new UiPreferences(
            Language: language,
            WindowBounds: windowBounds,
            WindowMaximized: maximized,
            LeftSidebarVisible: leftVisible,
            RightSidebarVisible: rightVisible,
            BottomBarVisible: bottomVisible,
            CenterCanvas: _centerCanvas,
            ShowGrid: _gridCheck.Checked,
            ExportScale: exportScale,
            ShowReference: _referenceVisible.Checked,
            ReferenceOpacity: (int)_referenceOpacity.Value,
            OnionSkin: _onionCheck?.Checked == true);
    }

    internal void SaveUiPreferences()
    {
        if (_preferencesRoot is null) return;
        try
        {
            UiPreferencesFile.Update(_preferencesRoot, current => CaptureUiPreferences(current.Language));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { }
    }

    internal void RecordRecentProject(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        try
        {
            string fullPath = Path.GetFullPath(path);
            string recoveryRoot = Path.GetFullPath(_recoveryDirectory)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (fullPath.StartsWith(recoveryRoot, StringComparison.OrdinalIgnoreCase)) return;

            _recentProjects = RecentProjects.Add(_recentProjects, fullPath);
            if (_preferencesRoot is not null)
                _recentProjects = RecentProjectsFile.Record(_preferencesRoot, fullPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or PathTooLongException) { }
    }

    internal void RebuildRecentProjectsMenu()
    {
        if (_recentMenu is null) return;
        if (_preferencesRoot is not null)
            _recentProjects = RecentProjectsFile.Load(_preferencesRoot);

        while (_recentMenu.Items.Count > 0)
        {
            ToolStripItem old = _recentMenu.Items[0];
            _recentMenu.Items.RemoveAt(0);
            old.Dispose();
        }

        if (_recentProjects.Count == 0)
        {
            _recentMenu.Items.Add(new ToolStripMenuItem(UiText.RecentProjectsEmpty) { Enabled = false });
            return;
        }

        for (int i = 0; i < _recentProjects.Count; i++)
        {
            string projectPath = _recentProjects[i];
            var item = new ToolStripMenuItem(PopupLayout.RecentLabel(i, _recentProjects, _recentMenu.Font, Screen.GetWorkingArea(_recentButton).Width))
            {
                ToolTipText = projectPath,
                Tag = projectPath,
            };
            item.Click += (_, _) => OpenRecentProject(projectPath, showErrors: true);
            _recentMenu.Items.Add(item);
        }

        _recentMenu.Items.Add(new ToolStripSeparator());
        var clearItem = new ToolStripMenuItem(UiText.RecentProjectsClear);
        clearItem.Click += (_, _) => ClearRecentProjects();
        _recentMenu.Items.Add(clearItem);
    }

    private void ShowRecentProjectsMenu()
    {
        if (_playing || _canvas.InteractionInProgress || _recentMenu is null || _openButton is null) return;
        RebuildRecentProjectsMenu();
        _recentMenu.Show(_openButton, new Point(0, _openButton.Height));
    }

    internal bool OpenRecentProject(string path, bool showErrors = true)
    {
        if (_playing || _canvas.InteractionInProgress || string.IsNullOrWhiteSpace(path)) return false;
        if (!File.Exists(path))
        {
            _recentProjects = RecentProjects.Remove(_recentProjects, path);
            if (_preferencesRoot is not null)
            {
                try { _recentProjects = RecentProjectsFile.Remove(_preferencesRoot, path); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { }
            }
            if (showErrors)
                MessageBox.Show(this, UiText.RecentProjectMissing(path), UiText.OpenProjectTitle, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }
        return OpenProjectFromPath(path, confirmDiscard: true, showErrors: showErrors);
    }

    internal void ClearRecentProjects()
    {
        _recentProjects.Clear();
        if (_preferencesRoot is null) return;
        try { RecentProjectsFile.Clear(_preferencesRoot); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { }
    }
}
