using System.Drawing;
using Xunit;

namespace PixelCanvas.Tests;

public sealed class RecoveryAndThumbnailTests
{
    [Theory]
    [InlineData(2048, 2048)]
    [InlineData(513, 257)]
    [InlineData(257, 513)]
    [InlineData(24, 24)]
    [InlineData(1, 96)]
    public void IncrementalThumbnailMatchesRebuildAcrossLayers(int width, int height) => UiTestSupport.RunInSta(() =>
    {
        using var timeline = new FrameTimeline();
        var bottom = new Layer("bottom", new PixelGrid(width, height));
        var top = new Layer("top", new PixelGrid(width, height));
        var hidden = new Layer("hidden", new PixelGrid(width, height), false);
        var frame = new AnimationFrame([bottom, top, hidden]);
        timeline.UpdateFrames([frame], 0);
        var image = timeline.GetThumbnail(frame);
        var random = new Random(817);
        for (int i = 0; i < 48; i++)
        {
            int x = random.Next(image.Width) * width / image.Width;
            int y = random.Next(image.Height) * height / image.Height;
            bottom.Grid.Set(x, y, 0x66112233);
            top.Grid.Set(x, y, i % 2 == 0 ? 0x77335577 : Argb.Transparent);
            hidden.Grid.Set(x, y, Color.Black.ToArgb());
            timeline.InvalidateSelected(new Rectangle(x, y, 1, 1));
            Assert.Same(image, timeline.GetThumbnail(frame));
        }

        using var reference = new FrameTimeline();
        var expected = reference.GetThumbnail(frame);
        for (int y = 0; y < image.Height; y++)
        for (int x = 0; x < image.Width; x++)
            Assert.Equal(expected.GetPixel(x, y).ToArgb(), image.GetPixel(x, y).ToArgb());
        timeline.InvalidateSelected(new Rectangle(0, 0, width, height));
        Assert.NotSame(image, timeline.GetThumbnail(frame));
    });

    [Fact]
    public void ThumbnailInvalidationDoesNotSuppressPendingCardChanges() => UiTestSupport.RunInSta(() =>
    {
        using var host = new Form();
        using var timeline = new FrameTimeline();
        var grid = new PixelGrid(2048, 2048);
        var frame = new AnimationFrame([new Layer("frame", grid)]);
        timeline.UpdateFrames([frame], 0);
        host.Controls.Add(timeline);
        host.Show();
        System.Windows.Forms.Application.DoEvents();
        var image = timeline.GetThumbnail(frame);
        var invalid = new List<Rectangle>();
        timeline.Invalidated += (_, e) => invalid.Add(e.InvalidRect);
        grid.Set(85, 42, 0x66123456);
        timeline.InvalidateSelected(new Rectangle(80, 40, 16, 8));
        Assert.Equal(new Rectangle(18, 12, 48, 48), Assert.Single(invalid));
        Assert.Equal(Argb.Over(0x66123456, Color.White.ToArgb()), image.GetPixel(2, 1).ToArgb());
        grid.Set(42, 42, Color.Red.ToArgb());
        timeline.InvalidateSelected(new Rectangle(42, 42, 1, 1));
        Assert.Single(invalid);
        Assert.Equal(Color.Red.ToArgb(), image.GetPixel(1, 1).ToArgb());
        timeline.InvalidateSelected();
        Assert.Equal(new Rectangle(0, 0, FrameTimeline.CellWidth, timeline.Height), invalid.Last());
        var rebuilt = timeline.GetThumbnail(frame);
        Assert.NotSame(image, rebuilt);
        grid.Set(85, 42, Argb.Transparent);
        timeline.InvalidateSelected(new Rectangle(85, 42, 1, 1));
        Assert.Equal(Color.White.ToArgb(), timeline.GetThumbnail(frame).GetPixel(2, 1).ToArgb());
        timeline.Update();
    });

    [Theory]
    [InlineData(2048, 2048)]
    [InlineData(4096, 1)]
    [InlineData(13, 57)]
    [InlineData(19, 11)]
    [InlineData(513, 1024)]
    public void TimelineDirtyRegionMatchesActualSamplePositions(int width, int height)
    {
        int longest = Math.Max(width, height);
        int w = Math.Max(1, 48 * width / longest), h = Math.Max(1, 48 * height / longest);
        var random = new Random(1221);
        for (int i = 0; i < 2000; i++)
        {
            int x = random.Next(width), y = random.Next(height);
            var region = new Rectangle(x, y, Math.Min(width - x, random.Next(1, 65)),
                Math.Min(height - y, random.Next(1, 65)));
            bool sampled = Enumerable.Range(0, w).Any(j => j * width / w >= x && j * width / w < region.Right)
                && Enumerable.Range(0, h).Any(j => j * height / h >= y && j * height / h < region.Bottom);
            Assert.Equal(sampled, FrameTimeline.SamplesRegion(width, height, region));
        }
    }

