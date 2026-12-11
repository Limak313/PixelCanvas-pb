using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Security.Cryptography;
using System.Windows.Forms;

namespace PixelCanvas;

/// <summary>主窗口：界面布局与交互编排（工具 / 调色板 / 尺寸 / 工程 / 导出）。</summary>
public sealed partial class MainForm : Form
{
    // ---------- 界面控件字段 ----------
    private ListBox _layerList = null!;

    private CanvasControl _canvas = null!;
    private Panel _canvasPanel = null!;
    private Panel _leftSidebar = null!, _rightSidebar = null!;
    private Panel _leftDock = null!, _rightDock = null!, _bottomDock = null!;
    private Control _leftHandle = null!, _rightHandle = null!, _bottomHandle = null!, _commandBar = null!, _statusBar = null!;
    private CheckBox _referenceVisible = null!;
    private NumericUpDown _referenceOpacity = null!;
    private ComboBox _sizeCombo = null!;
    private Label _sizeLabel = null!;
    private Button _resizeCanvasButton = null!;
    private bool _updatingSize;
    private NumericUpDown _brushSize = null!;
    private CheckBox _shapeFilledCheck = null!;
    private CheckBox _mirrorHCheck = null!, _mirrorVCheck = null!, _gridCheck = null!;
    private Button _undoButton = null!, _redoButton = null!;
    private Button _copyButton = null!, _cutButton = null!, _deleteSelectionButton = null!, _deselectButton = null!;
    private Button _flipHButton = null!, _flipVButton = null!, _rotateCcwButton = null!, _rotateCwButton = null!, _rotate180Button = null!, _scaleSelectionButton = null!;
    private Button _mergeDownButton = null!;
    private Button _openButton = null!, _recentButton = null!;
    private ContextMenuStrip? _recentMenu;
    private Action<bool> _setLeftVisible = null!, _setRightVisible = null!, _setBottomVisible = null!;
    private readonly string? _initialProjectPath;
    private readonly string? _preferencesRoot;
    private readonly ToolTip _toolTip = new();
    private readonly Dictionary<ToolKind, Button> _toolButtons = new();
    private FlowLayoutPanel _paletteFlow = null!;
    private Panel _colorPreview = null!;
    private readonly List<Button> _swatches = new();
    private ComboBox _scaleCombo = null!;
    private ComboBox _placementCombo = null!;
    private Label? _statusText, _statusHint;
    private readonly System.Windows.Forms.Timer _alphaNoticeTimer = new() { Interval = 6500 };
    private Panel _gradientPreview = null!;
    private Bitmap? _brandIcon;
    private SidebarWheelFilter? _sidebarWheelFilter;

    private static readonly int[] PresetSizes = { 8, 16, 32, 64, 128, 256, 512 };
    private static readonly int[] ExportScales = { 1, 2, 4, 8, 16 };

    public MainForm(int width = 32, int height = 32, string? initialProjectPath = null)
        : this(width, height, initialProjectPath, preferencesRoot: null)
    {
    }

    internal MainForm(int width, int height, string? initialProjectPath, string? preferencesRoot, string? recoveryDirectory = null)
    {
        _initialProjectPath = string.IsNullOrWhiteSpace(initialProjectPath) ? null : initialProjectPath;
        _preferencesRoot = string.IsNullOrWhiteSpace(preferencesRoot) ? null : preferencesRoot;
        _recoveryDirectory = recoveryDirectory ?? AppPaths.RecoveryRoot;
        _palette = new List<string>(Palettes.Db32);
        _currentColor = Argb.FromRgb(0x000000);
        _frames.Add(CreateBlankFrame(width, height));

        Text = TitleText();
        ClientSize = new Size(1280, 720);
        MinimumSize = new Size(960, 600);
        StartPosition = FormStartPosition.CenterScreen;
        KeyPreview = true;
        try
        {
            Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        }
        catch { /* 图标提取失败时保留默认窗体图标 */ }
        Font = UiText.CreateUiFont(9F);
        BackColor = PixelTheme.ChromeBg;
        ForeColor = PixelTheme.TextPrimary;
        PixelTheme.ApplyDarkTitleBar(this);

        BuildUi();
        RefreshLayerList();
        RebuildPaletteUi();
        UpdateUndoButtons();
        UpdateSelectionButtons();
        RestoreSizeSelection();
        SetTool(ToolKind.Pencil);
        Move += (_, _) => TrackNormalWindowBounds();
        ResizeEnd += (_, _) => TrackNormalWindowBounds();
        SizeChanged += (_, _) => TrackNormalWindowBounds();
        if (_preferencesRoot is not null) LoadAndApplyPreferences();
        _updatePreferences = UpdatePreferencesFile.Load(AppPaths.LocalAppDataRoot);
        _autosaveTimer.Tick += async (_, _) => await AutosaveAsync();
    }

    private string TitleText() =>
        $"PixelCanvas - {(_projectPath is null ? UiText.Untitled : Path.GetFileName(_projectPath))}{(_dirty ? "*" : "")}";

    private void UpdateTitle() => Text = TitleText();

    private void SetDirty()
    {
        _editRevision++;
        _timeline?.InvalidateSelected();
        if (_dirty) return;
        _dirty = true;
        UpdateTitle();
    }

    /// <summary>统一入口：设置当前颜色（画布 + 界面同步）。</summary>
    private void SetCurrentColor(int argb)
    {
        _currentColor = argb;
        _canvas.CurrentColor = argb;
        SyncSwatchSelection();
        _gradientPreview?.Invalidate();
    }

    // ---------- 布局 ----------

    private void BuildUi()
    {
        // 中间画布（Fill 停靠必须最先加入，布局引擎最后处理它）
        _canvasPanel = new PixelWorkspacePanel
        {
            Dock = DockStyle.Fill,
            AutoScroll = true,
        };
        _canvas = new CanvasControl(ActiveGrid);
        _canvas.Layers = ActiveLayers;
        _canvasPanel.Controls.Add(_canvas);
        _canvasPanel.Resize += (_, _) =>
        {
            if (!_manualZoom) _canvas.UpdateZoom(CanvasAvailable());
            UpdateCanvasPlacement();
        };
        _canvas.SizeChanged += (_, _) => UpdateCanvasPlacement();
        _canvas.MouseEnter += (_, _) => _canvas.Focus();
        _canvas.MouseWheel += CanvasMouseWheel;
        _canvas.ZoomChanged += UpdateStatus;
        _canvas.MouseMove += (_, e) =>
        {
            if (_statusHint is null || _alphaNoticeTimer.Enabled) return;
            int x = Math.Clamp(e.X / _canvas.Zoom, 0, ActiveGrid.Width - 1);
            int y = Math.Clamp(e.Y / _canvas.Zoom, 0, ActiveGrid.Height - 1);
            _statusHint.Text = UiText.StatusCoordinates(x, y);
        };
        _canvas.MouseLeave += (_, _) => { if (_statusHint is not null && !_alphaNoticeTimer.Enabled) _statusHint.Text = UiText.StatusHintDefault; };
        _canvas.ImageAlphaQuantized += ShowAlphaNotice;
        RegisterLocalizer(() => _toolTip.SetToolTip(_canvasPanel, UiText.CanvasPanelToolTip));
        _canvas.ColorPicked += SetCurrentColor;   // 统一入口：画布 / 调色板 / 预览同步
        _canvas.PixelsChanged += () => SetDirty();
        _canvas.SelectionChanged += () => { UpdateSelectionButtons(); UpdateStatus(); };
        _canvas.CompositeUpdated += RefreshLivePreviewPixels;
        _previewTimer.Tick += (_, _) => AdvancePreviewPlayback(_previewPlayClock.ElapsedMilliseconds);
        _canvas.StrokeCommitted += before =>
        {
            if (!_canvas.LastStrokeChanged) return;
            CommitPixelChange(ActiveLayer, before);
            UpdateUndoButtons();
        };

        var left = BuildLeftPanel();
        var right = BuildRightPanel();
        _leftSidebar = left;
        _rightSidebar = right;

        // 控件采用固定坐标布局，给文字和系统控件保留足够空间。
        ExpandSidebar(left, 1.5f);
        ExpandSidebar(right, 1.5f);
        StyleSidebar(left);
        StyleSidebar(right);
        left.SyncContentLayout();
        right.SyncContentLayout();

        _sidebarWheelFilter = new SidebarWheelFilter(this, left, right);
        Application.AddMessageFilter(_sidebarWheelFilter);

        _animationBar = BuildAnimationBar();
        (_leftDock, _leftHandle, _setLeftVisible) = WrapWithInsetToggle(left, PixelToggleEdge.Left);
        (_rightDock, _rightHandle, _setRightVisible) = WrapWithInsetToggle(right, PixelToggleEdge.Right);
        (_bottomDock, _bottomHandle, _setBottomVisible) = WrapWithInsetToggle(_animationBar, PixelToggleEdge.Bottom);

        Controls.Add(_canvasPanel);
        Controls.Add(_leftDock);
        Controls.Add(_rightDock);
        Controls.Add(_bottomDock);
        Controls.Add(_statusBar = BuildStatusBar());
        Controls.Add(_commandBar = BuildCommandBar());

        AllowDrop = true;
        _canvasPanel.AllowDrop = true;
        _canvas.AllowDrop = true;
        DragEnter += OnFileDragEnter;
        DragDrop += OnFileDragDrop;
        _canvasPanel.DragEnter += OnFileDragEnter;
        _canvasPanel.DragDrop += OnFileDragDrop;
        _canvas.DragEnter += OnFileDragEnter;
        _canvas.DragDrop += OnFileDragDrop;
    }

    private Control BuildStatusBar()
    {
        var bar = new Panel { Dock = DockStyle.Bottom, Height = 30, BackColor = PixelTheme.ChromeBg, Padding = new Padding(12, 1, 12, 0) };
        bar.Paint += (_, e) =>
        {
            using var top = new Pen(PixelTheme.ChromeDivider);
            e.Graphics.DrawLine(top, 0, 0, bar.Width, 0);
        };
        _statusHint = new Label
        {
            Dock = DockStyle.Right, AutoSize = true, Padding = new Padding(10, 0, 10, 0),
            TextAlign = ContentAlignment.MiddleRight, ForeColor = PixelTheme.TextSecondary
        };
        _statusText = new Label
        {
            Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft,
            ForeColor = PixelTheme.TextPrimary, AutoEllipsis = true
        };
        _updateLink = new LinkLabel
        {
            Dock = DockStyle.Right, AutoSize = true, Padding = new Padding(8, 0, 8, 0),
            TextAlign = ContentAlignment.MiddleCenter,
            LinkColor = PixelTheme.Accent,
            ActiveLinkColor = Color.White,
            VisitedLinkColor = PixelTheme.Accent,
        };
        _updateLink.LinkClicked += async (_, _) => await CheckForUpdatesAsync(manual: true);
        var languageLink = BuildLanguageLink();
        RegisterLocalizer(() =>
        {
            _statusHint.Text = _alphaNoticeTimer.Enabled ? UiText.ImageAlphaNotice : UiText.StatusHintDefault;
            _updateLink.Text = _updateCheckRunning ? UiText.CheckingUpdates : UiText.CheckUpdates;
        });
        bar.Controls.Add(_statusText);
        bar.Controls.Add(_statusHint);
        bar.Controls.Add(_updateLink);
        bar.Controls.Add(languageLink);
        _alphaNoticeTimer.Tick += (_, _) =>
        {
            _alphaNoticeTimer.Stop();
            if (_statusHint.Text == UiText.ImageAlphaNotice) _statusHint.Text = UiText.StatusHintDefault;
        };
        return bar;
    }

    private void ShowAlphaNotice()
    {
        if (_statusHint is null) return;
        _alphaNoticeTimer.Stop();
        _statusHint.Text = UiText.ImageAlphaNotice;
        _alphaNoticeTimer.Start();
    }

    private void UpdateStatus()
    {
        if (_statusText is null || _canvas is null || ActiveLayers.Count == 0) return;
        string tool = UiText.ToolStatusName(_canvas.Tool);
        string selection = _canvas.SelectionBounds is { } sel
            ? $"     ·     {UiText.StatusSelection(sel.Width, sel.Height, sel.X, sel.Y)}"
            : "";
        _statusText.Text = $"■  {tool}     ·     {ActiveGrid.Width} × {ActiveGrid.Height} PX     ·     {_canvas.Zoom}×     ·     {ActiveLayers[ActiveLayerIndex].Name}{selection}";
    }

    /// <summary>
    /// 将左/右/下边栏与其 14px 内嵌折叠条封装在同一个框体容器内：
    /// 展开时箭头镶嵌在各自框线正中，收起时仅保留该 14px 纤细框条且不遮挡画布。
    /// </summary>
    private (Panel DockContainer, PixelEdgeToggle Toggle, Action<bool> SetPanelVisible) WrapWithInsetToggle(Control content, PixelToggleEdge edge)
    {
        int contentExtent = edge == PixelToggleEdge.Bottom ? content.Height : content.Width;
        var toggle = new PixelEdgeToggle(edge) { PanelVisible = true };
        int toggleExtent = edge == PixelToggleEdge.Bottom ? toggle.Height : toggle.Width;

        var dock = new Panel
        {
            Dock = edge switch
            {
                PixelToggleEdge.Left => DockStyle.Left,
                PixelToggleEdge.Right => DockStyle.Right,
                _ => DockStyle.Bottom,
            },
            BackColor = PixelTheme.SidebarBg,
        };
        if (edge == PixelToggleEdge.Bottom) dock.Height = contentExtent + toggleExtent;
        else dock.Width = contentExtent + toggleExtent;

        content.Dock = DockStyle.Fill;
        dock.Controls.Add(content);
        dock.Controls.Add(toggle);

        void SyncState(bool shown)
        {
            toggle.PanelVisible = shown;
            if (edge == PixelToggleEdge.Bottom) dock.Height = shown ? contentExtent + toggleExtent : toggleExtent;
            else dock.Width = shown ? contentExtent + toggleExtent : toggleExtent;
            string label = edge switch
            {
                PixelToggleEdge.Left => UiText.SidebarToggleText(true, shown),
                PixelToggleEdge.Right => UiText.SidebarToggleText(false, shown),
                _ => UiText.BottomBarToggleText(shown),
            };
            _toolTip.SetToolTip(toggle, label);
            toggle.AccessibleName = label;
        }

        void SetPanelVisible(bool shown)
        {
            content.Visible = shown;
            SyncState(shown);
        }

        toggle.Click += (_, _) => SetPanelVisible(!toggle.PanelVisible);
        content.VisibleChanged += (_, _) =>
        {
            if (Visible) SyncState(content.Visible);
        };
        RegisterLocalizer(() => SyncState(Visible ? content.Visible : toggle.PanelVisible));
        return (dock, toggle, SetPanelVisible);
    }

