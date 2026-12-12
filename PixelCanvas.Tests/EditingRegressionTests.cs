using Xunit;
using static PixelCanvas.Tests.UiTestSupport;
namespace PixelCanvas.Tests;

public class EditingRegressionTests
{
    [Fact]
    public void UpdateCheckUsesWindowPreferencesDirectory() => RunInSta(() =>
    {
        using var temp = new TempDir();
        UpdatePreferencesFile.Save(temp.Path, new UpdatePreferences(AutoCheck: false));
        using var form = new MainForm(4, 4, null, temp.Path);
        Invoke(form, "MarkUpdateChecked");
        var saved = UpdatePreferencesFile.Load(temp.Path);
        Assert.False(saved.AutoCheck);
        Assert.NotNull(saved.LastCheckUtc);
    });

    [Fact]
    public void LateSaveConflict()
    {
        using var temp = new TempDir();
        var storage = new ProjectStorage("conflict", "verify", "size", "changed");
        string path = temp.File("shared.pxproj");
        File.WriteAllText(path, "original");
        byte[] original = System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path));
        Assert.Throws<IOException>(() => storage.PublishProject(path, original, stage =>
        {
            File.WriteAllText(stage, "local");
            File.WriteAllText(path, "external");
        }));
        Assert.Equal("external", File.ReadAllText(path));
        Assert.Single(Directory.GetFiles(temp.Path));
        byte[] current = System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path));
        storage.PublishProject(path, current, stage => File.WriteAllText(stage, "window1"));
        Assert.Throws<IOException>(() => storage.PublishProject(path, current, stage => File.WriteAllText(stage, "window2")));
        Assert.Equal("window1", File.ReadAllText(path));
    }

    [Fact]
    public void RecoveryCannotBeSaveTarget() => RunInSta(() =>
    {
        using var temp = new TempDir();
        using var form = new MainForm(4, 4, null, null, temp.Path);
        Invoke(form, "InitializeRecovery");
        Handle(form, new { action = "add_layer" });
        Assert.True((bool)Invoke(form, "SaveRecovery"));
        string recovery = Directory.GetFiles(temp.Path, "*.pxproj").Single();
        byte[] hash = System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(recovery));
        string alias = Path.Combine(temp.Path, ".", Path.GetFileName(recovery).ToUpperInvariant());
        var error = Assert.Throws<System.Reflection.TargetInvocationException>(() => Invoke(form, "SaveBoundProject", alias, hash));
        Assert.IsType<IOException>(error.InnerException);
        Assert.True(File.Exists(recovery));
        Assert.True(form.Session.Dirty);
        string target = temp.File("saved.pxproj");
        Invoke(form, "SaveBoundProject", target, null!);
        Assert.False(File.Exists(recovery));
        Assert.NotNull(ProjectFile.TryLoad(target, out _));
    });

    [Fact]
    public void ReturnToSavePoint() => RunInSta(() =>
    {
        using var temp = new TempDir();
        using var form = new MainForm(4, 4);
        Invoke(form, "SaveBoundProject", temp.File("saved.pxproj"), null!);
        foreach (var action in new[] { "paint", "add_layer" })
        {
            Handle(form, new { action, arguments = new { pixels = new[] { new { x = 1, y = 1, color = "#FF000080" } } } });
            Assert.True(form.Session.Dirty);
            Handle(form, new { action = "undo" });
            Assert.False(form.Session.Dirty);
            Handle(form, new { action = "redo" });
            Assert.True(form.Session.Dirty);
            Handle(form, new { action = "undo" });
        }
    });

    [Theory]
    [InlineData(Keys.OemOpenBrackets, 1)]
    [InlineData(Keys.OemCloseBrackets, 0)]
    public void SwitchDuringLine(Keys key, int index) => RunInSta(() =>
    {
        using var form = new MainForm(4, 4);
        form.CreateControl();
        Handle(form, new { action = "add_layer" });
        Handle(form, new { action = "select_layer", arguments = new { layer = index } });
        Invoke(form, "SetTool", ToolKind.Line);
        var canvas = Field<CanvasControl>(form, "_canvas");
        var mouse = new MouseEventArgs(MouseButtons.Left, 1, 1, 1, 0);
        Invoke(canvas, "OnMouseDown", mouse);
        Invoke(form, "OnKeyDown", new KeyEventArgs(key));
        Invoke(canvas, "OnMouseUp", mouse);
        Assert.Equal(index, CurrentFrame(form).ActiveLayer);
        Assert.True(form.Session.Dirty);
        Assert.True(CurrentFrame(form).Layers[index].History.CanUndo);
        Handle(form, new { action = "undo" });
        Assert.All(ActiveGrid(form).Snapshot(), p => Assert.Equal(0, p));
    });
}
