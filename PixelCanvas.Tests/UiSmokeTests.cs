using System.Drawing;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows.Forms;
using PixelCanvas;
using Xunit;

namespace PixelCanvas.Tests;

/// <summary>
/// 交互式 WinForms 冒烟测试：在 STA 线程内创建窗体与控件，通过反射覆盖帧切换、独立撤销历史、
/// 播放定时器、批量绘画、组合工具、批量帧、洋葱皮、时间轴拖放、调色板与预设、双轴镜像、
/// 图层合成、参考图、填充/渐变镜像、选区、图层、视图与尺寸调整等界面路径。
/// 分组：只依赖「能创建窗体句柄」的用例标 Category=UiHost，随默认门禁进 CI；
/// 依赖真实 WinForms 定时器消息泵的用例标 Category=InteractiveUI，由 CI ui-probe 非阻塞测量，
/// 本机也可用 .\scripts\build-and-test.ps1 -Ui 或 --filter "Category=InteractiveUI" 执行。
/// </summary>
public class UiSmokeTests
{
    private const BindingFlags Flags = UiTestSupport.InstanceNonPublic;

    private static JsonNode J(object value) => JsonSerializer.SerializeToNode(value)!;

    private static JsonNode Data(JsonNode node) => node["data"]!;

    [Fact]
    [Trait("Category", "UiHost")]
    public void ReferenceControl_LoadsAndClearsSourcePath()
    {
        UiTestSupport.RunInSta(() =>
        {
            using var control = new CanvasControl(new PixelGrid(4, 4));
            control.SetReferenceImage(new Bitmap(4, 4), @"C:\test\reference.png");
            var info = J(control.ReferenceInfo());
            Assert.Equal(@"C:\test\reference.png", info["sourcePath"]!.GetValue<string>());

            control.SetReferenceImage(null);
            info = J(control.ReferenceInfo());
            Assert.Null(info["sourcePath"]);
        });
    }

    [Fact]
    [Trait("Category", "UiHost")]
    public void FrameHistory_SwitchFrameUndoAndRedo()
    {
        UiTestSupport.RunInSta(() =>
        {
            using var form = new MainForm(4, 4);
            form.CreateControl();

            UiTestSupport.Handle(form, new { action = "paint", arguments = new { pixels = new[] { new { x = 0, y = 0, color = "#FF0000" } } } });
            UiTestSupport.Invoke(form, "AddAnimationFrame", true);
            UiTestSupport.Handle(form, new { action = "paint", arguments = new { pixels = new[] { new { x = 0, y = 0, color = "#00FF00" } } } });

            UiTestSupport.Invoke(form, "SwitchFrame", 0);
            // 注意：SwitchFrame 会替换 _grid 指向的 Grid 对象，断言前必须重新取字段，不能缓存跨帧引用。
            Assert.Equal(Argb.FromRgb(0xFF0000), UiTestSupport.ActiveGrid(form).Get(0, 0));

            // 撤销按全局动作先后：最新一笔是帧 1 上的绿笔画，因此自动切回帧 1，并恢复成复制时的红色。
            UiTestSupport.Handle(form, new { action = "undo", arguments = new { } });
            Assert.Equal(1, UiTestSupport.Field<int>(form, "_activeFrame"));
            Assert.Equal(Argb.FromRgb(0xFF0000), UiTestSupport.ActiveGrid(form).Get(0, 0));

            // 重做该笔画，离线断言仍在帧 1 上。
            UiTestSupport.Handle(form, new { action = "redo", arguments = new { } });
            Assert.Equal(Argb.FromRgb(0x00FF00), UiTestSupport.ActiveGrid(form).Get(0, 0));
        });
    }

    [Fact]
    [Trait("Category", "UiHost")]
    public void Playback_AdvanceByElapsedSwitchesFrame()
    {
        UiTestSupport.RunInSta(() =>
        {
            using var form = new MainForm(4, 4);
            form.CreateControl();

            UiTestSupport.Handle(form, new { action = "paint", arguments = new { pixels = new[] { new { x = 0, y = 0, color = "#FF0000" } } } });
            UiTestSupport.Invoke(form, "AddAnimationFrame", true);
            UiTestSupport.Invoke(form, "SwitchFrame", 0);
            UiTestSupport.Invoke(form, "ToggleAnimation");
            Assert.True(UiTestSupport.Field<bool>(form, "_playing"));
            Assert.Equal(2, UiTestSupport.Field<List<AnimationFrame>>(form, "_frames").Count);
            Assert.Equal(0, UiTestSupport.Field<int>(form, "_activeFrame"));
            Assert.Equal(8, UiTestSupport.Field<int>(form, "_fps"));

            // 8 fps 下 elapsed=180ms 应前进 1 帧；直接注入耗时，不等待定时器消息。
            UiTestSupport.Invoke(form, "AdvancePlayback", 180L);
            Assert.Equal(1, UiTestSupport.Field<int>(form, "_activeFrame"));
            Assert.Equal(Argb.FromRgb(0xFF0000), UiTestSupport.ActiveGrid(form).Get(0, 0));

            UiTestSupport.Invoke(form, "AdvancePlayback", 0L);
            Assert.Equal(1, UiTestSupport.Field<int>(form, "_activeFrame"));

            UiTestSupport.Invoke(form, "ToggleAnimation");
            Assert.False(UiTestSupport.Field<bool>(form, "_playing"));
        });
    }

    [Fact]
    [Trait("Category", "InteractiveUI")]
    public void PlaybackTimer_AdvancesFrameOnRealMessagePump()
    {
        UiTestSupport.RunInSta(() =>
        {
            using var form = new MainForm(4, 4);
            form.CreateControl();

            UiTestSupport.Handle(form, new { action = "paint", arguments = new { pixels = new[] { new { x = 0, y = 0, color = "#FF0000" } } } });
            UiTestSupport.Invoke(form, "AddAnimationFrame", true);
            UiTestSupport.Invoke(form, "SwitchFrame", 0);

            // 1 fps 把等待窗口拉宽到 1 秒，避免 8 fps 下 180ms 边界抖动。
            UiTestSupport.Field<NumericUpDown>(form, "_fpsControl")!.Value = 1;
            UiTestSupport.Invoke(form, "ToggleAnimation");
            Assert.True(UiTestSupport.Field<bool>(form, "_playing"));
            Assert.Equal(0, UiTestSupport.Field<int>(form, "_activeFrame"));

            int ticks = 0;
            System.Windows.Forms.Timer timer = UiTestSupport.Field<System.Windows.Forms.Timer>(form, "_animationTimer");
            timer.Tick += (_, _) => ticks++;

            // 负向对照：只 Sleep 不泵消息，WinForms 定时器不应触发，帧号也不应变化。
            Thread.Sleep(1100);
            Assert.Equal(0, ticks);
            Assert.Equal(0, UiTestSupport.Field<int>(form, "_activeFrame"));

            // 正向对照：DoEvents 泵消息后 Timer.Tick 必须真实触发并切到下一帧。
            var deadline = DateTime.UtcNow.AddSeconds(4);
            while (UiTestSupport.Field<int>(form, "_activeFrame") == 0 && DateTime.UtcNow < deadline)
            {
                Thread.Sleep(20);
                Application.DoEvents();
            }
            Assert.True(ticks > 0, "消息泵运行后未触发 Timer.Tick。");
            Assert.Equal(1, UiTestSupport.Field<int>(form, "_activeFrame"));

            UiTestSupport.Invoke(form, "ToggleAnimation");
            Assert.False(UiTestSupport.Field<bool>(form, "_playing"));
        });
    }

