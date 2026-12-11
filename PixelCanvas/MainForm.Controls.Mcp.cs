using System.Text.Json.Nodes;

namespace PixelCanvas;

public sealed partial class MainForm
{
    private static bool? OptionalFlag(JsonObject args, string name)
    {
        if (args[name] is null) return null;
        if (args[name] is JsonValue v && v.TryGetValue<bool>(out bool flag)) return flag;
        throw new ArgumentException($"{name} 必须为布尔值。");
    }

    private object SelectLayerFromMcp(JsonObject args)
    {
        int index = McpCanvas.LayerIndex(args, ActiveLayers, ActiveLayerIndex);
        ActiveLayerIndex = index; RefreshLayerList(); ActivateLayer();
        return new { ok = true, data = FrameStatusFromMcp() };
    }

    private object ClearLayerFromMcp(JsonObject args)
    {
        if (OptionalFlag(args, "confirm") != true) throw new ArgumentException("清空图层须传入 confirm=true。");
        int index = McpCanvas.LayerIndex(args, ActiveLayers, ActiveLayerIndex);
        var layer = ActiveLayers[index];
        if (!layer.Visible) throw new ArgumentException("不能修改隐藏图层。");
        bool changed = ClearLayerPixels(layer);
        return new { ok = true, data = new { layer = index, changed } };
    }

    private object ResizeFromMcp(JsonObject args)
    {
        var (width, height) = McpCanvas.ResizeDimensions(args);
        if (OptionalFlag(args, "preserve_content") != true)
        {
            if (args["anchor"] is not null || args["offset_x"] is not null || args["offset_y"] is not null)
                throw new ArgumentException("指定 anchor、offset_x 或 offset_y 时须设置 preserve_content=true。");
            if (width == ActiveGrid.Width && height == ActiveGrid.Height)
                return new { ok = true, data = new { changed = false, canvas = FrameStatusFromMcp() } };
            if (OptionalFlag(args, "confirm") != true)
                throw new ArgumentException("调整尺寸会清空所有帧及撤销历史，须传入 confirm=true，或传入 preserve_content=true 保留内容。");
            ApplyCanvasSize(width, height);
            return new { ok = true, data = new { changed = true, canvas = FrameStatusFromMcp() } };
        }

        var (offsetX, offsetY, anchorName) = McpCanvas.ResizePlacement(args, ActiveGrid, width, height);
        bool changed = ResizeCanvasPreservingContent(width, height, offsetX, offsetY, showErrors: false);
        return new { ok = true, data = new { changed, preserved = true, offsetX, offsetY, anchor = anchorName, canvas = FrameStatusFromMcp() } };
    }

    private object SelectionInfo() => new { bounds = _canvas.SelectionBounds is { } r ? new { x = r.X, y = r.Y, width = r.Width, height = r.Height } : null, copied = _canvas.HasCopiedSelection };

    private object SelectionSetFromMcp(JsonObject args)
    {
        bool clear = OptionalFlag(args, "clear") ?? false;
        if (clear) _canvas.SetSelection(null);
        else
        {
            var r = new Rectangle(McpCanvas.Number(args, "x"), McpCanvas.Number(args, "y"), McpCanvas.Number(args, "width"), McpCanvas.Number(args, "height"));
            _canvas.SetSelection(r); SetTool(ToolKind.Selection);
        }
        return new { ok = true, data = SelectionInfo() };
    }

    private object SelectionCopyFromMcp()
    {
        if (_canvas.SelectionBounds is null) throw new InvalidOperationException("没有选区。");
        _canvas.CopySelection(); return new { ok = true, data = SelectionInfo() };
    }

    private object SelectionPasteFromMcp()
    {
        if (!_canvas.HasCopiedSelection) throw new InvalidOperationException("选区缓存为空。");
        if (!ActiveLayers[ActiveLayerIndex].Visible) throw new InvalidOperationException("不能修改隐藏图层。");
        SetTool(ToolKind.Selection); _canvas.PasteSelection();
        return new { ok = true, data = new { changed = _canvas.LastStrokeChanged, selection = SelectionInfo() } };
    }

