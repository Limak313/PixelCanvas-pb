using System.IO.Pipes;
using System.Diagnostics;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace PixelCanvas;

/// <summary>通过标准输入输出提供 MCP，并用当前用户专属命名管道连接画布。</summary>
public static class McpBridge
{
    private static int _lastOpenedId, _lastOpenedWidth, _lastOpenedHeight;
    private static long _lastOpenedAt;
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    private static readonly JsonObject InfoSchema = Schema("""
        {"type":"object","properties":{"process_id":{"type":"integer","description":"PixelCanvas 进程 ID；仅有一个窗口时可省略"}},"additionalProperties":false}
        """);
    private static readonly JsonObject ReadSchema = Schema("""
        {"type":"object","properties":{"process_id":{"type":"integer"},"layer":{"type":"integer","description":"从 0 开始，默认为当前图层"},"x":{"type":"integer"},"y":{"type":"integer"},"width":{"type":"integer"},"height":{"type":"integer"}},"additionalProperties":false}
        """);
    private static readonly JsonObject PaintSchema = Schema("""
        {"type":"object","properties":{"process_id":{"type":"integer"},"layer":{"type":"integer","description":"从 0 开始，默认为当前图层"},"pixels":{"type":"array","minItems":1,"maxItems":4096,"items":{"type":"object","properties":{"x":{"type":"integer"},"y":{"type":"integer"},"color":{"type":"string","description":"#RRGGBB 或 transparent"}},"required":["x","y","color"],"additionalProperties":false}}},"required":["pixels"],"additionalProperties":false}
        """);
    private static readonly JsonObject ShapeSchema = Schema("""
        {"type":"object","properties":{"process_id":{"type":"integer"},"layer":{"type":"integer"},"shape":{"type":"string","enum":["line","rectangle","ellipse"]},"x1":{"type":"integer"},"y1":{"type":"integer"},"x2":{"type":"integer"},"y2":{"type":"integer"},"color":{"type":"string","description":"#RRGGBB 或 transparent"},"size":{"type":"integer","minimum":1,"maximum":32},"filled":{"type":"boolean","description":"rectangle/ellipse 是否实心填充，默认 false"}},"required":["shape","x1","y1","x2","y2","color"],"additionalProperties":false}
        """);
    private static readonly JsonObject BatchSchema = Schema("""
        {"type":"object","properties":{"process_id":{"type":"integer"},"operations":{"type":"array","minItems":1,"maxItems":64,"items":{"type":"object","properties":{"type":{"type":"string","enum":["paint","shape","fill","gradient"]},"layer":{"type":"integer"},"pixels":{"type":"array","minItems":1,"maxItems":4096,"items":{"type":"object","properties":{"x":{"type":"integer"},"y":{"type":"integer"},"color":{"type":"string"}},"required":["x","y","color"],"additionalProperties":false}},"shape":{"type":"string","enum":["line","rectangle","ellipse"]},"x":{"type":"integer"},"y":{"type":"integer"},"x1":{"type":"integer"},"y1":{"type":"integer"},"x2":{"type":"integer"},"y2":{"type":"integer"},"end_x":{"type":"integer"},"end_y":{"type":"integer"},"color":{"type":"string"},"start_color":{"type":"string"},"end_color":{"type":"string"},"size":{"type":"integer","minimum":1,"maximum":32},"filled":{"type":"boolean","description":"rectangle/ellipse 是否实心填充，默认 false"}},"required":["type"],"additionalProperties":false}}},"required":["operations"],"additionalProperties":false}
        """);
    private static JsonObject CreateArtworkSchema()
    {
        var operations = BatchSchema["properties"]!["operations"]!.DeepClone();
        var schema = Schema("""
            {"type":"object","properties":{"width":{"type":"integer","minimum":4,"maximum":512},"height":{"type":"integer","minimum":4,"maximum":512},"reuse_existing":{"type":"boolean","description":"尝试复用尺寸匹配、未修改的空白画布"},"process_id":{"type":"integer","description":"指定要复用的画布，须同时设置 reuse_existing=true"},"layers":{"type":"array","minItems":1,"maxItems":32,"description":"图层名称，从底层到顶层；每个操作必须明确指定 layer 索引","items":{"type":"string","minLength":1,"maxLength":100}},"project_path":{"type":"string","description":"可选，不存在的 .pxproj 绝对路径；省略使用默认产出目录"}},"required":["layers","operations"],"additionalProperties":false}
            """);
        schema["properties"]!["operations"] = operations;
        return schema;
    }
    private static JsonObject BatchFramesSchema()
    {
        var schema = Schema("""
            {"type":"object","properties":{"process_id":{"type":"integer"},"fps":{"type":"integer","minimum":1,"maximum":60},"frames":{"type":"array","minItems":1,"maxItems":32,"description":"依次追加到动画末尾；copy=true 复制上一帧（首帧复制当前帧）","items":{"type":"object","properties":{"copy":{"type":"boolean"}},"additionalProperties":false}}},"required":["frames"],"additionalProperties":false}
            """);
        var operations = BatchSchema["properties"]!["operations"]!.DeepClone();
        operations["minItems"] = 0;
        schema["properties"]!["frames"]!["items"]!["properties"]!["operations"] = operations;
        return schema;
    }
    private static readonly JsonObject FillSchema = Schema("""
        {"type":"object","properties":{"process_id":{"type":"integer"},"layer":{"type":"integer"},"x":{"type":"integer"},"y":{"type":"integer"},"color":{"type":"string","description":"#RRGGBB 或 transparent"}},"required":["x","y","color"],"additionalProperties":false}
        """);
    private static readonly JsonObject GradientSchema = Schema("""
        {"type":"object","properties":{"process_id":{"type":"integer"},"layer":{"type":"integer"},"x":{"type":"integer"},"y":{"type":"integer"},"end_x":{"type":"integer"},"end_y":{"type":"integer"},"start_color":{"type":"string","description":"#RRGGBB"},"end_color":{"type":"string","description":"#RRGGBB"}},"required":["x","y","end_x","end_y","start_color","end_color"],"additionalProperties":false}
        """);
    private static readonly JsonObject RegionSchema = Schema("""
        {"type":"object","properties":{"process_id":{"type":"integer"},"layer":{"type":"integer"},"x":{"type":"integer"},"y":{"type":"integer"},"width":{"type":"integer","minimum":1},"height":{"type":"integer","minimum":1},"dest_x":{"type":"integer"},"dest_y":{"type":"integer"}},"required":["x","y","width","height","dest_x","dest_y"],"additionalProperties":false}
        """);
    private static readonly JsonObject DeleteLayerSchema = Schema("""
        {"type":"object","properties":{"process_id":{"type":"integer"},"layer":{"type":"integer"},"confirm":{"type":"boolean","description":"删除不可撤销，须明确传入 true"}},"required":["confirm"],"additionalProperties":false}
        """);
    private static readonly JsonObject MoveLayerSchema = Schema("""
        {"type":"object","properties":{"process_id":{"type":"integer"},"layer":{"type":"integer"},"target_index":{"type":"integer","description":"目标索引，从底层 0 开始"}},"required":["target_index"],"additionalProperties":false}
        """);
    private static readonly JsonObject LayerVisibilitySchema = Schema("""
        {"type":"object","properties":{"process_id":{"type":"integer"},"layer":{"type":"integer"},"visible":{"type":"boolean"}},"required":["visible"],"additionalProperties":false}
        """);
    private static readonly JsonObject CanvasOutputSchema = Schema("""
        {"type":"object","properties":{"process_id":{"type":"integer"},"path":{"type":"string","description":"不存在的输出文件绝对路径；省略使用默认产出目录"},"scale":{"type":"integer","minimum":1,"maximum":16}},"additionalProperties":false}
        """);
    private static JsonObject SpriteSheetSchema(bool project)
    {
        var schema = project ? FileExportSchema() : (JsonObject)CanvasOutputSchema.DeepClone();
        schema["properties"]!["columns"] = new JsonObject { ["type"] = "integer", ["minimum"] = 1, ["maximum"] = 64, ["description"] = "每行帧数；默认向上取整的帧数平方根" };
        schema["properties"]!["metadata"] = new JsonObject { ["type"] = "boolean", ["description"] = "同时输出 .png.json 帧布局，默认 false" };
        return schema;
    }
    private static readonly JsonObject CanvasLayerSchema = Schema("""
        {"type":"object","properties":{"process_id":{"type":"integer"},"layer":{"type":"integer","description":"从 0 开始，默认为当前图层"}},"additionalProperties":false}
        """);
    private static readonly JsonObject SvgExportSchema = Schema("""
        {"type":"object","properties":{"process_id":{"type":"integer"},"path":{"type":"string","description":"不存在的 .svg 绝对路径；省略使用默认产出目录"}},"additionalProperties":false}
        """);
    private static JsonObject FrameSequenceSchema() => Schema("""
        {"type":"object","properties":{"process_id":{"type":"integer"},"directory":{"type":"string","description":"不存在或空目录的绝对路径，脚本会在此写 frame-001.png…"},"base_name":{"type":"string","description":"文件基名，默认 frame；不能含路径分隔符"},"scale":{"type":"integer","minimum":1,"maximum":16}},"required":["directory"],"additionalProperties":false}
        """);
    static McpBridge()
    {
        void AddMirror(JsonNode properties)
        {
            properties["mirror_h"] = new JsonObject { ["type"] = "boolean", ["description"] = "左右镜像，默认 false" };
            properties["mirror_v"] = new JsonObject { ["type"] = "boolean", ["description"] = "上下镜像，默认 false" };
        }
        foreach (var schema in new[] { PaintSchema, ShapeSchema, FillSchema, GradientSchema }) AddMirror(schema["properties"]!);
        AddMirror(BatchSchema["properties"]!["operations"]!["items"]!["properties"]!);
    }
    private static JsonObject Schema(string s) => JsonNode.Parse(s)!.AsObject();
    private static JsonObject FileSchema(JsonObject source)
    {
        var result = (JsonObject)source.DeepClone();
        var properties = result["properties"]!.AsObject();
        properties.Remove("process_id");
        properties["path"] = new JsonObject { ["type"] = "string", ["description"] = "工程文件的绝对路径（.pxproj）" };
        var required = result["required"] as JsonArray;
        if (required is null) { required = new JsonArray(); result["required"] = required; }
        required.Add("path");
        return result;
    }

