using Xunit;

namespace PixelCanvas.Tests;

public class CrashHandlerTests
{
    [Fact]
    public void Handle_WritesLocalReportWithoutShowingDialog()
    {
        var paths = CrashHandler.Handle(new InvalidOperationException("handler-test"),
            "CrashHandlerTests", terminate: false, showDialog: false);
        Assert.NotNull(paths);
        try
        {
            Assert.True(File.Exists(paths!.JsonPath));
            Assert.True(File.Exists(paths.TextPath));
            Assert.Contains("handler-test", File.ReadAllText(paths.TextPath));
        }
        finally
        {
            try { File.Delete(paths!.JsonPath); } catch { }
            try { File.Delete(paths.TextPath); } catch { }
        }
    }

    [Fact]
    public void Handle_ResetsLockAfterNonTerminatingException()
    {
        var first = CrashHandler.Handle(new InvalidOperationException("first-bg"),
            "CrashHandlerTests", terminate: false, showDialog: false);
        var second = CrashHandler.Handle(new InvalidOperationException("second-bg"),
            "CrashHandlerTests", terminate: false, showDialog: false);
        try
        {
            Assert.NotNull(first);
            Assert.NotNull(second);
            Assert.NotEqual(first!.TextPath, second!.TextPath);
            Assert.Contains("second-bg", File.ReadAllText(second.TextPath));
        }
        finally
        {
            if (first is not null)
            {
                try { File.Delete(first.JsonPath); } catch { }
                try { File.Delete(first.TextPath); } catch { }
            }
            if (second is not null)
            {
                try { File.Delete(second.JsonPath); } catch { }
                try { File.Delete(second.TextPath); } catch { }
            }
        }
    }
}
