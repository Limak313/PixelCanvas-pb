using System.Drawing;
using Xunit;

namespace PixelCanvas.Tests;

public sealed class RecoveryAndThumbnailTests
{
    [Fact]
    public void LoadingSecondAnimationStopsOldPreview() => UiTestSupport.RunInSta(() =>
    {
        using var dir = new TempDir();
        using var form = new MainForm(4, 4);
        UiTestSupport.Handle(form, new { action = "add_frame" });
        UiTestSupport.Invoke(form, "TogglePreviewPlayback");
        Assert.True(UiTestSupport.Field<bool>(form, "_previewPlaying"));
        var frames = form.Session.Document.Frames;
        string path = dir.File("new.pxproj");
        ProjectFile.Save(path, frames[0].Layers, 0, ["123456"], frames: frames);
        Assert.True(form.OpenProjectFromPath(path, false, false));
        Assert.False(UiTestSupport.Field<bool>(form, "_previewPlaying"));
        Assert.Equal(0, UiTestSupport.Field<int>(form, "_previewFrameIndex"));
    });

    [Fact]
    public void RecoveryKeepsFinalStructureAndPixelUndo() => UiTestSupport.RunInSta(() =>
    {
        using var dir = new TempDir();
        using var form = new MainForm(4, 4, null, null, dir.Path);
        UiTestSupport.Handle(form, new { action = "add_layer" });
        var frames = form.Session.Document.Frames;
        var grid = frames[0].Layers[1].Grid;
        frames[0].Layers[1].History.Commit(grid.Snapshot());
        grid.Set(0, 0, 0x40123456);
        var store = new RecoveryStore();
        var path = dir.File("restore.pxproj");
        Assert.True(store.Write(path, RecoveryStore.Capture(frames, ["112233"], 0, 8), store.Epoch));
        Assert.Null(UiTestSupport.Invoke(form, "RestoreRecovery", new RecoveryStore.Candidate(path, DateTime.Now)));
        Assert.Equal(0x40123456, UiTestSupport.ActiveGrid(form).Get(0, 0));
        Assert.True((bool)UiTestSupport.Invoke(form, "StepHistory", false));
        Assert.Equal(0, UiTestSupport.ActiveGrid(form).Get(0, 0));
        Assert.False((bool)UiTestSupport.Invoke(form, "StepHistory", false));
        Assert.Equal(2, UiTestSupport.CurrentFrame(form).Layers.Count);
    });