    [Fact]
    [Trait("Category", "UiHost")]
    public void BatchPaint_RollsBackOnInvalid_AndSaveExportReportsPartial()
    {
        using var dir = new TempDir();
        UiTestSupport.RunInSta(() =>
        {
            using var form = new MainForm(4, 4);
            form.CreateControl();
            var grid = UiTestSupport.ActiveGrid(form);

            UiTestSupport.Handle(form, new
            {
                action = "batch_paint",
                arguments = new
                {
                    operations = new object[]
                    {
                        new { type = "paint", pixels = new[] { new { x = 0, y = 0, color = "#FF0000" } } },
                        new { type = "shape", shape = "line", x1 = 1, y1 = 0, x2 = 2, y2 = 0, color = "#00FF00" }
                    }
                }
            });
            Assert.Equal(Argb.FromRgb(0xFF0000), grid.Get(0, 0));
            Assert.Equal(Argb.FromRgb(0x00FF00), grid.Get(2, 0));

            var invalid = new
            {
                action = "batch_paint",
                arguments = new
                {
                    operations = new object[]
                    {
                        new { type = "fill", x = 0, y = 0, color = "#0000FF" },
                        new { type = "paint", pixels = new[] { new { x = 99, y = 0, color = "#000000" } } }
                    }
                }
            };
            var ex = Assert.Throws<TargetInvocationException>(() => UiTestSupport.Handle(form, invalid));
            Assert.IsType<ArgumentException>(UiTestSupport.Inner<ArgumentException>(ex));
            Assert.Equal(Argb.FromRgb(0xFF0000), grid.Get(0, 0));

            UiTestSupport.Handle(form, new { action = "undo", arguments = new { } });
            Assert.Equal(Argb.Transparent, grid.Get(0, 0));
            Assert.Equal(Argb.Transparent, grid.Get(2, 0));

            string saved = dir.File("batch-saved.pxproj"), png = Path.Combine(dir.Path, "batch.png");
            var save = J(UiTestSupport.Handle(form, new { action = "save_export", arguments = new { project_path = saved, png_path = png } }));
            Assert.True(File.Exists(saved));
            Assert.True(File.Exists(png));
            Assert.True(Data(save)["pngExported"]!.GetValue<bool>());

            string badPng = Path.Combine(dir.Path, "blocked-target.png");
            Directory.CreateDirectory(badPng);
            var partial = J(UiTestSupport.Handle(form, new { action = "save_export", arguments = new { png_path = badPng } }));
            Assert.True(Data(partial)["projectSaved"]!.GetValue<bool>());
            Assert.False(Data(partial)["pngExported"]!.GetValue<bool>());
        });
    }

    [Fact]
    [Trait("Category", "UiHost")]
    public void SaveCopyAndConflictingWrite_KeepTheCurrentProjectBoundAndDirty()
    {
        using var dir = new TempDir();
        UiTestSupport.RunInSta(() =>
        {
            using var form = new MainForm(4, 4);
            string original = dir.File("original.pxproj");
            UiTestSupport.Handle(form, new { action = "save_project", arguments = new { path = original } });
            UiTestSupport.Handle(form, new
            {
                action = "paint",
                arguments = new { pixels = new[] { new { x = 0, y = 0, color = "#FF0000" } } },
            });

            string copy = dir.File("copy.pxproj");
            UiTestSupport.Handle(form, new { action = "save_copy", arguments = new { path = copy } });
            Assert.Equal(original, UiTestSupport.Field<string>(form, "_projectPath"));
            Assert.True(UiTestSupport.Field<bool>(form, "_dirty"));
            var copied = ProjectFile.TryLoad(copy, out string error);
            Assert.True(copied is not null, error);
            Assert.Equal(Argb.FromRgb(0xFF0000), copied.Grid.Get(0, 0));

            string externallySaved = File.ReadAllText(original) + Environment.NewLine;
            File.WriteAllText(original, externallySaved);
            var conflict = Assert.Throws<TargetInvocationException>(() =>
                UiTestSupport.Handle(form, new { action = "save_project", arguments = new { } }));
            Assert.IsType<IOException>(UiTestSupport.Inner<IOException>(conflict));
            Assert.Equal(externallySaved, File.ReadAllText(original));
            Assert.Equal(original, UiTestSupport.Field<string>(form, "_projectPath"));
            Assert.True(UiTestSupport.Field<bool>(form, "_dirty"));
        });
    }

    [Fact]
    [Trait("Category", "UiHost")]
    public void CreateArtwork_SavesLayers_ReuseAndFailureStage()
    {
        using var dir = new TempDir();
        UiTestSupport.RunInSta(() =>
        {
            using var form = new MainForm(4, 4);
            form.CreateControl();

            var reuse = J(UiTestSupport.Handle(form, new { action = "reuse_info", arguments = new { } }));
            Assert.True(Data(reuse)["reusable"]!.GetValue<bool>());

            string artPath = dir.File("artwork.pxproj");
            var artArgs = new
            {
                width = 4,
                height = 4,
                layers = new[] { "背景", "主体" },
                operations = new object[]
                {
                    new { type = "fill", layer = 0, x = 0, y = 0, color = "#FF0000" },
                    new { type = "paint", layer = 1, pixels = new[] { new { x = 1, y = 1, color = "#00FF00" } } }
                },
                project_path = artPath
            };
            var art = J(UiTestSupport.Handle(form, new { action = "create_artwork", arguments = artArgs }));
            var project = ProjectFile.TryLoad(artPath, out _);
            Assert.Equal("saved", Data(art)["completedStage"]!.GetValue<string>());
            Assert.NotNull(project);
            Assert.Equal(2, project!.Layers.Count);
            Assert.Equal("背景", project.Layers[0].Name);
            Assert.Equal(Argb.FromRgb(0x00FF00), project.Layers[1].Grid.Get(1, 1));

            reuse = J(UiTestSupport.Handle(form, new { action = "reuse_info", arguments = new { } }));
            Assert.False(Data(reuse)["reusable"]!.GetValue<bool>());

            using var failedForm = new MainForm(4, 4);
            failedForm.CreateControl();
            var failedArgs = new
            {
                width = 4,
                height = 4,
                layers = new[] { "底层", "顶层" },
                operations = new object[] { new { type = "paint", layer = 1, pixels = new[] { new { x = 99, y = 0, color = "#FF0000" } } } },
                project_path = dir.File("should-not-exist.pxproj")
            };
            var failed = J(UiTestSupport.Handle(failedForm, new { action = "create_artwork", arguments = failedArgs }));
            Assert.Equal("layers_created", Data(failed)["completedStage"]!.GetValue<string>());
            Assert.False(File.Exists(failedArgs.project_path));
        });
    }

