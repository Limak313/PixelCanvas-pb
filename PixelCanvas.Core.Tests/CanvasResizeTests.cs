using System.Text.Json.Nodes;
using PixelCanvas;
using Xunit;

namespace PixelCanvas.Tests;

public class CanvasResizeTests
{
    [Theory]
    [InlineData(CanvasAnchor.TopLeft, 0, 0)]
    [InlineData(CanvasAnchor.TopCenter, 2, 0)]
    [InlineData(CanvasAnchor.TopRight, 4, 0)]
    [InlineData(CanvasAnchor.MiddleLeft, 0, 3)]
    [InlineData(CanvasAnchor.Center, 2, 3)]
    [InlineData(CanvasAnchor.MiddleRight, 4, 3)]
    [InlineData(CanvasAnchor.BottomLeft, 0, 6)]
    [InlineData(CanvasAnchor.BottomCenter, 2, 6)]
    [InlineData(CanvasAnchor.BottomRight, 4, 6)]
    public void ComputeOffset_CoversAllNineAnchors(CanvasAnchor anchor, int expectedX, int expectedY)
    {
        var (offsetX, offsetY) = CanvasResize.ComputeOffset(4, 4, 8, 10, anchor);
        Assert.Equal(expectedX, offsetX);
        Assert.Equal(expectedY, offsetY);
    }

    [Fact]
    public void LegacyExtentSurvivesResizeAndExport()
    {
        using var dir = new TempDir();
        var grid = new PixelGrid(1024, 1);
        grid.Set(1023, 0, Argb.FromRgb(0x123456));
        var resized = CanvasResize.ResizeGrid(grid, 1024, 2, 0, 0);
        ProjectFile.Save(dir.File("large.pxproj"), [new Layer("a", resized)], 0, ["123456"]);
        var loaded = ProjectFile.TryLoad(dir.File("large.pxproj"), out _)!;
        Assert.Equal(grid.Get(1023, 0), loaded.Grid.Get(1023, 0));
        PngExport.Save(dir.File("large.png"), loaded.Grid.RawPixels, 1024, 2, 1);
        Assert.True(File.Exists(dir.File("large.png")));
    }

    [Fact]
    public void ComputeMarginDeltas_ReportsExpandAndCropSides()
    {
        var (left, right, top, bottom) = CanvasResize.ComputeMarginDeltas(8, 8, 10, 6, 2, -1);
        Assert.Equal((2, 0, -1, -1), (left, right, top, bottom));
    }

    [Theory]
    [InlineData("top_left", true, CanvasAnchor.TopLeft)]
    [InlineData("CENTER", true, CanvasAnchor.Center)]
    [InlineData("BottomRight", true, CanvasAnchor.BottomRight)]
    [InlineData("middle_left", true, CanvasAnchor.MiddleLeft)]
    [InlineData("4", false, CanvasAnchor.Center)]
    [InlineData("unknown", false, CanvasAnchor.Center)]
    [InlineData("", false, CanvasAnchor.Center)]
    public void TryParseAnchor_ValidatesStrings(string input, bool expectedOk, CanvasAnchor expectedAnchor)
    {
        bool ok = CanvasResize.TryParseAnchor(input, out var actual);
        Assert.Equal(expectedOk, ok);
        if (expectedOk)
            Assert.Equal(expectedAnchor, actual);
    }

    [Fact]
    public void FormatAnchor_RoundTripsThroughTryParse()
    {
        foreach (CanvasAnchor anchor in Enum.GetValues<CanvasAnchor>())
        {
            string formatted = CanvasResize.FormatAnchor(anchor);
            Assert.True(CanvasResize.TryParseAnchor(formatted, out var parsed));
            Assert.Equal(anchor, parsed);
        }
    }

