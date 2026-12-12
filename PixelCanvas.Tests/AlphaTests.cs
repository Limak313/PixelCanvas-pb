using Xunit;
namespace PixelCanvas.Tests;

public class AlphaTests
{
    [Theory]
    [InlineData(128, false)]
    [InlineData(129, false)]
    [InlineData(128, true)]
    public void RoundTripAndExport(int threshold, bool matte)
    {
        using var dir = new TempDir();
        int[] alphas = [0, 1, 127, 128, 254, 255];
        var grid = new PixelGrid(6, 1);
        for (int i = 1; i < alphas.Length; i++) grid.Set(i, 0, (alphas[i] << 24) | 0xFF0000);
        var frame = new AnimationFrame([new Layer("test", grid)]);
        var original = grid.Snapshot();
        string project = dir.File("file.pxproj");
        ProjectFile.Save(project, frame.Layers, 0, ["112233"]);
        Assert.Contains("\"version\":4", File.ReadAllText(project));
        Assert.Equal(original, ProjectFile.TryLoad(project, out _)!.Grid.Snapshot());
        var store = new RecoveryStore();
        var capture = RecoveryStore.Capture([frame], ["112233"], 0, 8);
        Assert.True(store.Write(project, capture, store.Epoch));
        Assert.Equal(original, ProjectFile.TryLoad(project, out _)!.Grid.Snapshot());
        string sheet = dir.File("sheet.png");
        SpriteSheetExport.Save(sheet, [frame], 1, 1);
        var seq = FrameSequenceExport.Save(dir.File("sequence"), "test", [frame]);
        foreach (var file in new[] { sheet, seq.Files[0] })
        {
            using var bmp = new Bitmap(file);
            Assert.Equal(original, ImageImport.PixelsFromImage(bmp, 6, 1, out _).Pixels);
        }
        SvgExport.Save(dir.File("test.svg"), original, 6, 1);
        Assert.Contains("fill-opacity=", File.ReadAllText(dir.File("test.svg")));
        Assert.Equal(grid.Get(3, 0), McpCanvas.ParseColor("#FF000080"));
        string path = dir.File("test.gif");
        GifExport.Save(path, [frame, frame], 10, 1, threshold: threshold, background: matte ? Color.Blue.ToArgb() : null);
        using var bitmap = new Bitmap(path);
        Assert.Equal(matte ? 255 : 0, bitmap.GetPixel(2, 0).A);
        Assert.Equal(matte || threshold == 128 ? 255 : 0, bitmap.GetPixel(3, 0).A);
        if (matte)
        {
            Assert.Equal(Color.Blue.ToArgb(), bitmap.GetPixel(0, 0).ToArgb());
            Assert.Equal(unchecked((int)0xFF80007F), bitmap.GetPixel(3, 0).ToArgb());
        }
        Assert.Equal(10, BitConverter.ToInt32(bitmap.GetPropertyItem(0x5100)!.Value!, 0));
        Assert.Contains("NETSCAPE2.0", System.Text.Encoding.ASCII.GetString(File.ReadAllBytes(path)));
        Assert.Equal(original, grid.Snapshot());
        var bottom = new Layer("bottom", new PixelGrid(6, 1));
        bottom.Grid.Set(3, 0, Color.Blue.ToArgb());
        frame.Layers.Insert(0, bottom);
        Assert.Equal(unchecked((int)0xFF80007F), FrameComposite.Flatten(frame, 6, 1)[3]);
    }
}