    [Fact]
    [Trait("Category", "UiHost")]
    public void AnimationFrames_OnionSkin_ReorderAndTimelineDrag()
    {
        using var dir = new TempDir();
        UiTestSupport.RunInSta(() =>
        {
            using var form = new MainForm(4, 4);
            form.CreateControl();

            UiTestSupport.Handle(form, new { action = "paint", arguments = new { pixels = new[] { new { x = 0, y = 0, color = "#FF0000" } } } });
            var preview = Data(J(UiTestSupport.Handle(form, new { action = "preview", arguments = new { } })));
            using (var buffer = new MemoryStream(Convert.FromBase64String(preview["imageBase64"]!.GetValue<string>())))
            using (var image = new Bitmap(buffer))
            {
                Assert.Equal(Argb.FromRgb(0xFF0000), image.GetPixel(0, 0).ToArgb());
                Assert.Equal(0, image.GetPixel(3, 3).A);
            }

            UiTestSupport.Handle(form, new
            {
                action = "batch_frames",
                arguments = new
                {
                    fps = 12,
                    frames = new object[]
                    {
                        new { copy = true, operations = new[] { new { type = "paint", pixels = new[] { new { x = 1, y = 0, color = "#00FF00" } } } } },
                        new { copy = true, operations = new[] { new { type = "paint", pixels = new[] { new { x = 2, y = 0, color = "#0000FF" } } } } }
                    }
                }
            });
            var frames = UiTestSupport.Field<List<AnimationFrame>>(form, "_frames");
            Assert.Equal(3, frames.Count);
            Assert.Equal(Argb.FromRgb(0xFF0000), frames[1].Layers[0].Grid.Get(0, 0));
            Assert.Equal(Argb.FromRgb(0x00FF00), frames[2].Layers[0].Grid.Get(1, 0));
            Assert.Equal(Argb.FromRgb(0x0000FF), frames[2].Layers[0].Grid.Get(2, 0));

            var badFrames = new
            {
                action = "batch_frames",
                arguments = new
                {
                    fps = 20,
                    frames = new object[]
                    {
                        new { copy = true },
                        new { operations = new[] { new { type = "paint", pixels = new[] { new { x = 99, y = 0, color = "#FF0000" } } } } }
                    }
                }
            };
            var ex = Assert.Throws<TargetInvocationException>(() => UiTestSupport.Handle(form, badFrames));
            Assert.IsType<ArgumentException>(UiTestSupport.Inner<ArgumentException>(ex));
            Assert.Equal(3, frames.Count);
            Assert.Equal(12, UiTestSupport.Field<int>(form, "_fps"));

            var onion = (CheckBox)UiTestSupport.Field<CheckBox>(form, "_onionCheck")!;
            var onionResult = Data(J(UiTestSupport.Handle(form, new { action = "onion_skin", arguments = new { enabled = true } })));
            Assert.True(onion.Checked);
            Assert.True(onionResult["onionEnabled"]!.GetValue<bool>());
            Assert.True(onionResult["onionVisible"]!.GetValue<bool>());

            var canvas = UiTestSupport.Field<CanvasControl>(form, "_canvas");
            Assert.NotNull(UiTestSupport.Field<object?>(canvas, "_onionPrevious"));
            Assert.Equal(0, canvas.NativeBitmap.GetPixel(3, 3).A);

            var chosenFrame = frames[2];
            UiTestSupport.Handle(form, new { action = "move_frame", arguments = new { frame = 2, target_index = 0 } });
            Assert.Same(chosenFrame, frames[0]);
            Assert.Equal(0, UiTestSupport.Field<int>(form, "_activeFrame"));

            string reorderedPath = dir.File("reordered.pxproj");
            UiTestSupport.Handle(form, new { action = "save_project", arguments = new { path = reorderedPath } });
            var reordered = ProjectFile.TryLoad(reorderedPath, out _);
            Assert.NotNull(reordered);
            Assert.Equal(Argb.FromRgb(0x0000FF), reordered!.Frames[0].Layers[0].Grid.Get(2, 0));

            UiTestSupport.Invoke(form, "ToggleAnimation");
            Assert.Null(UiTestSupport.Field<object?>(canvas, "_onionNext"));
            var playingInfo = Data(J(UiTestSupport.Handle(form, new { action = "info", arguments = new { } })));
            Assert.True(playingInfo["onionEnabled"]!.GetValue<bool>());
            Assert.False(playingInfo["onionVisible"]!.GetValue<bool>());

            var playingEx = Assert.Throws<TargetInvocationException>(() =>
                UiTestSupport.Handle(form, new { action = "move_frame", arguments = new { frame = 0, target_index = 1 } }));
            Assert.IsType<InvalidOperationException>(UiTestSupport.Inner<InvalidOperationException>(playingEx));

            UiTestSupport.Invoke(form, "ToggleAnimation");
            var timeline = UiTestSupport.Field<Control>(form, "_timeline");
            timeline.CreateControl();
            timeline.GetType().GetMethod("OnMouseDown", Flags)!.Invoke(timeline, new object[] { new MouseEventArgs(MouseButtons.Left, 1, 10, 10, 0) });
            timeline.GetType().GetMethod("OnMouseUp", Flags)!.Invoke(timeline, new object[] { new MouseEventArgs(MouseButtons.Left, 1, 170, 10, 0) });
            Assert.Same(chosenFrame, frames[2]);
        });
    }