    public static async Task RunAsync()
    {
        using var input = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false));
        using var output = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true };
        while (await input.ReadLineAsync().ConfigureAwait(false) is { } line)
        {
            JsonObject? request;
            try { request = JsonNode.Parse(line) as JsonObject ?? throw new JsonException(); }
            catch (JsonException)
            {
                await output.WriteLineAsync(JsonSerializer.Serialize(new { jsonrpc = "2.0", id = (object?)null, error = new { code = -32700, message = "Parse error" } })).ConfigureAwait(false);
                continue;
            }
            if (!request.ContainsKey("id")) continue;
            JsonNode? id = request["id"]?.DeepClone();
            object response;
            try
            {
                string method = McpCanvas.Text(request, "method");
                object result = method switch
                {
                    "initialize" => Initialize(request["params"] as JsonObject),
                    "ping" => new { },
                    "tools/list" => ListTools(),
                    "tools/call" => await CallToolAsync(request["params"] as JsonObject ?? throw new ArgumentException("Missing params")).ConfigureAwait(false),
                    _ => throw new NotSupportedException("Method not found"),
                };
                response = new { jsonrpc = "2.0", id, result };
            }
            catch (Exception ex)
            {
                response = new { jsonrpc = "2.0", id, error = new { code = ex is NotSupportedException ? -32601 : -32602, message = ex.Message } };
            }
            await output.WriteLineAsync(JsonSerializer.Serialize(response, JsonOptions)).ConfigureAwait(false);
        }
    }

    private static string ServerVersion()
    {
        var v = typeof(McpBridge).Assembly.GetName().Version;
        return v is null ? "1.0.0" : $"{v.Major}.{v.Minor}.{v.Build}";
    }

    private static object Initialize(JsonObject? args)
    {
        string? requested = args?["protocolVersion"]?.GetValue<string>();
        string version = requested is "2025-11-25" or "2025-06-18" or "2025-03-26" or "2024-11-05" ? requested : "2025-06-18";
        return new
        {
            protocolVersion = version, capabilities = new { tools = new { listChanged = false } },
            serverInfo = new { name = "pixelcanvas", version = ServerVersion() },
            instructions = OperatingSystem.IsWindows()
                ? "本地画布使用 process_id 区分窗口；图层索引从底部 0 开始。文件绘制保存到新的输出文件，不覆盖源文件。"
                : "当前平台没有实时画布窗口，仅提供 pixelcanvas_project 的 project_* 磁盘工程动作；实时画布及 pixelcanvas_canvas / layers / settings / animation / draw / files 仅支持 Windows。"
        };
    }

    private const string CanvasGroup = "pixelcanvas_canvas";
    private const string DrawGroup = "pixelcanvas_draw";
    private const string LayersGroup = "pixelcanvas_layers";
    private const string AnimationGroup = "pixelcanvas_animation";
    private const string SettingsGroup = "pixelcanvas_settings";
    private const string FilesGroup = "pixelcanvas_files";
    private const string ProjectGroup = "pixelcanvas_project";

    private sealed record ToolDefinition(string Name, string Group, string Description, JsonObject InputSchema,
        string? PipeAction = null, int PipeTimeoutMs = 5000, bool ReturnsImage = false)
    {
        public bool IsAvailable => Group == ProjectGroup || OperatingSystem.IsWindows();
        public object Describe() => new { name = Name, description = Description, inputSchema = InputSchema };
    }

    private static readonly ToolDefinition[] ToolDefinitions =
    [
        new("open_canvas", CanvasGroup, "打开画布；reuse_existing=true 时可复用同尺寸未修改的空白窗口，多个候选需指定 process_id；force_new 新建。", Schema("{\"type\":\"object\",\"properties\":{\"width\":{\"type\":\"integer\",\"minimum\":4,\"maximum\":512},\"height\":{\"type\":\"integer\",\"minimum\":4,\"maximum\":512},\"force_new\":{\"type\":\"boolean\"},\"reuse_existing\":{\"type\":\"boolean\"},\"process_id\":{\"type\":\"integer\",\"minimum\":1}},\"additionalProperties\":false}")),
        new("create_artwork", CanvasGroup, "新开画布或复用未修改的空白画布、建立图层、批量绘画并保存为新工程；失败返回已完成阶段及窗口 ID。", CreateArtworkSchema()),
        new("list_canvases", CanvasGroup, "列出本机运行中的 PixelCanvas 窗口及进程 ID。", Schema("{\"type\":\"object\",\"properties\":{},\"additionalProperties\":false}")),
        new("canvas_info", CanvasGroup, "读取正在运行的画布尺寸、图层和当前图层。", InfoSchema, "info"),
        new("canvas_select_layer", LayersGroup, "切换当前选中图层，不修改像素。", Schema("{\"type\":\"object\",\"properties\":{\"process_id\":{\"type\":\"integer\"},\"layer\":{\"type\":\"integer\",\"minimum\":0}},\"required\":[\"layer\"],\"additionalProperties\":false}"), "select_layer"),
        new("canvas_clear_layer", LayersGroup, "清空指定图层，可撤销；必须显式确认。", Schema("{\"type\":\"object\",\"properties\":{\"process_id\":{\"type\":\"integer\"},\"layer\":{\"type\":\"integer\"},\"confirm\":{\"type\":\"boolean\"}},\"required\":[\"confirm\"],\"additionalProperties\":false}"), "clear_layer"),
        new("canvas_resize", CanvasGroup, "调整画布尺寸。建议传 preserve_content=true 保留全部帧和图层（支持 anchor 或 offset_x/offset_y，可用 canvas_undo 撤销）。兼容清空模式已弃用，当前仍默认使用，且须传 confirm=true。新建空白画布请用 open_canvas。", Schema("{\"type\":\"object\",\"properties\":{\"process_id\":{\"type\":\"integer\"},\"width\":{\"type\":\"integer\",\"minimum\":1,\"maximum\":1024},\"height\":{\"type\":\"integer\",\"minimum\":1,\"maximum\":1024},\"confirm\":{\"type\":\"boolean\",\"deprecated\":true,\"description\":\"仅兼容清空模式需要\"},\"preserve_content\":{\"type\":\"boolean\",\"description\":\"建议设为 true 以扩边或裁剪并保留全部帧和图层；默认 false 是已弃用的兼容清空模式\"},\"anchor\":{\"type\":\"string\",\"enum\":[\"top_left\",\"top_center\",\"top_right\",\"middle_left\",\"center\",\"middle_right\",\"bottom_left\",\"bottom_center\",\"bottom_right\"],\"description\":\"仅 preserve_content=true 可用，默认 center\"},\"offset_x\":{\"type\":\"integer\",\"minimum\":-1024,\"maximum\":1024,\"description\":\"旧画布原点在新画布中的 X 偏移，需与 offset_y 成对提供\"},\"offset_y\":{\"type\":\"integer\",\"minimum\":-1024,\"maximum\":1024,\"description\":\"旧画布原点在新画布中的 Y 偏移，需与 offset_x 成对提供\"}},\"required\":[\"width\",\"height\"],\"additionalProperties\":false}"), "resize"),
        new("canvas_selection_get", LayersGroup, "读取界面选区和复制缓存状态。", InfoSchema, "selection_get"),
        new("canvas_selection_set", LayersGroup, "设置界面矩形选区，或 clear=true 取消选区。", Schema("{\"type\":\"object\",\"properties\":{\"process_id\":{\"type\":\"integer\"},\"x\":{\"type\":\"integer\"},\"y\":{\"type\":\"integer\"},\"width\":{\"type\":\"integer\"},\"height\":{\"type\":\"integer\"},\"clear\":{\"type\":\"boolean\"}},\"additionalProperties\":false}"), "selection_set"),
        new("canvas_selection_copy", LayersGroup, "复制当前界面选区到软件内部缓存。", InfoSchema, "selection_copy"),
        new("canvas_selection_paste", LayersGroup, "粘贴内部选区缓存，位置和透明像素行为与界面一致。", InfoSchema, "selection_paste"),
        new("canvas_selection_transform", LayersGroup, "对当前界面选区执行翻转、90°/180° 旋转或最近邻缩放，可撤销。", Schema("{\"type\":\"object\",\"properties\":{\"process_id\":{\"type\":\"integer\"},\"operation\":{\"type\":\"string\",\"enum\":[\"flip_h\",\"flip_v\",\"rotate_cw\",\"rotate_ccw\",\"rotate_180\",\"scale\"]},\"width\":{\"type\":\"integer\",\"minimum\":1,\"maximum\":512,\"description\":\"仅 scale 需要\"},\"height\":{\"type\":\"integer\",\"minimum\":1,\"maximum\":512,\"description\":\"仅 scale 需要\"}},\"required\":[\"operation\"],\"additionalProperties\":false}"), "selection_transform"),
        new("canvas_draw_options_get", SettingsGroup, "读取界面当前工具、颜色、画笔和镜像设置。", InfoSchema, "draw_options_get"),
        new("canvas_draw_options_set", SettingsGroup, "设置界面工具、颜色、画笔大小、实心形状和镜像；MCP 绘画仍需在调用时明确指定镜像。", Schema("{\"type\":\"object\",\"properties\":{\"process_id\":{\"type\":\"integer\"},\"tool\":{\"type\":\"string\",\"enum\":[\"pencil\",\"eraser\",\"eyedropper\",\"fill\",\"line\",\"rectangle\",\"ellipse\",\"selection\",\"gradient\"]},\"color\":{\"type\":\"string\"},\"gradient_end\":{\"type\":\"string\"},\"brush_size\":{\"type\":\"integer\",\"minimum\":1,\"maximum\":32},\"shape_filled\":{\"type\":\"boolean\"},\"mirror_h\":{\"type\":\"boolean\"},\"mirror_v\":{\"type\":\"boolean\"}},\"additionalProperties\":false}"), "draw_options_set"),
        new("canvas_view_get", SettingsGroup, "读取缩放、滚动、画布位置、网格、沉浸和侧栏状态。", InfoSchema, "view_get"),
        new("canvas_view_set", SettingsGroup, "设置画布视图；沉浸模式下侧栏设置需先退出沉浸。", Schema("{\"type\":\"object\",\"properties\":{\"process_id\":{\"type\":\"integer\"},\"zoom\":{\"type\":\"integer\",\"minimum\":1,\"maximum\":128},\"fit\":{\"type\":\"boolean\"},\"scroll_x\":{\"type\":\"integer\",\"minimum\":0},\"scroll_y\":{\"type\":\"integer\",\"minimum\":0},\"placement\":{\"type\":\"string\",\"enum\":[\"center\",\"top_left\"]},\"grid\":{\"type\":\"boolean\"},\"immersive\":{\"type\":\"boolean\"},\"left_sidebar\":{\"type\":\"boolean\"},\"right_sidebar\":{\"type\":\"boolean\"}},\"additionalProperties\":false}"), "view_set"),
        new("canvas_preview", SettingsGroup, "读取当前帧可见图层合成后的透明 PNG 预览，不含参考图与网格。", Schema("{\"type\":\"object\",\"properties\":{\"process_id\":{\"type\":\"integer\"},\"max_side\":{\"type\":\"integer\",\"minimum\":1,\"maximum\":512}},\"additionalProperties\":false}"), "preview", ReturnsImage: true),
        new("canvas_add_frame", AnimationGroup, "在当前帧后新增空白帧或复制当前帧并切换。", Schema("{\"type\":\"object\",\"properties\":{\"process_id\":{\"type\":\"integer\"},\"copy\":{\"type\":\"boolean\",\"description\":\"true 复制当前帧，默认 false 新增空白帧\"}},\"additionalProperties\":false}"), "add_frame"),
        new("canvas_batch_frames", AnimationGroup, "一次向末尾追加最多 32 帧，并对每帧批量绘画；全部成功才写入。每帧最多 64 操作，合计最多 256 操作、16384 像素。整批追加可一步撤销。", BatchFramesSchema(), "batch_frames", PipeTimeoutMs: 30_000),
        new("canvas_select_frame", AnimationGroup, "切换动画帧，索引从 0 开始。", Schema("{\"type\":\"object\",\"properties\":{\"process_id\":{\"type\":\"integer\"},\"frame\":{\"type\":\"integer\",\"minimum\":0}},\"required\":[\"frame\"],\"additionalProperties\":false}"), "select_frame"),
        new("canvas_move_frame", AnimationGroup, "将动画帧移动到目标位置，索引从 0 开始；当前选中的帧保持选中，排序可撤销。", Schema("{\"type\":\"object\",\"properties\":{\"process_id\":{\"type\":\"integer\"},\"frame\":{\"type\":\"integer\",\"minimum\":0},\"target_index\":{\"type\":\"integer\",\"minimum\":0}},\"required\":[\"frame\",\"target_index\"],\"additionalProperties\":false}"), "move_frame"),
        new("canvas_set_onion_skin", AnimationGroup, "设置洋葱皮开关；仅影响窗口显示，播放期间暂时隐藏，不进入预览或导出。", Schema("{\"type\":\"object\",\"properties\":{\"process_id\":{\"type\":\"integer\"},\"enabled\":{\"type\":\"boolean\"}},\"required\":[\"enabled\"],\"additionalProperties\":false}"), "onion_skin"),
        new("canvas_delete_frame", AnimationGroup, "删除当前帧，须明确确认且至少保留一帧；删除可用 canvas_undo 撤销。", Schema("{\"type\":\"object\",\"properties\":{\"process_id\":{\"type\":\"integer\"},\"confirm\":{\"type\":\"boolean\"}},\"required\":[\"confirm\"],\"additionalProperties\":false}"), "delete_frame"),
        new("canvas_import_frame", AnimationGroup, "从本机绝对路径导入同尺寸 PNG、JPEG 或 BMP 图片作为新帧；保留 8 位 Alpha。", Schema("{\"type\":\"object\",\"properties\":{\"process_id\":{\"type\":\"integer\"},\"path\":{\"type\":\"string\"}},\"required\":[\"path\"],\"additionalProperties\":false}"), "import_frame"),
        new("canvas_set_playback", AnimationGroup, "开始或停止动画，可同时设置每秒 1–60 帧。", Schema("{\"type\":\"object\",\"properties\":{\"process_id\":{\"type\":\"integer\"},\"playing\":{\"type\":\"boolean\"},\"fps\":{\"type\":\"integer\",\"minimum\":1,\"maximum\":60}},\"required\":[\"playing\"],\"additionalProperties\":false}"), "playback"),
        new("canvas_read_pixels", DrawGroup, "读取当前画布的指定图层区域，最多 4096 像素。", ReadSchema, "read"),
        new("canvas_pick_composite_color", DrawGroup, "读取当前帧指定坐标的可见图层合成颜色，不包含参考图、网格或洋葱皮。", Schema("{\"type\":\"object\",\"properties\":{\"process_id\":{\"type\":\"integer\"},\"x\":{\"type\":\"integer\"},\"y\":{\"type\":\"integer\"}},\"required\":[\"x\",\"y\"],\"additionalProperties\":false}"), "read_composite"),
        new("canvas_reference_info", SettingsGroup, "读取参考图状态、原始尺寸和加载时的 sourcePath；文件可能已移动、修改或删除，图像为加载时的快照。", InfoSchema, "reference_info"),
        new("canvas_reference_image", SettingsGroup, "以 PNG 图片读取窗口中已加载的参考图，保留原始内容并限制最长边，供观察或临摹；不读取画布合成图。", Schema("{\"type\":\"object\",\"properties\":{\"process_id\":{\"type\":\"integer\"},\"max_side\":{\"type\":\"integer\",\"minimum\":1,\"maximum\":512,\"description\":\"预览最长边像素数，默认 512\"}},\"additionalProperties\":false}"), "reference_image", ReturnsImage: true),
        new("canvas_reference_load", SettingsGroup, "从本机绝对路径加载 PNG、JPEG、BMP 或 GIF 参考图，不修改画布。", Schema("{\"type\":\"object\",\"properties\":{\"process_id\":{\"type\":\"integer\"},\"path\":{\"type\":\"string\"}},\"required\":[\"path\"],\"additionalProperties\":false}"), "reference_load"),
        new("canvas_reference_settings", SettingsGroup, "设置参考图显示状态和不透明度百分比，至少传一个参数。", Schema("{\"type\":\"object\",\"properties\":{\"process_id\":{\"type\":\"integer\"},\"visible\":{\"type\":\"boolean\"},\"opacity\":{\"type\":\"integer\",\"minimum\":0,\"maximum\":100}},\"additionalProperties\":false}"), "reference_settings"),
        new("canvas_reference_clear", SettingsGroup, "移除已加载的参考图，不修改画布。", InfoSchema, "reference_clear"),
        new("canvas_paint_pixels", DrawGroup, "在运行中的画布批量绘制像素，一次调用对应一步撤销。", PaintSchema, "paint"),
        new("canvas_replace_color", DrawGroup, "替换当前帧指定图层中匹配的全部颜色，可撤销；支持 transparent。", Schema("{\"type\":\"object\",\"properties\":{\"process_id\":{\"type\":\"integer\"},\"layer\":{\"type\":\"integer\"},\"from_color\":{\"type\":\"string\"},\"to_color\":{\"type\":\"string\"}},\"required\":[\"from_color\",\"to_color\"],\"additionalProperties\":false}"), "replace_color"),
        new("canvas_palette_get", SettingsGroup, "读取当前工程调色板。", InfoSchema, "palette_get"),
        new("canvas_palette_set", SettingsGroup, "替换当前工程调色板；不改变画布像素。", Schema("{\"type\":\"object\",\"properties\":{\"process_id\":{\"type\":\"integer\"},\"colors\":{\"type\":\"array\",\"minItems\":1,\"maxItems\":1024,\"items\":{\"type\":\"string\"}}},\"required\":[\"colors\"],\"additionalProperties\":false}"), "palette_set"),
        new("canvas_palette_load", SettingsGroup, "从 .pxpal、.hex（Lospec）或 .gpl（GIMP）文件加载调色板，不改变画布像素。", Schema("{\"type\":\"object\",\"properties\":{\"process_id\":{\"type\":\"integer\"},\"path\":{\"type\":\"string\"}},\"required\":[\"path\"],\"additionalProperties\":false}"), "palette_load"),
        new("canvas_palette_save", FilesGroup, "将调色板保存到新的 .pxpal、.hex 或 .gpl 文件（默认 .pxpal），不覆盖已有文件。", CanvasOutputSchema, "palette_save"),
        new("canvas_batch_paint", DrawGroup, "依次批量绘制像素、形状、填充或渐变；全部成功才生效，每个受影响图层各一步撤销。最多64个操作，合计16384个像素。", BatchSchema, "batch_paint", PipeTimeoutMs: 30_000),
        new("canvas_draw_shape", DrawGroup, "在运行中的画布绘制直线、空心/实心矩形或椭圆，可撤销。", ShapeSchema, "shape"),
        new("canvas_fill", DrawGroup, "填充起点所在的四连通同色区域，可撤销。", FillSchema, "fill"),
        new("canvas_gradient", DrawGroup, "在起点所在的四连通同色区域绘制线性渐变，可撤销。", GradientSchema, "gradient"),
        new("canvas_copy_region", DrawGroup, "复制当前图层矩形区域到指定位置；透明像素不覆盖目标，可撤销。", RegionSchema, "copy_region"),
        new("canvas_move_region", DrawGroup, "移动当前图层矩形区域到指定位置，清除源区域，可撤销。", RegionSchema, "move_region"),
        new("canvas_add_layer", LayersGroup, "在当前图层上方创建新图层。", InfoSchema, "add_layer"),
        new("canvas_rename_layer", LayersGroup, "重命名指定图层（可用 canvas_undo 撤销）。", Schema("{\"type\":\"object\",\"properties\":{\"process_id\":{\"type\":\"integer\"},\"layer\":{\"type\":\"integer\",\"description\":\"从 0 开始，默认为当前图层\"},\"name\":{\"type\":\"string\",\"minLength\":1,\"maxLength\":100}},\"required\":[\"name\"],\"additionalProperties\":false}"), "rename_layer"),
        new("canvas_duplicate_layer", LayersGroup, "复制指定图层到其上方（可用 canvas_undo 撤销）。", Schema("{\"type\":\"object\",\"properties\":{\"process_id\":{\"type\":\"integer\"},\"layer\":{\"type\":\"integer\",\"description\":\"从 0 开始，默认为当前图层\"},\"name\":{\"type\":\"string\",\"minLength\":1,\"maxLength\":100}},\"additionalProperties\":false}"), "duplicate_layer"),
        new("canvas_merge_layer_down", LayersGroup, "将指定可见图层向下合并到下方可见图层（可用 canvas_undo 撤销）。", CanvasLayerSchema, "merge_layer_down"),
        new("canvas_delete_layer", LayersGroup, "删除指定图层（可用 canvas_undo 撤销），须明确确认，至少保留一层。", DeleteLayerSchema, "delete_layer"),
        new("canvas_move_layer", LayersGroup, "将图层移动到目标索引（可撤销），索引从底层 0 开始。", MoveLayerSchema, "move_layer"),
        new("canvas_set_layer_visibility", LayersGroup, "设置指定图层的显示状态（可撤销）。", LayerVisibilitySchema, "layer_visibility"),
        new("canvas_undo", LayersGroup, "撤销一步：不传 layer 时按动作先后自动选择图层像素或结构改动（帧与图层的新增、删除、排序、显隐）；传 layer 时只撤销该图层。", CanvasLayerSchema, "undo"),
        new("canvas_redo", LayersGroup, "重做一步：不传 layer 时按动作先后自动选择图层像素或结构改动；传 layer 时只重做该图层。", CanvasLayerSchema, "redo"),
        new("canvas_save_copy", FilesGroup, "将运行中的画布另存为新工程，不覆盖已有文件。", CanvasOutputSchema, "save_copy"),
        new("canvas_open_project", FilesGroup, "将现有工程打开到未修改的画布窗口；如有未保存修改则拒绝。", Schema("{\"type\":\"object\",\"properties\":{\"process_id\":{\"type\":\"integer\"},\"path\":{\"type\":\"string\",\"description\":\"现有 .pxproj 文件绝对路径\"}},\"required\":[\"path\"],\"additionalProperties\":false}"), "open_project"),
        new("canvas_save_project", FilesGroup, "保存当前工程；未命名画布省略路径时保存到默认产出目录，已有路径的工程将更新原文件。", Schema("{\"type\":\"object\",\"properties\":{\"process_id\":{\"type\":\"integer\"},\"path\":{\"type\":\"string\",\"description\":\"未命名画布的全新 .pxproj 文件绝对路径\"}},\"additionalProperties\":false}"), "save_project"),
        new("canvas_save_and_export", FilesGroup, "保存当前工程并将当前帧导出到新 PNG；请检查返回的 pngExported，导出失败时工程可能已保存。", Schema("{\"type\":\"object\",\"properties\":{\"process_id\":{\"type\":\"integer\"},\"project_path\":{\"type\":\"string\",\"description\":\"未命名工程的新 .pxproj 绝对路径\"},\"png_path\":{\"type\":\"string\",\"description\":\"不存在的 PNG 绝对路径\"},\"scale\":{\"type\":\"integer\",\"minimum\":1,\"maximum\":16}},\"additionalProperties\":false}"), "save_export", PipeTimeoutMs: 30_000),
        new("canvas_export_png", FilesGroup, "将运行中的画布导出到新的 PNG 文件。", CanvasOutputSchema, "export"),
        new("canvas_export_gif", FilesGroup, "将当前画布全部帧导出为循环 GIF；可用 palette 指定固定索引色或 use_project_palette 复用工程调色板，省略时自动量化。", CanvasGifSchema(), "export_gif", PipeTimeoutMs: 30_000),
        new("canvas_export_sprite_sheet", FilesGroup, "将当前画布全部帧按从左到右、从上到下排列为透明 PNG 精灵表；返回布局信息。", SpriteSheetSchema(false), "export_sprite_sheet", PipeTimeoutMs: 30_000),
        new("canvas_export_svg", FilesGroup, "将当前帧的可见图层导出为 SVG 矢量色块（相邻同色像素合并为矩形，透明留空），不随缩放失真。", SvgExportSchema, "export_svg"),
        new("canvas_export_frame_sequence", FilesGroup, "将全部帧按顺序导出为 PNG 序列（frame-001.png…）到一个新的空目录；用于游戏引擎逐帧素材。", FrameSequenceSchema(), "export_frames", PipeTimeoutMs: 30_000),
        new("canvas_export_presets_list", FilesGroup, "列出本机共享的导出预设。", InfoSchema, "presets_list"),
        new("canvas_export_presets_put", FilesGroup, "新增导出预设；替换同名预设须明确传入 overwrite=true。", Schema("""
            {"type":"object","properties":{"process_id":{"type":"integer"},"name":{"type":"string"},"format":{"type":"string","enum":["png","gif","sheet"]},"scale":{"type":"integer","minimum":1,"maximum":16},"fps":{"type":"integer","minimum":1,"maximum":60},"columns":{"type":"integer","minimum":1,"maximum":64},"directory":{"type":"string","description":"输出目录绝对路径，空字符串使用默认目录"},"metadata":{"type":"boolean","description":"精灵表预设是否同时输出 .png.json 帧布局"},"overwrite":{"type":"boolean"}},"required":["name","format"],"additionalProperties":false}
            """), "presets_put"),
        new("canvas_export_presets_delete", FilesGroup, "删除指定预设；需明确确认。", Schema("{\"type\":\"object\",\"properties\":{\"process_id\":{\"type\":\"integer\"},\"name\":{\"type\":\"string\"},\"confirm\":{\"type\":\"boolean\"}},\"required\":[\"name\",\"confirm\"],\"additionalProperties\":false}"), "presets_delete"),
        new("canvas_export_with_preset", FilesGroup, "按已保存的预设导出当前画布到新的文件；GIF 的预设帧率不修改工程帧率。", Schema("{\"type\":\"object\",\"properties\":{\"process_id\":{\"type\":\"integer\"},\"name\":{\"type\":\"string\"}},\"required\":[\"name\"],\"additionalProperties\":false}"), "export_preset", PipeTimeoutMs: 30_000),
        new("actor_batch", AnimationGroup, "Windows 角色加工任务。submit 使用绝对路径 inputs、output_path 和 options。list 查询队列，status/pause/retry/cancel 指定 id。", Schema("""
        {"type":"object","properties":{"command":{"enum":["submit","list","status","pause","cancel","retry"]},"id":{"type":"string"},"inputs":{"type":"array","items":{"type":"string"}},"output_path":{"type":"string"},"options":{"type":"object","properties":{"background":{"enum":["Auto","AI","Gradient","Solid","Original"]},"layout":{"enum":["Free","Bands","Grid"]},"cols":{"type":"integer"},"rows":{"type":"integer"},"threshold":{"type":"integer"},"tolerance":{"type":"integer"},"gap":{"type":"integer"},"group":{"enum":["Row","Column","Smart"]},"template":{"type":"integer"},"mode":{"enum":["Smart","Feet","Center","Custom","Original"]},"preset":{"type":"string"},"width":{"type":"integer"},"height":{"type":"integer"},"anchorX":{"type":"integer"},"anchorY":{"type":"integer"},"preview":{"type":"boolean"}}}},"required":["command"]}
        """)),
        new("project_create", ProjectGroup, "创建新的透明画布工程，不覆盖已有文件；省略路径时保存到默认产出目录。", Schema("{\"type\":\"object\",\"properties\":{\"path\":{\"type\":\"string\"},\"width\":{\"type\":\"integer\",\"minimum\":4,\"maximum\":512},\"height\":{\"type\":\"integer\",\"minimum\":4,\"maximum\":512}},\"required\":[\"width\",\"height\"],\"additionalProperties\":false}")),
        new("project_resize", ProjectGroup, "无损扩边或裁剪磁盘工程的全部帧与图层并另存为新工程，不覆盖原文件。", Schema("{\"type\":\"object\",\"properties\":{\"path\":{\"type\":\"string\",\"description\":\"工程文件的绝对路径（.pxproj）\"},\"output_path\":{\"type\":\"string\",\"description\":\"不存在的新 .pxproj 绝对路径；省略时自动生成\"},\"width\":{\"type\":\"integer\",\"minimum\":1,\"maximum\":1024},\"height\":{\"type\":\"integer\",\"minimum\":1,\"maximum\":1024},\"anchor\":{\"type\":\"string\",\"enum\":[\"top_left\",\"top_center\",\"top_right\",\"middle_left\",\"center\",\"middle_right\",\"bottom_left\",\"bottom_center\",\"bottom_right\"],\"description\":\"内容对齐锚点，默认 center\"},\"offset_x\":{\"type\":\"integer\",\"minimum\":-1024,\"maximum\":1024,\"description\":\"旧画布原点在新画布中的 X 偏移，需与 offset_y 成对提供\"},\"offset_y\":{\"type\":\"integer\",\"minimum\":-1024,\"maximum\":1024,\"description\":\"旧画布原点在新画布中的 Y 偏移，需与 offset_x 成对提供\"}},\"required\":[\"path\",\"width\",\"height\"],\"additionalProperties\":false}")),
        new("project_info", ProjectGroup, "读取磁盘工程的尺寸和图层，不影响打开的窗口。", FileSchema(InfoSchema)),
        new("project_read_pixels", ProjectGroup, "读取工程文件中指定图层的像素。", FileSchema(ReadSchema)),
        new("project_paint_pixels", ProjectGroup, "修改工程像素并另存到不存在的新文件，不覆盖源文件。", FilePaintSchema()),
        new("project_draw_shape", ProjectGroup, "绘制形状并另存为新工程，不覆盖原文件。", FileOutputSchema(ShapeSchema)),
        new("project_fill", ProjectGroup, "填充工程的连续同色区域并另存。", FileOutputSchema(FillSchema)),
        new("project_gradient", ProjectGroup, "对工程的连续同色区域绘制线性渐变并另存。", FileOutputSchema(GradientSchema)),
        new("project_copy_region", ProjectGroup, "复制工程中的矩形区域并另存。", FileOutputSchema(RegionSchema)),
        new("project_move_region", ProjectGroup, "移动工程中的矩形区域并另存。", FileOutputSchema(RegionSchema)),
        new("project_add_layer", ProjectGroup, "添加图层并另存为新工程。", FileOutputSchema(InfoSchema)),
        new("project_delete_layer", ProjectGroup, "删除指定图层并另存，不覆盖原文件。", FileOutputSchema(DeleteLayerSchema)),
        new("project_move_layer", ProjectGroup, "调整图层顺序并另存。", FileOutputSchema(MoveLayerSchema)),
        new("project_set_layer_visibility", ProjectGroup, "设置图层显隐并另存。", FileOutputSchema(LayerVisibilitySchema)),
        new("project_export_png", ProjectGroup, "导出工程可见图层到新的 PNG 文件。", FileExportSchema()),
        new("project_export_gif", ProjectGroup, "将工程全部帧导出为循环 GIF；可用 palette 指定固定索引色或 use_project_palette 复用工程调色板，省略时自动量化。", GifExportSchema()),
        new("project_export_sprite_sheet", ProjectGroup, "将工程全部帧导出为透明 PNG 精灵表；返回布局信息。", SpriteSheetSchema(true)),
    ];

    private static readonly Dictionary<string, ToolDefinition> ToolsByName =
        ToolDefinitions.ToDictionary(tool => tool.Name, StringComparer.Ordinal);

    private static (string Hint, string Example) GroupGuide(string group) => group switch
    {
        CanvasGroup => ("窗口与画布：打开、复用、列出窗口，读取或调整画布尺寸。", "示例：open_canvas 打开画布；canvas_info 读当前尺寸与帧数。"),
        LayersGroup => ("图层、选区与撤销：增删图层、调序、显隐、选区复制粘贴、撤销重做。", "示例：canvas_add_layer 新建图层；canvas_undo 撤销上一步。"),
        SettingsGroup => ("视图与外观：缩放/滚动、网格、参考图、工具选项、调色板。", "示例：canvas_view_set 设缩放；canvas_palette_set 换调色板。"),
        AnimationGroup => ("动画帧：新增/复制/删除/排序/导入帧，播放与洋葱皮。", "示例：canvas_add_frame 加帧；canvas_set_playback 播放。"),
        DrawGroup => ("绘制与读像素：像素、形状、填充、渐变、区域复制移动。", "示例：canvas_batch_paint 批量画；canvas_read_pixels 读像素。"),
        FilesGroup => ("保存与导出：PNG、GIF、SVG、精灵表、序列帧、导出预设。", "示例：canvas_export_gif 导出动图；canvas_save_project 保存工程。"),
        ProjectGroup => ("磁盘 .pxproj 工程：不依赖窗口，读取、修改另存、导出。", "示例：project_info 读工程；project_export_png 直接导出。"),
        _ => ("", "")
    };

    internal static object ListTools()
    {
        var definitions = ToolDefinitions.Where(tool => tool.IsAvailable).ToArray();
        var tools = definitions.GroupBy(tool => tool.Group)
            .Select(group =>
            {
                var guide = GroupGuide(group.Key);
                var names = group.Select(tool => tool.Name).ToArray();
                return new
                {
                    name = group.Key,
                    description = $"{guide.Hint} 动作：{string.Join("、", names)}。{guide.Example}参数格式用 pixelcanvas_tool_info 查询。",
                    inputSchema = new JsonObject
                    {
                        ["type"] = "object",
                        ["properties"] = new JsonObject
                        {
                            ["action"] = new JsonObject { ["type"] = "string", ["enum"] = new JsonArray(names.Select(n => (JsonNode?)JsonValue.Create(n)).ToArray()) },
                            ["arguments"] = new JsonObject { ["type"] = "object", ["description"] = "常用字段：path、output_path、x、y、width、height、color、scale、frame、layer、process_id、confirm；完整格式用 pixelcanvas_tool_info 查询。" }
                        },
                        ["required"] = new JsonArray("action", "arguments"), ["additionalProperties"] = false
                    }
                };
            }).Cast<object>().ToList();
        tools.Add(new
        {
            name = "pixelcanvas_tool_info", description = "查询一个 action 或一组 actions 的完整参数 schema；二者只能提供一个，批量最多 32 个。", inputSchema = new JsonObject
            {
                ["type"] = "object", ["properties"] = new JsonObject
                {
                    ["action"] = new JsonObject { ["type"] = "string", ["enum"] = new JsonArray(definitions.Select(tool => (JsonNode?)JsonValue.Create(tool.Name)).ToArray()) },
                    ["actions"] = new JsonObject { ["type"] = "array", ["minItems"] = 1, ["maxItems"] = 32, ["items"] = new JsonObject { ["type"] = "string", ["enum"] = new JsonArray(definitions.Select(tool => (JsonNode?)JsonValue.Create(tool.Name)).ToArray()) } }
                },
                ["oneOf"] = new JsonArray(new JsonObject { ["required"] = new JsonArray("action") }, new JsonObject { ["required"] = new JsonArray("actions") }), ["additionalProperties"] = false
            }
        });
        return new { tools };
    }

    private static JsonObject FilePaintSchema()
    {
        return FileOutputSchema(PaintSchema);
    }

    private static JsonObject FileOutputSchema(JsonObject source)
    {
        var schema = FileSchema(source);
        schema["properties"]!["output_path"] = new JsonObject { ["type"] = "string", ["description"] = "不存在的输出 .pxproj 绝对路径；省略时使用默认产出目录" };
        return schema;
    }

    private static JsonObject FileExportSchema()
    {
        var schema = FileOutputSchema(InfoSchema);
        schema["properties"]!["output_path"]!["description"] = "不存在的输出 .png 绝对路径；省略时使用默认产出目录";
        schema["properties"]!["scale"] = new JsonObject { ["type"] = "integer", ["minimum"] = 1, ["maximum"] = 16 };
        return schema;
    }

    private static JsonObject GifExportSchema()
    {
        var schema = FileExportSchema();
        schema["properties"]!["output_path"]!["description"] = "不存在的 .gif 绝对路径；省略时使用动画文件夹";
        AddGifPaletteSchema(schema);
        return schema;
    }

    private static JsonObject CanvasGifSchema()
    {
        var schema = (JsonObject)CanvasOutputSchema.DeepClone();
        schema["properties"]!["path"]!["description"] = "不存在的 .gif 绝对路径；省略时使用动画文件夹";
        AddGifPaletteSchema(schema);
        return schema;
    }

    private static void AddGifPaletteSchema(JsonObject schema)
    {
        schema["properties"]!["alpha_threshold"] = new JsonObject { ["type"] = "integer", ["minimum"] = 1, ["maximum"] = 255, ["description"] = "透明阈值，默认 128，与 background 互斥" };
        schema["properties"]!["background"] = new JsonObject { ["type"] = "string", ["description"] = "不透明背景 #RRGGBB，与 alpha_threshold 互斥" };
        schema["properties"]!["palette"] = new JsonObject
        {
            ["type"] = "array",
            ["minItems"] = 1,
            ["maxItems"] = 255,
            ["items"] = new JsonObject { ["type"] = "string", ["description"] = "#RRGGBB" },
            ["description"] = "固定索引色，按顺序写入 GIF 全局色表；透明固定为索引 0，画面外的颜色映射到最近色"
        };
        schema["properties"]!["use_project_palette"] = new JsonObject
        {
            ["type"] = "boolean",
            ["description"] = "使用工程调色板作为 GIF 固定索引色；与 palette 不能同时使用"
        };
    }

    private static ToolDefinition ResolveAction(string? group, string requested)
    {
        if (string.IsNullOrWhiteSpace(requested)) throw new ArgumentException("action 不能为空。");
        var exact = ToolDefinitions.FirstOrDefault(tool => string.Equals(tool.Name, requested, StringComparison.OrdinalIgnoreCase));
        if (exact is not null) return EnsureGroup(group, exact);

        // 容忍省略 canvas_ / project_ 前缀的写法；唯一匹配时直接放行，多义时要求带前缀。
        string trimmed = requested.Trim();
        var aliases = ToolDefinitions.Where(tool => tool.Name.EndsWith("_" + trimmed, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (aliases.Length == 1) return EnsureGroup(group, aliases[0]);
        if (aliases.Length > 1)
            throw new ArgumentException($"动作 {requested} 有多个候选：{string.Join("、", aliases.Select(tool => tool.Name))}；请带完整前缀，或先调用 pixelcanvas_tool_info。");

        var closest = ToolDefinitions.Select(tool => (tool.Name, Distance: EditDistance(tool.Name, trimmed)))
            .Where(x => x.Distance <= Math.Max(2, trimmed.Length / 3))
            .OrderBy(x => x.Distance).ThenBy(x => x.Name, StringComparer.Ordinal)
            .Take(3).Select(x => x.Name).ToArray();
        string hint = closest.Length > 0 ? $"是否想用：{string.Join("、", closest)}？" : "可用 pixelcanvas_tool_info 查看全部动作。";
        throw new ArgumentException($"未知动作 {requested}。{hint}");
    }

    private static ToolDefinition EnsureGroup(string? group, ToolDefinition action)
    {
        if (group is null || group == action.Group) return action;
        throw new ArgumentException($"动作 {action.Name} 属于 {action.Group}，请改用 {action.Group} 调用。");
    }

    private static object DescribeAction(string name)
    {
        var action = ResolveAction(null, name);
        if (!action.IsAvailable)
            throw new ArgumentException($"动作 {action.Name} 需要实时画布窗口，仅支持 Windows；当前平台可用 project_* 动作。");
        return action.Describe();
    }

    private static int EditDistance(string left, string right)
    {
        int[] previous = new int[right.Length + 1];
        int[] current = new int[right.Length + 1];
        for (int j = 0; j <= right.Length; j++) previous[j] = j;
        for (int i = 1; i <= left.Length; i++)
        {
            current[0] = i;
            for (int j = 1; j <= right.Length; j++)
            {
                int cost = char.ToLowerInvariant(left[i - 1]) == char.ToLowerInvariant(right[j - 1]) ? 0 : 1;
                current[j] = Math.Min(Math.Min(current[j - 1] + 1, previous[j] + 1), previous[j - 1] + cost);
            }
            (previous, current) = (current, previous);
        }
        return previous[right.Length];
    }

    internal static async Task<object> CallToolAsync(JsonObject request)
    {
        try
        {
            string name = McpCanvas.Text(request, "name");
            var args = request["arguments"] as JsonObject ?? new JsonObject();
            if (name == "pixelcanvas_tool_info")
            {
                if (args.ContainsKey("actions"))
                {
                    if (args.ContainsKey("action") || args["actions"] is not JsonArray actions || actions.Count is < 1 or > 32)
                        throw new ArgumentException("请提供 action 或 1–32 个 actions，不能同时提供。");
                    var result = new List<object>(actions.Count);
                    foreach (var item in actions)
                    {
                        if (item is not JsonValue value || !value.TryGetValue<string>(out string? action) || string.IsNullOrEmpty(action))
                            throw new ArgumentException("actions 必须包含有效的操作名称。");
                        result.Add(DescribeAction(action));
                    }
                    return new { content = new[] { new { type = "text", text = JsonSerializer.Serialize(result, JsonOptions) } }, isError = false };
                }
                var info = DescribeAction(McpCanvas.Text(args, "action"));
                return new { content = new[] { new { type = "text", text = JsonSerializer.Serialize(info, JsonOptions) } }, isError = false };
            }
            ToolDefinition definition;
            if (name.StartsWith("pixelcanvas_", StringComparison.Ordinal))
            {
                definition = ResolveAction(name, McpCanvas.Text(args, "action"));
                args = args["arguments"] as JsonObject ?? throw new ArgumentException("arguments 必须是对象。");
            }
            else if (ToolsByName.TryGetValue(name, out var direct)) definition = direct;
            else throw new ArgumentException("未知工具。");

            name = definition.Name;
            object data;
            if (name == "actor_batch" && OperatingSystem.IsWindows())
            {
                string cmd = McpCanvas.Text(args, "command");
                if (cmd == "list") data = ActorQueue.All();
                else if (cmd == "submit")
                {
                    string root = McpCanvas.Text(args, "output_path");
                    var options = args["options"]?.Deserialize<ActorOptions>(JsonSerializerOptions.Web) ?? new();
                    if (args["inputs"] is not JsonArray files || files.Count is < 1 or > 1000) throw new ArgumentException("需要 1–1000 个输入");
                    var result = new List<object>();
                    foreach (var node in files)
                    {
                        try
                        {
                            string file = node!.GetValue<string>();
                            string stem = Path.GetFileNameWithoutExtension(file);
                            if (stem.Trim('.', ' ').Length == 0) throw new ArgumentException("文件名无效");
                            result.Add(ActorQueue.Submit(file, Path.Combine(root, stem), options));
                        }
                        catch (Exception e) { result.Add(new { input = node, error = e.Message }); }
                    }
                    ActorQueue.Start(false); data = result;
                }
                else
                {
                    data = ActorQueue.Control(Guid.Parse(McpCanvas.Text(args, "id")), cmd);
                    if (cmd == "retry") ActorQueue.Start(false);
                }
            }
            else if (name == "open_canvas") data = await OpenCanvasAsync(args).ConfigureAwait(false);
            else if (name == "create_artwork") data = await CreateArtworkAsync(args).ConfigureAwait(false);
            else if (name == "list_canvases") data = await ListCanvasesAsync().ConfigureAwait(false);
            else if (definition.PipeAction is string action)
            {
                int id = McpCanvas.Number(args, "process_id");
                if (id < 0)
                {
                    var instances = await ListCanvasesAsync().ConfigureAwait(false);
                    if (instances.Count != 1) throw new ArgumentException("请先调用 list_canvases，并指定 process_id。");
                    id = instances[0];
                }
                var reply = await CallCanvasAsync(id, action, args, definition.PipeTimeoutMs).ConfigureAwait(false);
                if (reply["ok"]?.GetValue<bool>() != true) throw new InvalidOperationException(reply["error"]?.GetValue<string>() ?? "画布操作失败。");
                data = reply["data"]?.DeepClone() ?? new JsonObject();
                if (definition.ReturnsImage && data is JsonObject reference)
                {
                    string imageData = McpCanvas.Text(reference, "imageBase64");
                    reference.Remove("imageBase64");
                    return new { content = new object[] { new { type = "text", text = reference.ToJsonString(JsonOptions) }, new { type = "image", mimeType = "image/png", data = imageData } }, isError = false };
                }
            }
            else if (definition.Group == ProjectGroup) data = FileOperation(name, args);
            else throw new ArgumentException("未知工具。");
            return new { content = new[] { new { type = "text", text = JsonSerializer.Serialize(data, JsonOptions) } }, isError = false };
        }
        catch (Exception ex)
        {
            return new { content = new[] { new { type = "text", text = ex.Message } }, isError = true };
        }
    }

    private static object FileOperation(string name, JsonObject args)
    {
        if (name == "project_create")
        {
            string target = McpCanvas.NewPath(args, "path", ".pxproj");
            int width = McpCanvas.Number(args, "width"), height = McpCanvas.Number(args, "height");
            if (width is < 4 or > 512 || height is < 4 or > 512) throw new ArgumentException("宽高必须为 4–512。");
            var layers = new List<Layer> { new("图层 1", new PixelGrid(width, height)) };
            ProjectFile.Save(target, layers, 0, Palettes.Db32, overwrite: false);
            return new { path = target, width, height };
        }
        string path = McpCanvas.Text(args, "path");
        if (!Path.IsPathFullyQualified(path) || !string.Equals(Path.GetExtension(path), ".pxproj", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("path 必须是 .pxproj 文件的绝对路径。");
        var project = ProjectFile.TryLoad(path, out string error) ?? throw new ArgumentException("无法读取工程：" + error);
        return name switch
        {
            "project_info" => new { width = project.Grid.Width, height = project.Grid.Height, activeLayer = project.ActiveLayer, frameCount = project.Frames.Count, activeFrame = project.ActiveFrame, fps = project.FramesPerSecond, layers = project.Layers.Select((l, i) => new { index = i, name = l.Name, visible = l.Visible }).ToArray() },
            "project_resize" => ResizeFile(path, args, project),
            "project_read_pixels" => McpCanvas.Read(args, project.Layers, project.ActiveLayer),
            "project_paint_pixels" => PaintFile(path, args, project),
            "project_draw_shape" => ShapeFile(path, args, project),
            "project_fill" => FillFile(path, args, project, false),
            "project_gradient" => FillFile(path, args, project, true),
            "project_copy_region" => TransferFile(path, args, project, false),
            "project_move_region" => TransferFile(path, args, project, true),
            "project_add_layer" => AddFileLayer(path, args, project),
            "project_delete_layer" => ManageFileLayer(path, args, project, "delete"),
            "project_move_layer" => ManageFileLayer(path, args, project, "move"),
            "project_set_layer_visibility" => ManageFileLayer(path, args, project, "visibility"),
            "project_export_png" => ExportFile(args, project),
            "project_export_gif" => ExportGifFile(args, project),
            "project_export_sprite_sheet" => ExportSpriteSheetFile(args, project),
            _ => throw new ArgumentException("未知工具。"),
        };
    }

    private static object PaintFile(string path, JsonObject args, ProjectFile.LoadResult project)
    {
        string output = McpCanvas.NewPath(args, "output_path", ".pxproj", path, project.Frames.Count > 1);
        bool changed = McpCanvas.Paint(args, project.Layers, project.ActiveLayer);
        SaveFile(output, project, project.ActiveLayer);
        return new { changed, path = output };
    }

    private static object ResizeFile(string path, JsonObject args, ProjectFile.LoadResult project)
    {
        var (width, height) = McpCanvas.ResizeDimensions(args);
        var (offsetX, offsetY, anchorName) = McpCanvas.ResizePlacement(args, project.Grid, width, height);
        string output = McpCanvas.NewPath(args, "output_path", ".pxproj", path, project.Frames.Count > 1);
        var resized = CanvasResize.ResizeFrames(project.Frames, width, height, offsetX, offsetY);
        var activeLayers = resized[project.ActiveFrame].Layers;
        int activeLayer = resized[project.ActiveFrame].ActiveLayer;
        ProjectFile.Save(output, activeLayers, activeLayer, project.Palette, overwrite: false,
            frames: resized, activeFrame: project.ActiveFrame, framesPerSecond: project.FramesPerSecond);
        bool changed = width != project.Grid.Width || height != project.Grid.Height || offsetX != 0 || offsetY != 0;
        return new
        {
            path = output,
            changed,
            offsetX,
            offsetY,
            anchor = anchorName,
            canvas = McpCanvas.Info(activeLayers, activeLayer, resized.Count, project.ActiveFrame, project.FramesPerSecond, false)
        };
    }

    private static object ShapeFile(string path, JsonObject args, ProjectFile.LoadResult project)
    {
        string output = McpCanvas.NewPath(args, "output_path", ".pxproj", path, project.Frames.Count > 1);
        bool changed = McpCanvas.Shape(args, project.Layers, project.ActiveLayer);
        SaveFile(output, project, project.ActiveLayer);
        return new { changed, path = output };
    }

    private static object AddFileLayer(string path, JsonObject args, ProjectFile.LoadResult project)
    {
        string output = McpCanvas.NewPath(args, "output_path", ".pxproj", path, project.Frames.Count > 1);
        if (project.Layers.Count >= 32) throw new ArgumentException("最多支持 32 个图层。");
        int number = 1;
        while (project.Layers.Any(l => l.Name == $"图层 {number}")) number++;
        int active = EditorService.Insert(project.Layers, project.ActiveLayer,
            new Layer($"图层 {number}", new PixelGrid(project.Grid.Width, project.Grid.Height)));
        SaveFile(output, project, active);
        return new { path = output, activeLayer = active };
    }

    private static object FillFile(string path, JsonObject args, ProjectFile.LoadResult project, bool gradient)
    {
        string output = McpCanvas.NewPath(args, "output_path", ".pxproj", path, project.Frames.Count > 1);
        bool changed = McpCanvas.Fill(args, project.Layers, project.ActiveLayer, gradient);
        SaveFile(output, project, project.ActiveLayer);
        return new { changed, path = output };
    }

    private static object ManageFileLayer(string path, JsonObject args, ProjectFile.LoadResult project, string action)
    {
        string output = McpCanvas.NewPath(args, "output_path", ".pxproj", path, project.Frames.Count > 1);
        var (active, changed) = McpCanvas.ManageLayer(args, project.Layers, project.ActiveLayer, action);
        SaveFile(output, project, active);
        return new { path = output, changed, canvas = McpCanvas.Info(project.Layers, active) };
    }

    private static object TransferFile(string path, JsonObject args, ProjectFile.LoadResult project, bool move)
    {
        string output = McpCanvas.NewPath(args, "output_path", ".pxproj", path, project.Frames.Count > 1);
        bool changed = McpCanvas.TransferRegion(args, project.Layers, project.ActiveLayer, move);
        SaveFile(output, project, project.ActiveLayer);
        return new { changed, path = output };
    }

    private static object ExportFile(JsonObject args, ProjectFile.LoadResult project)
    {
        string output = McpCanvas.NewPath(args, "output_path", ".png");
        McpCanvas.ExportPng(output, project.Layers, McpCanvas.Number(args, "scale", 1));
        return new { path = output };
    }

    private static object ExportGifFile(JsonObject args, ProjectFile.LoadResult project)
    {
        string output = McpCanvas.NewPath(args, "output_path", ".gif", animation: true);
        var palette = GifPaletteFromArgs(args, project.Palette);
        GifExport.Save(output, project.Frames, project.FramesPerSecond, McpCanvas.Number(args, "scale", 1), palette: palette, threshold: McpCanvas.Number(args, "alpha_threshold", 128), background: McpCanvas.GifBackground(args));
        return new { path = output, frameCount = project.Frames.Count, fps = project.FramesPerSecond, loop = true, palette = palette is null ? "auto" : "custom", paletteColors = palette?.Length ?? 0 };
    }

    private static int[]? GifPaletteFromArgs(JsonObject args, IReadOnlyList<string> projectPalette)
    {
        bool useProject = args["use_project_palette"]?.GetValue<bool>() == true;
        if (useProject && args["palette"] is not null) throw new ArgumentException("palette 与 use_project_palette 不能同时使用。");
        if (args["palette"] is JsonNode node) return PaletteFile.Validate(node).Select(PaletteFile.ToArgb).ToArray();
        if (!useProject) return null;
        if (projectPalette.Count is < 1 or > 255) throw new ArgumentException($"工程调色板有 {projectPalette.Count} 色；GIF 索引色最多 255 色，请先精简调色板。");
        return projectPalette.Select(PaletteFile.ToArgb).ToArray();
    }

    private static object ExportSpriteSheetFile(JsonObject args, ProjectFile.LoadResult project)
    {
        string output = McpCanvas.NewPath(args, "output_path", ".png", animation: true);
        int columns = McpCanvas.Number(args, "columns", (int)Math.Ceiling(Math.Sqrt(project.Frames.Count)));
        bool metadata = args["metadata"]?.GetValue<bool>() == true;
        var layout = SpriteSheetExport.Save(output, project.Frames, columns, McpCanvas.Number(args, "scale", 1), writeMetadata: metadata, fps: project.FramesPerSecond);
        return new { path = output, layout = layout.ToData(), order = "row-major", metadataPath = layout.MetadataPath };
    }

    private static void SaveFile(string output, ProjectFile.LoadResult project, int activeLayer)
    {
        project.Frames[project.ActiveFrame].ActiveLayer = activeLayer;
        ProjectFile.Save(output, project.Layers, activeLayer, project.Palette, overwrite: false,
            frames: project.Frames, activeFrame: project.ActiveFrame, framesPerSecond: project.FramesPerSecond);
    }

    private static async Task<object> CreateArtworkAsync(JsonObject args)
    {
        int width = McpCanvas.Number(args, "width", 32), height = McpCanvas.Number(args, "height", 32);
        if (width is < 4 or > 512 || height is < 4 or > 512) throw new ArgumentException("画布宽高必须为 4–512 的整数。");
        string path = McpCanvas.NewPath(args, "project_path", ".pxproj");
        args["project_path"] = path;
        if (!Directory.Exists(Path.GetDirectoryName(path))) throw new ArgumentException("工程保存目录不存在。");
        if (args["layers"] is not JsonArray layers || layers.Count is < 1 or > 32) throw new ArgumentException("layers 必须包含 1–32 个图层名称。");
        foreach (var item in layers)
            if (item is not JsonValue v || !v.TryGetValue<string>(out string? name) || string.IsNullOrWhiteSpace(name) || name.Length > 100)
                throw new ArgumentException("图层名称必须为 1–100 个字符的非空字符串。");
        if (args["operations"] is not JsonArray operations || operations.Count is < 1 or > 64) throw new ArgumentException("operations 必须包含 1–64 个操作。");
        foreach (var item in operations)
        {
            if (item is not JsonObject operation || operation["layer"] is null) throw new ArgumentException("每个操作必须明确指定 layer 图层索引。");
            int index = McpCanvas.Number(operation, "layer");
            if (index < 0 || index >= layers.Count) throw new ArgumentException("操作的图层索引超出范围。");
        }
        bool reuse = args["reuse_existing"]?.GetValue<bool>() ?? false;
        var openArgs = new JsonObject { ["width"] = width, ["height"] = height, ["force_new"] = !reuse, ["reuse_existing"] = reuse };
        if (args["process_id"] is not null) openArgs["process_id"] = args["process_id"]!.DeepClone();
        var opened = JsonSerializer.SerializeToNode(await OpenCanvasAsync(openArgs).ConfigureAwait(false), JsonOptions)!.AsObject();
        if (opened["processId"] is null)
            return new { success = false, completedStage = "not_started", outcome = "ambiguous", candidates = opened["candidates"]?.DeepClone(), error = "有多个可复用画布，请指定 process_id。" };
        int id = opened["processId"]!.GetValue<int>();
        bool reused = opened["reused"]?.GetValue<bool>() ?? false;
        if (opened["ready"]?.GetValue<bool>() != true)
            return new { success = false, processId = id, completedStage = "opened", error = "画布尚未就绪，请检查窗口，勿重复打开。", outcome = "not_started" };
        try
        {
            var reply = await CallCanvasAsync(id, "create_artwork", args, 30000).ConfigureAwait(false);
            if (reply["ok"]?.GetValue<bool>() != true)
                return new { success = false, processId = id, completedStage = "opened", error = reply["error"]?.GetValue<string>() ?? "画布操作失败。", outcome = "not_started" };
            var result = reply["data"]!.DeepClone().AsObject();
            result["processId"] = id;
            result["reused"] = reused;
            return result;
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or OperationCanceledException or UnauthorizedAccessException)
        {
            return new { success = false, processId = id, completedStage = "opened", error = "通信中断，绘画或保存可能仍在进行，请先检查画布和工程文件，不要直接重试：" + ex.Message, outcome = "unknown" };
        }
    }

    /// <summary>判断 reuse_info 响应是否对应尺寸匹配、未修改的空白可复用画布。</summary>
    internal static bool MatchesReusable(JsonObject? reply, int width, int height)
    {
        var data = reply?["data"];
        return reply?["ok"]?.GetValue<bool>() == true
            && data?["reusable"]?.GetValue<bool>() == true
            && data?["width"]?.GetValue<int>() == width
            && data?["height"]?.GetValue<int>() == height;
    }

    private static async Task<object> OpenCanvasAsync(JsonObject args)
    {
        if (!OperatingSystem.IsWindows())
            throw new InvalidOperationException("实时画布宿主仅支持 Windows；当前平台可使用 project_* 文件工具与无头导出。");
        int width = McpCanvas.Number(args, "width", 32), height = McpCanvas.Number(args, "height", 32);
        if (width is < 4 or > 512 || height is < 4 or > 512) throw new ArgumentException("画布宽高必须为 4–512 的整数。");
        bool forceNew = args["force_new"]?.GetValue<bool>() ?? false;
        bool reuse = args["reuse_existing"]?.GetValue<bool>() ?? false;
        int requestedId = McpCanvas.Number(args, "process_id");
        if (args["process_id"] is not null && requestedId <= 0) throw new ArgumentException("process_id 必须为正整数。");
        if ((forceNew && reuse) || (!reuse && args["process_id"] is not null)) throw new ArgumentException("process_id 须配合 reuse_existing=true，且不能同时设置 force_new。");
        if (reuse)
        {
            var ids = requestedId > 0 ? new List<int> { requestedId } : await ListCanvasesAsync().ConfigureAwait(false);
            var matches = new List<int>();
            foreach (int candidate in ids)
            {
                try
                {
                    var reply = await CallCanvasAsync(candidate, "reuse_info", new JsonObject(), 1000).ConfigureAwait(false);
                    if (MatchesReusable(reply, width, height)) matches.Add(candidate);
                }
                catch (Exception ex) when (ex is IOException or TimeoutException or OperationCanceledException or UnauthorizedAccessException) { }
            }
            if (matches.Count > 1) return new { ready = false, reused = false, candidates = matches, message = "多个空白画布符合条件，请指定 process_id。" };
            if (matches.Count == 1) return new { processId = matches[0], ready = true, reused = true };
            if (requestedId > 0) throw new InvalidOperationException("指定画布不可复用：可能尺寸不符、不是未修改的空白画布或无法连接。");
            forceNew = true;
        }
        if (!forceNew && _lastOpenedId > 0 && _lastOpenedWidth == width && _lastOpenedHeight == height && Environment.TickCount64 - _lastOpenedAt < 5000)
        {
            JsonObject? check = null;
            bool unreachable = false;
            try
            {
                check = await CallCanvasAsync(_lastOpenedId, "reuse_info", new JsonObject(), 500).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or TimeoutException or OperationCanceledException or UnauthorizedAccessException)
            {
                unreachable = true;
            }

            if (unreachable)
            {
                return new { processId = _lastOpenedId, ready = false, reused = true, message = "刚启动的画布尚未响应，请检查窗口，不要重复启动。" };
            }

            bool reusable = MatchesReusable(check, width, height);

            if (reusable)
            {
                try
                {
                    var previous = await CallCanvasAsync(_lastOpenedId, "info", new JsonObject(), 500).ConfigureAwait(false);
                    if (previous["ok"]?.GetValue<bool>() == true)
                    {
                        var data = previous["data"];
                        bool ready = data?["ready"]?.GetValue<bool>() != false;
                        return new { processId = _lastOpenedId, ready, reused = true, canvas = data?.DeepClone() };
                    }
                }
                catch (Exception ex) when (ex is IOException or TimeoutException or OperationCanceledException or UnauthorizedAccessException) { }
            }

            // 缓存窗已被修改、尺寸不符或暂不可用：不复用，新开窗口。
            forceNew = true;
        }
        string appFile = OperatingSystem.IsWindows() ? "PixelCanvas.exe" : "PixelCanvas";
        string appPath = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "app", appFile));
        if (!File.Exists(appPath)) throw new FileNotFoundException("找不到插件附带的 PixelCanvas 程序；当前平台可改用 project_* 文件工具。", appPath);
        string bundledRuntime = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "runtime"));
        string runtimeHost = OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet";
        bool hasBundledRuntime = File.Exists(Path.Combine(bundledRuntime, runtimeHost));
        var startInfo = new ProcessStartInfo(appPath) { UseShellExecute = !hasBundledRuntime, WorkingDirectory = Path.GetDirectoryName(appPath)! };
        if (hasBundledRuntime)
        {
            string arch = System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture switch
            {
                System.Runtime.InteropServices.Architecture.X64 => "X64",
                System.Runtime.InteropServices.Architecture.Arm64 => "ARM64",
                System.Runtime.InteropServices.Architecture.X86 => "X86",
                System.Runtime.InteropServices.Architecture.Arm => "ARM",
                _ => ""
            };
            startInfo.Environment["DOTNET_ROOT"] = bundledRuntime;
            if (arch.Length > 0) startInfo.Environment["DOTNET_ROOT_" + arch] = bundledRuntime;
            startInfo.Environment["DOTNET_MULTILEVEL_LOOKUP"] = "0";
        }
        startInfo.ArgumentList.Add(width.ToString(System.Globalization.CultureInfo.InvariantCulture));
        startInfo.ArgumentList.Add(height.ToString(System.Globalization.CultureInfo.InvariantCulture));
        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("无法启动 PixelCanvas。");
        int id = process.Id;
        _lastOpenedId = id; _lastOpenedWidth = width; _lastOpenedHeight = height; _lastOpenedAt = Environment.TickCount64;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        while (!timeout.IsCancellationRequested)
        {
            if (process.HasExited) throw new InvalidOperationException("PixelCanvas 启动后已退出。");
            try
            {
                var reply = await CallCanvasAsync(id, "info", new JsonObject(), 500).ConfigureAwait(false);
                if (reply["ok"]?.GetValue<bool>() == true)
                {
                    var data = reply["data"];
                    bool ready = data?["ready"]?.GetValue<bool>() != false;
                    return new { processId = id, ready, canvas = data?.DeepClone() };
                }
            }
            catch (Exception ex) when (ex is IOException or TimeoutException or OperationCanceledException or UnauthorizedAccessException) { }
            await Task.Delay(200).ConfigureAwait(false);
        }
        return new { processId = id, ready = false, message = "窗口已启动，但尚未响应；请检查窗口是否在等待操作。" };
    }

    private static async Task<List<int>> ListCanvasesAsync()
    {
        var candidates = new List<int>();
        foreach (string pipePath in Directory.EnumerateFiles(@"\\.\pipe\", "PixelCanvas.Mcp.*"))
        {
            string suffix = Path.GetFileName(pipePath)["PixelCanvas.Mcp.".Length..];
            if (!int.TryParse(suffix, out int id) || id <= 0) continue;
            candidates.Add(id);
        }
        var results = await Task.WhenAll(candidates.Distinct().Select(async id =>
        {
            try
            {
                var reply = await CallCanvasAsync(id, "info", new JsonObject(), 1000).ConfigureAwait(false);
                return reply["ok"]?.GetValue<bool>() == true ? id : 0;
            }
            catch (Exception ex) when (ex is IOException or TimeoutException or OperationCanceledException or UnauthorizedAccessException) { return 0; }
        })).ConfigureAwait(false);
        return results.Where(id => id > 0).ToList();
    }

    private static async Task<JsonObject> CallCanvasAsync(int id, string action, JsonObject args, int timeoutMs = 5000)
    {
        if (id <= 0) throw new ArgumentException("process_id 必须为正整数。");
        using var timeout = new CancellationTokenSource(timeoutMs);
        await using var pipe = new NamedPipeClientStream(".", $"PixelCanvas.Mcp.{id}", PipeDirection.InOut, PipeOptions.Asynchronous);
        await pipe.ConnectAsync(timeout.Token).ConfigureAwait(false);
        using var reader = new StreamReader(pipe, new UTF8Encoding(false), false, 4096, true);
        using var writer = new StreamWriter(pipe, new UTF8Encoding(false), 4096, true) { AutoFlush = true };
        await writer.WriteLineAsync(JsonSerializer.Serialize(new { action, arguments = args })).ConfigureAwait(false);
        string? line = await reader.ReadLineAsync(timeout.Token).ConfigureAwait(false);
        return JsonNode.Parse(line ?? throw new IOException("画布未返回响应。")) as JsonObject ?? throw new IOException("画布响应格式不正确。");
    }
}