    private Control BuildCommandBar()
    {
        var bar = new FlowLayoutPanel
        {
            Dock = DockStyle.Top, Height = 50, BackColor = PixelTheme.ChromeBg,
            Padding = new Padding(12, 8, 8, 6), WrapContents = false,
            FlowDirection = FlowDirection.LeftToRight,
        };
        bar.Paint += (_, e) =>
        {
            using var bottom = new Pen(PixelTheme.ChromeDivider);
            e.Graphics.DrawLine(bottom, 0, bar.Height - 1, bar.Width, bar.Height - 1);
        };
        _brandIcon = PixelTheme.CreateBrandMosaicIcon();
        var brandLogo = new PictureBox
        {
            Image = _brandIcon, Size = new Size(18, 18), SizeMode = PictureBoxSizeMode.CenterImage,
            Margin = new Padding(0, 7, 6, 0), BackColor = Color.Transparent,
        };
        var brand = new Label
        {
            Text = "PIXELCANVAS", AutoSize = true, MinimumSize = new Size(0, 32),
            TextAlign = ContentAlignment.MiddleLeft, ForeColor = PixelTheme.AccentBright,
            Font = UiText.CreateUiFont(9.5F, FontStyle.Bold), Margin = new Padding(0, 0, 14, 0)
        };
        RegisterLocalizer(() =>
        {
            if (!string.Equals(brand.Font.FontFamily.Name, UiText.FontFamilyName, StringComparison.OrdinalIgnoreCase))
            {
                var old = brand.Font;
                brand.Font = UiText.CreateUiFont(9.5F, FontStyle.Bold);
                old.Dispose();
            }
        });
        bar.Controls.Add(brandLogo);
        bar.Controls.Add(brand);
        PixelButton AddCommand(Func<string> text, Func<string> tip, Action action, int width = 70, PixelButtonTone tone = PixelButtonTone.Default, int rightMargin = 6)
        {
            var button = new PixelButton { Width = width, Height = 32, Margin = new Padding(0, 0, rightMargin, 0), Tone = tone };
            button.Click += (_, _) => action();
            bar.Controls.Add(button);
            RegisterLocalizer(() =>
            {
                button.Text = text();
                _toolTip.SetToolTip(button, tip());
            });
            return button;
        }
        _openButton = AddCommand(() => UiText.CmdOpen, () => UiText.CmdOpenTip, OpenProject, width: 64, rightMargin: 1);
        _recentMenu = new ContextMenuStrip
        {
            Renderer = new PixelTheme.PixelMenuRenderer(),
            BackColor = PixelTheme.CardBg,
            ForeColor = PixelTheme.TextPrimary,
            ShowImageMargin = false,
        };
        _recentButton = new PixelButton
        {
            Text = "▾",
            Width = 24,
            Height = 32,
            Margin = new Padding(0, 0, 6, 0),
        };
        _recentButton.Click += (_, _) => ShowRecentProjectsMenu();
        bar.Controls.Add(_recentButton);
        RegisterLocalizer(() =>
        {
            _recentButton.AccessibleName = UiText.CmdRecentAccessible;
            _toolTip.SetToolTip(_recentButton, UiText.CmdRecentTip);
        });
        AddCommand(() => UiText.CmdSave, () => UiText.CmdSaveTip, SaveProject);
        AddCommand(() => UiText.CmdSaveAs, () => UiText.CmdSaveAsTip, SaveProjectAs, 84);
        _undoButton = AddCommand(() => UiText.CmdUndo, () => UiText.CmdUndoTip, DoUndo);
        _redoButton = AddCommand(() => UiText.CmdRedo, () => UiText.CmdRedoTip, DoRedo);
        AddCommand(() => UiText.CmdFit, () => UiText.CmdFitTip, FitCanvas);
        AddCommand(() => UiText.CmdExport, () => UiText.CmdExportTip, ExportPng, 76, PixelButtonTone.Primary);
        AddCommand(() => UiText.CmdImmersive, () => UiText.CmdImmersiveTip, ToggleImmersive);
        var placementLabel = new Label
        {
            AutoSize = true, MinimumSize = new Size(0, 32),
            TextAlign = ContentAlignment.MiddleRight, ForeColor = PixelTheme.TextSecondary,
            Margin = new Padding(10, 0, 6, 0)
        };
        var placement = _placementCombo = new PixelComboBox
        {
            Width = 112,
            Margin = new Padding(0, 3, 0, 0)
        };
        placement.SelectedIndexChanged += (_, _) =>
        {
            if (_applyingLocalization) return;
            _centerCanvas = placement.SelectedIndex == 1;
            UpdateCanvasPlacement();
        };
        RegisterLocalizer(() =>
        {
            placementLabel.Text = UiText.CanvasPositionLabel;
            placement.AccessibleName = UiText.CanvasPositionLabel;
            _toolTip.SetToolTip(placement, UiText.CanvasPositionTip);
            int selected = placement.Items.Count == 0 ? 0 : Math.Clamp(placement.SelectedIndex, 0, 1);
            placement.Items.Clear();
            placement.Items.AddRange(new object[] { UiText.CanvasPositionTopLeft, UiText.CanvasPositionCenter });
            placement.SelectedIndex = selected;
        });
        bar.Controls.Add(placementLabel);
        bar.Controls.Add(placement);
        return bar;
    }

    private void UpdateCanvasPlacement()
    {
        if (_canvasPanel is null || _canvas is null) return;
        Point scroll = _canvasPanel.AutoScrollPosition;
        int x = _centerCanvas ? Math.Max(0, (_canvasPanel.ClientSize.Width - _canvas.Width) / 2) : 0;
        int y = _centerCanvas ? Math.Max(0, (_canvasPanel.ClientSize.Height - _canvas.Height) / 2) : 0;
        var location = new Point(x + scroll.X, y + scroll.Y);
        if (_canvas.Location != location) _canvas.Location = location;
        _canvasPanel.Invalidate();
    }

    private static void StyleButton(Button button)
    {
        if (button is PixelButton) return;
        button.FlatStyle = FlatStyle.Flat;
        button.FlatAppearance.BorderColor = PixelTheme.ControlBorder;
        button.FlatAppearance.MouseOverBackColor = PixelTheme.ControlHover;
        button.BackColor = PixelTheme.ControlBg;
        button.ForeColor = PixelTheme.TextPrimary;
        button.UseVisualStyleBackColor = false;
    }

    private static void StyleSidebar(Control control)
    {
        if (control is PixelButton or PixelComboBox or PixelListBox or PixelCheckBox)
        {
            // 自绘像素控件已内建完整主题配色
        }
        else if (control is PixelGroupBox)
        {
            control.BackColor = PixelTheme.CardBg;
            control.ForeColor = PixelTheme.TextPrimary;
        }
        else if (control is TextBoxBase or NumericUpDown)
        {
            control.BackColor = PixelTheme.InputBg;
            control.ForeColor = PixelTheme.TextPrimary;
            if (control is NumericUpDown nud)
            {
                nud.BorderStyle = BorderStyle.FixedSingle;
                PixelTheme.ApplyDarkScrollbars(nud);
            }
        }
        else if (control is Button button) StyleButton(button);
        else if (control is Label label)
        {
            label.BackColor = Color.Transparent;
            label.ForeColor = label.ForeColor == Color.DimGray ? PixelTheme.TextSecondary : PixelTheme.TextPrimary;
        }
        else if (control is Panel panelControl)
        {
            bool insideCard = panelControl.Parent is PixelGroupBox;
            if (panelControl.BorderStyle == BorderStyle.None)
                panelControl.BackColor = insideCard ? PixelTheme.CardBg : PixelTheme.SidebarBg;
            panelControl.ForeColor = PixelTheme.TextPrimary;
            PixelTheme.ApplyDarkScrollbars(panelControl);
        }
        foreach (Control child in control.Controls) StyleSidebar(child);
    }

    private static void ExpandSidebar(Control control, float factor)
    {
        static int Scale(int value, float factor) => (int)Math.Round(value * factor);
        control.Bounds = new Rectangle(Scale(control.Left, factor), Scale(control.Top, factor),
            Scale(control.Width, factor), Scale(control.Height, factor));
        var margin = control.Margin;
        control.Margin = new Padding(Scale(margin.Left, factor), Scale(margin.Top, factor),
            Scale(margin.Right, factor), Scale(margin.Bottom, factor));
        var padding = control.Padding;
        control.Padding = new Padding(Scale(padding.Left, factor), Scale(padding.Top, factor),
            Scale(padding.Right, factor), Scale(padding.Bottom, factor));
        foreach (Control child in control.Controls) ExpandSidebar(child, factor);
    }

    private Size CanvasAvailable() => new(
        Math.Max(1, _canvasPanel.ClientSize.Width - 2),
        Math.Max(1, _canvasPanel.ClientSize.Height - 2));

    private void CanvasMouseWheel(object? sender, MouseEventArgs e)
    {
        if (e is HandledMouseEventArgs handled) handled.Handled = true;
        if (e.Delta == 0 || e.Button != MouseButtons.None) return;
        int oldZoom = _canvas.Zoom;
        int step = Math.Max(1, oldZoom / 8);
        int newZoom = Math.Clamp(oldZoom + Math.Sign(e.Delta) * step, 1, 128);
        if (newZoom == oldZoom) return;

        Point viewportPoint = _canvasPanel.PointToClient(_canvas.PointToScreen(e.Location));
        double canvasX = (double)e.X / oldZoom;
        double canvasY = (double)e.Y / oldZoom;
        _manualZoom = true;
        _canvas.SetZoom(newZoom);
        _canvasPanel.AutoScrollPosition = new Point(
            Math.Max(0, (int)Math.Round(canvasX * newZoom - viewportPoint.X)),
            Math.Max(0, (int)Math.Round(canvasY * newZoom - viewportPoint.Y)));
    }

    private PixelButton MakeButton(string text, int x, int y, int width, PixelButtonTone tone = PixelButtonTone.Default) => new()
    {
        Text = text,
        Location = new Point(x, y),
        Size = new Size(width, 26),
        Tone = tone,
    };