    [Fact]
    [Trait("Category", "UiHost")]
    public void Palette_ReplaceSaveLoad_AndPresetLifecycle()
    {
        using var dir = new TempDir();
        UiTestSupport.RunInSta(() =>
        {
            using var form = new MainForm(4, 4);
            form.CreateControl();
            var grid = UiTestSupport.ActiveGrid(form);

            UiTestSupport.Handle(form, new { action = "paint", arguments = new { pixels = new[] { new { x = 0, y = 0, color = "#FF0000" }, new { x = 1, y = 0, color = "#FF0000" } } } });
            var replaced = J(UiTestSupport.Handle(form, new { action = "replace_color", arguments = new { from_color = "#FF0000", to_color = "#00FF00" } }));
            Assert.Equal(2, Data(replaced)["replaced"]!.GetValue<int>());
            Assert.Equal(Argb.FromRgb(0x00FF00), grid.Get(1, 0));

            UiTestSupport.Handle(form, new { action = "undo", arguments = new { } });
            Assert.Equal(Argb.FromRgb(0xFF0000), grid.Get(0, 0));
            Assert.Equal(Argb.FromRgb(0xFF0000), grid.Get(1, 0));

            UiTestSupport.Handle(form, new { action = "palette_set", arguments = new { colors = new[] { "#123456", "ABCDEF" } } });
            string palettePath = Path.Combine(dir.Path, "palette.pxpal");
            UiTestSupport.Handle(form, new { action = "palette_save", arguments = new { path = palettePath } });
            UiTestSupport.Handle(form, new { action = "palette_set", arguments = new { colors = new[] { "#000000" } } });
            UiTestSupport.Handle(form, new { action = "palette_load", arguments = new { path = palettePath } });
            var paletteResult = J(UiTestSupport.Handle(form, new { action = "palette_get", arguments = new { } }));
            Assert.Contains("#123456", paletteResult.ToJsonString());
            Assert.Contains("#ABCDEF", paletteResult.ToJsonString());

            string invalidPalette = Path.Combine(dir.Path, "broken.pxpal");
            File.WriteAllText(invalidPalette, "{\"format\":\"pixelcanvas-palette\",\"version\":1,\"colors\":[\"bad\"]}");
            var badEx = Assert.Throws<TargetInvocationException>(() =>
                UiTestSupport.Handle(form, new { action = "palette_load", arguments = new { path = invalidPalette } }));
            Assert.IsType<ArgumentException>(UiTestSupport.Inner<ArgumentException>(badEx));
            Assert.Contains("#123456", J(UiTestSupport.Handle(form, new { action = "palette_get", arguments = new { } })).ToJsonString());

            string? oldPresetDir = Environment.GetEnvironmentVariable("PIXELCANVAS_PRESET_DIR");
            string? oldOutputDir = Environment.GetEnvironmentVariable("PIXELCANVAS_OUTPUT_DIR");
            try
            {
                Environment.SetEnvironmentVariable("PIXELCANVAS_PRESET_DIR", dir.Path);
                Environment.SetEnvironmentVariable("PIXELCANVAS_OUTPUT_DIR", dir.Path);
                UiTestSupport.Handle(form, new { action = "presets_put", arguments = new { name = "test", format = "gif", scale = 2, fps = 12, columns = 2, directory = "" } });
                var dup = Assert.Throws<TargetInvocationException>(() =>
                    UiTestSupport.Handle(form, new { action = "presets_put", arguments = new { name = "test", format = "png" } }));
                Assert.IsType<IOException>(UiTestSupport.Inner<IOException>(dup));

                var exported = Data(J(UiTestSupport.Handle(form, new { action = "export_preset", arguments = new { name = "test" } })));
                string exportedPath = exported["path"]!.GetValue<string>();
                Assert.True(File.Exists(exportedPath));
                Assert.Equal(".gif", Path.GetExtension(exportedPath));
                Assert.Equal(12, exported["fps"]!.GetValue<int>());
                Assert.Equal(8, UiTestSupport.Field<int>(form, "_fps"));

                UiTestSupport.Handle(form, new { action = "presets_put", arguments = new { name = "layout", format = "sheet", metadata = true } });
                var sheet = Data(J(UiTestSupport.Handle(form, new { action = "export_preset", arguments = new { name = "layout" } })));
                string sidecar = sheet["metadataPath"]!.GetValue<string>();
                Assert.Equal(sheet["path"]!.GetValue<string>() + ".json", sidecar);
                Assert.True(File.Exists(sidecar));

                Assert.Contains("test", J(UiTestSupport.Handle(form, new { action = "presets_list", arguments = new { } })).ToJsonString());
                var deleteConfirm = Assert.Throws<TargetInvocationException>(() =>
                    UiTestSupport.Handle(form, new { action = "presets_delete", arguments = new { name = "test", confirm = false } }));
                Assert.IsType<ArgumentException>(UiTestSupport.Inner<ArgumentException>(deleteConfirm));
                UiTestSupport.Handle(form, new { action = "presets_delete", arguments = new { name = "test", confirm = true } });
                Assert.DoesNotContain("test", J(UiTestSupport.Handle(form, new { action = "presets_list", arguments = new { } })).ToJsonString());
            }
            finally
            {
                Environment.SetEnvironmentVariable("PIXELCANVAS_PRESET_DIR", oldPresetDir);
                Environment.SetEnvironmentVariable("PIXELCANVAS_OUTPUT_DIR", oldOutputDir);
            }
        });
    }

    [Fact]
    [Trait("Category", "UiHost")]
    public void Mirror_LayerComposite_AndReferenceImage()
    {
        using var dir = new TempDir();
        UiTestSupport.RunInSta(() =>
        {
            using var form = new MainForm(5, 5);
            form.CreateControl();
            var grid = UiTestSupport.ActiveGrid(form);

            UiTestSupport.Handle(form, new { action = "paint", arguments = new { mirror_h = true, mirror_v = true, pixels = new[] { new { x = 0, y = 1, color = "#FF0000" } } } });
            Assert.Equal(Argb.FromRgb(0xFF0000), grid.Get(0, 1));
            Assert.Equal(Argb.FromRgb(0xFF0000), grid.Get(4, 1));
            Assert.Equal(Argb.FromRgb(0xFF0000), grid.Get(0, 3));
            Assert.Equal(Argb.FromRgb(0xFF0000), grid.Get(4, 3));

            UiTestSupport.Handle(form, new { action = "undo", arguments = new { } });
            Assert.Equal(Argb.Transparent, grid.Get(4, 3));

            UiTestSupport.Handle(form, new { action = "shape", arguments = new { shape = "line", x1 = 0, y1 = 0, x2 = 1, y2 = 0, color = "#FF0000", mirror_h = true } });
            Assert.Equal(Argb.FromRgb(0xFF0000), grid.Get(4, 0));

            UiTestSupport.Handle(form, new { action = "add_layer", arguments = new { } });
            UiTestSupport.Handle(form, new { action = "paint", arguments = new { pixels = new[] { new { x = 0, y = 0, color = "#00FF00" } } } });
            var composite = Data(J(UiTestSupport.Handle(form, new { action = "read_composite", arguments = new { x = 0, y = 0 } })));
            Assert.Equal("#00FF00", composite["color"]!.GetValue<string>());

            UiTestSupport.Handle(form, new { action = "layer_visibility", arguments = new { layer = 1, visible = false } });
            composite = Data(J(UiTestSupport.Handle(form, new { action = "read_composite", arguments = new { x = 0, y = 0 } })));
            Assert.Equal("#FF0000", composite["color"]!.GetValue<string>());

            string reference = Path.Combine(dir.Path, "reference.png");
            using (var image = new Bitmap(3, 2)) image.Save(reference);
            UiTestSupport.Handle(form, new { action = "reference_load", arguments = new { path = reference } });
            var referenceState = Data(J(UiTestSupport.Handle(form, new { action = "reference_settings", arguments = new { visible = false, opacity = 70 } })));
            Assert.True(referenceState["loaded"]!.GetValue<bool>());
            Assert.False(referenceState["visible"]!.GetValue<bool>());
            Assert.True(Math.Abs(referenceState["opacity"]!.GetValue<float>() - 0.7f) < 0.001f);

            var missing = Assert.Throws<TargetInvocationException>(() =>
                UiTestSupport.Handle(form, new { action = "reference_load", arguments = new { path = Path.Combine(dir.Path, "missing.png") } }));
            Assert.IsAssignableFrom<IOException>(missing.InnerException);
            referenceState = Data(J(UiTestSupport.Handle(form, new { action = "reference_info", arguments = new { } })));
            Assert.True(referenceState["loaded"]!.GetValue<bool>());

            UiTestSupport.Handle(form, new { action = "reference_clear", arguments = new { } });
        });
    }