    [Fact]
    public void TimelineBrushSkipsOnlyUnsampledPixelsAndKeepsMirroredAlpha() => UiTestSupport.RunInSta(() =>
    {
        var grid = new PixelGrid(96, 96);
        using var canvas = new CanvasControl(grid);
        canvas.SetZoom(4);
        canvas.CreateControl();
        canvas.Tool = ToolKind.Pencil;
        canvas.CurrentColor = 0x55123456;
        using var timeline = new FrameTimeline();
        var frame = new AnimationFrame([new Layer("Test", grid)]);
        timeline.UpdateFrames([frame], 0);
        canvas.PixelRegionChanged += timeline.InvalidateSelected;
        void Paint(int x)
        {
            var args = new MouseEventArgs(MouseButtons.Left, 1, x * 4, 8, 0);
            UiTestSupport.Invoke(canvas, "OnMouseDown", args);
            UiTestSupport.Invoke(canvas, "OnMouseUp", args);
        }

        var initial = timeline.GetThumbnail(frame);
        Paint(1);
        Assert.Equal(canvas.CurrentColor, grid.Get(1, 2));
        Assert.Same(initial, timeline.GetThumbnail(frame));
        Paint(2);
        int expected = Argb.Over(canvas.CurrentColor, Color.White.ToArgb());
        Assert.Equal(expected, timeline.GetThumbnail(frame).GetPixel(1, 1).ToArgb());
        canvas.MirrorH = true;
        Paint(3);
        Assert.Equal(Argb.Over(canvas.CurrentColor, Color.LightGray.ToArgb()),
            timeline.GetThumbnail(frame).GetPixel(46, 1).ToArgb());
        canvas.Tool = ToolKind.Eraser;
        Paint(3);
        Assert.Equal(Color.LightGray.ToArgb(), timeline.GetThumbnail(frame).GetPixel(46, 1).ToArgb());
    });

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
    public void TimelineCoalescesPendingEditsButAlwaysDropsStalePixels() => UiTestSupport.RunInSta(() =>
    {
        using var host = new System.Windows.Forms.Form();
        using var timeline = new FrameTimeline();
        var grid = new PixelGrid(4, 4);
        var first = new AnimationFrame([new Layer("First", grid)]);
        var second = new AnimationFrame([new Layer("Second", new PixelGrid(4, 4))]);
        timeline.UpdateFrames([first, second], 0);
        host.Controls.Add(timeline);
        host.Show();
        System.Windows.Forms.Application.DoEvents();
        var invalid = new List<Rectangle>();
        timeline.Invalidated += (_, e) => invalid.Add(e.InvalidRect);
        for (int i = 1; i <= 8; i++)
        {
            int argb = Color.FromArgb(32 * i - 1, 12, 34, 56).ToArgb();
            grid.Set(0, 0, argb);
            timeline.InvalidateSelected();
            var thumbnail = timeline.GetThumbnail(first);
            Assert.Equal(argb, grid.Get(0, 0));
            Assert.Equal(Argb.Over(argb, Color.White.ToArgb()), thumbnail.GetPixel(0, 0).ToArgb());
            Assert.Equal(Argb.Over(argb, Color.LightGray.ToArgb()), thumbnail.GetPixel(5, 0).ToArgb());
        }
        Assert.Single(invalid);
        timeline.Update();
        timeline.InvalidateSelected();
        Assert.Equal(2, invalid.Count);
        timeline.SelectedFrame = 1;
        timeline.InvalidateSelected();
        Assert.Equal(FrameTimeline.CellWidth, invalid[2].Left);
        timeline.SelectedFrame = 0;
        timeline.InvalidateSelected();
        Assert.Equal(0, invalid[3].Left);
    });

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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DeferredSaveRunsAfterCommitUnlessDocumentWasInvalidated(bool invalidate)
    {
        using var dir = new TempDir();
        UiTestSupport.RunInSta(() =>
        {
            using var form = new MainForm(32, 32, null, null, dir.Path);
            form.CreateControl();
            UiTestSupport.Invoke(form, "InitializeRecovery");
            var canvas = UiTestSupport.Field<CanvasControl>(form, "_canvas");
            canvas.SetZoom(1);
            canvas.CurrentColor = 0x40112233;
            var point = new MouseEventArgs(MouseButtons.Left, 1, 3, 5, 0);
            UiTestSupport.Invoke(canvas, "OnMouseDown", point);
            Assert.True(canvas.InteractionInProgress);
            UiTestSupport.Invoke(form, "AutosaveAsync");
            Assert.True(UiTestSupport.Field<bool>(form, "_saveAfterInteraction"));
            Assert.Empty(Directory.GetFiles(dir.Path, "*.pxproj"));
            if (invalidate) UiTestSupport.Invoke(form, "DeleteOwnRecovery");
            UiTestSupport.Invoke(canvas, "OnMouseUp", point);
            Assert.False(UiTestSupport.Field<bool>(form, "_saveAfterInteraction"));
            var timer = UiTestSupport.Field<System.Windows.Forms.Timer>(form, "_autosaveTimer");
            if (invalidate)
            {
                Assert.False(UiTestSupport.Field<bool>(form, "_autosaveRunning"));
                Assert.Equal(60000, timer.Interval);
                Assert.Empty(Directory.GetFiles(dir.Path, "*.pxproj"));
                return;
            }
            var watch = System.Diagnostics.Stopwatch.StartNew();
            while (UiTestSupport.Field<bool>(form, "_autosaveRunning") && watch.Elapsed < TimeSpan.FromSeconds(5))
            {
                Application.DoEvents();
                Thread.Sleep(1);
            }
            Assert.Equal(form.Session.Revision, UiTestSupport.Field<long>(form, "_savedRecoveryRevision"));
            string path = Assert.Single(Directory.GetFiles(dir.Path, "*.pxproj"));
            var doc = Assert.IsType<ProjectFile.LoadResult>(ProjectFile.TryLoad(path, out _));
            Assert.Equal(0x40112233, doc.Grid.Get(3, 5));
            Assert.True(UndoJournal.TryLoad(Path.ChangeExtension(path, ".undo"), doc.Frames, out int n, doc.RecoveryGeneration));
            Assert.Equal(1, n);
            doc.Layers[0].History.ApplyTo(doc.Grid, false);
            Assert.Equal(0, doc.Grid.Get(3, 5));
        });
    }