    [Fact]
    public void AutosaveKeepsTheCapturedRevisionWhileEditsContinue()
    {
        using var dir = new TempDir();
        UiTestSupport.RunInSta(() =>
        {
            using var form = new MainForm(4, 4, initialProjectPath: null, preferencesRoot: null, recoveryDirectory: dir.Path);
            form.CreateControl();
            UiTestSupport.Invoke(form, "InitializeRecovery");
            Paint("#FF0000");
            var first = (Task)UiTestSupport.Invoke(form, "AutosaveAsync");
            Paint("#0000FF");
            Complete(first);

            string path = Assert.Single(Directory.GetFiles(dir.Path, "*.pxproj"));
            Assert.Equal(Argb.FromRgb(0xff0000), ProjectFile.TryLoad(path, out _)!.Grid.Get(0, 0));
            Complete((Task)UiTestSupport.Invoke(form, "AutosaveAsync"));
            Assert.Equal(Argb.FromRgb(0x0000ff), ProjectFile.TryLoad(path, out _)!.Grid.Get(0, 0));

            void Paint(string color) => UiTestSupport.Handle(form, new { action = "paint", arguments = new { pixels = new[] { new { x = 0, y = 0, color } } } });
        });

        static void Complete(Task task)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            while (!task.IsCompleted && watch.Elapsed < TimeSpan.FromSeconds(5))
            {
                Application.DoEvents();
                Thread.Sleep(1);
            }
            Assert.True(task.IsCompleted);
            task.GetAwaiter().GetResult();
        }
    }

    [Fact]
    public void Restore_CorruptNewestLeavesOlderBackupRecoverable()
    {
        using var dir = new TempDir();
        string corrupt = dir.File("corrupt.pxproj");
        string older = dir.File("older.pxproj");
        File.WriteAllText(corrupt, "invalid json");
        var layer = new Layer("Layer", new PixelGrid(4, 4));
        int red = Argb.FromRgb(0xff0000);
        layer.Grid.Set(0, 0, red);
        ProjectFile.Save(older, [layer], 0, ["FF0000"]);

        UiTestSupport.RunInSta(() =>
        {
            using var form = new MainForm(4, 4, initialProjectPath: null, preferencesRoot: null, recoveryDirectory: dir.Path);
            Assert.NotNull(UiTestSupport.Invoke(form, "RestoreRecovery", new RecoveryStore.Candidate(corrupt, DateTime.Now)));
            Assert.True(File.Exists(corrupt));
            Assert.Equal(Argb.Transparent, UiTestSupport.ActiveGrid(form).Get(0, 0));

            Assert.Null(UiTestSupport.Invoke(form, "RestoreRecovery", new RecoveryStore.Candidate(older, DateTime.Now)));
            Assert.True(File.Exists(older));
            Assert.Equal(red, UiTestSupport.ActiveGrid(form).Get(0, 0));
            Assert.Null(RecoveryStore.TryLock(older));
        });
        using var availableAgain = RecoveryStore.TryLock(older);
        Assert.NotNull(availableAgain);
    }

    [Fact]
    public void TimelineReusesUnchangedFramesAndRebuildsEditedThumbnail()
    {
        UiTestSupport.RunInSta(() =>
        {
            using var timeline = new FrameTimeline();
            var first = new AnimationFrame([new Layer("First", new PixelGrid(4, 4))]);
            var second = new AnimationFrame([new Layer("Second", new PixelGrid(4, 4))]);
            var frames = new List<AnimationFrame> { first, second };
            timeline.UpdateFrames(frames, 0);
            var oldFirst = timeline.GetThumbnail(first);
            var oldSecond = timeline.GetThumbnail(second);

            first.Layers[0].Grid.Set(0, 0, Color.Red.ToArgb());
            timeline.InvalidateSelected();
            Assert.NotSame(oldFirst, timeline.GetThumbnail(first));
            Assert.Equal(Color.Red.ToArgb(), timeline.GetThumbnail(first).GetPixel(0, 0).ToArgb());
            Assert.Same(oldSecond, timeline.GetThumbnail(second));

            frames.Reverse();
            timeline.UpdateFrames(frames, 0);
            Assert.Same(oldSecond, timeline.GetThumbnail(second));
            frames.Remove(second);
            timeline.UpdateFrames(frames, 0);
            Assert.NotSame(oldSecond, timeline.GetThumbnail(second));
        });
    }

    [Fact]
    public void FrameDetailsUndoAndCopyThenDriveBothPlaybackModes()
    {
        UiTestSupport.RunInSta(() =>
        {
            using var form = new MainForm(4, 4);
            Assert.True(form.SetCurrentFrameDetails(" idle ", 250));
            UiTestSupport.Invoke(form, "DoUndo");
            Assert.Null(UiTestSupport.CurrentFrame(form).Tag);
            Assert.Null(UiTestSupport.CurrentFrame(form).DurationMs);
            UiTestSupport.Invoke(form, "DoRedo");
            Assert.Equal("idle", UiTestSupport.CurrentFrame(form).Tag);
            Assert.Equal(250, UiTestSupport.CurrentFrame(form).DurationMs);
            UiTestSupport.Invoke(form, "AddAnimationFrame", true);
            Assert.Equal(250, UiTestSupport.CurrentFrame(form).DurationMs);
            Assert.True(form.SetCurrentFrameDetails("move", 75));
            UiTestSupport.Invoke(form, "SwitchFrame", 0);

            UiTestSupport.Invoke(form, "TogglePreviewPlayback");
            form.AdvancePreviewPlayback(249);
            Assert.Equal(0, UiTestSupport.Field<int>(form, "_previewFrameIndex"));
            form.AdvancePreviewPlayback(250);
            Assert.Equal(1, UiTestSupport.Field<int>(form, "_previewFrameIndex"));
            form.AdvancePreviewPlayback(325);
            Assert.Equal(0, UiTestSupport.Field<int>(form, "_previewFrameIndex"));

            UiTestSupport.Invoke(form, "ToggleAnimation");
            form.AdvancePlayback(249);
            Assert.Equal(0, form.Session.Document.ActiveFrame);
            form.AdvancePlayback(250);
            Assert.Equal(1, form.Session.Document.ActiveFrame);
            form.AdvancePlayback(325);
            Assert.Equal(0, form.Session.Document.ActiveFrame);
            UiTestSupport.Invoke(form, "ToggleAnimation");
        });
    }
}
