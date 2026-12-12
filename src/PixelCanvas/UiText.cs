using System.Drawing;

namespace PixelCanvas;

/// <summary>
/// 桌面 UI 强类型中/英双语词典（零外部 satellite DLL 依赖，完全兼容单文件/精简包发布并支持热切换）。
/// </summary>
internal static class UiText
{
    private static UiLanguagePreference _preference = UiLanguagePreference.Auto;
    private static UiLanguage _current = ResolveStartupLanguage(out _preference);

    internal static UiLanguagePreference CurrentPreference => _preference;
    internal static UiLanguage CurrentLanguage
    {
        get => _current;
        set => _current = value;
    }

    internal static bool IsEnglish => _current == UiLanguage.En;
    internal static string FontFamilyName => IsEnglish ? "Segoe UI" : "Microsoft YaHei UI";

    internal static Font CreateUiFont(float size = 9F, FontStyle style = FontStyle.Regular) =>
        new(FontFamilyName, size, style);

    internal static void ReloadFromSettings()
    {
        _current = ResolveStartupLanguage(out _preference);
    }

    internal static void SetPreference(UiLanguagePreference preference, bool save = true, string? settingsRoot = null)
    {
        _preference = preference;
        _current = UiLanguageResolver.Resolve(preference);
        if (!save) return;
        try { UiPreferencesFile.Update(settingsRoot ?? AppPaths.SettingsRoot, current => current with { Language = preference }); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { }
    }

    private static UiLanguage ResolveStartupLanguage(out UiLanguagePreference preference)
    {
        preference = UiPreferencesFile.Load(AppPaths.SettingsRoot).Language;
        string? env = Environment.GetEnvironmentVariable(UiLanguageResolver.LanguageEnv);
        return UiLanguageResolver.Resolve(preference, envOverride: env);
    }

    private static string T(string zh, string en) => IsEnglish ? en : zh;

    // ---------- 通用 / 入口 ----------
    internal static string InvalidStartupSizeError => T(
        "启动参数无效：可传入单个 .pxproj 工程文件路径，或 4 至 512 之间的画布宽高两个整数。",
        "Invalid startup arguments: pass a single .pxproj project path, or two integer canvas dimensions between 4 and 512.");
    internal static string Untitled => T("未命名", "Untitled");
    internal static string DefaultProjectFileName => T("未命名.pxproj", "untitled.pxproj");
    internal static string DefaultLayerName(int number) => IsEnglish ? $"Layer {number}" : $"图层 {number}";
    internal static string Ok => T("确定", "OK");
    internal static string Cancel => T("取消", "Cancel");
    internal static string Close => T("关闭", "Close");

    // ---------- 语言菜单 ----------
    internal static string LanguageMenuButton => T("中文 ▾", "EN ▾");
    internal static string LanguageMenuToolTip => T("切换界面语言（中文 / English）", "Switch UI language (中文 / English)");
    internal static string LanguageMenuAccessibleName => T("界面语言", "UI Language");
    internal static string LanguageAuto => T("跟随系统 (Auto)", "System Default");
    internal static string LanguageZhCn => "简体中文";
    internal static string LanguageEn => "English";

    // ---------- 状态栏 / 侧边栏手柄 ----------
    internal static string StatusHintDefault => T("滚轮缩放  /  中键平移", "Wheel Zoom  /  Middle Pan");
    internal static string ImageAlphaNotice => T("已转换半透明像素（α < 128 透明，α ≥ 128 不透明）", "Converted partial alpha (below 128 transparent, 128+ opaque)");
    internal static string StatusCoordinates(int x, int y) => $"X {x}   Y {y}     ·     {StatusHintDefault}";
    internal static string StatusSelection(int width, int height, int x, int y) => IsEnglish ? $"Sel {width}×{height} ({x},{y})" : $"选区 {width}×{height} ({x},{y})";
    internal static string CanvasPanelToolTip => T(
        "在画布上滚动鼠标滚轮可缩放；放大后可使用滚动条移动画布。",
        "Scroll mouse wheel over the canvas to zoom; use scrollbars or middle-drag to pan.");
    internal static string CheckUpdates => T("检查更新", "Updates");
    internal static string CheckingUpdates => T("检查中…", "Checking…");
    internal static string SidebarToggleText(bool isLeft, bool visible) =>
        IsEnglish
            ? $"{(visible ? "Hide" : "Show")} {(isLeft ? "Left" : "Right")} Sidebar"
            : $"{(visible ? "隐藏" : "显示")}{(isLeft ? "左侧栏" : "右侧栏")}";
    internal static string BottomBarToggleText(bool visible) =>
        IsEnglish
            ? $"{(visible ? "Hide" : "Show")} Timeline Bar"
            : $"{(visible ? "隐藏" : "显示")}下边栏（序列帧）";

    // ---------- 顶部命令栏 ----------
    internal static string CmdOpen => T("打开", "Open");
    internal static string CmdOpenTip => T("打开工程（Ctrl+O）", "Open project (Ctrl+O)");
    internal static string CmdRecentAccessible => T("最近工程", "Recent Projects");
    internal static string CmdRecentTip => T("打开最近工程（Ctrl+Shift+O）", "Open recent projects (Ctrl+Shift+O)");
    internal static string RecentProjectsEmpty => T("（暂无最近工程）", "(No recent projects)");
    internal static string RecentProjectsClear => T("清空最近工程列表", "Clear Recent Projects");
    internal static string RecentProjectMissing(string path) => IsEnglish
        ? $"Project file not found and was removed from the recent list:\n{path}"
        : $"找不到工程文件，已从最近列表移除：\n{path}";
    internal static string CmdSave => T("保存", "Save");
    internal static string CmdSaveTip => T("保存工程（Ctrl+S）", "Save project (Ctrl+S)");
    internal static string CmdSaveAs => T("另存", "Save As");
    internal static string CmdSaveAsTip => T("另存为（Ctrl+Shift+S）", "Save As (Ctrl+Shift+S)");
    internal static string CmdUndo => T("撤销", "Undo");
    internal static string CmdUndoTip => T("撤销当前图层（Ctrl+Z）", "Undo (Ctrl+Z)");
    internal static string CmdRedo => T("重做", "Redo");
    internal static string CmdRedoTip => T("重做当前图层（Ctrl+Y）", "Redo (Ctrl+Y)");
    internal static string CmdFit => T("适应", "Fit");
    internal static string CmdFitTip => T("将画布适应窗口", "Fit canvas to window (F)");
    internal static string CmdExport => T("导出", "Export");
    internal static string CmdExportTip => T("导出 PNG、GIF 或 SVG", "Export PNG, GIF, or SVG (Ctrl+E)");
    internal static string CmdImmersive => T("沉浸", "Focus");
    internal static string CmdImmersiveTip => T("沉浸模式（F11）；快捷键帮助（F1）", "Immersive mode (F11); Shortcut help (F1)");
    internal static string CanvasPositionLabel => T("画布位置", "Position");
    internal static string CanvasPositionTopLeft => T("左上", "Top-Left");
    internal static string CanvasPositionCenter => T("居中", "Center");
    internal static string CanvasPositionTip => T(
        "设置画布较小时在工作区中的位置。放大后仍可滚动和平移。",
        "Choose where a small canvas sits in the workspace. Zoomed canvases remain scrollable.");

    // ---------- 左侧栏：尺寸 / 工具 / 渐变 / 画笔 / 镜像 / 选区 ----------
    internal static string GroupCanvasSize => T("画布尺寸", "Canvas Size");
    internal static string SizeCustom => T("自定义…", "Custom…");
    internal static string SizeComboTip => T("选择画布尺寸（无损扩边或裁剪，保留全部内容，可用 Ctrl+Z 撤销）。", "Choose canvas size (non-destructive expand or crop, undoable with Ctrl+Z).");
    internal static string ResizeCanvasButton => T("扩边 / 裁剪…", "Resize / Crop…");
    internal static string ResizeCanvasButtonTip => T("无损扩边或裁剪画布，保留所有帧与图层，可用 Ctrl+Z 撤销（Ctrl+Shift+D）。", "Expand or crop canvas without clearing frames or layers, undoable with Ctrl+Z (Ctrl+Shift+D).");
    internal static string CurrentSizeLabel(int width, int height) => IsEnglish ? $"Current: {width}×{height}" : $"当前：{width}×{height}";

    internal static string GroupTools => T("工具", "Tools");
    internal static string ToolButtonName(ToolKind tool) => tool switch
    {
        ToolKind.Pencil => T("画笔", "Pencil"),
        ToolKind.Eraser => T("橡皮", "Eraser"),
        ToolKind.Eyedropper => T("取色", "Picker"),
        ToolKind.Fill => T("填充", "Fill"),
        ToolKind.Line => T("直线", "Line"),
        ToolKind.Rectangle => T("矩形", "Rect"),
        ToolKind.Ellipse => T("椭圆", "Ellipse"),
        ToolKind.Selection => T("选区", "Select"),
        ToolKind.Gradient => T("渐变", "Grad"),
        _ => T("工具", "Tool"),
    };
    internal static string ToolStatusName(ToolKind tool) => tool switch
    {
        ToolKind.Pencil => T("画笔", "Pencil"),
        ToolKind.Eraser => T("橡皮", "Eraser"),
        ToolKind.Eyedropper => T("取色", "Eyedropper"),
        ToolKind.Fill => T("填充", "Fill"),
        ToolKind.Line => T("直线", "Line"),
        ToolKind.Rectangle => T("矩形", "Rectangle"),
        ToolKind.Ellipse => T("椭圆", "Ellipse"),
        ToolKind.Selection => T("选区", "Selection"),
        ToolKind.Gradient => T("渐变", "Gradient"),
        _ => T("工具", "Tool"),
    };
    internal static string ToolTipText(ToolKind tool) => tool switch
    {
        ToolKind.Pencil => T("绘制像素（B）。按住左键拖动可连续绘制。", "Draw pixels (B). Hold left mouse button and drag."),
        ToolKind.Eraser => T("擦除像素（E）。按住左键拖动可连续擦除。", "Erase pixels (E). Hold left mouse button and drag."),
        ToolKind.Eyedropper => T("拾取画布上的颜色（I）；也可随时右键取色。", "Pick a color from the canvas (I); right-click also picks anytime."),
        ToolKind.Fill => T("填充相连的同色区域（G）。", "Flood-fill connected pixels of the same color (G)."),
        ToolKind.Line => T("拖动绘制直线（L）；按住 Shift 锁 0°/45°/90°。", "Drag to draw a straight line (L); hold Shift for 0°/45°/90°."),
        ToolKind.Rectangle => T("拖动绘制矩形（R）；可切换实心，按住 Shift 锁正方形。", "Drag to draw a rectangle (R); toggle filled, hold Shift for square."),
        ToolKind.Ellipse => T("拖动绘制椭圆（O）；可切换实心，按住 Shift 锁正圆。", "Drag to draw an ellipse (O); toggle filled, hold Shift for circle."),
        ToolKind.Selection => T("拖动框选区域，再拖动选区移动（M）。支持复制/粘贴、翻转、旋转与缩放。", "Drag to select an area, then drag to move it (M). Supports copy/paste, flip, rotate, and scale."),
        ToolKind.Gradient => T("拖动填充连续同色区域的线性渐变（D）。当前颜色为起始色。", "Drag to fill a region with a linear gradient (D). Current color is the start color."),
        _ => ToolStatusName(tool),
    };

    internal static string ShapeFilled => T("实心形状", "Filled Shape");
    internal static string ShapeFilledTip => T(
        "绘制实心矩形或实心椭圆（U）。拖动直线/矩形/椭圆时按住 Shift 可锁角度或正方/正圆。",
        "Draw filled rectangles or ellipses (U). Hold Shift while dragging lines/shapes to lock angle or square/circle.");

    internal static string GroupGradient => T("渐变颜色", "Gradient");
    internal static string GradientEndColor => T("结束色…", "End Color…");
    internal static string GradientSwap => T("交换颜色", "Swap");
    internal static string GradientEndColorTip => T("选择渐变结束色（Ctrl+Shift+G）；起始色为当前画笔颜色。", "Choose gradient end color (Ctrl+Shift+G); start color is the active brush color.");
    internal static string GradientSwapTip => T("交换渐变的起始色和结束色。", "Swap gradient start and end colors.");

    internal static string GroupBrushSize => T("画笔大小", "Brush Size");
    internal static string BrushSizeTip => T("设置画笔和橡皮的大小，范围为 1–32 格。", "Set pencil and eraser size (1–32 px).");
    internal static string BrushSizeRange => T("1–32 格", "1–32 px");

    internal static string GroupMirrorDisplay => T("对称 / 显示", "Mirror / View");
    internal static string MirrorHorizontal => T("水平镜像", "Mirror H");
    internal static string MirrorVertical => T("垂直镜像", "Mirror V");
    internal static string GridLines => T("网格线", "Pixel Grid");
    internal static string MirrorHorizontalTip => T("在画布左右对称的位置同时绘制。", "Mirror drawing horizontally across the canvas.");
    internal static string MirrorVerticalTip => T("在画布上下对称的位置同时绘制。", "Mirror drawing vertically across the canvas.");
    internal static string GridLinesTip => T("显示或隐藏画布网格线；导出的图片不含网格线。", "Toggle pixel grid lines; exported images never include grid lines.");

    internal static string GroupSelectionClear => T("选区与清空", "Selection & Clear");
    internal static string SelectionCopy => T("复制", "Copy");
    internal static string SelectionPaste => T("粘贴", "Paste");
    internal static string SelectionCut => T("剪切", "Cut");
    internal static string SelectionDelete => T("删选区", "Del Sel");
    internal static string SelectionSelectAll => T("全选", "All");
    internal static string SelectionDeselect => T("取消", "None");
    internal static string SelectionFlipH => T("水平翻转", "Flip H");
    internal static string SelectionFlipV => T("垂直翻转", "Flip V");
    internal static string SelectionRotateCcw => T("左转 90°", "Rot -90°");
    internal static string SelectionRotateCw => T("右转 90°", "Rot +90°");
    internal static string SelectionRotate180 => T("旋转 180°", "Rot 180°");
    internal static string SelectionScale => T("缩放…", "Scale…");
    internal static string ClearCurrentLayer => T("清空当前图层", "Clear Current Layer");
    internal static string SelectionCopyTip => T("复制选区（Ctrl+C），同步写入系统剪贴板（PNG 透明）。", "Copy selection (Ctrl+C) and sync PNG to the Windows clipboard.");
    internal static string SelectionPasteTip => T("粘贴选区或图片（Ctrl+V），支持半透明像素。", "Paste a selection or image (Ctrl+V) with support for partial transparency.");
    internal static string SelectionCutTip => T("剪切选区并复制到剪贴板（Ctrl+X）。", "Cut selection to clipboard (Ctrl+X).");
    internal static string SelectionDeleteTip => T("清除选区内的像素，可撤销（Delete / Backspace）。", "Clear pixels inside selection, undoable (Delete / Backspace).");
    internal static string SelectionSelectAllTip => T("选中整个画布（Ctrl+A）。", "Select entire canvas (Ctrl+A).");
    internal static string SelectionDeselectTip => T("取消当前选区（Ctrl+D / Esc）。", "Clear current selection (Ctrl+D / Esc).");
    internal static string SelectionFlipHTip => T("将选区内容水平翻转（Ctrl+Alt+H）", "Flip selection horizontally (Ctrl+Alt+H)");
    internal static string SelectionFlipVTip => T("将选区内容垂直翻转（Ctrl+Alt+V）", "Flip selection vertically (Ctrl+Alt+V)");
    internal static string SelectionRotateCcwTip => T("将选区逆时针旋转 90°（Ctrl+Alt+←）", "Rotate selection 90° counter-clockwise (Ctrl+Alt+←)");
    internal static string SelectionRotateCwTip => T("将选区顺时针旋转 90°（Ctrl+Alt+→）", "Rotate selection 90° clockwise (Ctrl+Alt+→)");
    internal static string SelectionRotate180Tip => T("将选区旋转 180°（Ctrl+Alt+R）", "Rotate selection 180° (Ctrl+Alt+R)");
    internal static string SelectionScaleTip => T("按最近邻缩放选区（Ctrl+Alt+S）", "Scale selection with nearest-neighbor (Ctrl+Alt+S)");
    internal static string ClearCurrentLayerTip => T("清空当前图层的像素；可通过撤销恢复。", "Clear pixels on the current layer (undoable).");

    internal static string ScaleSelectionTitle => T("缩放选区", "Scale Selection");
    internal static string ScaleSelectionCurrent(int width, int height) => IsEnglish
        ? $"Current selection: {width}×{height}"
        : $"当前选区：{width}×{height}";
    internal static string ScaleSelectionWidthLabel(int max) => IsEnglish
        ? $"Target width (1–{max}):"
        : $"目标宽度（1–{max}）：";
    internal static string ScaleSelectionHeightLabel(int max) => IsEnglish
        ? $"Target height (1–{max}):"
        : $"目标高度（1–{max}）：";
    internal static string ScaleSelectionLockAspect => T("锁定宽高比", "Lock aspect ratio");
    internal static string ScaleSelectionPresetsLabel => T("快捷比例：", "Quick presets:");

    // ---------- 右侧栏：颜色 / 图层 / 导出 / 参考图 ----------
    internal static string GroupPreview => T("实时预览", "Live Preview");
    internal static string PopOutPreview => T("独立窗口", "Pop out");
    internal static string PopOutPreviewTip => T("打开独立预览窗口，也可以双击预览图。", "Open a separate preview window, or double-click the preview.");
    internal static string PreviewModeOneToOne => "1:1";
    internal static string PreviewModeFit => T("适应", "Fit");
    internal static string PreviewModeTip => T("在 1:1 像素原尺寸与适应预览框之间切换。", "Toggle between 1:1 pixel scale and fit-to-box preview.");
    internal static string PreviewPlayTip => T("在预览框中独立循环播放动画，不影响主画布编辑。", "Loop animation inside the preview box without locking the main canvas.");
    internal static string PreviewCanvasAccessible => T("1:1 实时缩略图预览", "1:1 Live Thumbnail Preview");

    internal static string GroupColors => T("颜色", "Colors");
    internal static string CustomColor => T("自定义颜色…", "Custom Color…");
    internal static string CustomColorTip => T("选择颜色并添加到调色板。", "Pick a custom color and add it to the palette.");
    internal static string ReplaceColor => T("替换颜色", "Replace");
    internal static string RemoveColor => T("删除颜色", "Remove");
    internal static string LoadPalette => T("加载色板", "Load Pal");
    internal static string SavePalette => T("保存色板", "Save Pal");
    internal static string ReplaceColorTip => T("替换当前帧当前图层中的一种颜色，可撤销。", "Replace one color in the active layer of the current frame (undoable).");
    internal static string RemoveColorTip => T("从调色板移除当前颜色，不影响画布；至少保留一种颜色。", "Remove active color from palette without changing pixels (keeps at least 1 color).");
    internal static string SwatchToolTip(string hex) => IsEnglish ? $"Select color #{hex}" : $"选择颜色 #{hex}";

    internal static string GroupExport => T("导出设置", "Export");
    internal static string ExportScaleLabel => T("放大倍数：", "Scale:");
    internal static string ExportScaleTip => T("选择导出图片的放大倍数，使用最近邻缩放。", "Choose nearest-neighbor export scale factor.");
    internal static string ExportPresetsButton => T("导出预设…", "Export Presets…");
    internal static string ExportPresetsTip => T("保存并复用 PNG、GIF 或精灵表的导出设置。", "Save and reuse PNG, GIF, or sprite sheet export settings.");

    internal static string GroupReference => T("参考图（仅显示）", "Reference (View Only)");
    internal static string OpenReference => T("打开参考图…", "Open Reference…");
    internal static string ShowReference => T("显示参考图", "Show Reference");
    internal static string OpacityLabel => T("不透明度：", "Opacity:");
    internal static string OpenReferenceTip => T("打开本地图片并铺满画布作为临摹参考；不会保存到工程或导出图片。", "Load a local image as a tracing overlay; never saved to projects or exports.");
    internal static string ShowReferenceTip => T("显示或隐藏参考图，不影响画布像素。", "Toggle reference image overlay without affecting canvas pixels.");
    internal static string OpacityTip => T("调整参考图的不透明度。", "Adjust reference image opacity.");

    internal static string GroupLayers => T("图层（上方遮盖下方）", "Layers (Top Covers Bottom)");
    internal static string LayerNew => T("新建", "New");
    internal static string LayerDelete => T("删除", "Delete");
    internal static string LayerToggleVisibility => T("显隐", "Show");
    internal static string LayerToggleVisibilityTip => T("显示或隐藏当前图层。", "Show or hide the active layer.");
    internal static string LayerRename => T("重命名", "Rename");
    internal static string LayerRenameTip => T("重命名当前图层（Ctrl+Shift+L 或双击列表项）。", "Rename active layer (Ctrl+Shift+L or double-click).");
    internal static string LayerDuplicate => T("复制", "Copy");
    internal static string LayerDuplicateTip => T("复制当前图层到上方（Ctrl+Shift+J）。", "Duplicate active layer above (Ctrl+Shift+J).");
    internal static string LayerMergeDown => T("合并", "Merge");
    internal static string LayerMergeDownTip => T("将当前图层向下合并到下方图层，可撤销（Ctrl+Shift+E）。", "Merge active layer down into layer below, undoable (Ctrl+Shift+E).");
    internal static string LayerCopySuffix => T(" 副本", " Copy");
    internal static string RenameLayerTitle => T("重命名图层", "Rename Layer");
    internal static string RenameLayerLabel => T("图层名称（1–100 字）：", "Layer name (1–100 chars):");
    internal static string RenameLayerInvalid => T("图层名称不能为空，且不能超过 100 个字符。", "Layer name cannot be empty and must be at most 100 characters.");
    internal static string LayerMergeBottomError => T("最底层无法向下合并。", "Cannot merge down from the bottom layer.");
    internal static string LayerMergeHiddenError => T("向下合并要求目标图层和下方图层均处于显示状态。", "Both the target layer and the layer below must be visible to merge down.");
    internal static string LayerMoveUp => T("上移", "Move Up");
    internal static string LayerMoveDown => T("下移", "Move Down");

    // ---------- 动画时间轴 ----------
    internal static string AnimationTimelineAccessible => T("动画时间轴", "Animation Timeline");
    internal static string AnimationFramesLabel => T("动画帧", "Frames");
    internal static string FrameAdd => T("新增", "Add");
    internal static string FrameAddTip => T("在当前帧之后创建空白帧", "Insert a blank frame after the current frame");
    internal static string FrameDuplicate => T("复制", "Copy");
    internal static string FrameDuplicateTip => T("复制当前帧及图层", "Duplicate current frame and its layers");
    internal static string FrameDelete => T("删除", "Delete");
    internal static string FrameDeleteTip => T("删除当前帧（至少保留一帧）", "Delete current frame (at least one frame required)");
    internal static string FrameImport => T("导入图", "Import");
    internal static string FrameImportTip => T("将同尺寸图片导入为新帧，保留像素透明度。", "Import an image of the same size as a new frame, preserving pixel transparency.");
    internal static string FrameDetails => T("帧属性", "Frame Details");
    internal static string FrameDetailsTip => T("编辑当前帧的标签和时长", "Edit the current frame's tag and duration");
    internal static string FrameTag => T("帧标签", "Frame tag");
    internal static string FrameDuration => T("时长（毫秒）", "Duration (ms)");
    internal static string FrameUseProjectRate => T("使用工程帧率", "Use project frame rate");
    internal static string FrameDetailsInvalid => T("标签最多 64 字且不能包含控制字符，单帧时长为 10–60000 毫秒。", "Use up to 64 characters without control characters for a tag and 10–60000 milliseconds for a frame duration.");
    internal static string FrameSpriteSheet => T("精灵表", "Sheet");
    internal static string FrameSpriteSheetTip => T("将所有帧按网格导出为 PNG", "Export all frames as a PNG sprite sheet");
    internal static string FrameSequence => T("序列帧", "Sequence");
    internal static string FrameSequenceTip => T("将全部帧逐张导出为 PNG 序列到新目录", "Export each frame as a numbered PNG sequence in a new folder");
    internal static string FrameMoveLeftTip => T("将当前帧左移（可撤销）", "Move current frame left (undoable)");
    internal static string FrameMoveRightTip => T("将当前帧右移（可撤销）", "Move current frame right (undoable)");
    internal static string FramePlay => T("播放", "Play");
    internal static string FrameStop => T("停止", "Stop");
    internal static string FramePlayTip => T("循环播放或停止动画", "Play or stop animation loop");
    internal static string OnionSkin => T("洋葱皮", "Onion Skin");
    internal static string OnionSkinAccessible => T("显示洋葱皮", "Show Onion Skin");
    internal static string OnionSkinTip => T("显示前一帧（红）和后一帧（蓝）；播放和导出时不显示", "Show previous (red) and next (blue) frames; hidden during playback and export");
    internal static string FpsLabel => T("帧/秒", "FPS");
    internal static string FpsAccessible => T("每秒帧数", "Frames Per Second");
    internal static string FrameStripAccessible => T("帧缩略图滚动区域", "Frame Thumbnails Scroll Area");
    internal static string FrameTimelineControlAccessible => T("动画帧缩略图时间轴", "Animation Frame Thumbnail Strip");
    internal static string FrameThumbnailLabel(int index) => IsEnglish ? $"F {index}" : $"帧 {index}";

    // ---------- 对话框与操作弹窗 ----------
    internal static string ReferenceOpenFilter => T(
        "图片文件 (*.png;*.jpg;*.jpeg;*.bmp;*.gif)|*.png;*.jpg;*.jpeg;*.bmp;*.gif|所有文件 (*.*)|*.*",
        "Image Files (*.png;*.jpg;*.jpeg;*.bmp;*.gif)|*.png;*.jpg;*.jpeg;*.bmp;*.gif|All Files (*.*)|*.*");
    internal static string ReferenceOpenTitle => T("选择参考图", "Select Reference Image");
    internal static string ReferenceDialogTitle => T("参考图", "Reference Image");
    internal static string ReferenceOpenFailed(string message) => IsEnglish ? "Could not open reference image: " + message : "无法打开参考图：" + message;

    internal static string LayerMaxReached => T("最多支持 32 个图层。", "Up to 32 layers are supported.");
    internal static string LayerTitle => T("图层", "Layers");
    internal static string AnimationPixelLimitReached => T("动画帧总像素已达上限。", "Animation total pixel limit reached.");
    internal static string LayerMinRequired => T("至少保留一个图层。", "At least one layer is required.");
    internal static string DeleteLayerTitle => T("删除图层", "Delete Layer");
    internal static string DeleteLayerConfirm(string layerName) => IsEnglish
        ? $"Delete \"{layerName}\"? (Undoable with Ctrl+Z)"
        : $"确定删除“{layerName}”？可用 Ctrl+Z 撤销。";

    internal static string PaletteTitle => T("调色板", "Palette");
    internal static string ColorNotInPalette => T("当前颜色不在调色板中。", "Current color is not in the palette.");
    internal static string PaletteMinRequired => T("至少保留一种颜色。", "At least one color must remain in the palette.");
    internal static string ReplaceColorTitle => T("替换颜色", "Replace Color");
    internal static string ShowCurrentLayerFirst => T("请先显示当前图层。", "Please make the current layer visible first.");
    internal static string ReplaceColorPickSource => T("接下来选择要被替换的颜色。", "Next, choose the color to replace.");
    internal static string ReplaceColorPickTarget => T("接下来选择替换后的颜色。", "Next, choose the replacement color.");
    internal static string ReplaceColorDone(int count) => IsEnglish ? $"Replaced {count} pixel(s)." : $"已替换 {count} 个像素。";
    internal static string PaletteOpenFilter => T(
        "支持的调色板 (*.pxpal;*.hex;*.gpl)|*.pxpal;*.hex;*.gpl|PixelCanvas 调色板 (*.pxpal)|*.pxpal|Lospec HEX (*.hex)|*.hex|GIMP 调色板 (*.gpl)|*.gpl|所有文件 (*.*)|*.*",
        "Supported Palettes (*.pxpal;*.hex;*.gpl)|*.pxpal;*.hex;*.gpl|PixelCanvas Palette (*.pxpal)|*.pxpal|Lospec HEX (*.hex)|*.hex|GIMP Palette (*.gpl)|*.gpl|All Files (*.*)|*.*");
    internal static string PaletteSaveFilter => T(
        "PixelCanvas 调色板 (*.pxpal)|*.pxpal|Lospec HEX (*.hex)|*.hex|GIMP 调色板 (*.gpl)|*.gpl",
        "PixelCanvas Palette (*.pxpal)|*.pxpal|Lospec HEX (*.hex)|*.hex|GIMP Palette (*.gpl)|*.gpl");
    internal static string PaletteFileFilter => PaletteOpenFilter;
    internal static string PaletteLoadFailed(string message) => IsEnglish ? "Could not load palette: " + message : "无法加载调色板：" + message;
    internal static string PaletteSaveFailed(string message) => IsEnglish ? "Could not save palette: " + message : "无法保存调色板：" + message;
    internal static string PaletteMaxColors(int max) => IsEnglish ? $"Palette supports up to {max} colors." : $"调色板最多支持 {max} 种颜色。";

    internal static string ResizeCanvasTitle => T("扩边 / 裁剪画布", "Resize / Crop Canvas");
    internal static string ResizeCanvasCurrent(int width, int height, int frameCount) => IsEnglish
        ? $"Current canvas: {width}×{height} ({frameCount} {(frameCount == 1 ? "frame" : "frames")})"
        : $"当前画布：{width}×{height}（{frameCount} 帧）";
    internal static string ResizeCanvasWidthLabel => T("目标宽度（1–1024）：", "Target width (1–1024):");
    internal static string ResizeCanvasHeightLabel => T("目标高度（1–1024）：", "Target height (1–1024):");
    internal static string ResizeCanvasQuickExpandLabel => T("快捷扩边：", "Quick expand:");
    internal static string ResizeCanvasResetSize => T("还原", "Reset");
    internal static string ResizeCanvasAnchorLabel => T("内容对齐（锚点）：", "Content anchor:");
    internal static string ResizeCanvasAnchorName(CanvasAnchor anchor) => anchor switch
    {
        CanvasAnchor.TopLeft => T("左上", "Top-Left"),
        CanvasAnchor.TopCenter => T("上中", "Top-Center"),
        CanvasAnchor.TopRight => T("右上", "Top-Right"),
        CanvasAnchor.MiddleLeft => T("左中", "Middle-Left"),
        CanvasAnchor.Center => T("居中", "Center"),
        CanvasAnchor.MiddleRight => T("右中", "Middle-Right"),
        CanvasAnchor.BottomLeft => T("左下", "Bottom-Left"),
        CanvasAnchor.BottomCenter => T("下中", "Bottom-Center"),
        CanvasAnchor.BottomRight => T("右下", "Bottom-Right"),
        _ => T("居中", "Center"),
    };
    internal static string ResizeCanvasUnchanged => T("尺寸未变化，无需调整。", "Size unchanged.");
    internal static string ResizeCanvasPreview(int left, int right, int top, int bottom)
    {
        static string Delta(int v) => v > 0 ? $"+{v}" : v.ToString();
        bool crops = left < 0 || right < 0 || top < 0 || bottom < 0;
        if (IsEnglish)
        {
            string summary = $"L {Delta(left)}  R {Delta(right)}  T {Delta(top)}  B {Delta(bottom)}";
            return crops
                ? $"{summary} · Crops out-of-bounds pixels (Undoable)"
                : $"{summary} · Keeps all pixels (Undoable)";
        }
        string zhSummary = $"左 {Delta(left)}  右 {Delta(right)}  上 {Delta(top)}  下 {Delta(bottom)}";
        return crops
            ? $"{zhSummary} · 超出边界将被裁去（Ctrl+Z 可撤销）"
            : $"{zhSummary} · 保留全部内容（Ctrl+Z 可撤销）";
    }
    internal static string ResizeCanvasPixelLimitError => T("调整后动画帧总像素超过上限（2200 万），无法调整。", "Resized animation exceeds the 22M total pixel limit.");

    internal static string ClearLayerTitle => T("清空图层", "Clear Layer");
    internal static string ClearLayerConfirm => T("确定要清空当前图层吗？（清空后可通过撤销恢复）", "Clear the current layer? (Undoable with Ctrl+Z)");

    internal static string ProjectFileFilter => T("像素画布工程 (*.pxproj)|*.pxproj|所有文件 (*.*)|*.*", "PixelCanvas Project (*.pxproj)|*.pxproj|All Files (*.*)|*.*");
    internal static string SaveProjectTitle => T("保存工程", "Save Project");
    internal static string OpenProjectTitle => T("打开工程", "Open Project");
    internal static string CannotCheckTargetFile(string message) => IsEnglish ? "Could not inspect target file: " + message : "无法检查目标文件：" + message;
    internal static string ProjectFileTooLarge(long maxMiB) => IsEnglish ? $"Project file exceeds the {maxMiB} MiB limit." : $"工程文件超过 {maxMiB} MiB 上限。";
    internal static string RecoveryTargetConflict => T("请将工程另存到当前恢复副本以外的位置。", "Choose a project file other than the active recovery copy.");
    internal static string ProjectChangedExternally => T("工程文件已被其他程序修改、替换或删除，请另存为新文件后再继续。", "The project file was modified, replaced, or deleted externally. Use Save As to save to a new file.");
    internal static string ProjectVerifyAfterSaveFailed => T("保存后无法确认工程文件，请检查保存位置。", "Could not verify the saved project file. Please check the destination.");
    internal static string SaveFailed(string message) => IsEnglish ? "Save failed: " + message : "保存失败：" + message;
    internal static string UnsavedChangesPrompt => T("当前工程有未保存的修改，是否保存？", "The current project has unsaved changes. Save before continuing?");
    internal static string CannotInspectProject(string message) => IsEnglish ? "Could not inspect project: " + message : "无法检查工程：" + message;
    internal static string CannotOpenProject(string error) => IsEnglish ? "Could not open project: " + error : "无法打开工程：" + error;
    internal static string ProjectChangedWhileReading => T("工程在读取时发生变化，请重试。", "The project file changed while reading. Please try again.");

    internal static string ExportFilterAnimation => T(
        "GIF 动画 (*.gif)|*.gif|PNG 图片 (*.png)|*.png|SVG 矢量 (*.svg)|*.svg",
        "GIF Animation (*.gif)|*.gif|PNG Image (*.png)|*.png|SVG Vector (*.svg)|*.svg");
    internal static string ExportFilterStatic => T(
        "PNG 图片 (*.png)|*.png|SVG 矢量 (*.svg)|*.svg|GIF 动画 (*.gif)|*.gif",
        "PNG Image (*.png)|*.png|SVG Vector (*.svg)|*.svg|GIF Animation (*.gif)|*.gif");
    internal static string ExportFailedTitle => T("导出图片或动画", "Export Image / Animation");
    internal static string ExportFailed(string message) => IsEnglish ? "Export failed: " + message : "导出失败：" + message;

    internal static string GifPaletteTitle => T("GIF 调色板", "GIF Palette");
    internal static string GifPaletteAuto => T("自动：最多 255 色，超出后用内置色板量化", "Auto: up to 255 colors, quantized if exceeded");
    internal static string GifPaletteAutoAccessible => T("GIF 自动调色板", "GIF Auto Palette");
    internal static string GifPaletteProjectUsable(int count) => IsEnglish
        ? $"Project palette: {count} colors, indexed (out-of-palette pixels map to nearest)"
        : $"工程调色板：{count} 色，按索引输出，画面外颜色映射到最近色";
    internal static string GifPaletteProjectTooMany(int count) => IsEnglish
        ? $"Project palette: {count} colors (unavailable above 255)"
        : $"工程调色板：{count} 色，超过 255 色不可用";
    internal static string GifPaletteProjectAccessible => T("GIF 工程调色板", "GIF Project Palette");
    internal static string GifPaletteHint => T(
        "固定索引色会让导出结果与工程色板完全一致，适合后续引擎或 GIF 调色板替换。",
        "Fixed indexed colors keep exported indices aligned with your project palette for game engines or palette swaps.");
    internal static string ExportButton => T("导出", "Export");

    internal static string StatusSummaryTitle => T("当前画布状态", "Canvas Status");
    internal static string StatusSummaryBody(
        string? headerLine,
        string hexColor,
        decimal brushSize,
        bool layerVisible,
        bool mirrorH,
        bool mirrorV,
        bool gridOn,
        bool refVisible,
        decimal refOpacity,
        object? exportScale,
        object? placement)
    {
        if (IsEnglish)
        {
            return $"{headerLine}\n" +
                   $"Color: #{hexColor}   Brush: {brushSize}\n" +
                   $"Active Layer: {(layerVisible ? "Visible" : "Hidden")}\n" +
                   $"Mirror H: {(mirrorH ? "On" : "Off")}   Mirror V: {(mirrorV ? "On" : "Off")}   Grid: {(gridOn ? "On" : "Off")}\n" +
                   $"Reference: {(refVisible ? "Visible" : "Hidden")}, Opacity {refOpacity}%\n" +
                   $"Export Scale: {exportScale}\n" +
                   $"Canvas Position: {placement}";
        }
        return $"{headerLine}\n" +
               $"颜色：#{hexColor}　画笔大小：{brushSize}\n" +
               $"当前图层：{(layerVisible ? "显示" : "隐藏")}\n" +
               $"水平镜像：{(mirrorH ? "开" : "关")}　垂直镜像：{(mirrorV ? "开" : "关")}　网格：{(gridOn ? "开" : "关")}\n" +
               $"参考图：{(refVisible ? "显示" : "隐藏")}，不透明度 {refOpacity}%\n" +
               $"导出放大：{exportScale}\n" +
               $"画布位置：{placement}";
    }

    // ---------- 快捷键指南 ----------
    internal static string ShortcutsTitle => T("快捷键指南", "Keyboard Shortcuts");
    internal static string ShortcutsSubtitle => T("绘图时按 F1 随时打开  ·  F2 查看当前状态", "Press F1 anytime while drawing  ·  F2 for current status");
    internal static string ShortcutsClose => T("关闭  Esc", "Close  Esc");
    internal static string ShortcutsSectionMode => T("模式与画布", "Mode & Canvas");
    internal static string ShortcutsSectionTools => T("绘图工具", "Drawing Tools");
    internal static string ShortcutsSectionEdit => T("编辑与选区", "Edit & Selection");
    internal static string ShortcutsSectionLayers => T("图层", "Layers");
    internal static string ShortcutsSectionFiles => T("文件与参考图", "Files & Reference");

    internal static (string Keys, string Action)[] ShortcutsModeItems() => IsEnglish
        ? new[]
        {
            ("F11 / Esc", "Immersive mode / Exit"),
            ("F1 / F2", "Shortcuts / Canvas status"),
            ("Mouse Wheel", "Zoom canvas"),
            ("Middle Drag / Space + Drag", "Pan canvas"),
            ("F", "Fit to window"),
            ("Ctrl + Shift + D", "Resize / crop canvas (keep content)"),
            ("Ctrl + Shift + P", "Toggle Top-Left / Center"),
        }
        : new[]
        {
            ("F11 / Esc", "沉浸模式 / 退出"),
            ("F1 / F2", "快捷键 / 当前状态"),
            ("滚轮", "缩放画布"),
            ("中键拖动 / 空格 + 拖动", "平移画布"),
            ("F", "适应窗口"),
            ("Ctrl + Shift + D", "扩边 / 裁剪画布（不清空）"),
            ("Ctrl + Shift + P", "切换左上 / 居中"),
        };

    internal static (string Keys, string Action)[] ShortcutsToolItems() => IsEnglish
        ? new[]
        {
            ("B / E", "Pencil / Eraser"),
            ("I / G", "Eyedropper / Flood fill"),
            ("L / R / O", "Line / Rectangle / Ellipse"),
            ("U", "Toggle filled rectangle / ellipse"),
            ("Shift + Drag", "Lock 45° line / square / circle"),
            ("M / D", "Selection / Gradient"),
            ("+ / -", "Adjust brush size"),
            (", / .", "Cycle palette colors"),
            ("C", "Custom color"),
            ("Ctrl + Shift + G", "Set gradient end color"),
            ("H / V", "Horizontal / Vertical mirror"),
            ("T", "Toggle pixel grid"),
        }
        : new[]
        {
            ("B / E", "画笔 / 橡皮"),
            ("I / G", "取色 / 填充"),
            ("L / R / O", "直线 / 矩形 / 椭圆"),
            ("U", "切换实心 / 空心形状"),
            ("Shift + 拖动", "直线 45° / 正方形 / 正圆"),
            ("M / D", "选区 / 渐变"),
            ("+ / -", "调整画笔大小"),
            (", / .", "切换调色板颜色"),
            ("C", "自定义颜色"),
            ("Ctrl + Shift + G", "设置渐变结束色"),
            ("H / V", "水平 / 垂直镜像"),
            ("T", "网格线"),
        };

    internal static (string Keys, string Action)[] ShortcutsEditItems() => IsEnglish
        ? new[]
        {
            ("Ctrl + Z / Y", "Undo / Redo"),
            ("Ctrl + Shift + Z", "Redo"),
            ("Ctrl + A / D", "Select all / Deselect"),
            ("Ctrl + C / X / V", "Copy / Cut / Paste selection"),
            ("Delete / Backspace / Esc", "Delete selection / Deselect"),
            ("Ctrl + Alt + H / V", "Flip selection H / V"),
            ("Ctrl + Alt + ← / →", "Rotate selection 90° CCW / CW"),
            ("Ctrl + Alt + R / S", "Rotate 180° / Scale selection"),
            ("Ctrl + Delete", "Clear current layer"),
        }
        : new[]
        {
            ("Ctrl + Z / Y", "撤销 / 重做"),
            ("Ctrl + Shift + Z", "重做"),
            ("Ctrl + A / D", "全选 / 取消选区"),
            ("Ctrl + C / X / V", "复制 / 剪切 / 粘贴选区"),
            ("Delete / Backspace / Esc", "删除选区像素 / 取消选区"),
            ("Ctrl + Alt + H / V", "水平 / 垂直翻转选区"),
            ("Ctrl + Alt + ← / →", "逆时针 / 顺时针旋转 90°"),
            ("Ctrl + Alt + R / S", "旋转 180° / 缩放选区"),
            ("Ctrl + Delete", "清空当前图层"),
        };

    internal static (string Keys, string Action)[] ShortcutsLayerItems() => IsEnglish
        ? new[]
        {
            ("[ / ]", "Select layer below / above"),
            ("Ctrl + Shift + N", "New layer"),
            ("Ctrl + Shift + Delete", "Delete layer"),
            ("Ctrl + Shift + H", "Show / Hide layer"),
            ("Ctrl + Shift + L", "Rename layer"),
            ("Ctrl + Shift + J", "Duplicate layer"),
            ("Ctrl + Shift + E", "Merge layer down"),
            ("Ctrl + Alt + ↑ / ↓", "Move layer up / down"),
        }
        : new[]
        {
            ("[ / ]", "选择下方 / 上方图层"),
            ("Ctrl + Shift + N", "新建图层"),
            ("Ctrl + Shift + Delete", "删除图层"),
            ("Ctrl + Shift + H", "显示 / 隐藏图层"),
            ("Ctrl + Shift + L", "重命名图层"),
            ("Ctrl + Shift + J", "复制当前图层"),
            ("Ctrl + Shift + E", "向下合并图层"),
            ("Ctrl + Alt + ↑ / ↓", "图层上移 / 下移"),
        };

    internal static (string Keys, string Action)[] ShortcutsFileItems() => IsEnglish
        ? new[]
        {
            ("Ctrl + S / O / E", "Save / Open / Export"),
            ("Ctrl + Shift + O", "Recent projects"),
            ("Ctrl + Shift + S", "Save As"),
            ("Ctrl + Shift + X", "Cycle export scale"),
            ("Ctrl + Shift + R", "Open reference image"),
            ("Ctrl + Shift + T", "Show / Hide reference"),
            ("Alt + ↑ / ↓", "Reference opacity"),
        }
        : new[]
        {
            ("Ctrl + S / O / E", "保存 / 打开 / 导出"),
            ("Ctrl + Shift + O", "最近工程"),
            ("Ctrl + Shift + S", "另存为"),
            ("Ctrl + Shift + X", "切换导出倍数"),
            ("Ctrl + Shift + R", "打开参考图"),
            ("Ctrl + Shift + T", "显示 / 隐藏参考图"),
            ("Alt + ↑ / ↓", "参考图不透明度"),
        };

    // ---------- 关闭与自动恢复 ----------
    internal static string CloseAppTitle => T("关闭 PixelCanvas", "Close PixelCanvas");
    internal static string RecoveryPromptTitle => T("恢复未保存的作品", "Recover Unsaved Work");
    internal static string RecoveryChoose => T("选择恢复副本。可恢复图层像素历史，无法撤销崩溃前的增删帧、图层等结构更改。", "Choose a backup. Pixel history can be restored, but previous frame and layer structure changes cannot be undone.");
    internal static string RecoveryOpen => T("恢复", "Recover");
    internal static string RecoveryLater => T("稍后", "Later");
    internal static string RecoveryUnavailable => T("副本不可用或正在被另一个窗口使用。", "The backup is unavailable or in use by another window.");
    internal static string RecoveryFailed(string error) => T($"已跳过此副本。可选择其他副本。{error}", $"Skipped this backup. You can select another one. {error}");
    internal static string AutosaveTitle => T("自动保存", "Autosave");
    internal static string AutosaveInitFailed(string message) => IsEnglish ? "Could not enable autosave (manual save still works): " + message : "无法启用自动保存，仍可手动保存工程：" + message;
    internal static string AutosaveFailed(string message) => IsEnglish ? "Autosave failed. Please save manually: " + message : "自动保存失败，请手动保存工程：" + message;

    // ---------- 动画操作弹窗与图片导入 ----------
    internal static string AnimationLimitReached => T("已达到动画帧或总像素上限。", "Animation frame or total pixel limit reached.");
    internal static string AnimationMinOneFrame => T("至少保留一帧。", "At least one frame is required.");
    internal static string DeleteFrameTitle => T("删除帧", "Delete Frame");
    internal static string DeleteFrameConfirm => T("删除当前帧及其图层？（可用 Ctrl+Z 撤销）", "Delete current frame and its layers? (Undoable with Ctrl+Z)");
    internal static string ImportFrameFilter => T("图片文件 (*.png;*.jpg;*.jpeg;*.bmp)|*.png;*.jpg;*.jpeg;*.bmp", "Image Files (*.png;*.jpg;*.jpeg;*.bmp)|*.png;*.jpg;*.jpeg;*.bmp");
    internal static string ImportFrameDialogTitle => T("导入图片作为新帧", "Import Image as New Frame");
    internal static string ImportFrameTitle => T("导入帧", "Import Frame");
    internal static string ImportFrameFailed(string message) => IsEnglish ? "Could not import image: " + message : "无法导入图片：" + message;
    internal static string ImportFramePathMustBeAbsolute => T("图片路径必须是绝对路径。", "Image path must be an absolute path.");
    internal static string ImportFrameUnsupportedExt => T("仅支持 PNG、JPEG 或 BMP 图片。", "Only PNG, JPEG, and BMP images are supported.");
    internal static string ImportFrameSizeMismatch(int width, int height) => IsEnglish
        ? $"Image dimensions must match the canvas ({width}×{height})."
        : $"图片尺寸须与画布一致（{width}×{height}）。";

    internal static string ExportSpriteSheetTitle => T("导出精灵表", "Export Sprite Sheet");
    internal static string SpriteSheetColumnsLabel => T("每行帧数：", "Columns:");
    internal static string SpriteSheetColumnsAccessible => T("精灵表每行帧数", "Sprite Sheet Columns");
    internal static string SpriteSheetFilter => T("PNG 精灵表 (*.png)|*.png", "PNG Sprite Sheet (*.png)|*.png");
    internal static string SpriteSheetMetadata => T("同时导出帧布局 JSON", "Also export frame layout JSON");
    internal static string SpriteSheetMetadataOverwrite(string path) => T($"替换现有的帧布局文件？\n{path}", $"Replace the existing frame layout file?\n{path}");
    internal static string SpriteSheetExportFailed(string message) => IsEnglish ? "Sprite sheet export failed: " + message : "精灵表导出失败：" + message;

    internal static string ExportSequenceTitle => T("导出序列帧", "Export Frame Sequence");
    internal static string SequenceFolderSuffix => T("序列帧", "frames");
    internal static string SequenceExportDone(int frameCount, int width, int height, int scale, string directory) => IsEnglish
        ? $"Exported {frameCount} frames ({width}×{height}, {scale}×) to:\n{directory}"
        : $"{frameCount} 帧（{width}×{height}，{scale}×）已导出：\n{directory}";
    internal static string SequenceExportFailed(string message) => IsEnglish ? "Frame sequence export failed: " + message : "序列帧导出失败：" + message;

    // ---------- 导出预设对话框 ----------
    internal static string PresetsBusyError => T("请先停止播放或结束画布操作。", "Stop playback or finish the current canvas action first.");
    internal static string PresetsTitle => T("导出预设", "Export Presets");
    internal static string PresetsSavedAccessible => T("已保存的预设", "Saved Presets");
    internal static string PresetsNameAccessible => T("预设名称", "Preset Name");
    internal static string PresetsFormatAccessible => T("导出格式", "Export Format");
    internal static string PresetsFormatPng => T("PNG 当前帧", "PNG (Current Frame)");
    internal static string PresetsFormatGif => T("GIF 动画", "GIF Animation");
    internal static string PresetsFormatSheet => T("PNG 精灵表", "PNG Sprite Sheet");
    internal static string PresetsScaleAccessible => T("预设放大倍数", "Preset Export Scale");
    internal static string PresetsFpsAccessible => T("预设 GIF 帧率", "Preset GIF FPS");
    internal static string PresetsColumnsAccessible => T("预设精灵表列数", "Preset Sprite Sheet Columns");
    internal static string PresetsDirectoryAccessible => T("预设输出目录", "Preset Output Directory");
    internal static string PresetsBrowse => T("选择…", "Browse…");
    internal static string PresetsBrowseDescription => T("选择输出目录", "Select Output Directory");
    internal static string[] PresetsFormLabels() => IsEnglish
        ? new[] { "Saved Presets", "Preset Name", "Export Format", "Scale Factor", "GIF FPS", "Sheet Columns", "Output Dir (opt.)" }
        : new[] { "已保存预设", "预设名称", "导出格式", "放大倍数", "GIF 帧/秒", "精灵表列数", "输出目录（可留空）" };
    internal static string PresetsSave => T("保存预设", "Save Preset");
    internal static string PresetsDelete => T("删除预设", "Delete Preset");
    internal static string PresetsExport => T("按设置导出", "Export Now");
    internal static string PresetsReplaceConfirm => T("替换同名预设？", "Replace the existing preset with the same name?");
    internal static string PresetsSelectToDelete => T("请选择要删除的预设。", "Select a preset to delete.");
    internal static string PresetsDeleteConfirm(string name) => IsEnglish ? $"Delete preset \"{name}\"?" : $"删除预设“{name}”？";
    internal static string PresetsExportedMessage(string path) => IsEnglish ? "Exported to:\n" + path : "已导出到：\n" + path;
    internal static string PresetsExportedTitle => T("导出完成", "Export Complete");
    internal static string PresetsLoadFailed(string message) => IsEnglish ? "Could not load export presets: " + message : "无法读取导出预设：" + message;

    // ---------- 软件更新与安装器校验 ----------
    internal static string UpdateTitle => T("软件更新", "Software Update");
    internal static string UpdateAlreadyChecking => T("正在检查更新，请稍候。", "Already checking for updates, please wait.");
    internal static string UpdateCheckFailed(string message) => IsEnglish ? "Update check failed: " + message : "检查更新失败：" + message;
    internal static string UpdateDownloadVerifying => T("更新下载完成，正在校验…", "Download complete, verifying…");
    internal static string UpdateDownloading(int percent) => IsEnglish ? $"Downloading update {percent}%" : $"正在下载更新 {percent}%";
    internal static string UpdateDownloadFailed(string message) => IsEnglish ? "Update download failed: " + message : "下载更新失败：" + message;
    internal static string UpdateInstallTitle => T("安装更新", "Install Update");
    internal static string UpdateInstallConfirm(string installerPath) => IsEnglish
        ? $"The installer has been downloaded and verified (SHA-256):\n{installerPath}\n\nInstalling will close PixelCanvas and run the installer silently.\nInstall now?"
        : $"安装包已下载并通过 SHA-256 校验：\n{installerPath}\n\n安装会关闭 PixelCanvas，随后静默运行安装器。\n是否立即安装？";
    internal static string UpdateLaunchFailed(string message, string installerPath) => IsEnglish
        ? $"Could not launch the update installer: {message}\n\nYou can run it manually:\n{installerPath}"
        : $"无法启动更新安装器：{message}\n\n可手动运行：\n{installerPath}";
    internal static string UpdateUnsavedBeforeInstall => T(
        "当前工程有未保存的修改。安装更新会关闭 PixelCanvas，是否先保存？",
        "The current project has unsaved changes. Installing the update will close PixelCanvas. Save first?");
    internal static string UpdateRecoveryFailed => T(
        "无法写入自动恢复副本，已取消安装更新。",
        "Could not write an autosave backup. Update installation was canceled.");

    internal static string UpdateDialogNewVersion(string version) => IsEnglish ? $"New Version {version} Available" : $"发现新版本 {version}";
    internal static string UpdateDialogUpToDate(string version) => IsEnglish ? $"You're Up to Date ({version})" : $"当前已是最新版本（{version}）";
    internal static string UpdateDialogSubtitleAvailable(string currentVersion, string installerName, string sizeText) => IsEnglish
        ? $"Current {currentVersion}  ·  {installerName}  ·  {sizeText}"
        : $"当前版本 {currentVersion}  ·  {installerName}  ·  {sizeText}";
    internal static string UpdateDialogSubtitleSource(string repository) => IsEnglish ? $"Source: {repository}" : $"更新源：{repository}";
    internal static string UpdateDialogReleaseNotes => T("更新说明", "Release Notes");
    internal static string UpdateDialogNoNotes => T("（该版本没有发布说明）", "(No release notes provided)");
    internal static string UpdateDialogAutoCheck => T("启动时自动检查更新", "Automatically check for updates on startup");
    internal static string UpdateDialogViewRelease => T("查看 Release 页面", "View Release Page");
    internal static string UpdateDialogViewReleases => T("查看 Releases 页面", "View Releases Page");
    internal static string UpdateDialogOpenCrashReports => T("打开崩溃报告目录", "Open Crash Reports Folder");
    internal static string UpdateDialogDownloadInstall => T("下载并安装", "Download & Install");
    internal static string UpdateDialogLater => T("稍后", "Later");
    internal static string UpdateDialogOpenBrowserFailed(string message) => IsEnglish ? "Could not open browser: " + message : "无法打开浏览器：" + message;
    internal static string UpdateDialogUnknownSize => T("大小未知", "Unknown size");

    internal static string InstallerThumbprintInvalid => T("更新签名者指纹配置格式不正确。", "Configured update signer thumbprint format is invalid.");
    internal static string InstallerMissingSignature => T("安装包没有可读取的 Authenticode 签名，已停止更新。", "Installer has no readable Authenticode signature. Update aborted.");
    internal static string InstallerSignatureIntegrityFailed(int trustStatus) => IsEnglish
        ? $"Installer Authenticode integrity check failed (0x{trustStatus:X8}). Update aborted."
        : $"安装包 Authenticode 签名完整性校验失败（0x{trustStatus:X8}），已停止更新。";
    internal static string InstallerSignerMismatch => T("安装包签名者与固定指纹不一致，已停止更新。", "Installer signer does not match the pinned thumbprint. Update aborted.");
    internal static string InstallerLaunchError => T("无法启动更新安装器。", "Could not start the update installer.");

    // ---------- 崩溃报告 ----------
    internal static string CrashDialogTitle => T("PixelCanvas 遇到错误", "PixelCanvas Encountered an Error");
    internal static string CrashDialogBody(string exceptionType, string message, string? reportPath, string failure)
    {
        if (IsEnglish)
        {
            string head = $"PixelCanvas encountered an error: {exceptionType}\n{message}";
            if (reportPath is not null)
                return head + $"\n\nCrash report saved to:\n{reportPath}\n\nOpen the crash reports folder?";
            return head + $"\n\nCould not save crash report: {failure}\n\nOpen the crash reports folder?";
        }
        string zhHead = $"PixelCanvas 遇到错误：{exceptionType}\n{message}";
        if (reportPath is not null)
            return zhHead + $"\n\n崩溃报告已保存：\n{reportPath}\n\n是否打开报告所在目录？";
        return zhHead + $"\n\n无法写入崩溃报告：{failure}\n\n是否打开崩溃报告目录？";
    }
    internal static string CrashOpenFolderFailed(string message) => IsEnglish ? "Could not open crash reports folder: " + message : "无法打开崩溃报告目录：" + message;
}