    [Fact]
    public void ResizeGrid_ExpandsCropsAndHandlesDisjointOffsets()
    {
        var source = new PixelGrid(4, 4);
        int red = Argb.FromRgb(0xFF0000);
        int green = Argb.FromRgb(0x00FF00);
        int blue = Argb.FromRgb(0x0000FF);
        source.Set(0, 0, red);
        source.Set(1, 2, green);
        source.Set(3, 3, blue);

        // Expand 4x4 -> 8x8 at offset (2, 2)
        var expanded = CanvasResize.ResizeGrid(source, 8, 8, 2, 2);
        Assert.Equal(8, expanded.Width);
        Assert.Equal(8, expanded.Height);
        Assert.Equal(red, expanded.Get(2, 2));
        Assert.Equal(green, expanded.Get(3, 4));
        Assert.Equal(blue, expanded.Get(5, 5));
        Assert.Equal(Argb.Transparent, expanded.Get(0, 0));

        // Crop 8x8 -> 4x4 at offset (-2, -2) restores original coordinates
        var cropped = CanvasResize.ResizeGrid(expanded, 4, 4, -2, -2);
        Assert.Equal(red, cropped.Get(0, 0));
        Assert.Equal(green, cropped.Get(1, 2));
        Assert.Equal(blue, cropped.Get(3, 3));

        // Mixed axis: wider width, shorter height
        var mixed = CanvasResize.ResizeGrid(source, 6, 4, 1, -2);
        Assert.Equal(Argb.Transparent, mixed.Get(1, 0)); // old (0, 2)
        Assert.Equal(green, mixed.Get(2, 0));            // old (1, 2)
        Assert.Equal(blue, mixed.Get(4, 1));             // old (3, 3)

        // Disjoint offset produces empty transparent grid
        var disjoint = CanvasResize.ResizeGrid(source, 4, 4, 10, 10);
        Assert.All(disjoint.RawPixels, p => Assert.Equal(Argb.Transparent, p));
    }

