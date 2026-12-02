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
    private NumericUpDown _brushSize = null!;
    private CheckBox _mirrorHCheck = null!, _mirrorVCheck = null!, _gridCheck = null!;
    private Button _undoButton = null!, _redoButton = null!;
    private readonly ToolTip _toolTip = new();
    private readonly Dictionary<ToolKind, Button> _toolButtons = new();
    private FlowLayoutPanel _paletteFlow = null!;
    private Panel _colorPreview = null!;
    private readonly List<Button> _swatches = new();
    private ComboBox _scaleCombo = null!;
    private ComboBox _placementCombo = null!;
    private Label? _statusText, _statusHint;
    private Panel _gradientPreview = null!;
    private Bitmap? _brandIcon;
    private SidebarWheelFilter? _sidebarWheelFilter;

    private static readonly int[] PresetSizes = { 8, 16, 32, 64, 128, 256, 512 };
    private static readonly int[] ExportScales = { 1, 2, 4, 8, 16 };

    public MainForm(int width = 32, int height = 32)
    {
        _grid = new PixelGrid(width, height);
        _palette = new List<string>(Palettes.Db32);
        _currentColor = Argb.FromRgb(0x000000);
        _layers.Add(new Layer(UiText.DefaultLayerName(1), _grid));
        _layers[0].SetHistoryBudget(_historyBudget);
        _frames.Add(new AnimationFrame(_layers));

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
        RestoreSizeSelection();
        SetTool(ToolKind.Pencil);
        _updatePreferences = UpdatePreferencesFile.Load(AppPaths.LocalAppDataRoot);
        _autosaveTimer.Tick += (_, _) => { SaveRecovery(); };
    }

    private string TitleText() =>
        $"PixelCanvas - {(_projectPath is null ? UiText.Untitled : Path.GetFileName(_projectPath))}{(_dirty ? "*" : "")}";

    private void UpdateTitle() => Text = TitleText();

    private void SetDirty()
    {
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
        _canvas = new CanvasControl(_grid);
        _canvas.Layers = _layers;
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
            if (_statusHint is null) return;
            int x = Math.Clamp(e.X / _canvas.Zoom, 0, _grid.Width - 1);
            int y = Math.Clamp(e.Y / _canvas.Zoom, 0, _grid.Height - 1);
            _statusHint.Text = UiText.StatusCoordinates(x, y);
        };
        _canvas.MouseLeave += (_, _) => { if (_statusHint is not null) _statusHint.Text = UiText.StatusHintDefault; };
        RegisterLocalizer(() => _toolTip.SetToolTip(_canvasPanel, UiText.CanvasPanelToolTip));
        _canvas.ColorPicked += SetCurrentColor;   // 统一入口：画布 / 调色板 / 预览同步
        _canvas.PixelsChanged += () => SetDirty();
        _canvas.StrokeCommitted += before =>
        {
            if (_canvas.LastStrokeChanged)
            {
                _history.Commit(before);
                UpdateUndoButtons();
            }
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
        (_leftDock, _leftHandle) = WrapWithInsetToggle(left, PixelToggleEdge.Left);
        (_rightDock, _rightHandle) = WrapWithInsetToggle(right, PixelToggleEdge.Right);
        (_bottomDock, _bottomHandle) = WrapWithInsetToggle(_animationBar, PixelToggleEdge.Bottom);

        Controls.Add(_canvasPanel);
        Controls.Add(_leftDock);
        Controls.Add(_rightDock);
        Controls.Add(_bottomDock);
        Controls.Add(_statusBar = BuildStatusBar());
        Controls.Add(_commandBar = BuildCommandBar());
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
            _statusHint.Text = UiText.StatusHintDefault;
            _updateLink.Text = _updateCheckRunning ? UiText.CheckingUpdates : UiText.CheckUpdates;
        });
        bar.Controls.Add(_statusText);
        bar.Controls.Add(_statusHint);
        bar.Controls.Add(_updateLink);
        bar.Controls.Add(languageLink);
        return bar;
    }

    private void UpdateStatus()
    {
        if (_statusText is null || _canvas is null || _layers.Count == 0) return;
        string tool = UiText.ToolStatusName(_canvas.Tool);
        _statusText.Text = $"■  {tool}     ·     {_grid.Width} × {_grid.Height} PX     ·     {_canvas.Zoom}×     ·     {_layers[_activeLayer].Name}";
    }

    /// <summary>
    /// 将左/右/下边栏与其 14px 内嵌折叠条封装在同一个框体容器内：
    /// 展开时箭头镶嵌在各自框线正中，收起时仅保留该 14px 纤细框条且不遮挡画布。
    /// </summary>
    private (Panel DockContainer, PixelEdgeToggle Toggle) WrapWithInsetToggle(Control content, PixelToggleEdge edge)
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

        toggle.Click += (_, _) =>
        {
            bool next = !toggle.PanelVisible;
            content.Visible = next;
            SyncState(next);
        };
        content.VisibleChanged += (_, _) =>
        {
            if (Visible) SyncState(content.Visible);
        };
        RegisterLocalizer(() => SyncState(Visible ? content.Visible : toggle.PanelVisible));
        return (dock, toggle);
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
        PixelButton AddCommand(Func<string> text, Func<string> tip, Action action, int width = 70, PixelButtonTone tone = PixelButtonTone.Default)
        {
            var button = new PixelButton { Width = width, Height = 32, Margin = new Padding(0, 0, 6, 0), Tone = tone };
            button.Click += (_, _) => action();
            bar.Controls.Add(button);
            RegisterLocalizer(() =>
            {
                button.Text = text();
                _toolTip.SetToolTip(button, tip());
            });
            return button;
        }
        AddCommand(() => UiText.CmdOpen, () => UiText.CmdOpenTip, OpenProject);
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
        var sizeGroup = new PixelGroupBox { AccentColor = PixelTheme.Accent, Width = 164, Height = 74, Margin = new Padding(0, 0, 0, 8) };
        _sizeCombo = new PixelComboBox { Left = 10, Top = 24, Width = 144 };
        foreach (int s in PresetSizes) _sizeCombo.Items.Add($"{s}×{s}");
        _sizeCombo.Items.Add(UiText.SizeCustom);
        _sizeCombo.SelectedIndex = 2;   // 32×32
        _sizeCombo.SelectedIndexChanged += OnSizeComboChanged;
        _sizeLabel = new Label { Left = 10, Top = 50, AutoSize = true, ForeColor = Color.DimGray };
        sizeGroup.Controls.Add(_sizeCombo);
        sizeGroup.Controls.Add(_sizeLabel);
        flow.Controls.Add(sizeGroup);

        // 工具
        var toolGroup = new PixelGroupBox { AccentColor = PixelTheme.AccentBright, Width = 164, Height = 190, Margin = new Padding(0, 0, 0, 8) };
        AddToolButton(toolGroup, ToolKind.Pencil, 0);
        AddToolButton(toolGroup, ToolKind.Eraser, 1);
        AddToolButton(toolGroup, ToolKind.Eyedropper, 2);
        AddToolButton(toolGroup, ToolKind.Fill, 3);
        AddToolButton(toolGroup, ToolKind.Line, 4);
        AddToolButton(toolGroup, ToolKind.Rectangle, 5);
        AddToolButton(toolGroup, ToolKind.Ellipse, 6);
        AddToolButton(toolGroup, ToolKind.Selection, 7);
        AddToolButton(toolGroup, ToolKind.Gradient, 8);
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
        _brushSize = new NumericUpDown { Left = 10, Top = 24, Width = 44, Minimum = 1, Maximum = 4, Value = 1 };
        _brushSize.ValueChanged += (_, _) =>
        {
            _canvas.BrushSize = (int)_brushSize.Value;
            _canvas.Invalidate();   // 刷新悬停高亮
        };
        var brushTip = new Label { Left = 60, Top = 27, AutoSize = true, ForeColor = Color.DimGray };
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
        var editGroup = new PixelGroupBox { AccentColor = PixelTheme.CoralAccent, Width = 164, Height = 100, Margin = new Padding(0, 0, 0, 8) };
        var clearButton = MakeButton("", 10, 56, 142);
        clearButton.Click += (_, _) => ClearCanvas();
        editGroup.Controls.Add(clearButton);
        var copyButton = MakeButton("", 10, 22, 68);
        var pasteButton = MakeButton("", 84, 22, 68);
        copyButton.Click += (_, _) => _canvas.CopySelection();
        pasteButton.Click += (_, _) => { SetTool(ToolKind.Selection); _canvas.PasteSelection(); };
        editGroup.Controls.Add(copyButton);
        editGroup.Controls.Add(pasteButton);
        flow.Controls.Add(editGroup);

        RegisterLocalizer(() =>
        {
            sizeGroup.Text = UiText.GroupCanvasSize;
            int selectedSize = _sizeCombo.SelectedIndex;
            _sizeCombo.Items[PresetSizes.Length] = UiText.SizeCustom;
            _sizeCombo.SelectedIndex = selectedSize;
            _toolTip.SetToolTip(_sizeCombo, UiText.SizeComboTip);

            toolGroup.Text = UiText.GroupTools;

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
            clearButton.Text = UiText.ClearCurrentLayer;
            _toolTip.SetToolTip(copyButton, UiText.SelectionCopyTip);
            _toolTip.SetToolTip(pasteButton, UiText.SelectionPasteTip);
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

        var layerGroup = new PixelGroupBox { AccentColor = PixelTheme.MintAccent, Width = 192, Height = 176, Margin = new Padding(0, 0, 0, 8) };
        _layerList = new PixelListBox { Left = 8, Top = 22, Width = 176, Height = 74 };
        _layerList.SelectedIndexChanged += (_, _) =>
        {
            if (_updatingLayers || _layerList.SelectedIndex < 0) return;
            _activeLayer = _layers.Count - 1 - _layerList.SelectedIndex;
            ActivateLayer();
        };
        var addLayer = MakeButton("", 8, 100, 54);
        var deleteLayer = MakeButton("", 69, 100, 54);
        var visibility = MakeButton("", 130, 100, 54);
        var upLayer = MakeButton("", 8, 134, 84);
        var downLayer = MakeButton("", 100, 134, 84);
        addLayer.Click += (_, _) => AddLayer();
        deleteLayer.Click += (_, _) => DeleteLayer();
        visibility.Click += (_, _) => ToggleLayerVisibility();
        upLayer.Click += (_, _) => MoveLayer(1);
        downLayer.Click += (_, _) => MoveLayer(-1);
        layerGroup.Controls.AddRange(new Control[] { _layerList, addLayer, deleteLayer, visibility, upLayer, downLayer });
        flow.Controls.Add(layerGroup);
        flow.Controls.SetChildIndex(layerGroup, 1);

        RegisterLocalizer(() =>
        {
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
        try
        {
            using var source = Image.FromFile(dialog.FileName);
            _canvas.SetReferenceImage(new Bitmap(source), Path.GetFullPath(dialog.FileName));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or OutOfMemoryException or System.Runtime.InteropServices.ExternalException)
        {
            MessageBox.Show(this, UiText.ReferenceOpenFailed(ex.Message), UiText.ReferenceDialogTitle, MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void RefreshLayerList()
    {
        _updatingLayers = true;
        _layerList.Items.Clear();
        for (int i = _layers.Count - 1; i >= 0; i--)
            _layerList.Items.Add($"{(_layers[i].Visible ? "●" : "○")} {_layers[i].Name}");
        _layerList.SelectedIndex = _layers.Count - 1 - _activeLayer;
        _updatingLayers = false;
    }

    private void ActivateLayer()
    {
        _grid = _layers[_activeLayer].Grid;
        _canvas.Editable = _layers[_activeLayer].Visible;
        _canvas.SetGrid(_grid);
        UpdateUndoButtons();
        UpdateStatus();
    }

    private void AddLayer()
    {
        if (_layers.Count >= 32) { MessageBox.Show(this, UiText.LayerMaxReached); return; }
        if (_frames.Count > 1 && _frames.Sum(f => (long)f.Layers.Count * _grid.Width * _grid.Height) + (long)_grid.Width * _grid.Height > ProjectFile.MaxAnimationPixels) { MessageBox.Show(this, UiText.AnimationPixelLimitReached, UiText.LayerTitle); return; }
        int number = 1;
        while (_layers.Any(l => l.Name == UiText.DefaultLayerName(number))) number++;
        RecordStructure();
        var layer = new Layer(UiText.DefaultLayerName(number), new PixelGrid(_grid.Width, _grid.Height));
        layer.SetHistoryBudget(_historyBudget);
        _layers.Insert(++_activeLayer, layer);
        RefreshLayerList(); ActivateLayer(); SetDirty();
    }

    private void DeleteLayer()
    {
        if (_layers.Count == 1) { MessageBox.Show(this, UiText.LayerMinRequired); return; }
        if (MessageBox.Show(this, UiText.DeleteLayerConfirm(_layers[_activeLayer].Name), UiText.DeleteLayerTitle, MessageBoxButtons.OKCancel, MessageBoxIcon.Warning) != DialogResult.OK) return;
        RecordStructure();
        _layers.RemoveAt(_activeLayer);
        _activeLayer = Math.Min(_activeLayer, _layers.Count - 1);
        RefreshLayerList(); ActivateLayer(); SetDirty();
    }

    private void ToggleLayerVisibility()
    {
        RecordStructure();
        var layer = _layers[_activeLayer];
        layer.Visible = !layer.Visible;
        RefreshLayerList(); ActivateLayer(); SetDirty();
    }

    private void MoveLayer(int delta)
    {
        int target = _activeLayer + delta;
        if (target < 0 || target >= _layers.Count) return;
        RecordStructure();
        (_layers[_activeLayer], _layers[target]) = (_layers[target], _layers[_activeLayer]);
        _activeLayer = target;
        RefreshLayerList(); ActivateLayer(); SetDirty();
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
        if (!_layers[_activeLayer].Visible) { MessageBox.Show(this, UiText.ShowCurrentLayerFirst, UiText.ReplaceColorTitle); return; }
        using var source = new ColorDialog { FullOpen = true, Color = Color.FromArgb(_currentColor) };
        MessageBox.Show(this, UiText.ReplaceColorPickSource, UiText.ReplaceColorTitle);
        if (source.ShowDialog(this) != DialogResult.OK) return;
        using var target = new ColorDialog { FullOpen = true, Color = Color.FromArgb(_currentColor) };
        MessageBox.Show(this, UiText.ReplaceColorPickTarget, UiText.ReplaceColorTitle);
        if (target.ShowDialog(this) != DialogResult.OK) return;
        var args = new System.Text.Json.Nodes.JsonObject { ["from_color"] = $"#{source.Color.R:X2}{source.Color.G:X2}{source.Color.B:X2}", ["to_color"] = $"#{target.Color.R:X2}{target.Color.G:X2}{target.Color.B:X2}" };
        var (_, count) = McpCanvas.ReplaceColor(args, _layers, _activeLayer);
        if (count > 0) { _canvas.RefreshFromData(); UpdateUndoButtons(); SetDirty(); }
        MessageBox.Show(this, UiText.ReplaceColorDone(count), UiText.ReplaceColorTitle);
    }

    private void LoadPaletteUi()
    {
        if (_playing) return;
        using var dialog = new OpenFileDialog { Filter = UiText.PaletteFileFilter, InitialDirectory = OutputPaths.DirectoryPath(".pxpal") };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        try { ApplyPalette(PaletteFile.Load(dialog.FileName)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or System.Text.Json.JsonException)
        { MessageBox.Show(this, UiText.PaletteLoadFailed(ex.Message), UiText.PaletteTitle, MessageBoxButtons.OK, MessageBoxIcon.Error); }
    }

    private void SavePaletteUi()
    {
        using var dialog = new SaveFileDialog { Filter = UiText.PaletteFileFilter, InitialDirectory = OutputPaths.DirectoryPath(".pxpal"), FileName = "palette.pxpal" };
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
        if (_applyingLocalization) return;
        int index = _sizeCombo.SelectedIndex;
        if (index < 0) return;

        if (index < PresetSizes.Length)
        {
            int s = PresetSizes[index];
            if (s == _grid.Width && s == _grid.Height) return;
            if (!ChangeSize(s, s))
                RestoreSizeSelection();          // 用户取消：恢复下拉框到当前实际尺寸
        }
        else
        {
            using var dlg = new SizeDialog(_grid.Width, _grid.Height);
            if (dlg.ShowDialog(this) == DialogResult.OK)
                ChangeSize(dlg.ValueWidth, dlg.ValueHeight);
            RestoreSizeSelection();
        }
    }

    /// <summary>切换画布尺寸（确认 → 清空画布与撤销历史）。返回 false 表示用户取消。</summary>
    private bool ChangeSize(int w, int h)
    {
        if (w == _grid.Width && h == _grid.Height) return true;
        var r = MessageBox.Show(this,
            UiText.ResizeConfirm(w, h),
            UiText.ResizeTitle, MessageBoxButtons.OKCancel, MessageBoxIcon.Question);
        if (r != DialogResult.OK) return false;
        ApplyCanvasSize(w, h);
        return true;
    }

    private void ApplyCanvasSize(int w, int h)
    {
        _grid = new PixelGrid(w, h);
        _layers = new List<Layer> { new(UiText.DefaultLayerName(1), _grid) };
        _frames = new List<AnimationFrame> { new(_layers) }; _activeFrame = 0;
        _structureUndo.Clear();
        _historyBudget = new HistoryBudget();
        _layers[0].SetHistoryBudget(_historyBudget);
        _activeLayer = 0;
        _canvas.Layers = _layers;
        _canvas.Editable = true;
        RefreshLayerList();
        _canvas.SetGrid(_grid);
        _manualZoom = false;
        _canvas.UpdateZoom(CanvasAvailable());
        UpdateUndoButtons();
        UpdateSizeLabel();
        RefreshAnimationControls();
        SetDirty();
    }

    /// <summary>让尺寸下拉框反映当前实际尺寸（预设方形则选中，否则清空选择）。</summary>
    private void RestoreSizeSelection()
    {
        int idx = Array.IndexOf(PresetSizes, _grid.Width);
        _sizeCombo.SelectedIndex = (_grid.Height == _grid.Width && idx >= 0) ? idx : -1;
        UpdateSizeLabel();
    }

    private void UpdateSizeLabel()
    {
        _sizeLabel.Text = UiText.CurrentSizeLabel(_grid.Width, _grid.Height);
        UpdateStatus();
    }

    /// <summary>自定义尺寸对话框：宽/高文本框 + 校验（4–512，非法弹错误且不应用）。</summary>
    private sealed class SizeDialog : Form
    {
        private readonly TextBox _w = new();
        private readonly TextBox _h = new();
        public int ValueWidth { get; private set; }
        public int ValueHeight { get; private set; }

        public SizeDialog(int curW, int curH)
        {
            Text = UiText.CustomSizeTitle;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterParent;
            MaximizeBox = MinimizeBox = false;
            ClientSize = new Size(450, 195);
            Font = UiText.CreateUiFont(9F);

            var lblW = new Label { Text = UiText.CustomSizeWidthLabel, Location = new Point(24, 27), AutoSize = true };
            _w.SetBounds(180, 21, 210, 35);
            _w.Text = curW.ToString();
            var lblH = new Label { Text = UiText.CustomSizeHeightLabel, Location = new Point(24, 78), AutoSize = true };
            _h.SetBounds(180, 72, 210, 35);
            _h.Text = curH.ToString();
            var ok = new PixelButton { Text = UiText.Ok, DialogResult = DialogResult.OK, Location = new Point(180, 132), Size = new Size(105, 36), Tone = PixelButtonTone.Primary };
            ok.Click += OnOk;
            var cancel = new PixelButton { Text = UiText.Cancel, DialogResult = DialogResult.Cancel, Location = new Point(300, 132), Size = new Size(105, 36) };
            Controls.AddRange(new Control[] { lblW, _w, lblH, _h, ok, cancel });
            AcceptButton = ok;
            CancelButton = cancel;
            PixelTheme.ApplyThemeTree(this);
        }

        private void OnOk(object? sender, EventArgs e)
        {
            if (!int.TryParse(_w.Text.Trim(), out int w) || !int.TryParse(_h.Text.Trim(), out int h)
                || w < 4 || w > 512 || h < 4 || h > 512)
            {
                MessageBox.Show(this, UiText.CustomSizeInvalidMessage, UiText.CustomSizeInvalidTitle,
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                DialogResult = DialogResult.None;   // 校验不通过：不关闭对话框
                return;
            }
            ValueWidth = w;
            ValueHeight = h;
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
        SyncCurrentFrame();
        var best = BestPixelHistory(redo);
        bool structure = redo ? _structureUndo.CanRedo : _structureUndo.CanUndo;
        if (best is null && !structure) return false;
        long pixelSeq = best?.Item3 ?? (redo ? long.MaxValue : long.MinValue);
        bool structureFirst = structure && (best is null ||
            (redo ? _structureUndo.RedoSeq < pixelSeq : _structureUndo.UndoSeq > pixelSeq));
        if (structureFirst)
        {
            var current = CaptureStructure();
            RestoreStructureSnapshot(redo ? _structureUndo.Redo(current) : _structureUndo.Undo(current));
        }
        else
        {
            int frameIndex = best!.Value.Item1, layerIndex = best.Value.Item2;
            if (frameIndex != _activeFrame) SwitchFrame(frameIndex);
            if (layerIndex != _activeLayer) { _activeLayer = layerIndex; ActivateLayer(); }
            var layer = _layers[layerIndex];
            int[] current = layer.Grid.Snapshot();
            layer.Grid.Restore(redo ? layer.History.Redo(current) : layer.History.Undo(current));
            _canvas.RefreshFromData();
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
        _undoButton.Enabled = _history.CanUndo || _structureUndo.CanUndo;
        _redoButton.Enabled = _history.CanRedo || _structureUndo.CanRedo;
    }

    private void ClearCanvas()
    {
        if (!_layers[_activeLayer].Visible) return;
        if (!HasAnyPixel(_grid)) return;         // 已是空画布：不必弹确认框，也不产生历史步骤
        if (MessageBox.Show(this, UiText.ClearLayerConfirm, UiText.ClearLayerTitle,
                MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
        int[] before = _grid.Snapshot();
        _grid.Clear();
        _canvas.RefreshFromData();
        _history.Commit(before);
        UpdateUndoButtons();
        SetDirty();
    }

    private static bool HasAnyPixel(PixelGrid grid)
    {
        foreach (int p in grid.RawPixels)
            if (p != 0) return true;
        return false;
    }

    // ---------- 工程保存 / 载入 ----------

    private void SaveProject()
    {
        if (!EnsureProjectPath()) return;
        if (!TryWriteProject(_projectPath!)) return;
        _dirty = false;
        DeleteOwnRecovery();
        UpdateTitle();
    }

    private void SaveProjectAs()
    {
        using var dialog = new SaveFileDialog
        {
            Filter = UiText.ProjectFileFilter,
            InitialDirectory = OutputPaths.DirectoryPath(".pxproj", _frames.Count > 1),
            FileName = _projectPath is null ? UiText.DefaultProjectFileName : Path.GetFileName(_projectPath),
        };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        byte[]? expected;
        try { expected = Fingerprint(dialog.FileName); }
        catch (Exception ex) { MessageBox.Show(this, UiText.CannotCheckTargetFile(ex.Message), UiText.SaveProjectTitle, MessageBoxButtons.OK, MessageBoxIcon.Error); return; }
        if (!TryWriteProject(dialog.FileName, expected, useCurrentFingerprint: false)) return;
        _projectPath = dialog.FileName;
        _dirty = false;
        DeleteOwnRecovery();
        UpdateTitle();
    }

    /// <summary>确保已有工程路径；没有则弹出保存对话框并记录（用户取消返回 false）。</summary>
    private bool EnsureProjectPath()
    {
        if (_projectPath != null) return true;
        using var dlg = new SaveFileDialog
        {
            Filter = UiText.ProjectFileFilter,
            InitialDirectory = OutputPaths.DirectoryPath(".pxproj", _frames.Count > 1),
            FileName = UiText.DefaultProjectFileName,
        };
        if (dlg.ShowDialog(this) != DialogResult.OK) return false;
        try { _projectFingerprint = Fingerprint(dlg.FileName); }
        catch (Exception ex) { MessageBox.Show(this, UiText.CannotCheckTargetFile(ex.Message), UiText.SaveProjectTitle, MessageBoxButtons.OK, MessageBoxIcon.Error); return false; }
        _projectPath = dlg.FileName;
        return true;
    }

    /// <summary>写入工程文件；失败弹错误提示并返回 false（保留路径便于重试）。</summary>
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

    private void WriteProjectChecked(string path, byte[]? expected)
    {
        if (!SameFingerprint(expected, Fingerprint(path)))
            throw new IOException(UiText.ProjectChangedExternally);
        SyncCurrentFrame();
        ProjectFile.Save(path, _layers, _activeLayer, _palette, overwrite: expected is not null, frames: _frames, activeFrame: _activeFrame, framesPerSecond: _fps);
        _projectFingerprint = Fingerprint(path) ?? throw new IOException(UiText.ProjectVerifyAfterSaveFailed);
    }

    private bool TryWriteProject(string path, byte[]? expected = null, bool useCurrentFingerprint = true)
    {
        try
        {
            WriteProjectChecked(path, useCurrentFingerprint ? _projectFingerprint : expected);
            return true;
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, UiText.SaveFailed(ex.Message), UiText.SaveProjectTitle,
                MessageBoxButtons.OK, MessageBoxIcon.Error);
            return false;
        }
    }

    private void OpenProject()
    {
        using var dlg = new OpenFileDialog
        {
            Filter = UiText.ProjectFileFilter,
        };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;

        if (_dirty)
        {
            var choice = MessageBox.Show(this, UiText.UnsavedChangesPrompt, UiText.OpenProjectTitle,
                MessageBoxButtons.YesNoCancel, MessageBoxIcon.Warning);
            if (choice == DialogResult.Cancel) return;
            if (choice == DialogResult.Yes)
            {
                if (!EnsureProjectPath() || !TryWriteProject(_projectPath!)) return;
                _dirty = false;
                UpdateTitle();
            }
        }

        byte[]? before;
        try { before = Fingerprint(dlg.FileName); }
        catch (Exception ex) { MessageBox.Show(this, UiText.CannotInspectProject(ex.Message), UiText.OpenProjectTitle, MessageBoxButtons.OK, MessageBoxIcon.Error); return; }
        var result = ProjectFile.TryLoad(dlg.FileName, out string error);
        if (result is null)
        {
            MessageBox.Show(this, UiText.CannotOpenProject(error), UiText.OpenProjectTitle,
                MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;                              // 校验失败：当前画布保持不变
        }

        byte[]? after;
        try { after = Fingerprint(dlg.FileName); }
        catch (Exception ex) { MessageBox.Show(this, UiText.CannotInspectProject(ex.Message), UiText.OpenProjectTitle, MessageBoxButtons.OK, MessageBoxIcon.Error); return; }
        if (before is null || !SameFingerprint(before, after)) { MessageBox.Show(this, UiText.ProjectChangedWhileReading, UiText.OpenProjectTitle, MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
        ApplyLoadedProject(result, dlg.FileName, after!);
    }

    private void ApplyLoadedProject(ProjectFile.LoadResult result, string path, byte[] fingerprint)
    {
        DeleteOwnRecovery();
        _frames = result.Frames;
        _activeFrame = result.ActiveFrame;
        _fps = result.FramesPerSecond;
        _animationTimer.Interval = AnimationClock.PollIntervalMs(_fps);
        _grid = result.Grid;
        _layers = result.Layers;
        _historyBudget = new HistoryBudget();
        foreach (var frame in _frames) foreach (var layer in frame.Layers) layer.SetHistoryBudget(_historyBudget);
        _structureUndo.Clear();
        _activeLayer = result.ActiveLayer;
        _palette = result.Palette;
        _canvas.Layers = _layers;
        _canvas.Editable = _layers[_activeLayer].Visible;
        RefreshLayerList();
        _projectPath = path;
        _projectFingerprint = fingerprint;
        _dirty = false;

        _canvas.SetGrid(_grid);
        _manualZoom = false;
        _canvas.UpdateZoom(CanvasAvailable());
        SetCurrentColor(Argb.FromRgbHex(_palette[0]));
        RebuildPaletteUi();
        RestoreSizeSelection();
        UpdateUndoButtons();
        UpdateTitle();
        RefreshAnimationControls();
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
            FileName = $"pixel-art-{_grid.Width}x{_grid.Height}" + (animation ? ".gif" : ".png"),
        };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;

        try
        {
            if (string.Equals(Path.GetExtension(dlg.FileName), ".svg", StringComparison.OrdinalIgnoreCase))
            {
                // SVG 是矢量的，不需要放大倍数；导出当前帧的可见图层
                SyncCurrentFrame();
                SvgExport.Save(dlg.FileName, FrameComposite.Flatten(_layers, _grid.Width, _grid.Height), _grid.Width, _grid.Height, overwrite: true);
                return;
            }
            if (string.Equals(Path.GetExtension(dlg.FileName), ".gif", StringComparison.OrdinalIgnoreCase))
            {
                if (!AskGifPalette(out var gifPalette)) return;
                SyncCurrentFrame();
                GifExport.Save(dlg.FileName, _frames, _fps, scale, overwrite: true, palette: gifPalette);
                return;
            }
            using var bmp = new Bitmap(_grid.Width * scale, _grid.Height * scale, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp))
            {
                g.InterpolationMode = InterpolationMode.NearestNeighbor;   // 最近邻放大
                g.PixelOffsetMode = PixelOffsetMode.Half;
                g.DrawImage(_canvas.NativeBitmap,
                    new Rectangle(0, 0, bmp.Width, bmp.Height),
                    new Rectangle(0, 0, _grid.Width, _grid.Height),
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

        if (e.KeyCode == Keys.F2 && !e.Control && !e.Alt && !e.Shift)
        {
            MessageBox.Show(this,
                UiText.StatusSummaryBody(
                    _statusText?.Text,
                    Argb.ToRgbHex(_currentColor),
                    _brushSize.Value,
                    _layers[_activeLayer].Visible,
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
                case Keys.N: AddLayer(); break;
                case Keys.S: SaveProjectAs(); break;
                case Keys.G: ChooseGradientEndColor(); break;
                case Keys.Delete: DeleteLayer(); break;
                case Keys.H: ToggleLayerVisibility(); break;
                case Keys.R: OpenReferenceImage(); break;
                case Keys.T: _referenceVisible.Checked = !_referenceVisible.Checked; break;
                case Keys.X: _scaleCombo.SelectedIndex = (_scaleCombo.SelectedIndex + 1) % _scaleCombo.Items.Count; break;
                case Keys.P: _placementCombo.SelectedIndex = 1 - _placementCombo.SelectedIndex; break;
                case Keys.D:
                    using (var dialog = new SizeDialog(_grid.Width, _grid.Height))
                        if (dialog.ShowDialog(this) == DialogResult.OK) ChangeSize(dialog.ValueWidth, dialog.ValueHeight);
                    RestoreSizeSelection();
                    break;
                default: goto OtherShortcuts;
            }
            e.Handled = true; e.SuppressKeyPress = true; return;
        }
        if (e.Control && e.Alt && !e.Shift && e.KeyCode is Keys.Up or Keys.Down)
        { MoveLayer(e.KeyCode == Keys.Up ? 1 : -1); e.Handled = true; e.SuppressKeyPress = true; return; }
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
        if (e.Control && e.KeyCode == Keys.C) { _canvas.CopySelection(); e.Handled = true; e.SuppressKeyPress = true; return; }
        if (e.Control && e.KeyCode == Keys.V) { SetTool(ToolKind.Selection); _canvas.PasteSelection(); e.Handled = true; e.SuppressKeyPress = true; return; }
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
                if (_activeLayer > 0) { _activeLayer--; RefreshLayerList(); ActivateLayer(); }
                break;
            case Keys.OemCloseBrackets:
                if (_activeLayer + 1 < _layers.Count) { _activeLayer++; RefreshLayerList(); ActivateLayer(); }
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
            _leftSidebar.Visible = _leftWasVisible;
            _rightSidebar.Visible = _rightWasVisible;
            _animationBar.Visible = _bottomWasVisible;
            if (_leftHandle is PixelEdgeToggle lt) lt.PanelVisible = _leftWasVisible;
            if (_rightHandle is PixelEdgeToggle rt) rt.PanelVisible = _rightWasVisible;
            if (_bottomHandle is PixelEdgeToggle bt) bt.PanelVisible = _bottomWasVisible;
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
    }

    protected override void OnDeactivate(EventArgs e)
    {
        _canvas.SetPanModifier(false);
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
            ReleaseRecoveryLockOnly();
            return;
        }
        if (_playing) ToggleAnimation();

        if (!_dirty) { CloseRecovery(); return; }

        var choice = MessageBox.Show(this, UiText.UnsavedChangesPrompt, UiText.CloseAppTitle,
            MessageBoxButtons.YesNoCancel, MessageBoxIcon.Warning);
        if (choice == DialogResult.Cancel)
        {
            e.Cancel = true;
        }
        else if (choice == DialogResult.Yes)
        {
            if (!EnsureProjectPath()) { e.Cancel = true; return; }   // 用户在保存对话框取消
            if (!TryWriteProject(_projectPath!)) e.Cancel = true;    // 保存失败：不丢失数据
            else _dirty = false;
        }
        if (!e.Cancel) CloseRecovery();
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        _canvas.UpdateZoom(CanvasAvailable());
        _recoveryPending = true;
        StartMcpPipe();
        try { InitializeRecovery(); }
        finally { _recoveryPending = false; }
        BeginInvoke(new Action(() => _ = CheckForUpdatesOnStartupAsync()));
    }

    private void InitializeRecovery()
    {
        try
        {
            Directory.CreateDirectory(_recoveryDirectory);
            _recoveryLock = new FileStream(Path.ChangeExtension(RecoveryPath, ".lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            foreach (string candidate in Directory.GetFiles(_recoveryDirectory, "*.pxproj").OrderByDescending(File.GetLastWriteTimeUtc))
            {
                if (string.Equals(candidate, RecoveryPath, StringComparison.OrdinalIgnoreCase)) continue;
                FileStream candidateLock;
                try { candidateLock = new FileStream(Path.ChangeExtension(candidate, ".lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
                catch (IOException) { continue; }
                using (candidateLock)
                {
                    var choice = MessageBox.Show(this, UiText.RecoveryPromptBody(File.GetLastWriteTime(candidate)), UiText.RecoveryPromptTitle, MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                    if (choice != DialogResult.Yes) break;
                    var result = ProjectFile.TryLoad(candidate, out string error);
                    if (result is null) { MessageBox.Show(this, UiText.RecoveryFailed(error), UiText.RecoveryFailedTitle, MessageBoxButtons.OK, MessageBoxIcon.Error); break; }
                    // 先写入当前会话的副本，确认成功后才移除旧副本。
                    ProjectFile.Save(RecoveryPath, result.Layers, result.ActiveLayer, result.Palette, frames: result.Frames, activeFrame: result.ActiveFrame, framesPerSecond: result.FramesPerSecond);
                    _frames = result.Frames; _activeFrame = result.ActiveFrame; _fps = result.FramesPerSecond;
                    _animationTimer.Interval = AnimationClock.PollIntervalMs(_fps);
                    _layers = result.Layers;
                    _historyBudget = new HistoryBudget();
                    foreach (var frame in _frames) foreach (var layer in frame.Layers) layer.SetHistoryBudget(_historyBudget);
                    // 撤销历史与副本一起恢复；文件缺失或与文档对不上时静默跳过，不影响作品本身。
                    UndoJournal.TryLoad(Path.ChangeExtension(candidate, ".undo"), _frames, out _);
                    _structureUndo.Clear();
                    _activeLayer = result.ActiveLayer;
                    _grid = result.Grid;
                    _palette = result.Palette;
                    _projectPath = null;
                    _projectFingerprint = null;
                    _canvas.Layers = _layers;
                    _canvas.Editable = _layers[_activeLayer].Visible;
                    _canvas.SetGrid(_grid);
                    _manualZoom = false;
                    _canvas.UpdateZoom(CanvasAvailable());
                    RefreshLayerList();
                    SetCurrentColor(Argb.FromRgbHex(_palette[0]));
                    RebuildPaletteUi(); RestoreSizeSelection(); UpdateUndoButtons(); RefreshAnimationControls();
                    _dirty = true; UpdateTitle();
                    try { File.Delete(candidate); } catch { }
                    try { File.Delete(Path.ChangeExtension(candidate, ".undo")); } catch { }
                    break;
                }
            }
            _autosaveTimer.Start();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, UiText.AutosaveInitFailed(ex.Message), UiText.AutosaveTitle, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private bool SaveRecovery()
    {
        if (!_dirty) return true;
        if (_canvas.InteractionInProgress || _recoveryLock is null) return false;
        try
        {
            SyncCurrentFrame();
            ProjectFile.Save(RecoveryPath, _layers, _activeLayer, _palette, frames: _frames, activeFrame: _activeFrame, framesPerSecond: _fps);
            SaveRecoveryUndo();
            _autosaveErrorShown = false;
            return true;
        }
        catch (Exception ex)
        {
            if (!_autosaveErrorShown)
            {
                _autosaveErrorShown = true;
                MessageBox.Show(this, UiText.AutosaveFailed(ex.Message), UiText.AutosaveTitle, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            return false;
        }
    }

    /// <summary>把像素撤销栈写入副本旁；失败只影响撤销历史的可恢复性，不打断自动保存。</summary>
    private void SaveRecoveryUndo()
    {
        try { UndoJournal.Save(RecoveryUndoPath, _frames); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { }
    }

    private void DeleteOwnRecovery()
    {
        try { if (File.Exists(RecoveryPath)) File.Delete(RecoveryPath); } catch { }
        try { if (File.Exists(RecoveryUndoPath)) File.Delete(RecoveryUndoPath); } catch { }
    }

    private void CloseRecovery()
    {
        _autosaveTimer.Stop();
        _animationTimer.Stop();
        DeleteOwnRecovery();
        _recoveryLock?.Dispose();
        _recoveryLock = null;
        try { File.Delete(Path.ChangeExtension(RecoveryPath, ".lock")); } catch { }
    }
}