    private object SelectionTransformFromMcp(JsonObject args)
    {
        if (_canvas.SelectionBounds is null) throw new InvalidOperationException("没有选区。");
        if (!ActiveLayers[ActiveLayerIndex].Visible) throw new InvalidOperationException("不能修改隐藏图层。");
        string operation = McpCanvas.Text(args, "operation").Trim().ToLowerInvariant();
        if (operation == "scale")
        {
            if (args["width"] is null || args["height"] is null)
                throw new ArgumentException("scale 操作必须同时传入 width 和 height。");
            int width = McpCanvas.Number(args, "width");
            int height = McpCanvas.Number(args, "height");
            if (width < 1 || width > ActiveGrid.Width || height < 1 || height > ActiveGrid.Height)
                throw new ArgumentException($"width 须为 1–{ActiveGrid.Width}，height 须为 1–{ActiveGrid.Height}。");
            SetTool(ToolKind.Selection);
            _canvas.ScaleSelection(width, height);
            return new { ok = true, data = new { changed = _canvas.LastStrokeChanged, selection = SelectionInfo() } };
        }
        if (args["width"] is not null || args["height"] is not null)
            throw new ArgumentException("仅 scale 操作支持 width 和 height 参数。");
        SelectionTransformKind kind = operation switch
        {
            "flip_h" => SelectionTransformKind.FlipHorizontal,
            "flip_v" => SelectionTransformKind.FlipVertical,
            "rotate_cw" => SelectionTransformKind.Rotate90Cw,
            "rotate_ccw" => SelectionTransformKind.Rotate90Ccw,
            "rotate_180" => SelectionTransformKind.Rotate180,
            _ => throw new ArgumentException("operation 必须为 flip_h、flip_v、rotate_cw、rotate_ccw、rotate_180 或 scale。"),
        };
        SetTool(ToolKind.Selection);
        _canvas.TransformSelection(kind);
        return new { ok = true, data = new { changed = _canvas.LastStrokeChanged, selection = SelectionInfo() } };
    }

    private object RenameLayerFromMcp(JsonObject args)
    {
        int index = McpCanvas.LayerIndex(args, ActiveLayers, ActiveLayerIndex);
        bool changed = RenameLayer(index, McpCanvas.Text(args, "name"));
        return new { ok = true, data = new { changed, layer = index, canvas = FrameStatusFromMcp() } };
    }

    private object DuplicateLayerFromMcp(JsonObject args)
    {
        int index = McpCanvas.LayerIndex(args, ActiveLayers, ActiveLayerIndex);
        DuplicateLayerAt(index, args["name"] is null ? null : McpCanvas.Text(args, "name"));
        return new { ok = true, data = new { changed = true, layer = ActiveLayerIndex, canvas = FrameStatusFromMcp() } };
    }

    private object MergeLayerDownFromMcp(JsonObject args)
    {
        int index = McpCanvas.LayerIndex(args, ActiveLayers, ActiveLayerIndex);
        MergeLayerAt(index);
        return new { ok = true, data = new { changed = true, layer = index - 1, canvas = FrameStatusFromMcp() } };
    }

    private object DrawOptionsInfo() => new { tool = _canvas.Tool.ToString().ToLowerInvariant(), color = _currentColor == Argb.Transparent ? "transparent" : "#" + Argb.ToRgbHex(_currentColor), gradientEnd = "#" + Argb.ToRgbHex(_canvas.GradientEndColor), brushSize = (int)_brushSize.Value, shapeFilled = _shapeFilledCheck.Checked, mirrorH = _mirrorHCheck.Checked, mirrorV = _mirrorVCheck.Checked };

