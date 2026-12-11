using System.Text.Json;
using PixelCanvas;
using Xunit;

namespace PixelCanvas.Tests;

public class PaletteTests
{
    [Fact]
    public void SaveLoad_RoundTripsColors()
    {
        using var dir = new TempDir();
        var path = dir.File("palette.pxpal");
        PaletteFile.Save(path, new[] { "123456", "ABCDEF" });

        var loaded = PaletteFile.Load(path);
        Assert.Equal(new[] { "123456", "ABCDEF" }, loaded);
    }

    [Fact]
    public void Load_BrokenPalette_Rejected()
    {
        using var dir = new TempDir();
        var path = dir.File("broken.pxpal");
        File.WriteAllText(path, "{\"format\":\"pixelcanvas-palette\",\"version\":1,\"colors\":[\"bad\"]}");

        Assert.Throws<ArgumentException>(() => PaletteFile.Load(path));
    }

    [Fact]
    public void Load_WrongFormat_Rejected()
    {
        using var dir = new TempDir();
        var path = dir.File("wrong.pxpal");
        File.WriteAllText(path, JsonSerializer.Serialize(new { format = "other", version = 1, colors = new[] { "#123456" } }));

        Assert.Throws<ArgumentException>(() => PaletteFile.Load(path));
    }

    [Fact]
    public void Validate_AcceptsHashPrefixAndNormalizes()
    {
        var colors = PaletteFile.Validate(JsonSerializer.SerializeToNode(new[] { "#123456", "abcdef" }));
        Assert.Equal(new[] { "123456", "ABCDEF" }, colors);
    }

    [Fact]
    public void HexAndGpl_SaveLoadAndValidation()
    {
        using var dir = new TempDir();

        // .hex 读写与注释/BOM 兼容
        string hexPath = dir.File("lospec.hex");
        PaletteFile.Save(hexPath, new[] { "#1a2b3c", "ff00aa" });
        Assert.Equal(new[] { "1A2B3C", "FF00AA" }, PaletteFile.Load(hexPath));

        string hexWithComments = dir.File("comments.hex");
        File.WriteAllText(hexWithComments, "\uFEFF; Lospec\n// header\n\n#00ff88\n112233\n");
        Assert.Equal(new[] { "00FF88", "112233" }, PaletteFile.Load(hexWithComments));

        string badHex = dir.File("bad.hex");
        File.WriteAllText(badHex, "#12345\n");
        Assert.Throws<ArgumentException>(() => PaletteFile.Load(badHex));

        // .gpl 读写与空格/制表符/头部校验
        string gplPath = dir.File("gimp.gpl");
        PaletteFile.Save(gplPath, new[] { "123456", "ABCDEF" }, paletteName: "TestPal");
        Assert.Equal(new[] { "123456", "ABCDEF" }, PaletteFile.Load(gplPath));
        string gplContent = File.ReadAllText(gplPath);
        Assert.StartsWith("GIMP Palette\nName: TestPal\n", gplContent);

        string gplCustom = dir.File("custom.gpl");
        File.WriteAllText(gplCustom, "\uFEFFGIMP Palette\nName: Demo\nColumns: 4\n#\n  0 128 255\tSky Blue\n255  16   0  Red\n");
        Assert.Equal(new[] { "0080FF", "FF1000" }, PaletteFile.Load(gplCustom));

        string badGplHeader = dir.File("noheader.gpl");
        File.WriteAllText(badGplHeader, "255 0 0 Red\n");
        Assert.Throws<ArgumentException>(() => PaletteFile.Load(badGplHeader));

        string badGplRgb = dir.File("badrgb.gpl");
        File.WriteAllText(badGplRgb, "GIMP Palette\n256 0 0 Overflow\n");
        Assert.Throws<ArgumentException>(() => PaletteFile.Load(badGplRgb));

        string unsupported = dir.File("bad.txt");
        File.WriteAllText(unsupported, "123456");
        Assert.Throws<ArgumentException>(() => PaletteFile.Load(unsupported));
        Assert.Throws<ArgumentException>(() => PaletteFile.Save(unsupported, new[] { "123456" }));
    }
}