    [Fact]
    [Trait("Category", "UiHost")]
    public void FillAndGradient_MirrorDirection()
    {
        UiTestSupport.RunInSta(() =>
        {
            using var form = new MainForm(5, 5);
            form.CreateControl();
            var grid = UiTestSupport.ActiveGrid(form);

            UiTestSupport.Handle(form, new { action = "shape", arguments = new { shape = "line", x1 = 2, y1 = 0, x2 = 2, y2 = 4, color = "#000000" } });
            UiTestSupport.Handle(form, new { action = "fill", arguments = new { x = 0, y = 0, color = "#FF0000", mirror_h = true } });
            Assert.Equal(Argb.FromRgb(0xFF0000), grid.Get(4, 0));

            UiTestSupport.Handle(form, new { action = "undo", arguments = new { } });
            UiTestSupport.Handle(form, new { action = "gradient", arguments = new { x = 0, y = 0, end_x = 1, end_y = 0, start_color = "#FF0000", end_color = "#0000FF", mirror_h = true } });
            Assert.Equal(Argb.FromRgb(0xFF0000), grid.Get(4, 0));
            Assert.Equal(Argb.FromRgb(0x0000FF), grid.Get(3, 0));
        });
    }

    [Fact]
    [Trait("Category", "UiHost")]
    public void Selection_Layer_View_AndResize()
    {
        using var dir = new TempDir();
        UiTestSupport.RunInSta(() =>
        {
            using var form = new MainForm(5, 5);
            form.CreateControl();

            string? priorRoot = Environment.GetEnvironmentVariable("PIXELCANVAS_OUTPUT_DIR");
            Environment.SetEnvironmentVariable("PIXELCANVAS_OUTPUT_DIR", dir.Path);
            try
            {
                string PathFor(object request) => Data(J(UiTestSupport.Handle(form, request)))["path"]!.GetValue<string>();
                string sheet = PathFor(new { action = "export_sprite_sheet", arguments = new { } });
                string canvasPng = PathFor(new { action = "export", arguments = new { } });
                string gif = PathFor(new { action = "export_gif", arguments = new { } });
                UiTestSupport.Handle(form, new { action = "add_frame", arguments = new { } });
                string project = PathFor(new { action = "save_copy", arguments = new { } });
                Assert.Equal(Path.Combine(dir.Path, "动画"), Path.GetDirectoryName(sheet));
                Assert.Equal(Path.Combine(dir.Path, "PNG"), Path.GetDirectoryName(canvasPng));
                Assert.Equal(Path.Combine(dir.Path, "动画"), Path.GetDirectoryName(gif));
                Assert.Equal(Path.Combine(dir.Path, "工程"), Path.GetDirectoryName(project));

                string explicitPng = Path.Combine(dir.Path, "画布显式", "嵌套", "图片.png");
                Assert.Equal(explicitPng, PathFor(new { action = "export", arguments = new { path = explicitPng } }));
                Assert.True(File.Exists(explicitPng));
                string explicitProject = Path.Combine(dir.Path, "画布工程", "嵌套", "新建.pxproj");
                Assert.Equal(explicitProject, PathFor(new { action = "save_project", arguments = new { path = explicitProject } }));
                Assert.True(File.Exists(explicitProject));
            }
            finally
            {
                Environment.SetEnvironmentVariable("PIXELCANVAS_OUTPUT_DIR", priorRoot);
            }

            UiTestSupport.Handle(form, new { action = "paint", arguments = new { pixels = new[] { new { x = 0, y = 0, color = "#123456" } } } });
            UiTestSupport.Handle(form, new { action = "selection_set", arguments = new { x = 0, y = 0, width = 1, height = 1 } });
            UiTestSupport.Handle(form, new { action = "selection_copy", arguments = new { } });
            var pasted = Data(J(UiTestSupport.Handle(form, new { action = "selection_paste", arguments = new { } })));
            Assert.True(pasted["changed"]!.GetValue<bool>());
            // add_frame 已切换过帧，_grid 指向新帧网格；断言前重新取字段，不能缓存旧引用。
            Assert.Equal(Argb.FromRgb(0x123456), UiTestSupport.ActiveGrid(form).Get(1, 1));

            var clearConfirm = Assert.Throws<TargetInvocationException>(() =>
                UiTestSupport.Handle(form, new { action = "clear_layer", arguments = new { confirm = false } }));
            Assert.IsType<ArgumentException>(UiTestSupport.Inner<ArgumentException>(clearConfirm));
            UiTestSupport.Handle(form, new { action = "clear_layer", arguments = new { confirm = true } });
            UiTestSupport.Handle(form, new { action = "undo", arguments = new { } });
            Assert.Equal(Argb.FromRgb(0x123456), UiTestSupport.ActiveGrid(form).Get(1, 1));

            UiTestSupport.Handle(form, new { action = "add_layer", arguments = new { } });
            var selected = Data(J(UiTestSupport.Handle(form, new { action = "select_layer", arguments = new { layer = 0 } })));
            Assert.Equal(0, selected["activeLayer"]!.GetValue<int>());

            var options = Data(J(UiTestSupport.Handle(form, new { action = "draw_options_set", arguments = new { tool = "line", color = "#FF0000", brush_size = 3, mirror_h = true } })));
            Assert.Equal("line", options["tool"]!.GetValue<string>());
            Assert.True(options["mirrorH"]!.GetValue<bool>());

            var view = Data(J(UiTestSupport.Handle(form, new { action = "view_set", arguments = new { zoom = 3, grid = false, placement = "center" } })));
            Assert.Equal(3, view["zoom"]!.GetValue<int>());
            Assert.False(view["grid"]!.GetValue<bool>());

            var resizeConfirm = Assert.Throws<TargetInvocationException>(() =>
                UiTestSupport.Handle(form, new { action = "resize", arguments = new { width = 8, height = 8, confirm = false } }));
            Assert.IsType<ArgumentException>(UiTestSupport.Inner<ArgumentException>(resizeConfirm));
            Assert.Equal(Argb.FromRgb(0x123456), UiTestSupport.ActiveGrid(form).Get(0, 0));

            var resized = Data(J(UiTestSupport.Handle(form, new { action = "resize", arguments = new { width = 8, height = 8, confirm = true } })));
            Assert.Equal(8, resized["canvas"]!["width"]!.GetValue<int>());
            Assert.Equal(1, resized["canvas"]!["frameCount"]!.GetValue<int>());
        });
    }