    private PixelSidebarViewport BuildLeftPanel()
    {
        var panel = new PixelSidebarViewport { Dock = DockStyle.Left, Width = 178 };
        var flow = panel.Content;

        // 画布尺寸
        var sizeGroup = new PixelGroupBox { AccentColor = PixelTheme.Accent, Width = 164, Height = 106, Margin = new Padding(0, 0, 0, 8) };
        _sizeCombo = new PixelComboBox { Left = 10, Top = 24, Width = 144 };
        foreach (int s in PresetSizes) _sizeCombo.Items.Add($"{s}×{s}");
        _sizeCombo.Items.Add(UiText.SizeCustom);
        _sizeCombo.SelectedIndex = 2;   // 32×32
        _sizeCombo.SelectedIndexChanged += OnSizeComboChanged;
        _sizeLabel = new Label { Left = 10, Top = 49, AutoSize = true, ForeColor = Color.DimGray };
        _resizeCanvasButton = MakeButton("", 10, 72, 144);
        _resizeCanvasButton.Click += (_, _) => ShowResizeCanvasDialog();
        sizeGroup.Controls.Add(_sizeCombo);
        sizeGroup.Controls.Add(_sizeLabel);
        sizeGroup.Controls.Add(_resizeCanvasButton);
        flow.Controls.Add(sizeGroup);

        // 工具
        var toolGroup = new PixelGroupBox { AccentColor = PixelTheme.AccentBright, Width = 164, Height = 214, Margin = new Padding(0, 0, 0, 8) };
        AddToolButton(toolGroup, ToolKind.Pencil, 0);
        AddToolButton(toolGroup, ToolKind.Eraser, 1);
        AddToolButton(toolGroup, ToolKind.Eyedropper, 2);
        AddToolButton(toolGroup, ToolKind.Fill, 3);
        AddToolButton(toolGroup, ToolKind.Line, 4);
        AddToolButton(toolGroup, ToolKind.Rectangle, 5);
        AddToolButton(toolGroup, ToolKind.Ellipse, 6);
        AddToolButton(toolGroup, ToolKind.Selection, 7);
        AddToolButton(toolGroup, ToolKind.Gradient, 8);
        _shapeFilledCheck = new PixelCheckBox { Left = 10, Top = 182, AutoSize = true };
        _shapeFilledCheck.CheckedChanged += (_, _) => _canvas.ShapeFilled = _shapeFilledCheck.Checked;
        toolGroup.Controls.Add(_shapeFilledCheck);
        flow.Controls.Add(toolGroup);

        var gradientGroup = new PixelGroupBox { AccentColor = PixelTheme.VioletAccent, Width = 164, Height = 92, Margin = new Padding(0, 0, 0, 8) };
        _gradientPreview = new Panel { Left = 10, Top = 22, Width = 142, Height = 18, BorderStyle = BorderStyle.FixedSingle };
        _gradientPreview.Paint += (_, e) =>
        {
            var rect = _gradientPreview.ClientRectangle;
            if (rect.Width < 1 || rect.Height < 1) return;
            using var brush = new LinearGradientBrush(rect, Color.FromArgb(_currentColor), Color.FromArgb(_canvas.GradientEndColor), 0f);
            e.Graphics.FillRectangle(brush, rect);
            using var border = new Pen(PixelTheme.ControlBorder);
            e.Graphics.DrawRectangle(border, 0, 0, rect.Width - 1, rect.Height - 1);
        };
        var endColor = MakeButton("", 10, 50, 68);
        var swapColors = MakeButton("", 84, 50, 68);
        endColor.Click += (_, _) => ChooseGradientEndColor();
        swapColors.Click += (_, _) => SwapGradientColors();
        gradientGroup.Controls.AddRange(new Control[] { _gradientPreview, endColor, swapColors });
        flow.Controls.Add(gradientGroup);

        // 画笔大小
        var brushGroup = new PixelGroupBox { AccentColor = PixelTheme.GoldAccent, Width = 164, Height = 62, Margin = new Padding(0, 0, 0, 8) };
        _brushSize = new NumericUpDown { Left = 10, Top = 24, Width = 54, Minimum = 1, Maximum = PaintOps.MaxBrushSize, Value = 1 };
        _brushSize.ValueChanged += (_, _) =>
        {
            _canvas.BrushSize = (int)_brushSize.Value;
            _canvas.Invalidate();   // 刷新悬停高亮
        };
        var brushTip = new Label { Left = 70, Top = 27, AutoSize = true, ForeColor = Color.DimGray };
        brushGroup.Controls.Add(_brushSize);
        brushGroup.Controls.Add(brushTip);
        flow.Controls.Add(brushGroup);

        // 对称与显示
        var mirrorGroup = new PixelGroupBox { AccentColor = PixelTheme.MintAccent, Width = 164, Height = 108, Margin = new Padding(0, 0, 0, 8) };
        _mirrorHCheck = new PixelCheckBox { Left = 10, Top = 22, AutoSize = true };
        _mirrorVCheck = new PixelCheckBox { Left = 10, Top = 46, AutoSize = true };
        _gridCheck = new PixelCheckBox { Left = 10, Top = 70, AutoSize = true, Checked = true };
        _mirrorHCheck.CheckedChanged += (_, _) => _canvas.MirrorH = _mirrorHCheck.Checked;
        _mirrorVCheck.CheckedChanged += (_, _) => _canvas.MirrorV = _mirrorVCheck.Checked;
        _gridCheck.CheckedChanged += (_, _) => { _canvas.ShowGrid = _gridCheck.Checked; _canvas.Invalidate(); };
        mirrorGroup.Controls.AddRange(new Control[] { _mirrorHCheck, _mirrorVCheck, _gridCheck });
        flow.Controls.Add(mirrorGroup);

        // 编辑
        var editGroup = new PixelGroupBox { AccentColor = PixelTheme.CoralAccent, Width = 164, Height = 252, Margin = new Padding(0, 0, 0, 8) };
        var copyButton = _copyButton = MakeButton("", 10, 22, 68);
        var pasteButton = MakeButton("", 84, 22, 68);
        copyButton.Click += (_, _) => CopySelectionUi();
        pasteButton.Click += (_, _) => PasteSelectionUi();
        var cutButton = _cutButton = MakeButton("", 10, 54, 68);
        var deleteSelectionButton = _deleteSelectionButton = MakeButton("", 84, 54, 68);
        cutButton.Click += (_, _) => CutSelectionUi();
        deleteSelectionButton.Click += (_, _) => DeleteSelectionUi();
        var selectAllButton = MakeButton("", 10, 86, 68);
        var deselectButton = _deselectButton = MakeButton("", 84, 86, 68);
        selectAllButton.Click += (_, _) => SelectAllUi();
        deselectButton.Click += (_, _) => _canvas.ClearSelection();
        var flipHButton = _flipHButton = MakeButton("", 10, 118, 68);
        var flipVButton = _flipVButton = MakeButton("", 84, 118, 68);
        var rotateCcwButton = _rotateCcwButton = MakeButton("", 10, 150, 68);
        var rotateCwButton = _rotateCwButton = MakeButton("", 84, 150, 68);
        var rotate180Button = _rotate180Button = MakeButton("", 10, 182, 68);
        var scaleSelectionButton = _scaleSelectionButton = MakeButton("", 84, 182, 68);
        flipHButton.Click += (_, _) => TransformSelectionUi(SelectionTransformKind.FlipHorizontal);
        flipVButton.Click += (_, _) => TransformSelectionUi(SelectionTransformKind.FlipVertical);
        rotateCcwButton.Click += (_, _) => TransformSelectionUi(SelectionTransformKind.Rotate90Ccw);
        rotateCwButton.Click += (_, _) => TransformSelectionUi(SelectionTransformKind.Rotate90Cw);
        rotate180Button.Click += (_, _) => TransformSelectionUi(SelectionTransformKind.Rotate180);
        scaleSelectionButton.Click += (_, _) => ScaleSelectionUi();
        var clearButton = MakeButton("", 10, 216, 142);
        clearButton.Click += (_, _) => ClearCanvas();
        editGroup.Controls.AddRange(new Control[]
        {
            copyButton, pasteButton,
            cutButton, deleteSelectionButton,
            selectAllButton, deselectButton,
            flipHButton, flipVButton,
            rotateCcwButton, rotateCwButton,
            rotate180Button, scaleSelectionButton,
            clearButton
        });
        flow.Controls.Add(editGroup);

        RegisterLocalizer(() =>
        {
            sizeGroup.Text = UiText.GroupCanvasSize;
            _updatingSize = true;
            try
            {
                int selectedSize = _sizeCombo.SelectedIndex;
                _sizeCombo.Items[PresetSizes.Length] = UiText.SizeCustom;
                _sizeCombo.SelectedIndex = selectedSize;
            }
            finally { _updatingSize = false; }
            _toolTip.SetToolTip(_sizeCombo, UiText.SizeComboTip);
            _resizeCanvasButton.Text = UiText.ResizeCanvasButton;
            _toolTip.SetToolTip(_resizeCanvasButton, UiText.ResizeCanvasButtonTip);

            toolGroup.Text = UiText.GroupTools;
            _shapeFilledCheck.Text = UiText.ShapeFilled;
            _toolTip.SetToolTip(_shapeFilledCheck, UiText.ShapeFilledTip);

            gradientGroup.Text = UiText.GroupGradient;
            endColor.Text = UiText.GradientEndColor;
            swapColors.Text = UiText.GradientSwap;
            _toolTip.SetToolTip(endColor, UiText.GradientEndColorTip);
            _toolTip.SetToolTip(swapColors, UiText.GradientSwapTip);

            brushGroup.Text = UiText.GroupBrushSize;
            _toolTip.SetToolTip(_brushSize, UiText.BrushSizeTip);
            brushTip.Text = UiText.BrushSizeRange;

            mirrorGroup.Text = UiText.GroupMirrorDisplay;
            _mirrorHCheck.Text = UiText.MirrorHorizontal;
            _mirrorVCheck.Text = UiText.MirrorVertical;
            _gridCheck.Text = UiText.GridLines;
            _toolTip.SetToolTip(_mirrorHCheck, UiText.MirrorHorizontalTip);
            _toolTip.SetToolTip(_mirrorVCheck, UiText.MirrorVerticalTip);
            _toolTip.SetToolTip(_gridCheck, UiText.GridLinesTip);

            editGroup.Text = UiText.GroupSelectionClear;
            copyButton.Text = UiText.SelectionCopy;
            pasteButton.Text = UiText.SelectionPaste;
            cutButton.Text = UiText.SelectionCut;
            deleteSelectionButton.Text = UiText.SelectionDelete;
            selectAllButton.Text = UiText.SelectionSelectAll;
            deselectButton.Text = UiText.SelectionDeselect;
            flipHButton.Text = UiText.SelectionFlipH;
            flipVButton.Text = UiText.SelectionFlipV;
            rotateCcwButton.Text = UiText.SelectionRotateCcw;
            rotateCwButton.Text = UiText.SelectionRotateCw;
            rotate180Button.Text = UiText.SelectionRotate180;
            scaleSelectionButton.Text = UiText.SelectionScale;
            clearButton.Text = UiText.ClearCurrentLayer;
            _toolTip.SetToolTip(copyButton, UiText.SelectionCopyTip);
            _toolTip.SetToolTip(pasteButton, UiText.SelectionPasteTip);
            _toolTip.SetToolTip(cutButton, UiText.SelectionCutTip);
            _toolTip.SetToolTip(deleteSelectionButton, UiText.SelectionDeleteTip);
            _toolTip.SetToolTip(selectAllButton, UiText.SelectionSelectAllTip);
            _toolTip.SetToolTip(deselectButton, UiText.SelectionDeselectTip);
            _toolTip.SetToolTip(flipHButton, UiText.SelectionFlipHTip);
            _toolTip.SetToolTip(flipVButton, UiText.SelectionFlipVTip);
            _toolTip.SetToolTip(rotateCcwButton, UiText.SelectionRotateCcwTip);
            _toolTip.SetToolTip(rotateCwButton, UiText.SelectionRotateCwTip);
            _toolTip.SetToolTip(rotate180Button, UiText.SelectionRotate180Tip);
            _toolTip.SetToolTip(scaleSelectionButton, UiText.SelectionScaleTip);
            _toolTip.SetToolTip(clearButton, UiText.ClearCurrentLayerTip);
        });

        return panel;
    }

    private void AddToolButton(GroupBox group, ToolKind tool, int row)
    {
        var b = new PixelButton
        {
            Location = new Point(10 + row % 2 * 74, 20 + row / 2 * 32),
            Size = new Size(68, 26),
            Image = MakeToolIcon(tool),
        };
        b.Click += (_, _) => SetTool(tool);
        RegisterLocalizer(() =>
        {
            b.Text = UiText.ToolButtonName(tool);
            b.AccessibleName = UiText.ToolStatusName(tool);
            _toolTip.SetToolTip(b, UiText.ToolTipText(tool));
        });
        _toolButtons[tool] = b;
        group.Controls.Add(b);
    }

    private static Bitmap MakeToolIcon(ToolKind tool)
    {
        string[] rows = tool switch
        {
            ToolKind.Pencil => new[] { ".......##.", "......###.", ".....###..", "....###...", "...###....", "..###.....", ".###......", ".##.......", ".#........", ".........." },
            ToolKind.Eraser => new[] { "..........", "....####..", "...######.", "..##..##..", ".##..##...", ".#####....", "..###.....", "...######.", "..........", ".........." },
            ToolKind.Eyedropper => new[] { "......###.", ".....####.", "....###...", "...###....", "..###.....", ".###......", ".##.......", "##........", "#.........", ".........." },
            ToolKind.Fill => new[] { "....##....", "...#..#...", "..#....#..", ".########.", ".########.", "..######..", "...####...", "....##..#.", "........#.", ".........." },
            ToolKind.Line => new[] { "........##", ".......##.", "......##..", ".....##...", "....##....", "...##.....", "..##......", ".##.......", "##........", ".........." },
            ToolKind.Rectangle => new[] { "..........", ".########.", ".#......#.", ".#......#.", ".#......#.", ".#......#.", ".#......#.", ".########.", "..........", ".........." },
            ToolKind.Ellipse => new[] { "..........", "...####...", "..#....#..", ".#......#.", ".#......#.", ".#......#.", "..#....#..", "...####...", "..........", ".........." },
            ToolKind.Gradient => new[] { "..........", ".#.#.####.", ".#.#.####.", ".#.#.####.", ".#.#.####.", ".#.#.####.", ".#.#.####.", ".#.#.####.", "..........", ".........." },
            _ => new[] { "..........", ".##.##.##.", ".#......#.", "..........", ".#......#.", ".#......#.", "..........", ".##.##.##.", "..........", ".........." },
        };
        var image = new Bitmap(20, 20);
        for (int y = 0; y < rows.Length; y++)
            for (int x = 0; x < rows[y].Length; x++)
                if (rows[y][x] == '#')
                    for (int dy = 0; dy < 2; dy++)
                        for (int dx = 0; dx < 2; dx++)
                            image.SetPixel(x * 2 + dx, y * 2 + dy, Color.FromArgb(228, 240, 255));
        return image;
    }

    private void SetTool(ToolKind tool)
    {
        _canvas.Tool = tool;
        _canvas.Invalidate();
        UpdateStatus();
        foreach (var (kind, button) in _toolButtons)
        {
            bool active = kind == tool;
            if (button is PixelButton pb) pb.Active = active;
            else
            {
                button.BackColor = active ? PixelTheme.AccentBg : PixelTheme.ControlBg;
                button.ForeColor = active ? Color.White : PixelTheme.TextPrimary;
            }
        }
    }