    [Fact]
    public void ResizeGrid_RejectsOutOfRangeDimensionsAndOffsets()
    {
        var grid = new PixelGrid(8, 8);
        Assert.Throws<ArgumentOutOfRangeException>(() => CanvasResize.ResizeGrid(grid, 0, 8, 0, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => CanvasResize.ResizeGrid(grid, 8, 1025, 0, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => CanvasResize.ResizeGrid(grid, 8, 8, -1025, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => CanvasResize.ResizeGrid(grid, 8, 8, 0, 1025));
    }

    [Fact]
    public void ResizeFrames_IsImmutableAndPreservesMetadataAcrossFramesAndLayers()
    {
        var f0l0 = new Layer("底图", new PixelGrid(4, 4), visible: true);
        var f0l1 = new Layer("阴影", new PixelGrid(4, 4), visible: false);
        f0l0.Grid.Set(0, 0, Argb.FromRgb(0x112233));
        f0l1.Grid.Set(3, 3, Argb.FromRgb(0x445566));

        var f1l0 = new Layer("帧2底图", new PixelGrid(4, 4), visible: true);
        f1l0.Grid.Set(2, 1, Argb.FromRgb(0x778899));

        var frames = new List<AnimationFrame>
        {
            new(new List<Layer> { f0l0, f0l1 }, activeLayer: 1),
            new(new List<Layer> { f1l0 }, activeLayer: 0),
        };

        var budget = new HistoryBudget();
        var resized = CanvasResize.ResizeFrames(frames, 8, 6, CanvasAnchor.Center, budget);

        // Source objects remain completely untouched
        Assert.Equal(4, f0l0.Grid.Width);
        Assert.Equal(4, f0l0.Grid.Height);
        Assert.Equal(Argb.FromRgb(0x112233), f0l0.Grid.Get(0, 0));

        Assert.Equal(2, resized.Count);
        Assert.Equal(1, resized[0].ActiveLayer);
        Assert.Equal("底图", resized[0].Layers[0].Name);
        Assert.True(resized[0].Layers[0].Visible);
        Assert.Equal("阴影", resized[0].Layers[1].Name);
        Assert.False(resized[0].Layers[1].Visible);

        // Center offset for 4x4 -> 8x6 is (2, 1)
        Assert.Equal(Argb.FromRgb(0x112233), resized[0].Layers[0].Grid.Get(2, 1));
        Assert.Equal(Argb.FromRgb(0x445566), resized[0].Layers[1].Grid.Get(5, 4));
        Assert.Equal(Argb.FromRgb(0x778899), resized[1].Layers[0].Grid.Get(4, 2));
    }

    [Fact]
    public void ResizeFrames_RejectsExceedingMaxAnimationPixels()
    {
        var frames = Enumerable.Range(0, 100)
            .Select(_ => new AnimationFrame(new List<Layer> { new("图层 1", new PixelGrid(4, 4)) }))
            .ToList();

        Assert.Throws<InvalidOperationException>(() => CanvasResize.ResizeFrames(frames, 512, 512, CanvasAnchor.Center));
    }

    [Fact]
    public async Task ProjectResize_McpPreservesMultiFrameProjectWithoutOverwritingSource()
    {
        using var dir = new TempDir();
        string sourcePath = Path.Combine(dir.Path, "source.pxproj");
        string resizedPath = Path.Combine(dir.Path, "resized.pxproj");
        string explicitOffsetPath = Path.Combine(dir.Path, "offset.pxproj");

        var frame0Layer = new Layer("主体", new PixelGrid(4, 4), visible: true);
        frame0Layer.Grid.Set(0, 0, Argb.FromRgb(0xAA0000));
        var frame1Layer = new Layer("主体", new PixelGrid(4, 4), visible: true);
        frame1Layer.Grid.Set(3, 3, Argb.FromRgb(0x00BB00));
        var frames = new List<AnimationFrame>
        {
            new(new List<Layer> { frame0Layer }, 0),
            new(new List<Layer> { frame1Layer }, 0),
        };
        ProjectFile.Save(sourcePath, frames[0].Layers, 0, Palettes.Db32, overwrite: false, frames: frames, activeFrame: 0, framesPerSecond: 12);

        var response = await McpTestHost.InvokeAsync("pixelcanvas_project", new
        {
            action = "project_resize",
            arguments = new { path = sourcePath, output_path = resizedPath, width = 8, height = 8, anchor = "bottom_right" }
        });
        Assert.False(McpTestHost.IsError(response), McpTestHost.Text(response));
        var payload = JsonNode.Parse(McpTestHost.Text(response))!;
        Assert.True(payload["changed"]!.GetValue<bool>());
        Assert.Equal("bottom_right", payload["anchor"]!.GetValue<string>());
        Assert.Equal(4, payload["offsetX"]!.GetValue<int>());
        Assert.Equal(4, payload["offsetY"]!.GetValue<int>());
        Assert.Equal(8, payload["canvas"]!["width"]!.GetValue<int>());
        Assert.Equal(2, payload["canvas"]!["frameCount"]!.GetValue<int>());

        // Original file untouched
        var original = ProjectFile.TryLoad(sourcePath, out _)!;
        Assert.Equal(4, original.Grid.Width);

        // Resized file has all frames, FPS, and shifted pixels
        var loaded = ProjectFile.TryLoad(resizedPath, out _)!;
        Assert.Equal(8, loaded.Grid.Width);
        Assert.Equal(8, loaded.Grid.Height);
        Assert.Equal(2, loaded.Frames.Count);
        Assert.Equal(12, loaded.FramesPerSecond);
        Assert.Equal(Argb.FromRgb(0xAA0000), loaded.Frames[0].Layers[0].Grid.Get(4, 4));
        Assert.Equal(Argb.FromRgb(0x00BB00), loaded.Frames[1].Layers[0].Grid.Get(7, 7));

        // Explicit offset_x/offset_y
        var offsetResponse = await McpTestHost.InvokeAsync("pixelcanvas_project", new
        {
            action = "project_resize",
            arguments = new { path = sourcePath, output_path = explicitOffsetPath, width = 6, height = 6, offset_x = 1, offset_y = 2 }
        });
        Assert.False(McpTestHost.IsError(offsetResponse), McpTestHost.Text(offsetResponse));
        var loadedOffset = ProjectFile.TryLoad(explicitOffsetPath, out _)!;
        Assert.Equal(Argb.FromRgb(0xAA0000), loadedOffset.Frames[0].Layers[0].Grid.Get(1, 2));

        // Conflicting anchor and offset_x rejected
        var conflict = await McpTestHost.InvokeAsync("pixelcanvas_project", new
        {
            action = "project_resize",
            arguments = new { path = sourcePath, output_path = Path.Combine(dir.Path, "bad.pxproj"), width = 6, height = 6, anchor = "center", offset_x = 1, offset_y = 1 }
        });
        Assert.True(McpTestHost.IsError(conflict));
    }
}