    [Fact]
    [Trait("Category", "UiHost")]
    public void SelectionTransform_McpFlipsRotatesScalesAndValidates()
    {
        UiTestSupport.RunInSta(() =>
        {
            using var form = new MainForm(8, 8);
            form.CreateControl();

            // 无选区时拒绝
            var noSelection = Assert.Throws<TargetInvocationException>(() =>
                UiTestSupport.Handle(form, new { action = "selection_transform", arguments = new { operation = "flip_h" } }));
            Assert.IsType<InvalidOperationException>(UiTestSupport.Inner<InvalidOperationException>(noSelection));

            UiTestSupport.Handle(form, new
            {
                action = "paint",
                arguments = new
                {
                    pixels = new[]
                    {
                        new { x = 2, y = 2, color = "#FF0000" },
                        new { x = 3, y = 2, color = "#00FF00" },
                    }
                }
            });
            UiTestSupport.Handle(form, new { action = "selection_set", arguments = new { x = 2, y = 2, width = 2, height = 2 } });

            var flip = Data(J(UiTestSupport.Handle(form, new { action = "selection_transform", arguments = new { operation = "flip_h" } })));
            Assert.True(flip["changed"]!.GetValue<bool>());
            var grid = UiTestSupport.ActiveGrid(form);
            Assert.Equal(Argb.FromRgb(0x00FF00), grid.Get(2, 2));
            Assert.Equal(Argb.FromRgb(0xFF0000), grid.Get(3, 2));

            var rotate = Data(J(UiTestSupport.Handle(form, new { action = "selection_transform", arguments = new { operation = "rotate_cw" } })));
            Assert.True(rotate["changed"]!.GetValue<bool>());
            Assert.Equal(Argb.FromRgb(0xFF0000), grid.Get(3, 3));

            var scaled = Data(J(UiTestSupport.Handle(form, new { action = "selection_transform", arguments = new { operation = "scale", width = 4, height = 4 } })));
            Assert.True(scaled["changed"]!.GetValue<bool>());
            Assert.Equal(4, scaled["selection"]!["bounds"]!["width"]!.GetValue<int>());
            Assert.Equal(4, scaled["selection"]!["bounds"]!["height"]!.GetValue<int>());

            // scale 缺宽高或超范围时报错
            var badScale = Assert.Throws<TargetInvocationException>(() =>
                UiTestSupport.Handle(form, new { action = "selection_transform", arguments = new { operation = "scale", width = 4 } }));
            Assert.IsType<ArgumentException>(UiTestSupport.Inner<ArgumentException>(badScale));

            var outOfRange = Assert.Throws<TargetInvocationException>(() =>
                UiTestSupport.Handle(form, new { action = "selection_transform", arguments = new { operation = "scale", width = 9, height = 2 } }));
            Assert.IsType<ArgumentException>(UiTestSupport.Inner<ArgumentException>(outOfRange));

            // 撤销回到 rotate_cw 之前 -> flip_h -> 原始状态
            UiTestSupport.Handle(form, new { action = "undo", arguments = new { } });
            UiTestSupport.Handle(form, new { action = "undo", arguments = new { } });
            UiTestSupport.Handle(form, new { action = "undo", arguments = new { } });
            Assert.Equal(Argb.FromRgb(0xFF0000), grid.Get(2, 2));
            Assert.Equal(Argb.FromRgb(0x00FF00), grid.Get(3, 2));
        });
    }

    [Fact]
    [Trait("Category", "UiHost")]
    public void LayerOps_McpRenameDuplicateMergeDownAndUndo()
    {
        UiTestSupport.RunInSta(() =>
        {
            using var form = new MainForm(6, 6);
            form.CreateControl();

            UiTestSupport.Handle(form, new { action = "paint", arguments = new { pixels = new[] { new { x = 0, y = 0, color = "#FF0000" } } } });

            var renamed = Data(J(UiTestSupport.Handle(form, new { action = "rename_layer", arguments = new { name = "  背景层  " } })));
            Assert.True(renamed["changed"]!.GetValue<bool>());
            Assert.Equal("背景层", renamed["canvas"]!["layers"]![0]!["name"]!.GetValue<string>());

            var badName = Assert.Throws<TargetInvocationException>(() =>
                UiTestSupport.Handle(form, new { action = "rename_layer", arguments = new { name = "   " } }));
            Assert.IsType<ArgumentException>(UiTestSupport.Inner<ArgumentException>(badName));

            var duplicated = Data(J(UiTestSupport.Handle(form, new { action = "duplicate_layer", arguments = new { } })));
            Assert.True(duplicated["changed"]!.GetValue<bool>());
            Assert.Equal(1, duplicated["layer"]!.GetValue<int>());
            Assert.Equal(2, duplicated["canvas"]!["layers"]!.AsArray().Count);

            UiTestSupport.Handle(form, new { action = "paint", arguments = new { pixels = new[] { new { x = 1, y = 1, color = "#00FF00" } } } });

            // 隐藏底层时不能向下合并
            UiTestSupport.Handle(form, new { action = "layer_visibility", arguments = new { layer = 0, visible = false } });
            var hiddenMerge = Assert.Throws<TargetInvocationException>(() =>
                UiTestSupport.Handle(form, new { action = "merge_layer_down", arguments = new { layer = 1 } }));
            Assert.IsType<InvalidOperationException>(UiTestSupport.Inner<InvalidOperationException>(hiddenMerge));
            UiTestSupport.Handle(form, new { action = "layer_visibility", arguments = new { layer = 0, visible = true } });

            var merged = Data(J(UiTestSupport.Handle(form, new { action = "merge_layer_down", arguments = new { layer = 1 } })));
            Assert.True(merged["changed"]!.GetValue<bool>());
            Assert.Equal(0, merged["layer"]!.GetValue<int>());
            var layers = UiTestSupport.CurrentFrame(form).Layers;
            Assert.Single(layers);
            Assert.Equal(Argb.FromRgb(0xFF0000), layers[0].Grid.Get(0, 0));
            Assert.Equal(Argb.FromRgb(0x00FF00), layers[0].Grid.Get(1, 1));

            // 底层不能再向下合并
            var bottomMerge = Assert.Throws<TargetInvocationException>(() =>
                UiTestSupport.Handle(form, new { action = "merge_layer_down", arguments = new { layer = 0 } }));
            Assert.IsType<InvalidOperationException>(UiTestSupport.Inner<InvalidOperationException>(bottomMerge));

            // 撤销合并后恢复为 2 层且底层不含 (1,1) 的绿色像素
            UiTestSupport.Handle(form, new { action = "undo", arguments = new { } });
            layers = UiTestSupport.CurrentFrame(form).Layers;
            Assert.Equal(2, layers.Count);
            Assert.Equal(Argb.FromRgb(0xFF0000), layers[0].Grid.Get(0, 0));
            Assert.Equal(Argb.Transparent, layers[0].Grid.Get(1, 1));
            Assert.Equal(Argb.FromRgb(0x00FF00), layers[1].Grid.Get(1, 1));
        });
    }