    private PixelSidebarViewport BuildRightPanel()
    {
        var panel = new PixelSidebarViewport { Dock = DockStyle.Right, Width = 206 };
        var flow = panel.Content;

        // 实时预览（1:1 / 适应 + 独立循环播放）
        var previewGroup = new PixelGroupBox { AccentColor = PixelTheme.AccentBright, Width = 192, Height = 166, Margin = new Padding(0, 0, 0, 8) };
        _previewControl = new CanvasPreviewControl { Left = 8, Top = 22, Width = 176, Height = 104 };
        _previewControl.SetLiveSource(() => _canvas.NativeBitmap);
        _previewInfoLabel = new Label { Left = 8, Top = 137, Width = 86, Height = 18, AutoEllipsis = true, ForeColor = PixelTheme.TextMuted };
        _previewModeButton = MakeButton("", 98, 132, 46);
        _previewModeButton.Height = 24;
        _previewModeButton.Click += (_, _) => { _previewControl.FitMode = !_previewControl.FitMode; RefreshLivePreview(); };
        _previewPlayButton = MakeButton("▶", 148, 132, 36, PixelButtonTone.Success);
        _previewPlayButton.Height = 24;
        _previewPlayButton.Click += (_, _) => TogglePreviewPlayback();
        previewGroup.Controls.AddRange(new Control[] { _previewControl, _previewInfoLabel, _previewModeButton, _previewPlayButton });
        flow.Controls.Add(previewGroup);

        // 调色板
        var paletteGroup = new PixelGroupBox { AccentColor = PixelTheme.GoldAccent, Width = 192, Height = 224, Margin = new Padding(0, 0, 0, 8) };
        _paletteFlow = new FlowLayoutPanel
        {
            Left = 8, Top = 20, Width = 176, Height = 90,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            AutoScroll = true,
            BorderStyle = BorderStyle.FixedSingle,
            BackColor = PixelTheme.InputBg,
        };
        var customButton = MakeButton("", 8, 120, 118);
        customButton.Click += (_, _) => AddCustomColor();
        _colorPreview = new Panel { Left = 134, Top = 120, Size = new Size(50, 26), BorderStyle = BorderStyle.FixedSingle };
        _colorPreview.Paint += (_, e) =>
        {
            using var outer = new Pen(PixelTheme.ControlBorder);
            e.Graphics.DrawRectangle(outer, 0, 0, _colorPreview.ClientSize.Width - 1, _colorPreview.ClientSize.Height - 1);
            using var inner = new Pen(Color.FromArgb(140, Color.White));
            e.Graphics.DrawRectangle(inner, 1, 1, _colorPreview.ClientSize.Width - 3, _colorPreview.ClientSize.Height - 3);
        };
        paletteGroup.Controls.Add(_paletteFlow);
        paletteGroup.Controls.Add(customButton);
        paletteGroup.Controls.Add(_colorPreview);
        var replace = MakeButton("", 8, 153, 84);
        var remove = MakeButton("", 100, 153, 84);
        var loadPalette = MakeButton("", 8, 187, 84);
        var savePalette = MakeButton("", 100, 187, 84);
        replace.Click += (_, _) => ReplaceColorUi();
        remove.Click += (_, _) => RemovePaletteColor();
        loadPalette.Click += (_, _) => LoadPaletteUi();
        savePalette.Click += (_, _) => SavePaletteUi();
        paletteGroup.Controls.AddRange(new Control[] { replace, remove, loadPalette, savePalette });
        flow.Controls.Add(paletteGroup);

        // 导出
        var exportGroup = new PixelGroupBox { AccentColor = PixelTheme.Accent, Width = 192, Height = 108, Margin = new Padding(0, 0, 0, 8) };
        var scaleLabel = new Label { Left = 8, Top = 20, AutoSize = true };
        _scaleCombo = new PixelComboBox { Left = 8, Top = 38, Width = 176 };
        foreach (int s in ExportScales) _scaleCombo.Items.Add($"{s}×");
        _scaleCombo.SelectedIndex = 3;   // 默认 8×
        exportGroup.Controls.Add(scaleLabel);
        exportGroup.Controls.Add(_scaleCombo);
        var presetsButton = MakeButton("", 8, 72, 176);
        presetsButton.Click += (_, _) => ShowExportPresets();
        exportGroup.Controls.Add(presetsButton);
        flow.Controls.Add(exportGroup);

        var referenceGroup = new PixelGroupBox { AccentColor = PixelTheme.VioletAccent, Width = 192, Height = 120, Margin = new Padding(0, 0, 0, 8) };
        var openReference = MakeButton("", 8, 22, 176);
        var showReference = _referenceVisible = new PixelCheckBox { Left = 8, Top = 55, AutoSize = true, Checked = true };
        var opacityLabel = new Label { Left = 8, Top = 87, AutoSize = true };
        var opacity = _referenceOpacity = new NumericUpDown { Left = 100, Top = 82, Width = 68, Minimum = 0, Maximum = 100, Value = 35, Increment = 5 };
        var opacityUnit = new Label { Text = "%", Left = 170, Top = 87, AutoSize = true };
        openReference.Click += (_, _) => OpenReferenceImage();
        showReference.CheckedChanged += (_, _) => { _canvas.ShowReference = showReference.Checked; _canvas.Invalidate(); };
        opacity.ValueChanged += (_, _) => _canvas.ReferenceOpacity = (float)opacity.Value / 100f;
        referenceGroup.Controls.AddRange(new Control[] { openReference, showReference, opacityLabel, opacity, opacityUnit });
        flow.Controls.Add(referenceGroup);

        var layerGroup = new PixelGroupBox { AccentColor = PixelTheme.MintAccent, Width = 192, Height = 208, Margin = new Padding(0, 0, 0, 8) };
        _layerList = new PixelListBox { Left = 8, Top = 22, Width = 176, Height = 74 };
        _layerList.SelectedIndexChanged += (_, _) =>
        {
            if (_updatingLayers || _layerList.SelectedIndex < 0) return;
            ActiveLayerIndex = ActiveLayers.Count - 1 - _layerList.SelectedIndex;
            ActivateLayer();
        };
        _layerList.DoubleClick += (_, _) => RenameLayerUi();
        var addLayer = MakeButton("", 8, 100, 54);
        var deleteLayer = MakeButton("", 69, 100, 54);
        var visibility = MakeButton("", 130, 100, 54);
        var renameLayer = MakeButton("", 8, 134, 54);
        var duplicateLayer = MakeButton("", 69, 134, 54);
        var mergeDownLayer = _mergeDownButton = MakeButton("", 130, 134, 54);
        var upLayer = MakeButton("", 8, 168, 84);
        var downLayer = MakeButton("", 100, 168, 84);
        addLayer.Click += (_, _) => AddLayer();
        deleteLayer.Click += (_, _) => DeleteLayer();
        visibility.Click += (_, _) => ToggleLayerVisibility();
        renameLayer.Click += (_, _) => RenameLayerUi();
        duplicateLayer.Click += (_, _) => DuplicateLayer();
        mergeDownLayer.Click += (_, _) => MergeLayerDown();
        upLayer.Click += (_, _) => MoveLayer(1);
        downLayer.Click += (_, _) => MoveLayer(-1);
        layerGroup.Controls.AddRange(new Control[]
        {
            _layerList, addLayer, deleteLayer, visibility,
            renameLayer, duplicateLayer, mergeDownLayer,
            upLayer, downLayer
        });
        flow.Controls.Add(layerGroup);
        flow.Controls.SetChildIndex(layerGroup, 2);

        RegisterLocalizer(() =>
        {
            previewGroup.Text = UiText.GroupPreview;
            _previewControl.AccessibleName = UiText.PreviewCanvasAccessible;
            _toolTip.SetToolTip(_previewModeButton, UiText.PreviewModeTip);
            _toolTip.SetToolTip(_previewPlayButton, UiText.PreviewPlayTip);
            RefreshLivePreview();

            paletteGroup.Text = UiText.GroupColors;
            customButton.Text = UiText.CustomColor;
            _toolTip.SetToolTip(customButton, UiText.CustomColorTip);
            replace.Text = UiText.ReplaceColor;
            remove.Text = UiText.RemoveColor;
            loadPalette.Text = UiText.LoadPalette;
            savePalette.Text = UiText.SavePalette;
            _toolTip.SetToolTip(replace, UiText.ReplaceColorTip);
            _toolTip.SetToolTip(remove, UiText.RemoveColorTip);

            exportGroup.Text = UiText.GroupExport;
            scaleLabel.Text = UiText.ExportScaleLabel;
            _toolTip.SetToolTip(_scaleCombo, UiText.ExportScaleTip);
            presetsButton.Text = UiText.ExportPresetsButton;
            _toolTip.SetToolTip(presetsButton, UiText.ExportPresetsTip);

            referenceGroup.Text = UiText.GroupReference;
            openReference.Text = UiText.OpenReference;
            showReference.Text = UiText.ShowReference;
            opacityLabel.Text = UiText.OpacityLabel;
            _toolTip.SetToolTip(openReference, UiText.OpenReferenceTip);
            _toolTip.SetToolTip(showReference, UiText.ShowReferenceTip);
            _toolTip.SetToolTip(opacity, UiText.OpacityTip);

            layerGroup.Text = UiText.GroupLayers;
            addLayer.Text = UiText.LayerNew;
            deleteLayer.Text = UiText.LayerDelete;
            visibility.Text = UiText.LayerToggleVisibility;
            _toolTip.SetToolTip(visibility, UiText.LayerToggleVisibilityTip);
            renameLayer.Text = UiText.LayerRename;
            duplicateLayer.Text = UiText.LayerDuplicate;
            mergeDownLayer.Text = UiText.LayerMergeDown;
            _toolTip.SetToolTip(renameLayer, UiText.LayerRenameTip);
            _toolTip.SetToolTip(duplicateLayer, UiText.LayerDuplicateTip);
            _toolTip.SetToolTip(mergeDownLayer, UiText.LayerMergeDownTip);
            upLayer.Text = UiText.LayerMoveUp;
            downLayer.Text = UiText.LayerMoveDown;
        });

        return panel;
    }

    private void OpenReferenceImage()
    {
        using var dialog = new OpenFileDialog
        {
            Filter = UiText.ReferenceOpenFilter,
            Title = UiText.ReferenceOpenTitle,
        };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        LoadReferenceFromPath(dialog.FileName, showErrors: true);
    }

    internal bool LoadReferenceFromPath(string path, bool showErrors = true)
    {
        try
        {
            string fullPath = Path.GetFullPath(path);
            using var file = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (file.Length > 64L * 1024 * 1024)
                throw new ArgumentException("参考图文件超过 64 MiB。");
            using var source = Image.FromStream(file);
            if (source.Width < 1 || source.Height < 1 || (long)source.Width * source.Height > ImageImport.MaxClipboardPixels)
                throw new ArgumentException($"参考图超过 {ImageImport.MaxClipboardPixels} 像素。");
            _canvas.SetReferenceImage(new Bitmap(source), fullPath);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or OutOfMemoryException or System.Runtime.InteropServices.ExternalException)
        {
            if (showErrors)
                MessageBox.Show(this, UiText.ReferenceOpenFailed(ex.Message), UiText.ReferenceDialogTitle, MessageBoxButtons.OK, MessageBoxIcon.Error);
            return false;
        }
    }

    private void OnFileDragEnter(object? sender, DragEventArgs e)
    {
        e.Effect = !_playing && !_canvas.InteractionInProgress && TryGetDroppedFile(e.Data, out _)
            ? DragDropEffects.Copy
            : DragDropEffects.None;
    }

    private void OnFileDragDrop(object? sender, DragEventArgs e)
    {
        if (TryGetDroppedFile(e.Data, out string path))
            HandleDroppedFile(path, showErrors: true);
    }

    private static bool TryGetDroppedFile(IDataObject? data, out string path)
    {
        path = string.Empty;
        if (data?.GetDataPresent(DataFormats.FileDrop) != true) return false;
        if (data.GetData(DataFormats.FileDrop) is not string[] files || files.Length == 0) return false;
        foreach (string candidate in files)
        {
            if (string.IsNullOrWhiteSpace(candidate)) continue;
            string ext = Path.GetExtension(candidate).ToLowerInvariant();
            if (ext is ".pxproj" or ".pxpal" or ".hex" or ".gpl" or ".png" or ".jpg" or ".jpeg" or ".bmp" or ".gif")
            {
                path = candidate;
                return true;
            }
        }
        return false;
    }

