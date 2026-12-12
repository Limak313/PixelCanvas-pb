using System.Text.Json;
using System.Text.Json.Nodes;
using PixelCanvas;
using Xunit;

namespace PixelCanvas.Tests;

/// <summary>
/// 图层结构撤销/重做：增删图层、调整顺序、切换显隐都进结构快照栈，与像素历史按动作序号统一排序。
/// 只依赖窗体句柄，标 Category=UiHost 随 CI 门禁运行。
/// </summary>
[Trait("Category", "UiHost")]
public class LayerUndoTests
{
    private static JsonNode J(object value) => JsonSerializer.SerializeToNode(value)!;
    private static JsonNode Data(object reply) => J(reply)["data"]!;

    private static object Call(MainForm form, string action, object arguments) =>
        UiTestSupport.Handle(form, new { action, arguments });

    private static JsonObject Info(MainForm form) => Data(Call(form, "info", new { })).AsObject();

    private static int LayerCount(MainForm form) => Info(form)["layers"]!.AsArray().Count;

    private static int ActiveLayer(MainForm form) => Info(form)["activeLayer"]!.GetValue<int>();

    private static string[] LayerNames(MainForm form) =>
        Info(form)["layers"]!.AsArray().Select(node => node!["name"]!.GetValue<string>()).ToArray();

    private static bool LayerVisible(MainForm form, int index) =>
        Info(form)["layers"]![index]!["visible"]!.GetValue<bool>();

    private static string Color(MainForm form, int x, int y) =>
        Data(Call(form, "read_composite", new { x, y }))["color"]!.GetValue<string>();

    private static void Paint(MainForm form, int x, int y, string color) =>
        Call(form, "paint", new { pixels = new[] { new { x, y, color } } });

    private static void Undo(MainForm form) => Call(form, "undo", new { });

    private static void Redo(MainForm form) => Call(form, "redo", new { });

    [Fact]
    public void SameLayerOperationsProduceSameDocument() => UiTestSupport.RunInSta(() =>
    {
        using var local = new MainForm(4, 4);
        using var live = new MainForm(4, 4);
        UiTestSupport.Invoke(local, "InsertBlankLayer");
        UiTestSupport.Invoke(local, "ToggleLayerVisibility");
        UiTestSupport.Invoke(local, "MoveLayer", -1);
        Call(live, "add_layer", new { });
        Call(live, "layer_visibility", new { layer = 1, visible = false });
        Call(live, "move_layer", new { layer = 1, target_index = 0 });
        Assert.Equal(local.Session.Document.Digest(), live.Session.Document.Digest());
        using var dir = new TempDir();
        live.Session.Document.Write(dir.File("test.pxproj"), false);
        var offline = CanvasDocument.FromProject(ProjectFile.TryLoad(dir.File("test.pxproj"), out _)!);
        McpCanvas.ManageLayer(new System.Text.Json.Nodes.JsonObject { ["layer"] = 0, ["visible"] = true },
            offline.Current.Layers, 0, "visibility");
        UiTestSupport.Invoke(local, "ToggleLayerVisibility");
        Assert.Equal(local.Session.Document.Digest(), offline.Digest());
    });

    [Fact]
    public void BatchAcrossLayersIsOneAction() => UiTestSupport.RunInSta(() =>
    {
        using var form = new MainForm(4, 4);
        Call(form, "add_layer", new { });
        Call(form, "batch_paint", new
        {
            operations = new[] { 0, 1 }.Select(layer =>
            new { type = "paint", layer, pixels = new[] { new { x = 0, y = 0, color = "#112233" } } })
        });
        Call(form, "undo", new { });
        Assert.All(form.Session.Document.Current.Layers, layer => Assert.Equal(0, layer.Grid.Get(0, 0)));
        Call(form, "redo", new { });
        Assert.All(form.Session.Document.Current.Layers, layer => Assert.Equal(Argb.FromRgb(0x112233), layer.Grid.Get(0, 0)));
    });

    [Fact]
    public void DeleteLayer_UndoRestoresLayerAndPixels_RedoRemovesAgain()
    {
        UiTestSupport.RunInSta(() =>
        {
            using var form = new MainForm(4, 4);
            form.CreateControl();

            Paint(form, 0, 0, "#FF0000");
            Call(form, "add_layer", new { });
            Paint(form, 1, 1, "#00FF00");
            Assert.Equal(2, LayerCount(form));
            Assert.Equal(1, ActiveLayer(form));

            Call(form, "delete_layer", new { layer = 1, confirm = true });
            Assert.Equal(1, LayerCount(form));
            Assert.Equal("transparent", Color(form, 1, 1));

            Undo(form);
            Assert.Equal(2, LayerCount(form));
            Assert.Equal(1, ActiveLayer(form));
            Assert.Equal("#00FF00", Color(form, 1, 1));
            Assert.Equal("#FF0000", Color(form, 0, 0));

            Redo(form);
            Assert.Equal(1, LayerCount(form));
            Assert.Equal("transparent", Color(form, 1, 1));
        });
    }

    [Fact]
    public void AddLayer_UndoRemovesLayer_RedoBringsItBack()
    {
        UiTestSupport.RunInSta(() =>
        {
            using var form = new MainForm(4, 4);
            form.CreateControl();

            Paint(form, 0, 0, "#FF0000");
            Call(form, "add_layer", new { });
            Assert.Equal(2, LayerCount(form));
            Assert.Equal(1, ActiveLayer(form));

            Undo(form);
            Assert.Equal(1, LayerCount(form));
            Assert.Equal(0, ActiveLayer(form));
            Assert.Equal("#FF0000", Color(form, 0, 0));

            Redo(form);
            Assert.Equal(2, LayerCount(form));
            Assert.Equal(1, ActiveLayer(form));
        });
    }