    [Fact]
    [Trait("Category", "UiHost")]
    public void CanvasResize_PreservesContentAcrossFramesAndLayers_WithFullUndoRedo()
    {
        UiTestSupport.RunInSta(() =>
        {
            using var form = new MainForm(4, 4);
            form.CreateControl();

            // 图层 0：绘制并重命名；图层 1：绘制并隐藏
            UiTestSupport.Handle(form, new { action = "rename_layer", arguments = new { layer = 0, name = "底图" } });
            UiTestSupport.Handle(form, new { action = "paint", arguments = new { layer = 0, pixels = new[] { new { x = 0, y = 0, color = "#FF0000" } } } });
            UiTestSupport.Handle(form, new { action = "add_layer", arguments = new { } });
            UiTestSupport.Handle(form, new { action = "rename_layer", arguments = new { layer = 1, name = "高光" } });
            UiTestSupport.Handle(form, new { action = "paint", arguments = new { layer = 1, pixels = new[] { new { x = 3, y = 3, color = "#00FF00" } } } });
            UiTestSupport.Handle(form, new { action = "layer_visibility", arguments = new { layer = 1, visible = false } });

            // 第 2 帧：保留结构并画一个不同坐标的像素，随后切回第 0 帧
            UiTestSupport.Handle(form, new { action = "add_frame", arguments = new { copy = false } });
            UiTestSupport.Handle(form, new { action = "paint", arguments = new { pixels = new[] { new { x = 2, y = 1, color = "#0000FF" } } } });
            UiTestSupport.Handle(form, new { action = "select_frame", arguments = new { frame = 0 } });

            // 非法参数拒绝且不改变画布
            var badAnchorWithoutPreserve = Assert.Throws<TargetInvocationException>(() =>
                UiTestSupport.Handle(form, new { action = "resize", arguments = new { width = 8, height = 8, anchor = "center" } }));
            Assert.IsType<ArgumentException>(UiTestSupport.Inner<ArgumentException>(badAnchorWithoutPreserve));

            var badConflict = Assert.Throws<TargetInvocationException>(() =>
                UiTestSupport.Handle(form, new { action = "resize", arguments = new { width = 8, height = 8, preserve_content = true, anchor = "center", offset_x = 1, offset_y = 1 } }));
            Assert.IsType<ArgumentException>(UiTestSupport.Inner<ArgumentException>(badConflict));

            var badHalfOffset = Assert.Throws<TargetInvocationException>(() =>
                UiTestSupport.Handle(form, new { action = "resize", arguments = new { width = 8, height = 8, preserve_content = true, offset_x = 1 } }));
            Assert.IsType<ArgumentException>(UiTestSupport.Inner<ArgumentException>(badHalfOffset));

            var badBounds = Assert.Throws<TargetInvocationException>(() =>
                UiTestSupport.Handle(form, new { action = "resize", arguments = new { width = 2, height = 8, preserve_content = true } }));
            Assert.IsType<ArgumentException>(UiTestSupport.Inner<ArgumentException>(badBounds));

            // 选定当前第 0 帧第 0 层再画一笔，用于测试 3 步 undo/redo 串联
            UiTestSupport.Handle(form, new { action = "select_layer", arguments = new { layer = 0 } });
            UiTestSupport.Handle(form, new { action = "paint", arguments = new { layer = 0, pixels = new[] { new { x = 1, y = 1, color = "#FFFF00" } } } });

            // 无损扩边到 8x8（居中偏移 (2, 2)）
            var expanded = Data(J(UiTestSupport.Handle(form, new { action = "resize", arguments = new { width = 8, height = 8, preserve_content = true, anchor = "center" } })));
            Assert.True(expanded["changed"]!.GetValue<bool>());
            Assert.True(expanded["preserved"]!.GetValue<bool>());
            Assert.Equal(2, expanded["offsetX"]!.GetValue<int>());
            Assert.Equal(2, expanded["offsetY"]!.GetValue<int>());
            Assert.Equal(8, expanded["canvas"]!["width"]!.GetValue<int>());
            Assert.Equal(8, expanded["canvas"]!["height"]!.GetValue<int>());
            Assert.Equal(2, expanded["canvas"]!["frameCount"]!.GetValue<int>());

            // 同步下拉框、标签、CanvasControl 尺寸与脏状态
            var sizeCombo = UiTestSupport.Field<ComboBox>(form, "_sizeCombo");
            var sizeLabel = UiTestSupport.Field<Label>(form, "_sizeLabel");
            var canvas = UiTestSupport.Field<CanvasControl>(form, "_canvas");
            Assert.Equal(0, sizeCombo.SelectedIndex); // PresetSizes[0] == 8
            Assert.Contains("8×8", sizeLabel.Text);
            Assert.Equal(8 * canvas.Zoom, canvas.Width);
            Assert.True(UiTestSupport.Field<bool>(form, "_dirty"));

            // 验证两帧与各层保留内容及元数据
            var frames = UiTestSupport.Field<List<AnimationFrame>>(form, "_frames");
            Assert.Equal("底图", frames[0].Layers[0].Name);
            Assert.Equal("高光", frames[0].Layers[1].Name);
            Assert.False(frames[0].Layers[1].Visible);
            Assert.Equal(Argb.FromRgb(0xFF0000), frames[0].Layers[0].Grid.Get(2, 2));
            Assert.Equal(Argb.FromRgb(0xFFFF00), frames[0].Layers[0].Grid.Get(3, 3));
            Assert.Equal(Argb.FromRgb(0x00FF00), frames[0].Layers[1].Grid.Get(5, 5));
            Assert.Equal(Argb.FromRgb(0x0000FF), frames[1].Layers[0].Grid.Get(4, 3));

            // 扩边后再画一笔新像素
            UiTestSupport.Handle(form, new { action = "paint", arguments = new { layer = 0, pixels = new[] { new { x = 0, y = 0, color = "#FF00FF" } } } });
            Assert.Equal(Argb.FromRgb(0xFF00FF), UiTestSupport.ActiveGrid(form).Get(0, 0));

            // Undo 1：撤销扩边后的新笔画
            UiTestSupport.Handle(form, new { action = "undo", arguments = new { } });
            Assert.Equal(Argb.Transparent, UiTestSupport.ActiveGrid(form).Get(0, 0));
            Assert.Equal(8, UiTestSupport.ActiveGrid(form).Width);

            // Undo 2：撤销扩边，恢复 4x4 与原坐标
            UiTestSupport.Handle(form, new { action = "undo", arguments = new { } });
            var gridAfterUndoResize = UiTestSupport.ActiveGrid(form);
            Assert.Equal(4, gridAfterUndoResize.Width);
            Assert.Equal(4, gridAfterUndoResize.Height);
            Assert.Equal(-1, sizeCombo.SelectedIndex); // 4 不在预设中
            Assert.Contains("4×4", sizeLabel.Text);
            Assert.Equal(4 * canvas.Zoom, canvas.Width);
            Assert.Equal(Argb.FromRgb(0xFF0000), gridAfterUndoResize.Get(0, 0));
            Assert.Equal(Argb.FromRgb(0xFFFF00), gridAfterUndoResize.Get(1, 1));

            // Undo 3：撤销扩边前的黄笔画
            UiTestSupport.Handle(form, new { action = "undo", arguments = new { } });
            Assert.Equal(Argb.Transparent, UiTestSupport.ActiveGrid(form).Get(1, 1));
            Assert.Equal(Argb.FromRgb(0xFF0000), UiTestSupport.ActiveGrid(form).Get(0, 0));

            // 连续 3 次 Redo 完整还原
            UiTestSupport.Handle(form, new { action = "redo", arguments = new { } });
            Assert.Equal(Argb.FromRgb(0xFFFF00), UiTestSupport.ActiveGrid(form).Get(1, 1));
            UiTestSupport.Handle(form, new { action = "redo", arguments = new { } });
            Assert.Equal(8, UiTestSupport.ActiveGrid(form).Width);
            Assert.Equal(Argb.FromRgb(0xFFFF00), UiTestSupport.ActiveGrid(form).Get(3, 3));
            UiTestSupport.Handle(form, new { action = "redo", arguments = new { } });
            Assert.Equal(Argb.FromRgb(0xFF00FF), UiTestSupport.ActiveGrid(form).Get(0, 0));

            // 裁剪 8x8 -> 4x4（top_left 偏移 (0,0) 会裁掉 (3,3) 处黄像素），撤销后完整恢复
            UiTestSupport.Handle(form, new { action = "resize", arguments = new { width = 4, height = 4, preserve_content = true, anchor = "bottom_right" } });
            var croppedGrid = UiTestSupport.ActiveGrid(form);
            Assert.Equal(4, croppedGrid.Width);
            Assert.Equal(Argb.Transparent, croppedGrid.Get(0, 0));

            UiTestSupport.Handle(form, new { action = "undo", arguments = new { } });
            var restoredGrid = UiTestSupport.ActiveGrid(form);
            Assert.Equal(8, restoredGrid.Width);
            Assert.Equal(Argb.FromRgb(0xFF00FF), restoredGrid.Get(0, 0));
            Assert.Equal(Argb.FromRgb(0xFF0000), restoredGrid.Get(2, 2));
            Assert.Equal(Argb.FromRgb(0xFFFF00), restoredGrid.Get(3, 3));
        });
    }