    private object DrawOptionsFromMcp(JsonObject args)
    {
        ToolKind? tool = null; int? color = null, endColor = null, size = null;
        if (args["tool"] is not null)
        {
            string text = McpCanvas.Text(args, "tool");
            if (!Enum.TryParse<ToolKind>(text, true, out var parsed) || !Enum.IsDefined(parsed) || int.TryParse(text, out _)) throw new ArgumentException("绘画工具名称不正确。");
            tool = parsed;
        }
        if (args["color"] is not null) color = McpCanvas.ParseColor(McpCanvas.Text(args, "color"));
        if (args["gradient_end"] is not null) { endColor = McpCanvas.ParseColor(McpCanvas.Text(args, "gradient_end")); if (endColor == Argb.Transparent) throw new ArgumentException("渐变颜色不能透明。"); }
        if (args["brush_size"] is not null) { size = McpCanvas.Number(args, "brush_size"); if (size is < 1 or > PaintOps.MaxBrushSize) throw new ArgumentException($"画笔大小须为 1–{PaintOps.MaxBrushSize}。"); }
        bool? h = OptionalFlag(args, "mirror_h"), v = OptionalFlag(args, "mirror_v"), shapeFilled = OptionalFlag(args, "shape_filled");
        if (tool.HasValue) SetTool(tool.Value);
        if (color.HasValue) SetCurrentColor(color.Value);
        if (endColor.HasValue) { _canvas.GradientEndColor = endColor.Value; _gradientPreview.Invalidate(); }
        if (size.HasValue) _brushSize.Value = size.Value;
        if (shapeFilled.HasValue) _shapeFilledCheck.Checked = shapeFilled.Value;
        if (h.HasValue) _mirrorHCheck.Checked = h.Value;
        if (v.HasValue) _mirrorVCheck.Checked = v.Value;
        return new { ok = true, data = DrawOptionsInfo() };
    }

    private object ViewInfo() => new { zoom = _canvas.Zoom, manualZoom = _manualZoom, placement = _centerCanvas ? "center" : "top_left", scrollX = -_canvasPanel.AutoScrollPosition.X, scrollY = -_canvasPanel.AutoScrollPosition.Y, grid = _gridCheck.Checked, immersive = _immersive, leftSidebar = _immersive ? _leftWasVisible : _leftSidebar.Visible, rightSidebar = _immersive ? _rightWasVisible : _rightSidebar.Visible };

    private object SetViewFromMcp(JsonObject args)
    {
        int? zoom = args["zoom"] is null ? null : McpCanvas.Number(args, "zoom"), x = args["scroll_x"] is null ? null : McpCanvas.Number(args, "scroll_x"), y = args["scroll_y"] is null ? null : McpCanvas.Number(args, "scroll_y");
        bool? fit = OptionalFlag(args, "fit"), grid = OptionalFlag(args, "grid"), immersive = OptionalFlag(args, "immersive"), left = OptionalFlag(args, "left_sidebar"), right = OptionalFlag(args, "right_sidebar");
        string? placement = args["placement"] is null ? null : McpCanvas.Text(args, "placement");
        if (zoom is < 1 or > 128 || x < 0 || y < 0 || (fit == true && zoom.HasValue)) throw new ArgumentException("缩放必须为 1–128，滚动坐标不能为负，fit 不能与 zoom 同时使用。");
        if (placement is not (null or "center" or "top_left")) throw new ArgumentException("placement 必须为 center 或 top_left。");
        if ((immersive ?? _immersive) && (left.HasValue || right.HasValue)) throw new ArgumentException("沉浸模式下请先退出再设置侧边栏。");
        if (immersive.HasValue && immersive.Value != _immersive) ToggleImmersive();
        if (left.HasValue) _leftSidebar.Visible = left.Value;
        if (right.HasValue) _rightSidebar.Visible = right.Value;
        if (placement is not null) _placementCombo.SelectedIndex = placement == "center" ? 1 : 0;
        if (grid.HasValue) _gridCheck.Checked = grid.Value;
        if (fit == true) FitCanvas();
        if (zoom.HasValue) { _manualZoom = true; _canvas.SetZoom(zoom.Value); }
        if (x.HasValue || y.HasValue) { _canvasPanel.AutoScrollPosition = new Point(x ?? -_canvasPanel.AutoScrollPosition.X, y ?? -_canvasPanel.AutoScrollPosition.Y); UpdateCanvasPlacement(); }
        return new { ok = true, data = ViewInfo() };
    }
}