    [Fact]
    public void MoveLayer_UndoRestoresOrder()
    {
        UiTestSupport.RunInSta(() =>
        {
            using var form = new MainForm(4, 4);
            form.CreateControl();

            Paint(form, 0, 0, "#FF0000");
            Call(form, "add_layer", new { });
            Paint(form, 1, 1, "#00FF00");
            string[] before = LayerNames(form);
            Assert.Equal(new[] { UiText.DefaultLayerName(1), UiText.DefaultLayerName(2) }, before);

            Call(form, "move_layer", new { layer = 1, target_index = 0 });
            Assert.Equal(new[] { UiText.DefaultLayerName(2), UiText.DefaultLayerName(1) }, LayerNames(form));

            Undo(form);
            Assert.Equal(before, LayerNames(form));
        });
    }

    [Fact]
    public void LayerVisibility_ToggleIsUndoable()
    {
        UiTestSupport.RunInSta(() =>
        {
            using var form = new MainForm(4, 4);
            form.CreateControl();

            Paint(form, 0, 0, "#FF0000");
            Call(form, "layer_visibility", new { layer = 0, visible = false });
            Assert.False(LayerVisible(form, 0));
            Assert.Equal("transparent", Color(form, 0, 0));

            Undo(form);
            Assert.True(LayerVisible(form, 0));
            Assert.Equal("#FF0000", Color(form, 0, 0));

            Redo(form);
            Assert.False(LayerVisible(form, 0));
        });
    }

    [Fact]
    public void StructureChange_DropsPixelRedo()
    {
        UiTestSupport.RunInSta(() =>
        {
            using var form = new MainForm(4, 4);
            form.CreateControl();

            Paint(form, 0, 0, "#FF0000");
            Paint(form, 1, 1, "#00FF00");
            Undo(form);                                  // 撤销第二笔，重做栈里留下这笔像素
            Assert.Equal("transparent", Color(form, 1, 1));

            Call(form, "add_layer", new { });             // 结构改动应让像素重做失效
            Assert.Equal(2, LayerCount(form));

            Redo(form);                                  // 重做栈已被结构改动清空：什么都不会发生
            Assert.Equal(2, LayerCount(form));
            Assert.Equal("transparent", Color(form, 1, 1));
        });
    }

    [Fact]
    public void PixelEdit_DropsStructureRedo_AndNoOpKeepsIt()
    {
        UiTestSupport.RunInSta(() =>
        {
            using var form = new MainForm(4, 4);
            Paint(form, 0, 0, "#FF0000");
            Call(form, "duplicate_layer", new { });
            Undo(form);
            var redoButton = UiTestSupport.Field<Button>(form, "_redoButton");
            Assert.True(redoButton.Enabled);

            Paint(form, 0, 0, "#FF0000");
            Assert.True(redoButton.Enabled);
            Call(form, "batch_paint", new
            {
                operations = new[] { new { type = "paint", pixels = new[] { new { x = 1, y = 0, color = "#00FF00" } } } },
            });

            Assert.False(redoButton.Enabled);
            Assert.False(Data(Call(form, "redo", new { }))["changed"]!.GetValue<bool>());
            Assert.Equal(1, LayerCount(form));
            Assert.Equal("#00FF00", Color(form, 1, 0));
        });
    }

    [Fact]
    public void InactiveLayerHistory_EnablesGlobalButtons_AndTargetedUndoKeepsSelection()
    {
        UiTestSupport.RunInSta(() =>
        {
            using var dir = new TempDir();
            string path = dir.File("layers.pxproj");
            ProjectFile.Save(path, [new("One", new(4, 4)), new("Two", new(4, 4))], 1, ["000000"]);
            using var form = new MainForm(4, 4);
            Assert.True(form.OpenProjectFromPath(path, confirmDiscard: false, showErrors: false));
            var undoButton = UiTestSupport.Field<Button>(form, "_undoButton");
            var redoButton = UiTestSupport.Field<Button>(form, "_redoButton");
            Assert.False(undoButton.Enabled);

            Call(form, "paint", new { layer = 0, pixels = new[] { new { x = 0, y = 0, color = "#FF0000" } } });
            Assert.True(undoButton.Enabled);
            Assert.True(Data(Call(form, "undo", new { layer = 0 }))["changed"]!.GetValue<bool>());
            Assert.Equal(1, ActiveLayer(form));
            Assert.False(undoButton.Enabled);
            Assert.True(redoButton.Enabled);

            UiTestSupport.Invoke(form, "DoRedo");
            Assert.Equal(0, ActiveLayer(form));
            Assert.Equal("#FF0000", Color(form, 0, 0));
            Assert.True(undoButton.Enabled);
            Assert.False(redoButton.Enabled);
        });
    }

    [Fact]
    public void MergeInactiveLayer_KeepsTheSelectedLayer()
    {
        UiTestSupport.RunInSta(() =>
        {
            using var form = new MainForm(4, 4);
            Call(form, "add_layer", new { });
            Paint(form, 0, 0, "#FF0000");
            Call(form, "add_layer", new { });
            var selected = UiTestSupport.CurrentFrame(form).Layers[2];

            Call(form, "merge_layer_down", new { layer = 1 });
            Assert.Equal(2, LayerCount(form));
            Assert.Equal(1, ActiveLayer(form));
            Assert.Same(selected, UiTestSupport.CurrentFrame(form).Layers[1]);
            Assert.Equal("#FF0000", Color(form, 0, 0));

            Undo(form);
            Assert.Equal(2, ActiveLayer(form));
            Assert.Same(selected, UiTestSupport.CurrentFrame(form).Layers[2]);
        });
    }
}