    [Fact]
    [Trait("Category", "UiHost")]
    public void Mcp_HighFrequencyDrawing_Brush32_FilledShape_AndHexGplPalettes()
    {
        UiTestSupport.RunInSta(() =>
        {
            using var dir = new TempDir();
            using var form = new MainForm(16, 16);
            form.CreateControl();

            // 1. draw_options_set 支持 brush_size 1..32 与 shape_filled
            var opts = Data(J(UiTestSupport.Handle(form, new
            {
                action = "draw_options_set",
                arguments = new { tool = "rectangle", brush_size = 16, shape_filled = true }
            })));
            Assert.Equal(16, opts["brushSize"]!.GetValue<int>());
            Assert.True(opts["shapeFilled"]!.GetValue<bool>());

            var badSize = Assert.Throws<TargetInvocationException>(() =>
                UiTestSupport.Handle(form, new { action = "draw_options_set", arguments = new { brush_size = 33 } }));
            Assert.IsType<ArgumentException>(UiTestSupport.Inner<ArgumentException>(badSize));

            // 2. shape 支持 filled=true 与 size=8
            var shaped = Data(J(UiTestSupport.Handle(form, new
            {
                action = "shape",
                arguments = new { shape = "rectangle", x1 = 2, y1 = 2, x2 = 5, y2 = 5, color = "#11AA22", size = 8, filled = true }
            })));
            Assert.True(shaped["changed"]!.GetValue<bool>());
            Assert.Equal(Argb.FromRgb(0x11AA22), UiTestSupport.ActiveGrid(form).Get(3, 4));

            // 3. palette_save / palette_load 支持 .hex 与 .gpl
            UiTestSupport.Handle(form, new { action = "palette_set", arguments = new { colors = new[] { "#102030", "#405060" } } });
            string hexPath = Path.Combine(dir.Path, "export.hex");
            string gplPath = Path.Combine(dir.Path, "export.gpl");
            UiTestSupport.Handle(form, new { action = "palette_save", arguments = new { path = hexPath } });
            UiTestSupport.Handle(form, new { action = "palette_save", arguments = new { path = gplPath } });

            UiTestSupport.Handle(form, new { action = "palette_set", arguments = new { colors = new[] { "#FFFFFF" } } });
            var loadedHex = Data(J(UiTestSupport.Handle(form, new { action = "palette_load", arguments = new { path = hexPath } })));
            Assert.Equal(new[] { "#102030", "#405060" }, loadedHex["colors"]!.AsArray().Select(n => n!.GetValue<string>()));

            UiTestSupport.Handle(form, new { action = "palette_set", arguments = new { colors = new[] { "#000000" } } });
            var loadedGpl = Data(J(UiTestSupport.Handle(form, new { action = "palette_load", arguments = new { path = gplPath } })));
            Assert.Equal(new[] { "#102030", "#405060" }, loadedGpl["colors"]!.AsArray().Select(n => n!.GetValue<string>()));
        });
    }
}