    [Theory]
    [InlineData(1, 133)]
    [InlineData(257, 119)]
    [InlineData(99, 257)]
    [InlineData(512, 512)]
    public void ThumbnailMatchesSamplingWithAlphaAndHiddenLayers(int w, int h) => UiTestSupport.RunInSta(() =>
    {
        var bottom = new Layer("bottom", new PixelGrid(w, h));
        var top = new Layer("top", new PixelGrid(w, h));
        var hidden = new Layer("hidden", new PixelGrid(w, h), false);
        Array.Fill(hidden.Grid.RawPixels, Color.Black.ToArgb());
        for (int i = 0; i < w * h; i++)
        {
            bottom.Grid.RawPixels[i] = unchecked(i * 1140071481);
            top.Grid.RawPixels[i] = i % 3 == 0 ? Argb.Transparent : unchecked(i * 19501973);
        }
        using var timeline = new FrameTimeline();
        var image = timeline.GetThumbnail(new AnimationFrame([bottom, top, hidden]));
        int width = Math.Max(1, 48 * w / Math.Max(w, h));
        int height = Math.Max(1, 48 * h / Math.Max(w, h));
        Assert.Equal(new Size(width, height), image.Size);
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            int sx = x * w / width, sy = y * h / height;
            int bg = ((x / 5 + y / 5) % 2 == 0 ? Color.White : Color.LightGray).ToArgb();
            int expected = Argb.Over(top.Grid.Get(sx, sy), Argb.Over(bottom.Grid.Get(sx, sy), bg));
            Assert.Equal(expected, image.GetPixel(x, y).ToArgb());
        }
    });

    [Fact]
    public void TimelineRightEdgeExcludesAdjacentThumbnail() => UiTestSupport.RunInSta(() =>
    {
        using var timeline = new FrameTimeline();
        var first = new AnimationFrame([new Layer("first", new PixelGrid(16, 16))]);
        var next = new AnimationFrame([new Layer("next", new PixelGrid(16, 16))]);
        timeline.UpdateFrames([first, next], 0);
        using var target = new Bitmap(timeline.Width, timeline.Height);
        using var graphics = Graphics.FromImage(target);
        void Paint(int width)
        {
            var clip = new Rectangle(0, 0, width, timeline.Height);
            graphics.SetClip(clip);
            using var e = new System.Windows.Forms.PaintEventArgs(graphics, clip);
            UiTestSupport.Invoke(timeline, "OnPaint", e);
        }
        var cache = UiTestSupport.Field<Dictionary<AnimationFrame, Bitmap>>(timeline, "_thumbnails");
        Paint(FrameTimeline.CellWidth);
        Assert.True(cache.ContainsKey(first));
        Assert.False(cache.ContainsKey(next));
        Paint(FrameTimeline.CellWidth + 1);
        Assert.True(cache.ContainsKey(next));
    });

    [Fact]
    public void DoubleZoomCheckerRetainsPhaseAcrossTextureBoundary() => UiTestSupport.RunInSta(() =>
    {
        using var canvas = new CanvasControl(new PixelGrid(83, 75));
        canvas.SetZoom(2);
        using var bitmap = new Bitmap(canvas.Width, canvas.Height);
        using var g = Graphics.FromImage(bitmap);
        canvas.PaintBuffered(g, new Rectangle(3, 5, 154, 137));
        for (int y = 5; y < 142; y++)
        for (int x = 3; x < 157; x++)
            Assert.Equal(((x / 2 + y / 2) & 1) == 0 ? 0xcc : 0xff, (int)bitmap.GetPixel(x, y).R);
    });
}
