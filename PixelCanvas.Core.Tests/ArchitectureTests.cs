using Xunit;
namespace PixelCanvas.Tests;

public class ArchitectureTests
{
    [Fact]
    public void CoreRunsWithoutDesktopAssemblies()
    {
        var references = typeof(EditorService).Assembly.GetReferencedAssemblies();
        Assert.DoesNotContain(references, r => r.Name is "System.Windows.Forms" or "System.Drawing.Common" or "PixelCanvas");
    }
}