    internal bool HandleDroppedFile(string path, bool showErrors = true)
    {
        if (_playing || _canvas.InteractionInProgress || string.IsNullOrWhiteSpace(path)) return false;
        return Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".pxproj" => OpenProjectFromPath(path, confirmDiscard: true, showErrors: showErrors),
            ".pxpal" or ".hex" or ".gpl" => LoadPaletteFromPath(path, showErrors: showErrors),
            ".png" or ".jpg" or ".jpeg" or ".bmp" or ".gif" => LoadReferenceFromPath(path, showErrors: showErrors),
            _ => false,
        };
    }

    private void RefreshLayerList()
    {
        _updatingLayers = true;
        _layerList.Items.Clear();
        for (int i = ActiveLayers.Count - 1; i >= 0; i--)
            _layerList.Items.Add($"{(ActiveLayers[i].Visible ? "●" : "○")} {ActiveLayers[i].Name}");
        _layerList.SelectedIndex = ActiveLayers.Count - 1 - ActiveLayerIndex;
        _updatingLayers = false;
        UpdateLayerButtons();
    }

    private void ActivateLayer()
    {
        _canvas.Layers = ActiveLayers;
        _canvas.Editable = !_playing && ActiveLayer.Visible;
        _canvas.SetGrid(ActiveGrid);
        UpdateUndoButtons();
        UpdateSelectionButtons();
        UpdateLayerButtons();
        UpdateStatus();
    }

    private void UpdateSelectionButtons()
    {
        bool hasSelection = _canvas.SelectionBounds.HasValue && !_playing;
        bool canEditSelection = hasSelection && _canvas.Editable;
        _copyButton.Enabled = hasSelection;
        _deselectButton.Enabled = hasSelection;
        _cutButton.Enabled = canEditSelection;
        _deleteSelectionButton.Enabled = canEditSelection;
        _flipHButton.Enabled = canEditSelection;
        _flipVButton.Enabled = canEditSelection;
        _rotateCcwButton.Enabled = canEditSelection;
        _rotateCwButton.Enabled = canEditSelection;
        _rotate180Button.Enabled = canEditSelection;
        _scaleSelectionButton.Enabled = canEditSelection;
    }

    private void UpdateLayerButtons()
    {
        if (_mergeDownButton is not null)
            _mergeDownButton.Enabled = ActiveLayerIndex > 0 && !_playing;
    }

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal bool SyncSystemClipboard { get; set; } = true;

    private void SelectAllUi()
    {
        if (_playing || _canvas.InteractionInProgress) return;
        SetTool(ToolKind.Selection);
        _canvas.SelectAll();
    }

    private void CopySelectionUi()
    {
        if (_playing || _canvas.InteractionInProgress || _canvas.SelectionBounds is null) return;
        _canvas.CopySelection(syncSystemClipboard: SyncSystemClipboard);
    }

    private void PasteSelectionUi()
    {
        if (_playing || _canvas.InteractionInProgress || !_canvas.Editable) return;
        if (_canvas.PasteSelection(allowSystemClipboard: SyncSystemClipboard))
            SetTool(ToolKind.Selection);
    }

    private void CutSelectionUi()
    {
        if (_playing || _canvas.InteractionInProgress || !_canvas.Editable || _canvas.SelectionBounds is null) return;
        SetTool(ToolKind.Selection);
        _canvas.CutSelection(syncSystemClipboard: SyncSystemClipboard);
    }

    private void DeleteSelectionUi()
    {
        if (_playing || _canvas.InteractionInProgress || !_canvas.Editable || _canvas.SelectionBounds is null) return;
        _canvas.DeleteSelection();
    }

    private void TransformSelectionUi(SelectionTransformKind kind)
    {
        if (_playing || _canvas.InteractionInProgress || !_canvas.Editable || _canvas.SelectionBounds is null) return;
        SetTool(ToolKind.Selection);
        _canvas.TransformSelection(kind);
    }

    private void ScaleSelectionUi()
    {
        if (_playing || _canvas.InteractionInProgress || !_canvas.Editable || _canvas.SelectionBounds is not { } selection) return;
        SetTool(ToolKind.Selection);
        using var dialog = new ScaleSelectionDialog(selection.Width, selection.Height, ActiveGrid.Width, ActiveGrid.Height);
        if (dialog.ShowDialog(this) == DialogResult.OK)
            _canvas.ScaleSelection(dialog.ValueWidth, dialog.ValueHeight);
    }

    private void AddLayer() => RunLayerCommand(InsertBlankLayer);

    private void EnsureLayerCapacity()
    {
        if (ActiveLayers.Count >= 32) throw new InvalidOperationException(UiText.LayerMaxReached);
        if (_frames.Count > 1 && (_frames.Sum(frame => (long)frame.Layers.Count) + 1) * ActiveGrid.Width * ActiveGrid.Height > ProjectFile.MaxAnimationPixels)
            throw new InvalidOperationException(UiText.AnimationPixelLimitReached);
    }

    private void InsertBlankLayer()
    {
        EnsureLayerCapacity();
        int number = 1;
        while (ActiveLayers.Any(l => l.Name == UiText.DefaultLayerName(number))) number++;
        var layer = new Layer(UiText.DefaultLayerName(number), new PixelGrid(ActiveGrid.Width, ActiveGrid.Height));
        layer.SetHistoryBudget(_historyBudget);
        InsertLayerAbove(ActiveLayerIndex, layer);
    }

    private void InsertLayerAbove(int index, Layer layer)
    {
        RecordStructure();
        ActiveLayers.Insert(index + 1, layer);
        ActiveLayerIndex = index + 1;
        RefreshAfterLayerChange();
    }

    private void RefreshAfterLayerChange()
    {
        RefreshLayerList();
        ActivateLayer();
        SetDirty();
    }

    private void RunLayerCommand(Action command)
    {
        if (_playing || _canvas.InteractionInProgress) return;
        try { command(); }
        catch (InvalidOperationException ex)
        {
            MessageBox.Show(this, ex.Message, UiText.LayerTitle, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private void DeleteLayer()
    {
        if (ActiveLayers.Count == 1) { MessageBox.Show(this, UiText.LayerMinRequired); return; }
        if (MessageBox.Show(this, UiText.DeleteLayerConfirm(ActiveLayers[ActiveLayerIndex].Name), UiText.DeleteLayerTitle, MessageBoxButtons.OKCancel, MessageBoxIcon.Warning) != DialogResult.OK) return;
        RecordStructure();
        ActiveLayers.RemoveAt(ActiveLayerIndex);
        ActiveLayerIndex = Math.Min(ActiveLayerIndex, ActiveLayers.Count - 1);
        RefreshAfterLayerChange();
    }

    private void ToggleLayerVisibility()
    {
        RecordStructure();
        var layer = ActiveLayers[ActiveLayerIndex];
        layer.Visible = !layer.Visible;
        RefreshAfterLayerChange();
    }

    private void MoveLayer(int delta)
    {
        int target = ActiveLayerIndex + delta;
        if (target < 0 || target >= ActiveLayers.Count) return;
        RecordStructure();
        (ActiveLayers[ActiveLayerIndex], ActiveLayers[target]) = (ActiveLayers[target], ActiveLayers[ActiveLayerIndex]);
        ActiveLayerIndex = target;
        RefreshAfterLayerChange();
    }

    private void RenameLayerUi()
    {
        if (_playing || _canvas.InteractionInProgress) return;
        using var dialog = new RenameLayerDialog(ActiveLayers[ActiveLayerIndex].Name);
        if (dialog.ShowDialog(this) == DialogResult.OK)
            RenameLayer(ActiveLayerIndex, dialog.ValueName);
    }

    internal bool RenameLayer(int index, string newName)
    {
        string valid = LayerOps.ValidateName(newName);
        if (string.Equals(ActiveLayers[index].Name, valid, StringComparison.Ordinal)) return false;
        RecordStructure();
        ActiveLayers[index].Name = valid;
        RefreshLayerList();
        UpdateStatus();
        SetDirty();
        return true;
    }

    private void DuplicateLayer() => RunLayerCommand(() => DuplicateLayerAt(ActiveLayerIndex, null));

    private void DuplicateLayerAt(int index, string? name)
    {
        EnsureLayerCapacity();
        var source = ActiveLayers[index];
        string copyName = name ?? LayerOps.MakeCopyName(source.Name, UiText.LayerCopySuffix);
        InsertLayerAbove(index, LayerOps.CloneLayer(source, copyName, _historyBudget));
    }

    private void MergeLayerDown() => RunLayerCommand(() => MergeLayerAt(ActiveLayerIndex));

    private void MergeLayerAt(int index)
    {
        if (index <= 0) throw new InvalidOperationException(UiText.LayerMergeBottomError);
        var bottom = ActiveLayers[index - 1];
        var top = ActiveLayers[index];
        if (!bottom.Visible || !top.Visible)
            throw new InvalidOperationException(UiText.LayerMergeHiddenError);
        var merged = LayerOps.MergeOver(bottom, top, _historyBudget);
        RecordStructure();
        ActiveLayers[index - 1] = merged;
        ActiveLayers.RemoveAt(index);
        if (ActiveLayerIndex >= index) ActiveLayerIndex--;
        RefreshAfterLayerChange();
    }

    private sealed class RenameLayerDialog : Form
    {
        private readonly TextBox _nameBox = new();
        public string ValueName { get; private set; } = string.Empty;

        public RenameLayerDialog(string currentName)
        {
            Text = UiText.RenameLayerTitle;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterParent;
            MaximizeBox = MinimizeBox = false;
            ClientSize = new Size(420, 152);
            Font = UiText.CreateUiFont(9F);

            var label = new Label { Text = UiText.RenameLayerLabel, Location = new Point(20, 18), AutoSize = true };
            _nameBox.SetBounds(20, 44, 380, 30);
            _nameBox.MaxLength = LayerOps.MaxLayerNameLength;
            _nameBox.Text = currentName;
            _nameBox.SelectAll();

            var ok = new PixelButton { Text = UiText.Ok, DialogResult = DialogResult.OK, Location = new Point(196, 96), Size = new Size(96, 34), Tone = PixelButtonTone.Primary };
            ok.Click += OnOk;
            var cancel = new PixelButton { Text = UiText.Cancel, DialogResult = DialogResult.Cancel, Location = new Point(304, 96), Size = new Size(96, 34) };
            Controls.AddRange(new Control[] { label, _nameBox, ok, cancel });
            AcceptButton = ok;
            CancelButton = cancel;
            PixelTheme.ApplyThemeTree(this);
        }

        private void OnOk(object? sender, EventArgs e)
        {
            string trimmed = _nameBox.Text.Trim();
            if (trimmed.Length == 0 || trimmed.Length > LayerOps.MaxLayerNameLength)
            {
                MessageBox.Show(this, UiText.RenameLayerInvalid, UiText.RenameLayerTitle, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                DialogResult = DialogResult.None;
                return;
            }
            ValueName = trimmed;
        }
    }

    // ---------- 调色板 ----------

    private void ApplyPalette(List<string> colors)
    {
        if (_palette.SequenceEqual(colors, StringComparer.OrdinalIgnoreCase)) return;
        _palette = colors; RebuildPaletteUi(); SetDirty();
    }

    private void RemovePaletteColor()
    {
        int index = _palette.FindIndex(color => color.Equals(Argb.ToRgbHex(_currentColor), StringComparison.OrdinalIgnoreCase));
        if (index < 0) { MessageBox.Show(this, UiText.ColorNotInPalette, UiText.PaletteTitle); return; }
        if (_palette.Count == 1) { MessageBox.Show(this, UiText.PaletteMinRequired, UiText.PaletteTitle); return; }
        _palette.RemoveAt(index); RebuildPaletteUi(); SetDirty();
    }

    private void ReplaceColorUi()
    {
        if (_playing || _canvas.InteractionInProgress) return;
        if (!ActiveLayers[ActiveLayerIndex].Visible) { MessageBox.Show(this, UiText.ShowCurrentLayerFirst, UiText.ReplaceColorTitle); return; }
        using var source = new ColorDialog { FullOpen = true, Color = Color.FromArgb(_currentColor) };
        MessageBox.Show(this, UiText.ReplaceColorPickSource, UiText.ReplaceColorTitle);
        if (source.ShowDialog(this) != DialogResult.OK) return;
        using var target = new ColorDialog { FullOpen = true, Color = Color.FromArgb(_currentColor) };
        MessageBox.Show(this, UiText.ReplaceColorPickTarget, UiText.ReplaceColorTitle);
        if (target.ShowDialog(this) != DialogResult.OK) return;
        var args = new System.Text.Json.Nodes.JsonObject { ["from_color"] = $"#{source.Color.R:X2}{source.Color.G:X2}{source.Color.B:X2}", ["to_color"] = $"#{target.Color.R:X2}{target.Color.G:X2}{target.Color.B:X2}" };
        var (_, count) = McpCanvas.ReplaceColor(args, ActiveLayers, ActiveLayerIndex, CommitPixelChange);
        if (count > 0) RefreshAfterPixelChange();
        MessageBox.Show(this, UiText.ReplaceColorDone(count), UiText.ReplaceColorTitle);
    }

    private void LoadPaletteUi()
    {
        if (_playing) return;
        using var dialog = new OpenFileDialog { Filter = UiText.PaletteOpenFilter, InitialDirectory = OutputPaths.DirectoryPath(".pxpal") };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        LoadPaletteFromPath(dialog.FileName, showErrors: true);
    }

    internal bool LoadPaletteFromPath(string path, bool showErrors = true)
    {
        if (_playing) return false;
        try
        {
            ApplyPalette(PaletteFile.Load(Path.GetFullPath(path)));
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or System.Text.Json.JsonException)
        {
            if (showErrors)
                MessageBox.Show(this, UiText.PaletteLoadFailed(ex.Message), UiText.PaletteTitle, MessageBoxButtons.OK, MessageBoxIcon.Error);
            return false;
        }
    }

    private void SavePaletteUi()
    {
        using var dialog = new SaveFileDialog { Filter = UiText.PaletteSaveFilter, InitialDirectory = OutputPaths.DirectoryPath(".pxpal"), FileName = "palette", AddExtension = true };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        try { PaletteFile.Save(dialog.FileName, _palette, overwrite: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        { MessageBox.Show(this, UiText.PaletteSaveFailed(ex.Message), UiText.PaletteTitle, MessageBoxButtons.OK, MessageBoxIcon.Error); }
    }

    private void RebuildPaletteUi()
    {
        _paletteFlow.SuspendLayout();
        _paletteFlow.Controls.Clear();
        _swatches.Clear();
        foreach (string hex in _palette)
        {
            var swatch = new Button
            {
                Size = new Size(24, 24),
                FlatStyle = FlatStyle.Flat,
                Margin = new Padding(1),
                BackColor = Color.FromArgb(Argb.FromRgbHex(hex)),
                Tag = hex,
            };
            swatch.FlatAppearance.BorderSize = 1;
            _toolTip.SetToolTip(swatch, UiText.SwatchToolTip(hex));
            swatch.Click += SwatchClick;
            _paletteFlow.Controls.Add(swatch);
            _swatches.Add(swatch);
        }
        _paletteFlow.ResumeLayout();
        SyncSwatchSelection();
    }

    private void SwatchClick(object? sender, EventArgs e)
    {
        if (sender is Button { Tag: string hex })
            SetCurrentColor(Argb.FromRgbHex(hex));
    }

    /// <summary>同步色块高亮与当前颜色预览（取色到的颜色可能不在调色板中，则不高亮任何色块）。</summary>
    private void SyncSwatchSelection()
    {
        string currentHex = Argb.ToRgbHex(_currentColor);
        for (int i = 0; i < _swatches.Count; i++)
        {
            var swatch = _swatches[i];
            bool selected = swatch.Tag is string tagHex && string.Equals(tagHex, currentHex, StringComparison.OrdinalIgnoreCase);
            swatch.FlatAppearance.BorderColor = selected ? PixelTheme.AccentBright : PixelTheme.CardBorderDark;
            swatch.FlatAppearance.BorderSize = selected ? 3 : 1;
        }
        // 预览：0（透明）显示为白色底，其余直接显示当前颜色
        _colorPreview.BackColor = _currentColor == 0 ? Color.White : Color.FromArgb(_currentColor);
        _colorPreview.Invalidate();
    }

    private void AddCustomColor()
    {
        using var dlg = new ColorDialog
        {
            FullOpen = true,
            Color = Color.FromArgb(Argb.FromRgb(Convert.ToInt32(Argb.ToRgbHex(_currentColor), 16))),
        };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;

        string hex = $"{dlg.Color.R:X2}{dlg.Color.G:X2}{dlg.Color.B:X2}";
        int idx = _palette.FindIndex(p => string.Equals(p, hex, StringComparison.OrdinalIgnoreCase));
        if (idx < 0)
        {
            if (_palette.Count >= ProjectFile.MaxPaletteColors)
            {
                MessageBox.Show(this, UiText.PaletteMaxColors(ProjectFile.MaxPaletteColors), UiText.PaletteTitle, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            _palette.Add(hex);       // 追加到调色板末尾
            RebuildPaletteUi();
            SetDirty();              // 仅调色板内容真正变化时才算工程被修改
        }
        SetCurrentColor(Argb.FromRgbHex(hex));
    }

    private void ChooseGradientEndColor()
    {
        using var dialog = new ColorDialog { FullOpen = true, Color = Color.FromArgb(_canvas.GradientEndColor) };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        _canvas.GradientEndColor = Argb.FromRgb(dialog.Color.ToArgb());
        _gradientPreview.Invalidate();
    }

    private void SwapGradientColors()
    {
        int oldStart = _currentColor;
        SetCurrentColor(_canvas.GradientEndColor);
        _canvas.GradientEndColor = oldStart;
        _gradientPreview.Invalidate();
    }

    // ---------- 画布尺寸 ----------

    private void OnSizeComboChanged(object? sender, EventArgs e)
    {
        if (_applyingLocalization || _updatingSize) return;
        int index = _sizeCombo.SelectedIndex;
        if (index < 0) return;

        if (index < PresetSizes.Length)
        {
            int s = PresetSizes[index];
            if (s == ActiveGrid.Width && s == ActiveGrid.Height) return;
            ShowResizeCanvasDialog(s, s);
            RestoreSizeSelection();
        }
        else
        {
            ShowResizeCanvasDialog();
            RestoreSizeSelection();
        }
    }

    private void ShowResizeCanvasDialog(int? initialWidth = null, int? initialHeight = null)
    {
        if (_playing || _canvas.InteractionInProgress) return;
        using var dialog = new ResizeCanvasDialog(
            ActiveGrid.Width,
            ActiveGrid.Height,
            _frames.Count,
            initialWidth ?? ActiveGrid.Width,
            initialHeight ?? ActiveGrid.Height);
        if (dialog.ShowDialog(this) == DialogResult.OK)
            ResizeCanvasPreservingContent(dialog.ValueWidth, dialog.ValueHeight, dialog.SelectedAnchor, showErrors: true);
    }

    internal bool ResizeCanvasPreservingContent(int newWidth, int newHeight, CanvasAnchor anchor, bool showErrors = true)
    {
        var (offsetX, offsetY) = CanvasResize.ComputeOffset(ActiveGrid.Width, ActiveGrid.Height, newWidth, newHeight, anchor);
        return ResizeCanvasPreservingContent(newWidth, newHeight, offsetX, offsetY, showErrors);
    }

    internal bool ResizeCanvasPreservingContent(int newWidth, int newHeight, int offsetX, int offsetY, bool showErrors = true)
    {
        if (_playing || _canvas.InteractionInProgress) return false;
        if (newWidth is < CanvasResize.MinSize or > CanvasResize.MaxSize
            || newHeight is < CanvasResize.MinSize or > CanvasResize.MaxSize)
            throw new ArgumentOutOfRangeException(nameof(newWidth), $"画布宽高必须为 {CanvasResize.MinSize}–{CanvasResize.MaxSize}。");
        if (offsetX is < CanvasResize.MinOffset or > CanvasResize.MaxOffset
            || offsetY is < CanvasResize.MinOffset or > CanvasResize.MaxOffset)
            throw new ArgumentOutOfRangeException(nameof(offsetX), $"偏移量必须为 {CanvasResize.MinOffset}–{CanvasResize.MaxOffset}。");

        if (newWidth == ActiveGrid.Width && newHeight == ActiveGrid.Height && offsetX == 0 && offsetY == 0)
            return false;

        List<AnimationFrame> resizedFrames;
        try
        {
            resizedFrames = CanvasResize.ResizeFrames(_frames, newWidth, newHeight, offsetX, offsetY, _historyBudget);
        }
        catch (InvalidOperationException) when (showErrors)
        {
            MessageBox.Show(this, UiText.ResizeCanvasPixelLimitError, UiText.ResizeCanvasTitle,
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }

        RecordStructure();
        _frames = resizedFrames;
        RefreshCanvasSize();
        SetDirty();
        return true;
    }

    private void ApplyCanvasSize(int w, int h)
    {
        _structureUndo.Clear();
        _historyBudget = new HistoryBudget();
        _frames = [CreateBlankFrame(w, h)];
        _activeFrame = 0;
        _manualZoom = false;
        RefreshCanvasSize();
        SetDirty();
    }

    private AnimationFrame CreateBlankFrame(int width, int height)
    {
        var layer = new Layer(UiText.DefaultLayerName(1), new PixelGrid(width, height));
        layer.SetHistoryBudget(_historyBudget);
        return new AnimationFrame([layer]);
    }

    private void RefreshCanvasSize()
    {
        _timeline?.ClearThumbnails();
        RefreshLayerList();
        ActivateLayer();
        if (!_manualZoom) _canvas.UpdateZoom(CanvasAvailable());
        else _canvas.SetZoom(_canvas.Zoom);
        UpdateCanvasPlacement();
        RestoreSizeSelection();
        RefreshAnimationControls();
    }

    /// <summary>让尺寸下拉框反映当前实际尺寸（预设方形则选中，否则清空选择）。</summary>
    private void RestoreSizeSelection()
    {
        _updatingSize = true;
        try
        {
            int idx = Array.IndexOf(PresetSizes, ActiveGrid.Width);
            _sizeCombo.SelectedIndex = (ActiveGrid.Height == ActiveGrid.Width && idx >= 0) ? idx : -1;
            UpdateSizeLabel();
        }
        finally { _updatingSize = false; }
    }

    private void UpdateSizeLabel()
    {
        _sizeLabel.Text = UiText.CurrentSizeLabel(ActiveGrid.Width, ActiveGrid.Height);
        UpdateStatus();
    }

    /// <summary>无损扩边 / 裁剪画布对话框：目标宽高、快捷扩边、9 宫格锚点及四边变化预览。</summary>
    private sealed class ResizeCanvasDialog : Form
    {
        private readonly int _oldWidth;
        private readonly int _oldHeight;
        private readonly NumericUpDown _widthInput;
        private readonly NumericUpDown _heightInput;
        private readonly Label _previewLabel;
        private readonly ToolTip _anchorTips = new();
        private readonly (CanvasAnchor Anchor, PixelButton Button)[] _anchorButtons;
        private CanvasAnchor _selectedAnchor = CanvasAnchor.Center;
        private bool _updating;

        public int ValueWidth => (int)_widthInput.Value;
        public int ValueHeight => (int)_heightInput.Value;
        public CanvasAnchor SelectedAnchor => _selectedAnchor;

        public ResizeCanvasDialog(int oldWidth, int oldHeight, int frameCount, int initialWidth, int initialHeight)
        {
            _oldWidth = oldWidth;
            _oldHeight = oldHeight;

            Text = UiText.ResizeCanvasTitle;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterParent;
            MaximizeBox = MinimizeBox = false;
            ClientSize = new Size(480, 384);
            Font = UiText.CreateUiFont(9F);

            var currentLabel = new Label
            {
                Text = UiText.ResizeCanvasCurrent(oldWidth, oldHeight, frameCount),
                Location = new Point(22, 16),
                AutoSize = true,
                ForeColor = PixelTheme.TextSecondary,
            };

            var lblW = new Label { Text = UiText.ResizeCanvasWidthLabel, Location = new Point(22, 50), AutoSize = true };
            _widthInput = new NumericUpDown
            {
                Location = new Point(220, 44),
                Width = 232,
                Minimum = CanvasResize.MinSize,
                Maximum = CanvasResize.MaxSize,
                Value = Math.Clamp(initialWidth, CanvasResize.MinSize, CanvasResize.MaxSize),
            };

            var lblH = new Label { Text = UiText.ResizeCanvasHeightLabel, Location = new Point(22, 88), AutoSize = true };
            _heightInput = new NumericUpDown
            {
                Location = new Point(220, 82),
                Width = 232,
                Minimum = CanvasResize.MinSize,
                Maximum = CanvasResize.MaxSize,
                Value = Math.Clamp(initialHeight, CanvasResize.MinSize, CanvasResize.MaxSize),
            };

            var quickLabel = new Label
            {
                Text = UiText.ResizeCanvasQuickExpandLabel,
                Location = new Point(22, 126),
                AutoSize = true,
                ForeColor = PixelTheme.TextSecondary,
            };

            PixelButton MakeExpand(string text, int x, int delta)
            {
                var btn = new PixelButton { Text = text, Location = new Point(x, 120), Size = new Size(58, 28) };
                btn.Click += (_, _) => ExpandBy(delta);
                return btn;
            }
            var expand8 = MakeExpand("+8", 162, 8);
            var expand16 = MakeExpand("+16", 226, 16);
            var expand32 = MakeExpand("+32", 290, 32);
            var resetBtn = new PixelButton { Text = UiText.ResizeCanvasResetSize, Location = new Point(354, 120), Size = new Size(98, 28) };
            resetBtn.Click += (_, _) => SetDimensions(oldWidth, oldHeight);

            var anchorLabel = new Label
            {
                Text = UiText.ResizeCanvasAnchorLabel,
                Location = new Point(22, 174),
                AutoSize = true,
            };

            var gridSpecs = new (CanvasAnchor Anchor, string Glyph, int Col, int Row)[]
            {
                (CanvasAnchor.TopLeft, "↖", 0, 0),
                (CanvasAnchor.TopCenter, "↑", 1, 0),
                (CanvasAnchor.TopRight, "↗", 2, 0),
                (CanvasAnchor.MiddleLeft, "←", 0, 1),
                (CanvasAnchor.Center, "•", 1, 1),
                (CanvasAnchor.MiddleRight, "→", 2, 1),
                (CanvasAnchor.BottomLeft, "↙", 0, 2),
                (CanvasAnchor.BottomCenter, "↓", 1, 2),
                (CanvasAnchor.BottomRight, "↘", 2, 2),
            };

            var anchorButtons = new List<(CanvasAnchor Anchor, PixelButton Button)>(9);
            const int gridX = 220;
            const int gridY = 166;
            const int cellW = 44;
            const int cellH = 34;
            const int gap = 6;
            foreach (var spec in gridSpecs)
            {
                var btn = new PixelButton
                {
                    Text = spec.Glyph,
                    Location = new Point(gridX + spec.Col * (cellW + gap), gridY + spec.Row * (cellH + gap)),
                    Size = new Size(cellW, cellH),
                    AccessibleName = UiText.ResizeCanvasAnchorName(spec.Anchor),
                };
                _anchorTips.SetToolTip(btn, UiText.ResizeCanvasAnchorName(spec.Anchor));
                var targetAnchor = spec.Anchor;
                btn.Click += (_, _) => SelectAnchor(targetAnchor);
                anchorButtons.Add((spec.Anchor, btn));
                Controls.Add(btn);
            }
            _anchorButtons = anchorButtons.ToArray();

            _previewLabel = new Label
            {
                Location = new Point(22, 294),
                Width = 436,
                Height = 24,
                TextAlign = ContentAlignment.MiddleLeft,
                ForeColor = PixelTheme.TextSecondary,
            };

            var ok = new PixelButton { Text = UiText.Ok, DialogResult = DialogResult.OK, Location = new Point(242, 332), Size = new Size(100, 34), Tone = PixelButtonTone.Primary };
            var cancel = new PixelButton { Text = UiText.Cancel, DialogResult = DialogResult.Cancel, Location = new Point(352, 332), Size = new Size(100, 34) };

            _widthInput.ValueChanged += (_, _) => UpdatePreview();
            _heightInput.ValueChanged += (_, _) => UpdatePreview();

            Controls.AddRange(new Control[]
            {
                currentLabel, lblW, _widthInput, lblH, _heightInput,
                quickLabel, expand8, expand16, expand32, resetBtn,
                anchorLabel, _previewLabel, ok, cancel
            });
            AcceptButton = ok;
            CancelButton = cancel;
            PixelTheme.ApplyThemeTree(this);
            SelectAnchor(CanvasAnchor.Center);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _anchorTips.Dispose();
            base.Dispose(disposing);
        }

        private void ExpandBy(int delta)
        {
            SetDimensions((int)_widthInput.Value + delta, (int)_heightInput.Value + delta);
        }

        private void SetDimensions(int width, int height)
        {
            _updating = true;
            try
            {
                _widthInput.Value = Math.Clamp(width, CanvasResize.MinSize, CanvasResize.MaxSize);
                _heightInput.Value = Math.Clamp(height, CanvasResize.MinSize, CanvasResize.MaxSize);
            }
            finally { _updating = false; }
            UpdatePreview();
        }

        private void SelectAnchor(CanvasAnchor anchor)
        {
            _selectedAnchor = anchor;
            foreach (var (item, btn) in _anchorButtons)
                btn.Active = item == anchor;
            UpdatePreview();
        }

        private void UpdatePreview()
        {
            if (_updating) return;
            int newW = (int)_widthInput.Value;
            int newH = (int)_heightInput.Value;
            if (newW == _oldWidth && newH == _oldHeight)
            {
                _previewLabel.Text = UiText.ResizeCanvasUnchanged;
                _previewLabel.ForeColor = PixelTheme.TextSecondary;
                return;
            }
            var (offsetX, offsetY) = CanvasResize.ComputeOffset(_oldWidth, _oldHeight, newW, newH, _selectedAnchor);
            var (left, right, top, bottom) = CanvasResize.ComputeMarginDeltas(_oldWidth, _oldHeight, newW, newH, offsetX, offsetY);
            _previewLabel.Text = UiText.ResizeCanvasPreview(left, right, top, bottom);
            _previewLabel.ForeColor = (left < 0 || right < 0 || top < 0 || bottom < 0)
                ? PixelTheme.GoldAccent
                : PixelTheme.TextSecondary;
        }
    }

    /// <summary>选区最近邻缩放对话框：目标宽高、锁定宽高比与快捷倍率。</summary>
    private sealed class ScaleSelectionDialog : Form
    {
        private readonly NumericUpDown _widthInput;
        private readonly NumericUpDown _heightInput;
        private readonly PixelCheckBox _lockAspect;
        private readonly int _sourceWidth;
        private readonly int _sourceHeight;
        private readonly int _maxWidth;
        private readonly int _maxHeight;
        private bool _updating;

        public int ValueWidth => (int)_widthInput.Value;
        public int ValueHeight => (int)_heightInput.Value;

        public ScaleSelectionDialog(int sourceWidth, int sourceHeight, int maxWidth, int maxHeight)
        {
            _sourceWidth = sourceWidth;
            _sourceHeight = sourceHeight;
            _maxWidth = maxWidth;
            _maxHeight = maxHeight;

            Text = UiText.ScaleSelectionTitle;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterParent;
            MaximizeBox = MinimizeBox = false;
            ClientSize = new Size(450, 266);
            Font = UiText.CreateUiFont(9F);

            var currentLabel = new Label
            {
                Text = UiText.ScaleSelectionCurrent(sourceWidth, sourceHeight),
                Location = new Point(24, 18),
                AutoSize = true,
                ForeColor = PixelTheme.TextSecondary,
            };
            var lblW = new Label { Text = UiText.ScaleSelectionWidthLabel(maxWidth), Location = new Point(24, 54), AutoSize = true };
            _widthInput = new NumericUpDown
            {
                Location = new Point(210, 48),
                Width = 196,
                Minimum = 1,
                Maximum = maxWidth,
                Value = Math.Clamp(sourceWidth, 1, maxWidth),
            };
            var lblH = new Label { Text = UiText.ScaleSelectionHeightLabel(maxHeight), Location = new Point(24, 96), AutoSize = true };
            _heightInput = new NumericUpDown
            {
                Location = new Point(210, 90),
                Width = 196,
                Minimum = 1,
                Maximum = maxHeight,
                Value = Math.Clamp(sourceHeight, 1, maxHeight),
            };
            _lockAspect = new PixelCheckBox
            {
                Text = UiText.ScaleSelectionLockAspect,
                Location = new Point(24, 134),
                AutoSize = true,
                Checked = true,
            };
            var presetsLabel = new Label
            {
                Text = UiText.ScaleSelectionPresetsLabel,
                Location = new Point(24, 174),
                AutoSize = true,
                ForeColor = PixelTheme.TextSecondary,
            };

            PixelButton MakePreset(string label, int x, double factor)
            {
                var btn = new PixelButton { Text = label, Location = new Point(x, 168), Size = new Size(64, 30) };
                btn.Click += (_, _) => ApplyFactor(factor);
                return btn;
            }
            var preset50 = MakePreset("50%", 156, 0.5);
            var preset200 = MakePreset("200%", 228, 2.0);
            var preset300 = MakePreset("300%", 300, 3.0);

            var ok = new PixelButton { Text = UiText.Ok, DialogResult = DialogResult.OK, Location = new Point(196, 214), Size = new Size(98, 34), Tone = PixelButtonTone.Primary };
            var cancel = new PixelButton { Text = UiText.Cancel, DialogResult = DialogResult.Cancel, Location = new Point(308, 214), Size = new Size(98, 34) };

            _widthInput.ValueChanged += (_, _) => OnWidthChanged();
            _heightInput.ValueChanged += (_, _) => OnHeightChanged();

            Controls.AddRange(new Control[]
            {
                currentLabel, lblW, _widthInput, lblH, _heightInput,
                _lockAspect, presetsLabel, preset50, preset200, preset300, ok, cancel
            });
            AcceptButton = ok;
            CancelButton = cancel;
            PixelTheme.ApplyThemeTree(this);
        }

        private void OnWidthChanged()
        {
            if (_updating || !_lockAspect.Checked) return;
            _updating = true;
            try
            {
                int scaledH = (int)Math.Round((double)_widthInput.Value * _sourceHeight / _sourceWidth, MidpointRounding.AwayFromZero);
                _heightInput.Value = Math.Clamp(scaledH, 1, _maxHeight);
            }
            finally { _updating = false; }
        }

        private void OnHeightChanged()
        {
            if (_updating || !_lockAspect.Checked) return;
            _updating = true;
            try
            {
                int scaledW = (int)Math.Round((double)_heightInput.Value * _sourceWidth / _sourceHeight, MidpointRounding.AwayFromZero);
                _widthInput.Value = Math.Clamp(scaledW, 1, _maxWidth);
            }
            finally { _updating = false; }
        }

        private void ApplyFactor(double factor)
        {
            _updating = true;
            try
            {
                int w = (int)Math.Round(_sourceWidth * factor, MidpointRounding.AwayFromZero);
                int h = (int)Math.Round(_sourceHeight * factor, MidpointRounding.AwayFromZero);
                _widthInput.Value = Math.Clamp(w, 1, _maxWidth);
                _heightInput.Value = Math.Clamp(h, 1, _maxHeight);
            }
            finally { _updating = false; }
        }
    }

    // ---------- 工具动作 ----------

    private void DoUndo() => StepHistory(redo: false);

    private void DoRedo() => StepHistory(redo: true);

    /// <summary>
    /// 撤销或重做一步：图层像素历史与文档结构快照（帧 + 图层）按动作序号竞争——撤销取序号更大者，重做取更小者。
    /// 像素历史跨所有帧的所有图层扫描，因此可能落在非当前帧；命中时自动切到该帧图层再撤销。
    /// </summary>
    private bool StepHistory(bool redo)
    {
        if (_playing || _canvas.InteractionInProgress) return false;
        var best = BestPixelHistory(redo);
        bool structure = redo ? _structureUndo.CanRedo : _structureUndo.CanUndo;
        if (best is null && !structure) return false;
        long pixelSeq = best?.Item3 ?? (redo ? long.MaxValue : long.MinValue);
        bool structureFirst = structure && (best is null ||
            (redo ? _structureUndo.RedoSeq < pixelSeq : _structureUndo.UndoSeq > pixelSeq));
        if (structureFirst)
        {
            var current = _structureUndo.Capture(_frames, _activeFrame);
            RestoreStructureSnapshot(redo ? _structureUndo.Redo(current) : _structureUndo.Undo(current));
        }
        else
        {
            int frameIndex = best!.Value.Item1, layerIndex = best.Value.Item2;
            if (frameIndex != _activeFrame) SwitchFrame(frameIndex);
            if (layerIndex != ActiveLayerIndex)
            {
                ActiveLayerIndex = layerIndex;
                RefreshLayerList();
                ActivateLayer();
            }
            return StepPixelHistory(ActiveLayers[layerIndex], redo);
        }
        UpdateUndoButtons();
        SetDirty();
        return true;
    }

    /// <summary>在所有帧的所有图层中找出撤销/重做序号最优的一层（撤销取最大、重做取最小）。</summary>
    private (int Frame, int Layer, long Seq)? BestPixelHistory(bool redo)
    {
        (int Frame, int Layer, long Seq)? best = null;
        long sideEdge = redo ? long.MaxValue : long.MinValue;
        for (int f = 0; f < _frames.Count; f++)
        {
            var layers = _frames[f].Layers;
            for (int l = 0; l < layers.Count; l++)
            {
                long seq = redo ? layers[l].History.RedoSeq : layers[l].History.UndoSeq;
                if (seq == sideEdge) continue;
                if (best is null || (redo ? seq < best.Value.Seq : seq > best.Value.Seq)) best = (f, l, seq);
            }
        }
        return best;
    }

    private void UpdateUndoButtons()
    {
        _undoButton.Enabled = _structureUndo.CanUndo || BestPixelHistory(redo: false) is not null;
        _redoButton.Enabled = _structureUndo.CanRedo || BestPixelHistory(redo: true) is not null;
    }

    private bool StepPixelHistory(Layer layer, bool redo)
    {
        var history = layer.History;
        if (redo ? !history.CanRedo : !history.CanUndo) return false;
        int[] current = layer.Grid.Snapshot();
        layer.Grid.Restore(redo ? history.Redo(current) : history.Undo(current));
        RefreshAfterPixelChange();
        return true;
    }

    private void ClearRedoBranch()
    {
        _structureUndo.ClearRedo();
        foreach (var frame in _frames)
            foreach (var layer in frame.Layers)
                layer.History.ClearRedo();
    }

    private void CommitPixelChange(Layer layer, int[] before)
    {
        ClearRedoBranch();
        layer.History.Commit(before);
    }

    private void RefreshAfterPixelChange()
    {
        _canvas.RefreshFromData();
        UpdateUndoButtons();
        SetDirty();
    }

    private void ClearCanvas()
    {
        if (!ActiveLayers[ActiveLayerIndex].Visible) return;
        if (!HasAnyPixel(ActiveGrid)) return;         // 已是空画布：不必弹确认框，也不产生历史步骤
        if (MessageBox.Show(this, UiText.ClearLayerConfirm, UiText.ClearLayerTitle,
                MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
        ClearLayerPixels(ActiveLayer);
    }

    private bool ClearLayerPixels(Layer layer)
    {
        if (!HasAnyPixel(layer.Grid)) return false;
        int[] before = layer.Grid.Snapshot();
        layer.Grid.Clear();
        CommitPixelChange(layer, before);
        RefreshAfterPixelChange();
        return true;
    }

    private static bool HasAnyPixel(PixelGrid grid)
    {
        foreach (int p in grid.RawPixels)
            if (p != 0) return true;
        return false;
    }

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
            try { expected = Fingerprint(path); }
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
        if (!SameFingerprint(expected, Fingerprint(path)))
            throw new IOException(UiText.ProjectChangedExternally);
        WriteDocument(path, overwrite: expected is not null);
        _projectFingerprint = Fingerprint(path) ?? throw new IOException(UiText.ProjectVerifyAfterSaveFailed);
        _projectPath = path;
        _dirty = false;
        DeleteOwnRecovery();
        UpdateTitle();
        RecordRecentProject(path);
    }

    private void WriteDocument(string path, bool overwrite) =>
        ProjectFile.Save(path, ActiveLayers, ActiveLayerIndex, _palette, overwrite, _frames, _activeFrame, _fps);

    private static byte[]? Fingerprint(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (stream.Length > ProjectFile.MaxFileBytes) throw new IOException(UiText.ProjectFileTooLarge(ProjectFile.MaxFileBytes / 1024 / 1024));
            return SHA256.HashData(stream);
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    private static bool SameFingerprint(byte[]? a, byte[]? b) =>
        a is null ? b is null : b is not null && CryptographicOperations.FixedTimeEquals(a, b);

    private sealed class ProjectChangedWhileReadingException : IOException
    {
        public ProjectChangedWhileReadingException() : base(UiText.ProjectChangedWhileReading) { }
    }

    private static (ProjectFile.LoadResult Project, byte[] Fingerprint) ReadProjectChecked(string path)
    {
        byte[]? before = Fingerprint(path);
        var project = ProjectFile.TryLoad(path, out string error) ?? throw new InvalidDataException(error);
        byte[]? after = Fingerprint(path);
        if (before is null || after is null || !SameFingerprint(before, after))
            throw new ProjectChangedWhileReadingException();
        return (project, after);
    }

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
        if (confirmDiscard && _dirty)
        {
            var choice = MessageBox.Show(this, UiText.UnsavedChangesPrompt, UiText.OpenProjectTitle,
                MessageBoxButtons.YesNoCancel, MessageBoxIcon.Warning);
            if (choice == DialogResult.Cancel) return false;
            if (choice == DialogResult.Yes && !TrySaveProject()) return false;
        }

        string fullPath = Path.GetFullPath(path);
        (ProjectFile.LoadResult Project, byte[] Fingerprint) loaded;
        try { loaded = ReadProjectChecked(fullPath); }
        catch (Exception ex)
        {
            if (showErrors)
            {
                var (message, icon) = ex switch
                {
                    ProjectChangedWhileReadingException => (ex.Message, MessageBoxIcon.Warning),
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
        _frames = result.Frames;
        _activeFrame = result.ActiveFrame;
        _fps = result.FramesPerSecond;
        _animationTimer.Interval = AnimationClock.PollIntervalMs(_fps, _frames);
        _historyBudget = new HistoryBudget();
        foreach (var frame in _frames) foreach (var layer in frame.Layers) layer.SetHistoryBudget(_historyBudget);
        if (undoPath is not null && result.RecoveryGeneration is { } generation)
            UndoJournal.TryLoad(undoPath, _frames, out _, generation);
        _structureUndo.Clear();
        _palette = result.Palette;
        _projectPath = path;
        _projectFingerprint = fingerprint;
        _dirty = path is null;
        _manualZoom = false;
        SetCurrentColor(Argb.FromRgbHex(_palette[0]));
        RebuildPaletteUi();
        RefreshCanvasSize();
        UpdateTitle();
    }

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
                if (!AskGifPalette(out var gifPalette)) return;
                GifExport.Save(dlg.FileName, _frames, _fps, scale, overwrite: true, palette: gifPalette);
                return;
            }
            using var bmp = new Bitmap(ActiveGrid.Width * scale, ActiveGrid.Height * scale, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp))
            {
                g.InterpolationMode = InterpolationMode.NearestNeighbor;   // 最近邻放大
                g.PixelOffsetMode = PixelOffsetMode.Half;
                g.DrawImage(_canvas.NativeBitmap,
                    new Rectangle(0, 0, bmp.Width, bmp.Height),
                    new Rectangle(0, 0, ActiveGrid.Width, ActiveGrid.Height),
                    GraphicsUnit.Pixel);
            }
            AtomicFile.Write(dlg.FileName, stream => bmp.Save(stream, ImageFormat.Png), overwrite: true);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, UiText.ExportFailed(ex.Message), UiText.ExportFailedTitle,
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    /// <summary>GIF 导出前选择调色板；返回 false 表示取消导出。</summary>
    private bool AskGifPalette(out IReadOnlyList<int>? palette)
    {
        palette = null;
        int count = _palette.Count;
        bool projectUsable = count is >= 1 and <= 255;
        using var dialog = new Form
        {
            Text = UiText.GifPaletteTitle,
            ClientSize = new Size(470, 174),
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
            Left = 18, Top = 18, Width = 432, Height = 24, Checked = true,
            AccessibleName = UiText.GifPaletteAutoAccessible
        };
        var project = new RadioButton
        {
            Text = projectUsable
                ? UiText.GifPaletteProjectUsable(count)
                : UiText.GifPaletteProjectTooMany(count),
            Left = 18, Top = 52, Width = 432, Height = 24,
            Enabled = projectUsable,
            AccessibleName = UiText.GifPaletteProjectAccessible
        };
        var hint = new Label
        {
            Text = UiText.GifPaletteHint,
            Left = 18, Top = 82, Width = 432, Height = 38, ForeColor = PixelTheme.TextSecondary
        };
        var ok = new PixelButton { Text = UiText.ExportButton, Left = 272, Top = 130, Width = 84, Height = 30, DialogResult = DialogResult.OK, Tone = PixelButtonTone.Primary };
        var cancel = new PixelButton { Text = UiText.Cancel, Left = 366, Top = 130, Width = 84, Height = 30, DialogResult = DialogResult.Cancel };
        dialog.Controls.AddRange(new Control[] { auto, project, hint, ok, cancel });
        dialog.AcceptButton = ok; dialog.CancelButton = cancel;
        PixelTheme.ApplyThemeTree(dialog);
        if (dialog.ShowDialog(this) != DialogResult.OK) return false;
        if (project.Checked) palette = _palette.Select(PaletteFile.ToArgb).ToArray();
        return true;
    }

    // ---------- 快捷键 / 关闭 ----------

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (_playing) { e.Handled = true; e.SuppressKeyPress = true; return; }
        if (e.KeyCode == Keys.F11 && !e.Control && !e.Alt && !e.Shift)
        { ToggleImmersive(); e.Handled = true; e.SuppressKeyPress = true; return; }
        if (e.KeyCode == Keys.F1 && !e.Control && !e.Alt && !e.Shift)
        { ShowShortcutHelp(); e.Handled = true; e.SuppressKeyPress = true; return; }
        if (_immersive && e.KeyCode == Keys.Escape)
        { ToggleImmersive(); e.Handled = true; e.SuppressKeyPress = true; return; }
        if (ActiveControl is TextBoxBase or NumericUpDown or ComboBox) return;   // 文本输入时不抢按键
        if (e.KeyCode == Keys.ShiftKey) _canvas.SetShapeConstrain(true);
        if (!e.Control && !e.Alt && !e.Shift && e.KeyCode == Keys.Escape && _canvas.SelectionBounds.HasValue && !_canvas.InteractionInProgress)
        { _canvas.ClearSelection(); e.Handled = true; e.SuppressKeyPress = true; return; }
        if (!e.Control && !e.Alt && !e.Shift && e.KeyCode is Keys.Delete or Keys.Back && _canvas.SelectionBounds.HasValue && _canvas.Editable && !_canvas.InteractionInProgress)
        { DeleteSelectionUi(); e.Handled = true; e.SuppressKeyPress = true; return; }

        if (e.KeyCode == Keys.F2 && !e.Control && !e.Alt && !e.Shift)
        {
            MessageBox.Show(this,
                UiText.StatusSummaryBody(
                    _statusText?.Text,
                    Argb.ToRgbHex(_currentColor),
                    _brushSize.Value,
                    ActiveLayers[ActiveLayerIndex].Visible,
                    _mirrorHCheck.Checked,
                    _mirrorVCheck.Checked,
                    _gridCheck.Checked,
                    _referenceVisible.Checked,
                    _referenceOpacity.Value,
                    _scaleCombo.SelectedItem,
                    _placementCombo.SelectedItem),
                UiText.StatusSummaryTitle, MessageBoxButtons.OK, MessageBoxIcon.Information);
            if (_immersive) _canvas.Focus();
            e.Handled = true; e.SuppressKeyPress = true; return;
        }
        if (e.Control && e.Shift && !e.Alt)
        {
            switch (e.KeyCode)
            {
                case Keys.O: ShowRecentProjectsMenu(); break;
                case Keys.N: AddLayer(); break;
                case Keys.S: SaveProjectAs(); break;
                case Keys.G: ChooseGradientEndColor(); break;
                case Keys.Delete: DeleteLayer(); break;
                case Keys.H: ToggleLayerVisibility(); break;
                case Keys.L: RenameLayerUi(); break;
                case Keys.J: DuplicateLayer(); break;
                case Keys.E: MergeLayerDown(); break;
                case Keys.R: OpenReferenceImage(); break;
                case Keys.T: _referenceVisible.Checked = !_referenceVisible.Checked; break;
                case Keys.X: _scaleCombo.SelectedIndex = (_scaleCombo.SelectedIndex + 1) % _scaleCombo.Items.Count; break;
                case Keys.P: _placementCombo.SelectedIndex = 1 - _placementCombo.SelectedIndex; break;
                case Keys.D:
                    ShowResizeCanvasDialog();
                    break;
                default: goto OtherShortcuts;
            }
            e.Handled = true; e.SuppressKeyPress = true; return;
        }
        if (e.Control && e.Alt && !e.Shift && e.KeyCode is Keys.Up or Keys.Down)
        { MoveLayer(e.KeyCode == Keys.Up ? 1 : -1); e.Handled = true; e.SuppressKeyPress = true; return; }
        if (e.Control && e.Alt && !e.Shift)
        {
            switch (e.KeyCode)
            {
                case Keys.H: TransformSelectionUi(SelectionTransformKind.FlipHorizontal); break;
                case Keys.V: TransformSelectionUi(SelectionTransformKind.FlipVertical); break;
                case Keys.Left: TransformSelectionUi(SelectionTransformKind.Rotate90Ccw); break;
                case Keys.Right: TransformSelectionUi(SelectionTransformKind.Rotate90Cw); break;
                case Keys.R: TransformSelectionUi(SelectionTransformKind.Rotate180); break;
                case Keys.S: ScaleSelectionUi(); break;
                default: goto AfterControlAltShortcuts;
            }
            e.Handled = true; e.SuppressKeyPress = true; return;
        }
    AfterControlAltShortcuts:
        if (e.Alt && !e.Control && !e.Shift && e.KeyCode is Keys.Up or Keys.Down)
        {
            _referenceOpacity.Value = Math.Clamp(_referenceOpacity.Value + (e.KeyCode == Keys.Up ? 5 : -5), _referenceOpacity.Minimum, _referenceOpacity.Maximum);
            e.Handled = true; e.SuppressKeyPress = true; return;
        }
        if (e.Control && !e.Shift && !e.Alt && e.KeyCode == Keys.Delete)
        { ClearCanvas(); e.Handled = true; e.SuppressKeyPress = true; return; }
        if (e.Control && !e.Shift && !e.Alt && e.KeyCode == Keys.E)
        { ExportPng(); e.Handled = true; e.SuppressKeyPress = true; return; }

    OtherShortcuts:

        if (e.KeyCode == Keys.Space && !e.Control && !e.Alt)
        {
            _canvas.SetPanModifier(true);
            e.Handled = true;
            e.SuppressKeyPress = true;
            return;
        }

        if (e.Control && !e.Shift && e.KeyCode == Keys.Z) { DoUndo(); e.Handled = true; return; }
        if (e.Control && e.Shift && e.KeyCode == Keys.Z) { DoRedo(); e.Handled = true; return; }
        if (e.Control && e.KeyCode == Keys.Y) { DoRedo(); e.Handled = true; return; }
        if (e.Control && e.KeyCode == Keys.S) { SaveProject(); e.Handled = true; return; }
        if (e.Control && e.KeyCode == Keys.O) { OpenProject(); e.Handled = true; return; }
        if (e.Control && !e.Shift && !e.Alt && e.KeyCode == Keys.A) { SelectAllUi(); e.Handled = true; e.SuppressKeyPress = true; return; }
        if (e.Control && !e.Shift && !e.Alt && e.KeyCode == Keys.D) { if (!_canvas.InteractionInProgress) _canvas.ClearSelection(); e.Handled = true; e.SuppressKeyPress = true; return; }
        if (e.Control && !e.Shift && !e.Alt && e.KeyCode == Keys.X) { CutSelectionUi(); e.Handled = true; e.SuppressKeyPress = true; return; }
        if (e.Control && !e.Shift && !e.Alt && e.KeyCode == Keys.C) { CopySelectionUi(); e.Handled = true; e.SuppressKeyPress = true; return; }
        if (e.Control && !e.Shift && !e.Alt && e.KeyCode == Keys.V) { PasteSelectionUi(); e.Handled = true; e.SuppressKeyPress = true; return; }
        if (e.Control || e.Alt) return;

        switch (e.KeyCode)
        {
            case Keys.B: SetTool(ToolKind.Pencil); break;
            case Keys.E: SetTool(ToolKind.Eraser); break;
            case Keys.I: SetTool(ToolKind.Eyedropper); break;
            case Keys.G: SetTool(ToolKind.Fill); break;
            case Keys.L: SetTool(ToolKind.Line); break;
            case Keys.R: SetTool(ToolKind.Rectangle); break;
            case Keys.O: SetTool(ToolKind.Ellipse); break;
            case Keys.M: SetTool(ToolKind.Selection); break;
            case Keys.D: SetTool(ToolKind.Gradient); break;
            case Keys.U: _shapeFilledCheck.Checked = !_shapeFilledCheck.Checked; break;
            case Keys.C: AddCustomColor(); break;
            case Keys.F: FitCanvas(); break;
            case Keys.H: _mirrorHCheck.Checked = !_mirrorHCheck.Checked; break;
            case Keys.V: _mirrorVCheck.Checked = !_mirrorVCheck.Checked; break;
            case Keys.T: _gridCheck.Checked = !_gridCheck.Checked; break;
            case Keys.Oemcomma:
            case Keys.OemPeriod:
                int colorIndex = _palette.FindIndex(p => string.Equals(p, Argb.ToRgbHex(_currentColor), StringComparison.OrdinalIgnoreCase));
                int direction = e.KeyCode == Keys.OemPeriod ? 1 : -1;
                int next = colorIndex < 0 ? 0 : (colorIndex + direction + _palette.Count) % _palette.Count;
                SetCurrentColor(Argb.FromRgbHex(_palette[next]));
                break;
            case Keys.OemOpenBrackets:
                if (ActiveLayerIndex > 0) { ActiveLayerIndex--; RefreshLayerList(); ActivateLayer(); }
                break;
            case Keys.OemCloseBrackets:
                if (ActiveLayerIndex + 1 < ActiveLayers.Count) { ActiveLayerIndex++; RefreshLayerList(); ActivateLayer(); }
                break;
            case Keys.Oemplus: case Keys.Add: _brushSize.Value = Math.Min(_brushSize.Maximum, _brushSize.Value + 1); break;
            case Keys.OemMinus: case Keys.Subtract: _brushSize.Value = Math.Max(_brushSize.Minimum, _brushSize.Value - 1); break;
        }
    }

    private void ToggleImmersive()
    {
        if (_canvas.InteractionInProgress) return;
        SuspendLayout();
        if (!_immersive)
        {
            TrackNormalWindowBounds();
            _leftWasVisible = Visible ? _leftSidebar.Visible : (_leftHandle is PixelEdgeToggle lt && lt.PanelVisible);
            _rightWasVisible = Visible ? _rightSidebar.Visible : (_rightHandle is PixelEdgeToggle rt && rt.PanelVisible);
            _bottomWasVisible = Visible ? _animationBar.Visible : (_bottomHandle is PixelEdgeToggle bt && bt.PanelVisible);
            _previousBorder = FormBorderStyle;
            _previousWindowState = WindowState;
            _immersive = true;
            _leftDock.Visible = _rightDock.Visible = _bottomDock.Visible = false;
            _commandBar.Visible = _statusBar.Visible = false;
            WindowState = FormWindowState.Normal;
            FormBorderStyle = FormBorderStyle.None;
            WindowState = FormWindowState.Maximized;
        }
        else
        {
            WindowState = FormWindowState.Normal;
            FormBorderStyle = _previousBorder;
            _leftDock.Visible = _rightDock.Visible = _bottomDock.Visible = true;
            _setLeftVisible(_leftWasVisible);
            _setRightVisible(_rightWasVisible);
            _setBottomVisible(_bottomWasVisible);
            _commandBar.Visible = _statusBar.Visible = true;
            WindowState = _previousWindowState;
            _immersive = false;
        }
        ResumeLayout(true);
        _canvas.Focus();
    }

    private void ShowShortcutHelp()
    {
        using var dialog = new Form
        {
            Text = UiText.ShortcutsTitle, StartPosition = FormStartPosition.CenterParent,
            ClientSize = new Size(1020, 810), MinimumSize = new Size(820, 600),
            BackColor = PixelTheme.ChromeBg, ForeColor = PixelTheme.TextPrimary,
            Font = UiText.CreateUiFont(9F), ShowInTaskbar = false,
            MaximizeBox = false, MinimizeBox = false,
        };
        PixelTheme.ApplyDarkTitleBar(dialog);
        var header = new Panel { Dock = DockStyle.Top, Height = 92, Padding = new Padding(24, 10, 24, 0), BackColor = PixelTheme.ChromeBg };
        var title = new Label
        {
            Text = UiText.ShortcutsTitle, Dock = DockStyle.Top, Height = 40,
            Font = new Font(dialog.Font.FontFamily, 14F, FontStyle.Bold), ForeColor = PixelTheme.AccentBright
        };
        var subtitle = new Label
        {
            Text = UiText.ShortcutsSubtitle, Dock = DockStyle.Top, Height = 30,
            ForeColor = PixelTheme.TextSecondary
        };
        header.Controls.Add(subtitle);
        header.Controls.Add(title);

        var footer = new Panel { Dock = DockStyle.Bottom, Height = 65, Padding = new Padding(20, 12, 20, 12), BackColor = PixelTheme.ChromeBg };
        var close = new PixelButton { Text = UiText.ShortcutsClose, Dock = DockStyle.Right, Width = 128, DialogResult = DialogResult.Cancel, Tone = PixelButtonTone.Primary };
        footer.Controls.Add(close);
        dialog.CancelButton = close;
        dialog.AcceptButton = close;

        var columns = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Padding = new Padding(18, 0, 18, 0), BackColor = PixelTheme.ChromeBg };
        columns.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        columns.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        FlowLayoutPanel MakeColumn()
        {
            var col = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill, AutoScroll = true, FlowDirection = FlowDirection.TopDown,
                WrapContents = false, Padding = new Padding(4, 0, 8, 8), BackColor = PixelTheme.ChromeBg
            };
            PixelTheme.ApplyDarkScrollbars(col);
            return col;
        }
        var left = MakeColumn();
        var right = MakeColumn();
        columns.Controls.Add(left, 0, 0);
        columns.Controls.Add(right, 1, 0);

        void AddSection(FlowLayoutPanel column, string heading, Color accent, (string Keys, string Action)[] shortcuts)
        {
            var group = new PixelGroupBox
            {
                Text = heading, AccentColor = accent, Width = 446, Height = 38 + shortcuts.Length * 34,
                Margin = new Padding(0, 0, 0, 12)
            };
            for (int i = 0; i < shortcuts.Length; i++)
            {
                int y = 30 + i * 34;
                var keys = new Label
                {
                    Text = shortcuts[i].Keys, Left = 14, Top = y, Width = 205, Height = 28,
                    TextAlign = ContentAlignment.MiddleLeft, ForeColor = PixelTheme.AccentBright, BackColor = Color.Transparent
                };
                var action = new Label
                {
                    Text = shortcuts[i].Action, Left = 222, Top = y, Width = 212, Height = 28,
                    TextAlign = ContentAlignment.MiddleLeft, ForeColor = PixelTheme.TextPrimary, BackColor = Color.Transparent
                };
                group.Controls.Add(keys);
                group.Controls.Add(action);
            }
            column.Controls.Add(group);
        }

        AddSection(left, UiText.ShortcutsSectionMode, PixelTheme.Accent, UiText.ShortcutsModeItems());
        AddSection(left, UiText.ShortcutsSectionTools, PixelTheme.GoldAccent, UiText.ShortcutsToolItems());

        AddSection(right, UiText.ShortcutsSectionEdit, PixelTheme.CoralAccent, UiText.ShortcutsEditItems());
        AddSection(right, UiText.ShortcutsSectionLayers, PixelTheme.MintAccent, UiText.ShortcutsLayerItems());
        AddSection(right, UiText.ShortcutsSectionFiles, PixelTheme.VioletAccent, UiText.ShortcutsFileItems());

        dialog.Controls.Add(columns);
        dialog.Controls.Add(footer);
        dialog.Controls.Add(header);
        dialog.ShowDialog(this);
        if (_immersive) _canvas.Focus();
    }

    protected override void OnKeyUp(KeyEventArgs e)
    {
        base.OnKeyUp(e);
        if (e.KeyCode == Keys.Space) _canvas.SetPanModifier(false);
        if (e.KeyCode == Keys.ShiftKey) _canvas.SetShapeConstrain(false);
    }

    protected override void OnDeactivate(EventArgs e)
    {
        _canvas.SetPanModifier(false);
        _canvas.SetShapeConstrain(false);
        base.OnDeactivate(e);
    }

    private void FitCanvas()
    {
        _manualZoom = false;
        _canvasPanel.AutoScrollPosition = Point.Empty;
        _canvas.UpdateZoom(CanvasAvailable());
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        base.OnFormClosing(e);
        if (e.Cancel) return;
        if (_closingForUpdate)
        {
            SaveUiPreferences();
            ReleaseRecoveryLockOnly();
            return;
        }
        if (_playing) ToggleAnimation();

        if (!_dirty) { SaveUiPreferences(); CloseRecovery(); return; }

        var choice = MessageBox.Show(this, UiText.UnsavedChangesPrompt, UiText.CloseAppTitle,
            MessageBoxButtons.YesNoCancel, MessageBoxIcon.Warning);
        if (choice == DialogResult.Cancel)
        {
            e.Cancel = true;
        }
        else if (choice == DialogResult.Yes && !TrySaveProject())
            e.Cancel = true;
        if (!e.Cancel)
        {
            SaveUiPreferences();
            CloseRecovery();
        }
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        _canvas.UpdateZoom(CanvasAvailable());
        _recoveryPending = true;
        StartMcpPipe();
        try
        {
            if (_initialProjectPath is not null)
                OpenProjectFromPath(_initialProjectPath, confirmDiscard: false, showErrors: true);
            InitializeRecovery();
        }
        finally { _recoveryPending = false; }
        BeginInvoke(new Action(() => _ = CheckForUpdatesOnStartupAsync()));
    }

}
