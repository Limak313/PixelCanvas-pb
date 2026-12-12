using Xunit;
using PixelCanvas.Tests;
namespace PixelCanvas.Core.Tests;

public class ProjectValidationTests
{
    [Fact]
    public void BrokenUnicodeDoesNotPreventNextLoad()
    {
        using var temp = new TempDir();
        string path = temp.File("valid.pxproj");
        ProjectFile.Save(path, [new Layer("example", new PixelGrid(4, 4))], 0, ["112233"]);
        string broken = temp.File("broken.pxproj");
        File.WriteAllText(broken, File.ReadAllText(path).Replace("example", "\\uD800"));
        Assert.Null(ProjectFile.TryLoad(broken, out var error));
        Assert.NotEmpty(error);
        Assert.NotNull(ProjectFile.TryLoad(path, out _));
    }

    [Fact]
    public void RejectInvalidDocumentBeforeWrite()
    {
        using var temp = new TempDir();
        string path = temp.File("test.pxproj");
        var layer = new Layer("A", new PixelGrid(4, 4));
        ProjectFile.Save(path, [layer], 0, ["112233"]);
        var before = File.ReadAllBytes(path);
        Assert.Throws<ArgumentException>(() => ProjectFile.Save(path, [layer], 0, ["ZZZZZZ"]));
        Assert.Throws<ArgumentException>(() => ProjectFile.Save(path, [layer], 1, ["112233"]));
        layer.Name = new string('a', 101);
        Assert.Throws<ArgumentException>(() => ProjectFile.Save(path, [layer], 0, ["112233"]));
        Assert.Equal(before, File.ReadAllBytes(path));
    }
}
