using System.Drawing;
using System.Drawing.Imaging;
using System.Reflection;
using System.Windows.Forms;
using PixelCanvas;
using Xunit;

namespace PixelCanvas.Tests;

/// <summary>
/// 控件事件层：不移动真实鼠标，直接向 CanvasControl 发送 WinForms 鼠标消息，
/// 验证坐标映射、绘制、镜像、选区与工具快捷键。所有用例只需要窗口句柄，可进无头 CI。
/// </summary>
public sealed class UiInteractionTests
{
    private static readonly BindingFlags Flags = BindingFlags.Instance | BindingFlags.NonPublic;

    private static void Mouse(Control control, string method, MouseButtons button, int x, int y)
    {
        control.GetType().GetMethod(method, Flags)!.Invoke(
            control, new object[] { new MouseEventArgs(button, 1, x, y, 0) });
    }

    private static void MouseDown(Control control, int x, int y, MouseButtons button = MouseButtons.Left) =>
        Mouse(control, "OnMouseDown", button, x, y);

    private static void MouseMove(Control control, int x, int y) =>
        Mouse(control, "OnMouseMove", MouseButtons.Left, x, y);

    private static void MouseUp(Control control, int x, int y) =>
        Mouse(control, "OnMouseUp", MouseButtons.Left, x, y);

    [Fact]
    [Trait("Category", "UiHost")]
    public void WorkspaceHintDismissesOnMovementAndCanvasEntry()
    {
        UiTestSupport.RunInSta(() =>
        {
            using var form = new MainForm(16, 16);
            var panel = UiTestSupport.Field<Panel>(form, "_canvasPanel");
            var canvas = UiTestSupport.Field<CanvasControl>(form, "_canvas");
            var tip = UiTestSupport.Field<ToolTip>(form, "_workspaceTip");
            var shared = UiTestSupport.Field<ToolTip>(form, "_toolTip");
            Assert.Equal(UiText.CanvasPanelToolTip, tip.GetToolTip(panel));
            Assert.True(string.IsNullOrEmpty(shared.GetToolTip(panel)));

            UiTestSupport.Invoke(panel, "OnMouseEnter", EventArgs.Empty);
            Assert.True(tip.Active);
            UiTestSupport.Invoke(tip, "OnPopup", new PopupEventArgs(panel, panel, false, new Size(100, 20)));
            var origin = UiTestSupport.Field<Point?>(form, "_workspaceTipOrigin")!.Value;
            Mouse(panel, "OnMouseMove", MouseButtons.None, origin.X, origin.Y);
            Assert.True(tip.Active);
            Mouse(panel, "OnMouseMove", MouseButtons.None, origin.X + 1, origin.Y);
            Assert.False(tip.Active);

            UiTestSupport.Invoke(panel, "OnMouseEnter", EventArgs.Empty);
            UiTestSupport.Invoke(canvas, "OnMouseEnter", EventArgs.Empty);
            Assert.False(tip.Active);
            UiTestSupport.Invoke(panel, "OnMouseEnter", EventArgs.Empty);
            UiTestSupport.Invoke(panel, "OnMouseLeave", EventArgs.Empty);
            Assert.False(tip.Active);
            UiTestSupport.Invoke(panel, "OnMouseEnter", EventArgs.Empty);
            MouseDown(panel, 1, 1);
            Assert.False(tip.Active);
            UiTestSupport.Invoke(panel, "OnMouseEnter", EventArgs.Empty);
            UiTestSupport.Invoke(canvas, "OnMouseWheel", new MouseEventArgs(MouseButtons.None, 0, 1, 1, 120));
            Assert.False(tip.Active);
            UiTestSupport.Invoke(panel, "OnMouseEnter", EventArgs.Empty);
            UiTestSupport.Invoke(form, "OnDeactivate", EventArgs.Empty);
            Assert.False(tip.Active);
            Assert.True(shared.Active);
        });
    }

    [Theory]
    [Trait("Category", "UiHost")]
    [InlineData(ToolKind.Rectangle)]
    [InlineData(ToolKind.Ellipse)]
    public void FilledPreviewMatchesFullCompositeAfterReversingDrag(ToolKind tool)
    {
        UiTestSupport.RunInSta(() =>
        {
            var grid = new PixelGrid(133, 71);
            Layer[] layers = [new("base", new PixelGrid(133, 71)), new("active", grid),
                new("hidden", new PixelGrid(133, 71), false), new("top", new PixelGrid(133, 71))];
            Array.Fill(layers[0].Grid.RawPixels, Argb.FromRgb(0x223344));
            Array.Fill(layers[2].Grid.RawPixels, Argb.FromRgb(0xFFFFFF));
            Array.Fill(layers[3].Grid.RawPixels, 0x40446688);
            grid.Set(12, 16, 0x55667788);
            var original = grid.Snapshot();
            using var canvas = new CanvasControl(grid)
            {
                Layers = layers, Tool = tool, ShapeFilled = true,
                MirrorH = true, MirrorV = true, CurrentColor = 0x70998877
            };
            canvas.RefreshFromData();
            int commits = 0;
            canvas.StrokeCommitted += before => { Assert.Equal(original, before); commits++; };
            MouseDown(canvas, 36, 24);
            foreach (var (x, y) in new[] { (132, 70), (131, 69), (40, 26), (0, 0), (36, 24) })
            {
                MouseMove(canvas, x, y);
                var expected = new PixelGrid(133, 71);
                expected.Restore(original);
                PaintOps.DrawShape(expected, tool, 36, 24, x, y, 1, canvas.CurrentColor, true, true, true);
                Assert.Equal(expected.RawPixels, grid.RawPixels);
                var flat = FrameComposite.Flatten(layers, 133, 71);
                for (int i = 0; i < flat.Length; i++)
                    Assert.Equal(flat[i], canvas.NativeBitmap.GetPixel(i % 133, i / 133).ToArgb());
            }
            MouseUp(canvas, 36, 24);
            Assert.Equal(1, commits);
        });
    }

    [Fact]
    [Trait("Category", "UiHost")]
    public void Canvas_LeftClickPaintsAndCommitsStroke()
    {
        UiTestSupport.RunInSta(() =>
        {
            using var canvas = new CanvasControl(new PixelGrid(4, 4));
            canvas.SetZoom(10);
            canvas.CreateControl();
            canvas.Tool = ToolKind.Pencil;
            canvas.CurrentColor = Argb.FromRgb(0xFF0000);

            int[]? committed = null;
            int changed = 0;
            canvas.StrokeCommitted += before => committed = before;
            canvas.PixelsChanged += () => changed++;

            MouseDown(canvas, 15, 15);
            MouseUp(canvas, 15, 15);

            var grid = UiTestSupport.Field<PixelGrid>(canvas, "_grid");
            Assert.Equal(Argb.FromRgb(0xFF0000), grid.Get(1, 1));
            Assert.True(canvas.LastStrokeChanged);
            Assert.Equal(1, changed);
            Assert.NotNull(committed);
            Assert.Equal(Argb.Transparent, committed![1 * 4 + 1]);
        });
    }

    [Fact]
    [Trait("Category", "UiHost")]
    public void Canvas_DragPaintsContinuousLine()
    {
        UiTestSupport.RunInSta(() =>
        {
            using var canvas = new CanvasControl(new PixelGrid(6, 3));
            canvas.SetZoom(10);
            canvas.CreateControl();
            canvas.Tool = ToolKind.Pencil;
            canvas.CurrentColor = Argb.FromRgb(0x00FF00);

            MouseDown(canvas, 5, 5);
            MouseMove(canvas, 15, 5);
            MouseMove(canvas, 45, 5);
            MouseUp(canvas, 45, 5);

            var grid = UiTestSupport.Field<PixelGrid>(canvas, "_grid");
            for (int x = 0; x < 5; x++) Assert.Equal(Argb.FromRgb(0x00FF00), grid.Get(x, 0));
            Assert.Equal(Argb.Transparent, grid.Get(0, 1));
        });
    }

    [Fact]
    [Trait("Category", "UiHost")]
    public void Canvas_RightClickPicksColorWithoutEditing()
    {
        UiTestSupport.RunInSta(() =>
        {
            var grid = new PixelGrid(4, 4);
            grid.Set(1, 1, Argb.FromRgb(0x123456));
            using var canvas = new CanvasControl(grid);
            canvas.SetZoom(10);
            canvas.CreateControl();
            canvas.RefreshFromData();
            canvas.Tool = ToolKind.Pencil;
            canvas.CurrentColor = Argb.FromRgb(0xFF0000);

            int? picked = null;
            canvas.ColorPicked += color => picked = color;

            MouseDown(canvas, 15, 15, MouseButtons.Right);

            Assert.Equal(Argb.FromRgb(0x123456), picked);
            Assert.Equal(Argb.FromRgb(0x123456), grid.Get(1, 1));
            Assert.False(canvas.LastStrokeChanged);
        });
    }

    [Fact]
    [Trait("Category", "UiHost")]
    public void Canvas_MirrorPaintCoversAllQuadrants()
    {
        UiTestSupport.RunInSta(() =>
        {
            using var canvas = new CanvasControl(new PixelGrid(5, 5));
            canvas.SetZoom(10);
            canvas.CreateControl();
            canvas.Tool = ToolKind.Pencil;
            canvas.CurrentColor = Argb.FromRgb(0x0000FF);
            canvas.MirrorH = true;
            canvas.MirrorV = true;

            MouseDown(canvas, 5, 15);
            MouseUp(canvas, 5, 15);

            var grid = UiTestSupport.Field<PixelGrid>(canvas, "_grid");
            Assert.Equal(Argb.FromRgb(0x0000FF), grid.Get(0, 1));
            Assert.Equal(Argb.FromRgb(0x0000FF), grid.Get(4, 1));
            Assert.Equal(Argb.FromRgb(0x0000FF), grid.Get(0, 3));
            Assert.Equal(Argb.FromRgb(0x0000FF), grid.Get(4, 3));
        });
    }

    [Fact]
    [Trait("Category", "UiHost")]
    public void Canvas_SelectionDragThenMoveLeavesHole()
    {
        UiTestSupport.RunInSta(() =>
        {
            var grid = new PixelGrid(12, 12);
            for (int y = 2; y < 5; y++)
                for (int x = 2; x < 5; x++) grid.Set(x, y, Argb.FromRgb(0xFF0000));
            using var canvas = new CanvasControl(grid);
            canvas.SetZoom(10);
            canvas.CreateControl();
            canvas.RefreshFromData();
            canvas.Tool = ToolKind.Selection;

            MouseDown(canvas, 25, 25);
            MouseMove(canvas, 45, 45);
            MouseUp(canvas, 45, 45);
            Assert.Equal(new Rectangle(2, 2, 3, 3), canvas.SelectionBounds);

            MouseDown(canvas, 25, 25);
            MouseMove(canvas, 85, 85);
            MouseUp(canvas, 85, 85);

            Assert.Equal(Argb.Transparent, grid.Get(2, 2));
            Assert.Equal(Argb.FromRgb(0xFF0000), grid.Get(8, 8));
            Assert.Equal(new Rectangle(8, 8, 3, 3), canvas.SelectionBounds);
            Assert.True(canvas.LastStrokeChanged);
        });
    }

    [Fact]
    [Trait("Category", "UiHost")]
    public void Keyboard_ToolShortcutsSwitchTools()
    {
        UiTestSupport.RunInSta(() =>
        {
            using var form = new MainForm(5, 5);
            form.CreateControl();
            var canvas = UiTestSupport.Field<CanvasControl>(form, "_canvas");

            foreach (var (key, expected) in new[]
            {
                (Keys.B, ToolKind.Pencil),
                (Keys.E, ToolKind.Eraser),
                (Keys.I, ToolKind.Eyedropper),
                (Keys.G, ToolKind.Fill),
                (Keys.L, ToolKind.Line),
                (Keys.R, ToolKind.Rectangle),
                (Keys.O, ToolKind.Ellipse),
                (Keys.M, ToolKind.Selection),
                (Keys.D, ToolKind.Gradient),
            })
            {
                UiTestSupport.Invoke(form, "OnKeyDown", new KeyEventArgs(key));
                Assert.Equal(expected, canvas.Tool);
            }
        });
    }

    [Fact]
    [Trait("Category", "UiHost")]
    public void Keyboard_MirrorGridBrushAndUndoRedo()
    {
        UiTestSupport.RunInSta(() =>
        {
            using var form = new MainForm(5, 5);
            form.CreateControl();
            var canvas = UiTestSupport.Field<CanvasControl>(form, "_canvas");
            var mirrorH = UiTestSupport.Field<CheckBox>(form, "_mirrorHCheck");
            var mirrorV = UiTestSupport.Field<CheckBox>(form, "_mirrorVCheck");
            var gridCheck = UiTestSupport.Field<CheckBox>(form, "_gridCheck");
            var brush = UiTestSupport.Field<NumericUpDown>(form, "_brushSize");

            bool wasMirrorH = mirrorH.Checked;
            bool wasMirrorV = mirrorV.Checked;
            bool wasGrid = gridCheck.Checked;
            UiTestSupport.Invoke(form, "OnKeyDown", new KeyEventArgs(Keys.H));
            UiTestSupport.Invoke(form, "OnKeyDown", new KeyEventArgs(Keys.V));
            UiTestSupport.Invoke(form, "OnKeyDown", new KeyEventArgs(Keys.T));
            Assert.NotEqual(wasMirrorH, mirrorH.Checked);
            Assert.NotEqual(wasMirrorV, mirrorV.Checked);
            Assert.NotEqual(wasGrid, gridCheck.Checked);

            int before = (int)brush.Value;
            UiTestSupport.Invoke(form, "OnKeyDown", new KeyEventArgs(Keys.Oemplus));
            Assert.Equal(Math.Min(brush.Maximum, before + 1), brush.Value);
            UiTestSupport.Invoke(form, "OnKeyDown", new KeyEventArgs(Keys.OemMinus));
            Assert.Equal(before, brush.Value);

            UiTestSupport.Handle(form, new { action = "paint", arguments = new { pixels = new[] { new { x = 0, y = 0, color = "#FF0000" } } } });
            var grid = UiTestSupport.ActiveGrid(form);
            Assert.Equal(Argb.FromRgb(0xFF0000), grid.Get(0, 0));
            var undo = new KeyEventArgs(Keys.Control | Keys.Z);
            UiTestSupport.Invoke(form, "OnKeyDown", undo);
            Assert.True(undo.Handled);
            Assert.Equal(Argb.Transparent, UiTestSupport.ActiveGrid(form).Get(0, 0));

            var redo = new KeyEventArgs(Keys.Control | Keys.Y);
            UiTestSupport.Invoke(form, "OnKeyDown", redo);
            Assert.True(redo.Handled);
            Assert.Equal(Argb.FromRgb(0xFF0000), UiTestSupport.ActiveGrid(form).Get(0, 0));
        });
    }

    [Fact]
    [Trait("Category", "UiHost")]
    public void Keyboard_ImmersiveF11AndEscapeRestores()
    {
        UiTestSupport.RunInSta(() =>
        {
            using var form = new MainForm(5, 5);
            form.CreateControl();
            Assert.False(UiTestSupport.Field<bool>(form, "_immersive"));

            UiTestSupport.Invoke(form, "OnKeyDown", new KeyEventArgs(Keys.F11));
            Assert.True(UiTestSupport.Field<bool>(form, "_immersive"));

            UiTestSupport.Invoke(form, "OnKeyDown", new KeyEventArgs(Keys.Escape));
            Assert.False(UiTestSupport.Field<bool>(form, "_immersive"));
        });
    }

    [Fact]
    [Trait("Category", "UiHost")]
    public void Canvas_SelectionFlipRotateScaleAndUndoRedo()
    {
        UiTestSupport.RunInSta(() =>
        {
            var grid = new PixelGrid(8, 8);
            grid.Set(2, 2, Argb.FromRgb(0xFF0000));
            grid.Set(3, 2, Argb.FromRgb(0x00FF00));
            using var canvas = new CanvasControl(grid);
            canvas.SetZoom(4);
            canvas.CreateControl();
            canvas.RefreshFromData();
            canvas.Tool = ToolKind.Selection;

            var committed = new Stack<int[]>();
            int selectionChangedEvents = 0;
            canvas.StrokeCommitted += before => committed.Push(before);
            canvas.SelectionChanged += () => selectionChangedEvents++;

            canvas.SetSelection(new Rectangle(2, 2, 2, 2));
            Assert.Equal(1, selectionChangedEvents);

            Assert.True(canvas.TransformSelection(SelectionTransformKind.FlipHorizontal));
            Assert.Equal(Argb.FromRgb(0x00FF00), grid.Get(2, 2));
            Assert.Equal(Argb.FromRgb(0xFF0000), grid.Get(3, 2));
            Assert.Single(committed);

            Assert.True(canvas.TransformSelection(SelectionTransformKind.Rotate90Cw));
            Assert.Equal(Argb.FromRgb(0xFF0000), grid.Get(3, 3));

            Assert.True(canvas.ScaleSelection(4, 4));
            Assert.Equal(new Rectangle(1, 1, 4, 4), canvas.SelectionBounds);
            Assert.Equal(3, committed.Count);
            Assert.True(selectionChangedEvents >= 2);

            // Undo all 3 transform steps
            grid.Restore(committed.Pop());
            grid.Restore(committed.Pop());
            grid.Restore(committed.Pop());
            canvas.RefreshFromData();
            Assert.Equal(Argb.FromRgb(0xFF0000), grid.Get(2, 2));
            Assert.Equal(Argb.FromRgb(0x00FF00), grid.Get(3, 2));
        });
    }

    [Fact]
    [Trait("Category", "UiHost")]
    public void Keyboard_SelectionTransformShortcuts()
    {
        UiTestSupport.RunInSta(() =>
        {
            using var form = new MainForm(8, 8);
            form.CreateControl();
            var canvas = UiTestSupport.Field<CanvasControl>(form, "_canvas");
            var flipH = UiTestSupport.Field<Button>(form, "_flipHButton");
            var rotateCw = UiTestSupport.Field<Button>(form, "_rotateCwButton");
            var scaleBtn = UiTestSupport.Field<Button>(form, "_scaleSelectionButton");

            Assert.False(flipH.Enabled);
            Assert.False(rotateCw.Enabled);
            Assert.False(scaleBtn.Enabled);

            UiTestSupport.Handle(form, new { action = "paint", arguments = new { pixels = new[] { new { x = 2, y = 2, color = "#FF0000" }, new { x = 3, y = 2, color = "#00FF00" } } } });
            canvas.SetSelection(new Rectangle(2, 2, 2, 2));
            Assert.True(flipH.Enabled);
            Assert.True(rotateCw.Enabled);
            Assert.True(scaleBtn.Enabled);

            UiTestSupport.Invoke(form, "OnKeyDown", new KeyEventArgs(Keys.Control | Keys.Alt | Keys.H));
            var grid = UiTestSupport.ActiveGrid(form);
            Assert.Equal(Argb.FromRgb(0x00FF00), grid.Get(2, 2));
            Assert.Equal(Argb.FromRgb(0xFF0000), grid.Get(3, 2));

            UiTestSupport.Invoke(form, "OnKeyDown", new KeyEventArgs(Keys.Control | Keys.Alt | Keys.Right));
            Assert.Equal(Argb.FromRgb(0x00FF00), grid.Get(3, 2));
            Assert.Equal(Argb.FromRgb(0xFF0000), grid.Get(3, 3));

            UiTestSupport.Invoke(form, "OnKeyDown", new KeyEventArgs(Keys.Control | Keys.Alt | Keys.Left));
            Assert.Equal(Argb.FromRgb(0x00FF00), grid.Get(2, 2));
            Assert.Equal(Argb.FromRgb(0xFF0000), grid.Get(3, 2));

            UiTestSupport.Invoke(form, "OnKeyDown", new KeyEventArgs(Keys.Control | Keys.Alt | Keys.R));
            Assert.Equal(Argb.FromRgb(0xFF0000), grid.Get(2, 3));
            Assert.Equal(Argb.FromRgb(0x00FF00), grid.Get(3, 3));

            UiTestSupport.Invoke(form, "OnKeyDown", new KeyEventArgs(Keys.Control | Keys.Alt | Keys.V));
            Assert.Equal(Argb.FromRgb(0xFF0000), grid.Get(2, 2));
            Assert.Equal(Argb.FromRgb(0x00FF00), grid.Get(3, 2));

            canvas.SetSelection(null);
            Assert.False(flipH.Enabled);
        });
    }

    [Fact]
    [Trait("Category", "UiHost")]
    public void Canvas_SelectAllCutDeleteAndDeselect_AndImageImportRoundTrip()
    {
        UiTestSupport.RunInSta(() =>
        {
            var grid = new PixelGrid(6, 6);
            grid.Set(1, 1, Argb.FromRgb(0xFF0000));
            grid.Set(2, 2, Argb.FromRgb(0x00FF00));
            using var canvas = new CanvasControl(grid);
            canvas.SetZoom(4);
            canvas.CreateControl();
            canvas.RefreshFromData();
            canvas.Tool = ToolKind.Selection;

            var committed = new Stack<int[]>();
            canvas.StrokeCommitted += before => committed.Push(before);

            canvas.SelectAll();
            Assert.Equal(new Rectangle(0, 0, 6, 6), canvas.SelectionBounds);

            canvas.SetSelection(new Rectangle(1, 1, 2, 2));
            Assert.True(canvas.CutSelection());
            Assert.Equal(Argb.Transparent, grid.Get(1, 1));
            Assert.Equal(Argb.Transparent, grid.Get(2, 2));
            Assert.True(canvas.HasCopiedSelection);
            Assert.Single(committed);

            canvas.SetSelection(new Rectangle(3, 3, 1, 1));
            canvas.PasteSelection();
            Assert.Equal(Argb.FromRgb(0xFF0000), grid.Get(4, 4));
            Assert.Equal(Argb.FromRgb(0x00FF00), grid.Get(5, 5));

            Assert.True(canvas.DeleteSelection());
            Assert.Equal(Argb.Transparent, grid.Get(4, 4));
            Assert.Equal(Argb.Transparent, grid.Get(5, 5));

            canvas.ClearSelection();
            Assert.Null(canvas.SelectionBounds);

            // 验证 ImageImport 的完整透明度 与尺寸裁剪
            using var src = new Bitmap(8, 8);
            src.SetPixel(0, 0, Color.FromArgb(127, 255, 0, 0));
            src.SetPixel(1, 0, Color.FromArgb(128, 18, 52, 86));
            var (pixels, size) = ImageImport.PixelsFromImage(src, 4, 4, out bool alphaQuantized);
            Assert.False(alphaQuantized);
            Assert.Equal(new Size(4, 4), size);
            Assert.Equal(0x7FFF0000, pixels[0]);
            Assert.Equal(unchecked((int)0x80123456), pixels[1]);

            using var roundTrip = ImageImport.BitmapFromPixels(pixels, size);
            Assert.Equal(127, roundTrip.GetPixel(0, 0).A);
            Assert.Equal(unchecked((int)0x80123456), roundTrip.GetPixel(1, 0).ToArgb());
        });
    }

    [Fact]
    [Trait("Category", "UiHost")]
    public void Keyboard_SelectionAndLayerShortcuts()
    {
        UiTestSupport.RunInSta(() =>
        {
            using var form = new MainForm(6, 6);
            form.SyncSystemClipboard = false;
            form.CreateControl();
            var canvas = UiTestSupport.Field<CanvasControl>(form, "_canvas");
            var statusText = UiTestSupport.Field<Label>(form, "_statusText");
            var mergeBtn = UiTestSupport.Field<Button>(form, "_mergeDownButton");
            Assert.False(mergeBtn.Enabled);

            UiTestSupport.Handle(form, new { action = "paint", arguments = new { pixels = new[] { new { x = 1, y = 1, color = "#FF0000" } } } });

            // Ctrl+A 全选（状态栏显示选区尺寸）, Esc 取消, Ctrl+A + Delete / Backspace 清除像素
            UiTestSupport.Invoke(form, "OnKeyDown", new KeyEventArgs(Keys.Control | Keys.A));
            Assert.Equal(new Rectangle(0, 0, 6, 6), canvas.SelectionBounds);
            Assert.Contains("6×6", statusText.Text);
            UiTestSupport.Invoke(form, "OnKeyDown", new KeyEventArgs(Keys.Escape));
            Assert.Null(canvas.SelectionBounds);
            Assert.DoesNotContain("6×6 (0,0)", statusText.Text);

            UiTestSupport.Invoke(form, "OnKeyDown", new KeyEventArgs(Keys.Control | Keys.A));
            UiTestSupport.Invoke(form, "OnKeyDown", new KeyEventArgs(Keys.Delete));
            Assert.Equal(Argb.Transparent, UiTestSupport.ActiveGrid(form).Get(1, 1));
            UiTestSupport.Invoke(form, "OnKeyDown", new KeyEventArgs(Keys.Control | Keys.Z));
            Assert.Equal(Argb.FromRgb(0xFF0000), UiTestSupport.ActiveGrid(form).Get(1, 1));

            UiTestSupport.Invoke(form, "OnKeyDown", new KeyEventArgs(Keys.Control | Keys.A));
            UiTestSupport.Invoke(form, "OnKeyDown", new KeyEventArgs(Keys.Back));
            Assert.Equal(Argb.Transparent, UiTestSupport.ActiveGrid(form).Get(1, 1));
            UiTestSupport.Invoke(form, "OnKeyDown", new KeyEventArgs(Keys.Control | Keys.Z));
            Assert.Equal(Argb.FromRgb(0xFF0000), UiTestSupport.ActiveGrid(form).Get(1, 1));

            // Ctrl+X 剪切选区并 Ctrl+V 粘贴（不污染系统剪贴板）
            canvas.SetSelection(new Rectangle(1, 1, 2, 2));
            UiTestSupport.Invoke(form, "OnKeyDown", new KeyEventArgs(Keys.Control | Keys.X));
            Assert.Equal(Argb.Transparent, UiTestSupport.ActiveGrid(form).Get(1, 1));
            Assert.True(canvas.HasCopiedSelection);

            canvas.SetSelection(new Rectangle(2, 2, 1, 1));
            UiTestSupport.Invoke(form, "OnKeyDown", new KeyEventArgs(Keys.Control | Keys.V));
            Assert.Equal(Argb.FromRgb(0xFF0000), UiTestSupport.ActiveGrid(form).Get(3, 3));

            // Ctrl+Shift+C / Ctrl+Shift+V 不应误触发复制粘贴
            canvas.SetSelection(new Rectangle(0, 0, 1, 1));
            UiTestSupport.Invoke(form, "OnKeyDown", new KeyEventArgs(Keys.Control | Keys.Shift | Keys.C));
            Assert.Equal(new Rectangle(0, 0, 1, 1), canvas.SelectionBounds);
            UiTestSupport.Invoke(form, "OnKeyDown", new KeyEventArgs(Keys.Control | Keys.Shift | Keys.V));
            Assert.Equal(new Rectangle(0, 0, 1, 1), canvas.SelectionBounds);

            // Ctrl+D 取消选区，并撤销粘贴与剪切恢复 (1,1) 像素
            UiTestSupport.Invoke(form, "OnKeyDown", new KeyEventArgs(Keys.Control | Keys.D));
            Assert.Null(canvas.SelectionBounds);
            UiTestSupport.Invoke(form, "OnKeyDown", new KeyEventArgs(Keys.Control | Keys.Z));
            UiTestSupport.Invoke(form, "OnKeyDown", new KeyEventArgs(Keys.Control | Keys.Z));
            Assert.Equal(Argb.FromRgb(0xFF0000), UiTestSupport.ActiveGrid(form).Get(1, 1));

            // Ctrl+Shift+J 复制图层并修改新层，随后 Ctrl+Shift+E 向下合并，再 Ctrl+Z 无损撤销
            UiTestSupport.Invoke(form, "OnKeyDown", new KeyEventArgs(Keys.Control | Keys.Shift | Keys.J));
            var layers = UiTestSupport.CurrentFrame(form).Layers;
            Assert.Equal(2, layers.Count);
            Assert.True(mergeBtn.Enabled);
            UiTestSupport.Handle(form, new { action = "paint", arguments = new { pixels = new[] { new { x = 2, y = 2, color = "#00FF00" } } } });

            UiTestSupport.Invoke(form, "OnKeyDown", new KeyEventArgs(Keys.Control | Keys.Shift | Keys.E));
            Assert.Single(layers);
            Assert.False(mergeBtn.Enabled);
            Assert.Equal(Argb.FromRgb(0xFF0000), layers[0].Grid.Get(1, 1));
            Assert.Equal(Argb.FromRgb(0x00FF00), layers[0].Grid.Get(2, 2));

            UiTestSupport.Invoke(form, "OnKeyDown", new KeyEventArgs(Keys.Control | Keys.Z));
            layers = UiTestSupport.CurrentFrame(form).Layers;
            Assert.Equal(2, layers.Count);
            Assert.Equal(Argb.FromRgb(0xFF0000), layers[0].Grid.Get(1, 1));
            Assert.Equal(Argb.Transparent, layers[0].Grid.Get(2, 2));
            Assert.Equal(Argb.FromRgb(0x00FF00), layers[1].Grid.Get(2, 2));
        });
    }

    [Fact]
    [Trait("Category", "UiHost")]
    public void ClipboardImageCodec_RoundTripsPngTransparencyBitmapAndFileDrop()
    {
        UiTestSupport.RunInSta(() =>
        {
            using var dir = new TempDir();

            // 1. CreatePayload -> PNG 数据对象保留透明像素与精确 RGB
            int[] srcPixels =
            {
                Argb.Transparent, Argb.FromRgb(0x112233),
                Argb.FromRgb(0x445566), Argb.Transparent
            };
            using (var payload = ClipboardImageCodec.CreatePayload(srcPixels, new Size(2, 2)))
            {
                Assert.True(ClipboardImageCodec.TryReadDataObject(payload.DataObject, 64, 64, out int[] readPixels, out Size readSize, out bool alphaQuantized));
                Assert.False(alphaQuantized);
                Assert.Equal(new Size(2, 2), readSize);
                Assert.Equal(srcPixels, readPixels);
            }

            // 2. image/png byte[] 格式保留透明通道
            using (var pngBmp = ImageImport.BitmapFromPixels(srcPixels, new Size(2, 2)))
            using (var ms = new MemoryStream())
            {
                pngBmp.Save(ms, ImageFormat.Png);
                var mimeData = new DataObject();
                mimeData.SetData("image/png", false, ms.ToArray());
                Assert.True(ClipboardImageCodec.TryReadDataObject(mimeData, 64, 64, out int[] mimePixels, out Size mimeSize, out _));
                Assert.Equal(new Size(2, 2), mimeSize);
                Assert.Equal(srcPixels, mimePixels);
            }

            // 3. DataFormats.Bitmap 兜底读取
            using (var rawBmp = new Bitmap(2, 2))
            {
                rawBmp.SetPixel(0, 0, Color.FromArgb(255, 0xAA, 0xBB, 0xCC));
                rawBmp.SetPixel(1, 1, Color.FromArgb(255, 0x10, 0x20, 0x30));
                var bmpData = new DataObject();
                bmpData.SetData(DataFormats.Bitmap, true, rawBmp);
                Assert.True(ClipboardImageCodec.TryReadDataObject(bmpData, 64, 64, out int[] bmpPixels, out Size bmpSize, out _));
                Assert.Equal(new Size(2, 2), bmpSize);
                Assert.Equal(Argb.FromRgb(0xAABBCC), bmpPixels[0]);
                Assert.Equal(Argb.FromRgb(0x102030), bmpPixels[3]);
            }

            // 4. DataFormats.FileDrop 单张图片合法，多文件 / 非图片 / 不存在路径拒绝
            string imgPath = dir.File("clip.png");
            using (var fileBmp = ImageImport.BitmapFromPixels(srcPixels, new Size(2, 2)))
                fileBmp.Save(imgPath, ImageFormat.Png);
            var dropGood = new DataObject();
            dropGood.SetData(DataFormats.FileDrop, new[] { imgPath });
            Assert.True(ClipboardImageCodec.TryReadDataObject(dropGood, 64, 64, out int[] dropPixels, out Size dropSize, out _));
            Assert.Equal(new Size(2, 2), dropSize);
            Assert.Equal(srcPixels, dropPixels);

            string txtPath = dir.File("note.txt");
            File.WriteAllText(txtPath, "not an image");
            var dropTxt = new DataObject();
            dropTxt.SetData(DataFormats.FileDrop, new[] { txtPath });
            Assert.False(ClipboardImageCodec.TryReadDataObject(dropTxt, 64, 64, out _, out _, out _));

            var dropMulti = new DataObject();
            dropMulti.SetData(DataFormats.FileDrop, new[] { imgPath, imgPath });
            Assert.False(ClipboardImageCodec.TryReadDataObject(dropMulti, 64, 64, out _, out _, out _));

            var dropMissing = new DataObject();
            dropMissing.SetData(DataFormats.FileDrop, new[] { dir.File("missing.png") });
            Assert.False(ClipboardImageCodec.TryReadDataObject(dropMissing, 64, 64, out _, out _, out _));

            // 5. 空粘贴返回 false；跨尺寸读取按 CanvasResize.MaxSize 保留完整像素
            var smallGrid = new PixelGrid(4, 4);
            using var canvas = new CanvasControl(smallGrid);
            canvas.CreateControl();
            Assert.False(canvas.PasteSelection(allowSystemClipboard: false));

            int[] bigPixels = Enumerable.Repeat(Argb.FromRgb(0xABCDEF), 10 * 10).ToArray();
            using var bigPayload = ClipboardImageCodec.CreatePayload(bigPixels, new Size(10, 10));
            Assert.True(ClipboardImageCodec.TryReadDataObject(bigPayload.DataObject, CanvasResize.MaxSize, CanvasResize.MaxSize, out int[] keptPixels, out Size keptSize, out _));
            Assert.Equal(new Size(10, 10), keptSize);
            Assert.Equal(100, keptPixels.Length);
        });
    }

    [Fact]
    [Trait("Category", "UiHost")]
    public void MainForm_StartupProjectAndDragDrop()
    {
        using var dir = new TempDir();
        string projPath = dir.File("drag.pxproj");
        var savedGrid = new PixelGrid(6, 6);
        savedGrid.Set(2, 3, Argb.FromRgb(0x123456));
        ProjectFile.Save(projPath, new[] { new Layer("Base", savedGrid) }, 0, Palettes.Db32);

        string palPath = dir.File("custom.pxpal");
        PaletteFile.Save(palPath, new[] { "112233", "445566" }, overwrite: true);

        string refPath = dir.File("ref.png");
        using (var bmp = new Bitmap(4, 4)) bmp.Save(refPath);

        UiTestSupport.RunInSta(() =>
        {
            using var form = new MainForm(4, 4);
            form.CreateControl();

            Assert.True(form.HandleDroppedFile(projPath, showErrors: false));
            Assert.Equal(6, UiTestSupport.ActiveGrid(form).Width);
            Assert.Equal(Argb.FromRgb(0x123456), UiTestSupport.ActiveGrid(form).Get(2, 3));

            Assert.True(form.HandleDroppedFile(palPath, showErrors: false));
            Assert.Equal(new[] { "112233", "445566" }, form.Session.Document.Palette);

            Assert.True(form.HandleDroppedFile(refPath, showErrors: false));
            var canvas = UiTestSupport.Field<CanvasControl>(form, "_canvas");
            Assert.Contains("ref.png", System.Text.Json.JsonSerializer.Serialize(canvas.ReferenceInfo()));

            Assert.False(form.HandleDroppedFile(dir.File("unknown.txt"), showErrors: false));
        });
    }

    [Fact]
    [Trait("Category", "UiHost")]
    public void MainForm_PersistsUiPreferencesAndRecentProjectsAcrossSessions()
    {
        using var settingsDir = new TempDir();
        using var projectDir = new TempDir();

        string p1 = projectDir.File("first.pxproj");
        string p2 = projectDir.File("second.pxproj");
        ProjectFile.Save(p1, new[] { new Layer("L1", new PixelGrid(6, 6)) }, 0, Palettes.Db32);
        ProjectFile.Save(p2, new[] { new Layer("L1", new PixelGrid(8, 8)) }, 0, Palettes.Db32);

        UiLanguage previousLanguage = UiText.CurrentLanguage;
        UiLanguagePreference previousPreference = UiText.CurrentPreference;

        UiTestSupport.RunInSta(() =>
        {
            try
            {
                UiText.CurrentLanguage = UiLanguage.ZhCn;
                var working = Screen.PrimaryScreen!.WorkingArea;
                var targetBounds = new Rectangle(
                    working.X + 40,
                    working.Y + 40,
                    Math.Min(1080, working.Width - 40),
                    Math.Min(680, working.Height - 40));

                using (var form1 = new MainForm(16, 16, null, settingsDir.Path))
                {
                    form1.CreateControl();

                    var leftToggle = Assert.IsType<PixelEdgeToggle>(UiTestSupport.Field<Control>(form1, "_leftHandle"));
                    var rightToggle = Assert.IsType<PixelEdgeToggle>(UiTestSupport.Field<Control>(form1, "_rightHandle"));
                    var bottomToggle = Assert.IsType<PixelEdgeToggle>(UiTestSupport.Field<Control>(form1, "_bottomHandle"));
                    UiTestSupport.Invoke(leftToggle, "OnClick", EventArgs.Empty);
                    UiTestSupport.Invoke(rightToggle, "OnClick", EventArgs.Empty);
                    UiTestSupport.Invoke(bottomToggle, "OnClick", EventArgs.Empty);

                    UiTestSupport.Field<ComboBox>(form1, "_placementCombo").SelectedIndex = 1;
                    UiTestSupport.Field<CheckBox>(form1, "_gridCheck").Checked = false;
                    UiTestSupport.Field<ComboBox>(form1, "_scaleCombo").SelectedIndex = 4; // 16×
                    UiTestSupport.Field<CheckBox>(form1, "_referenceVisible").Checked = false;
                    UiTestSupport.Field<NumericUpDown>(form1, "_referenceOpacity").Value = 70;
                    UiTestSupport.Field<CheckBox>(form1, "_onionCheck").Checked = true;
                    form1.Bounds = targetBounds;
                    UiTestSupport.Invoke(form1, "TrackNormalWindowBounds");

                    Assert.True(form1.OpenProjectFromPath(p1, confirmDiscard: false, showErrors: false));
                    Assert.True(form1.OpenProjectFromPath(p2, confirmDiscard: false, showErrors: false));

                    form1.SaveUiPreferences();
                    // 切换并保存语言时不得覆盖布局与开关偏好
                    form1.SetLanguagePreference(UiLanguagePreference.En, save: true);
                }

                UiPreferences persisted = UiPreferencesFile.Load(settingsDir.Path);
                Assert.Equal(UiLanguagePreference.En, persisted.Language);
                Assert.False(persisted.LeftSidebarVisible);
                Assert.False(persisted.RightSidebarVisible);
                Assert.False(persisted.BottomBarVisible);
                Assert.True(persisted.CenterCanvas);
                Assert.False(persisted.ShowGrid);
                Assert.Equal(16, persisted.ExportScale);
                Assert.False(persisted.ShowReference);
                Assert.Equal(70, persisted.ReferenceOpacity);
                Assert.True(persisted.OnionSkin);

                using (var form2 = new MainForm(16, 16, null, settingsDir.Path))
                {
                    form2.CreateControl();

                    var leftToggle2 = Assert.IsType<PixelEdgeToggle>(UiTestSupport.Field<Control>(form2, "_leftHandle"));
                    var rightToggle2 = Assert.IsType<PixelEdgeToggle>(UiTestSupport.Field<Control>(form2, "_rightHandle"));
                    var bottomToggle2 = Assert.IsType<PixelEdgeToggle>(UiTestSupport.Field<Control>(form2, "_bottomHandle"));
                    Assert.False(leftToggle2.PanelVisible);
                    Assert.False(rightToggle2.PanelVisible);
                    Assert.False(bottomToggle2.PanelVisible);
                    Assert.True(UiTestSupport.Field<bool>(form2, "_centerCanvas"));
                    Assert.False(UiTestSupport.Field<CheckBox>(form2, "_gridCheck").Checked);
                    Assert.Equal(4, UiTestSupport.Field<ComboBox>(form2, "_scaleCombo").SelectedIndex);
                    Assert.False(UiTestSupport.Field<CheckBox>(form2, "_referenceVisible").Checked);
                    Assert.Equal(70, UiTestSupport.Field<NumericUpDown>(form2, "_referenceOpacity").Value);
                    Assert.True(UiTestSupport.Field<CheckBox>(form2, "_onionCheck").Checked);
                    Assert.Equal(targetBounds, form2.Bounds);

                    form2.RebuildRecentProjectsMenu();
                    var recentMenu = UiTestSupport.Field<ContextMenuStrip>(form2, "_recentMenu");
                    Assert.Equal(4, recentMenu.Items.Count); // 2 items + separator + clear
                    Assert.Contains("second.pxproj", recentMenu.Items[0].Text);
                    Assert.Contains("first.pxproj", recentMenu.Items[1].Text);

                    // 缺失文件点击时自动从列表移除
                    File.Delete(p2);
                    Assert.False(form2.OpenRecentProject(p2, showErrors: false));
                    Assert.Single(RecentProjectsFile.Load(settingsDir.Path));

                    // 打开存在的最近工程
                    Assert.True(form2.OpenRecentProject(p1, showErrors: false));
                    Assert.Equal(6, UiTestSupport.ActiveGrid(form2).Width);

                    // 清空最近工程列表
                    form2.ClearRecentProjects();
                    Assert.Empty(RecentProjectsFile.Load(settingsDir.Path));
                }
            }
            finally
            {
                UiText.SetPreference(previousPreference, save: false);
                UiText.CurrentLanguage = previousLanguage;
            }
        });
    }

    [Fact]
    [Trait("Category", "UiHost")]
    public void FilledShapes_ShiftConstrain_BrushSize32_LivePreview_AndHexGplDrop()
    {
        UiTestSupport.RunInSta(() =>
        {
            using var dir = new TempDir();
            using var form = new MainForm(16, 16);
            form.CreateControl();
            var canvas = UiTestSupport.Field<CanvasControl>(form, "_canvas");
            var grid = UiTestSupport.ActiveGrid(form);
            var brush = UiTestSupport.Field<NumericUpDown>(form, "_brushSize");
            var shapeFilledCheck = UiTestSupport.Field<CheckBox>(form, "_shapeFilledCheck");
            var previewControl = UiTestSupport.Field<CanvasPreviewControl>(form, "_previewControl");
            var previewInfo = UiTestSupport.Field<Label>(form, "_previewInfoLabel");
            var previewModeBtn = UiTestSupport.Field<Button>(form, "_previewModeButton");
            var previewPlayBtn = UiTestSupport.Field<Button>(form, "_previewPlayButton");

            // 1. 画笔大小放宽到 1-32，支持 + / - 调节
            Assert.Equal(32, brush.Maximum);
            brush.Value = 31;
            UiTestSupport.Invoke(form, "OnKeyDown", new KeyEventArgs(Keys.Oemplus));
            Assert.Equal(32, brush.Value);
            Assert.Equal(32, canvas.BrushSize);
            brush.Value = 1;

            // 2. U 快捷键切换实心形状，并绘制实心矩形
            Assert.False(shapeFilledCheck.Checked);
            UiTestSupport.Invoke(form, "OnKeyDown", new KeyEventArgs(Keys.U));
            Assert.True(shapeFilledCheck.Checked);
            Assert.True(canvas.ShapeFilled);

            canvas.SetZoom(4);
            canvas.Tool = ToolKind.Rectangle;
            canvas.CurrentColor = Argb.FromRgb(0xFF0000);
            MouseDown(canvas, 4, 4);     // (1,1)
            MouseMove(canvas, 16, 16);   // (4,4)
            MouseUp(canvas, 16, 16);
            Assert.Equal(Argb.FromRgb(0xFF0000), grid.Get(2, 2)); // 内部被实心填充
            Assert.Equal(Argb.FromRgb(0xFF0000), grid.Get(3, 3));

            // 3. Shift 约束绘制：矩形拖动中途开启约束锁定为正方形
            shapeFilledCheck.Checked = false;
            canvas.CurrentColor = Argb.FromRgb(0x00FF00);
            MouseDown(canvas, 20, 20);   // (5,5)
            MouseMove(canvas, 44, 28);   // (11,7) 非正方形
            canvas.SetShapeConstrain(true); // 锁定为 (11,11)
            MouseUp(canvas, 44, 28);
            Assert.Equal(Argb.FromRgb(0x00FF00), grid.Get(11, 11));
            Assert.Equal(Argb.Transparent, grid.Get(6, 7)); // 底边已移到 y=11，y=7 内部为透明
            canvas.SetShapeConstrain(false);

            // 4. 1:1 实时预览计算、渲染与独立循环动画预览（不锁定主画布）
            var (oneToOneRect, oneToOneBadge) = CanvasPreviewControl.ComputeDrawRect(new Size(16, 16), new Rectangle(0, 0, 176, 104), fitMode: false);
            Assert.Equal(new Size(16, 16), oneToOneRect.Size);
            Assert.Equal("1:1", oneToOneBadge);

            var (fitRect, fitBadge) = CanvasPreviewControl.ComputeDrawRect(new Size(16, 16), new Rectangle(0, 0, 176, 104), fitMode: true);
            Assert.Equal(new Size(96, 96), fitRect.Size);
            Assert.Equal("6×", fitBadge);

            var (bigRect, bigBadge) = CanvasPreviewControl.ComputeDrawRect(new Size(512, 512), new Rectangle(0, 0, 176, 104), fitMode: false);
            Assert.True(bigRect.Width <= 168 && bigRect.Height <= 96);
            Assert.EndsWith("%", bigBadge);

            Assert.Contains("1:1", previewInfo.Text);
            Assert.False(previewPlayBtn.Enabled); // 单帧禁用预览播放
            UiTestSupport.Invoke(previewModeBtn, "OnClick", EventArgs.Empty);
            Assert.True(previewControl.FitMode);

            using (var paintBmp = new Bitmap(previewControl.Width, previewControl.Height))
            using (var g = Graphics.FromImage(paintBmp))
            {
                var onPaint = typeof(CanvasPreviewControl).GetMethod("OnPaint", Flags)!;
                onPaint.Invoke(previewControl, new object[] { new PaintEventArgs(g, previewControl.ClientRectangle) });
            }

            // 新增第二帧并开启独立预览播放：主画布仍在第 0 帧且保持可编辑
            UiTestSupport.Handle(form, new { action = "add_frame", arguments = new { copy = false } });
            UiTestSupport.Handle(form, new { action = "paint", arguments = new { pixels = new[] { new { x = 0, y = 0, color = "#0000FF" } } } });
            UiTestSupport.Handle(form, new { action = "select_frame", arguments = new { frame = 0 } });
            Assert.True(previewPlayBtn.Enabled);

            UiTestSupport.Invoke(previewPlayBtn, "OnClick", EventArgs.Empty);
            Assert.True(UiTestSupport.Field<bool>(form, "_previewPlaying"));
            form.AdvancePreviewPlayback(150);
            Assert.Equal(1, UiTestSupport.Field<int>(form, "_previewFrameIndex"));
            Assert.Equal(0, form.Session.Document.ActiveFrame);
            Assert.True(canvas.Editable);

            // 5. 拖放 .hex 与 .gpl 加载调色板
            string hexPath = dir.File("palette.hex");
            PaletteFile.Save(hexPath, new[] { "112233", "445566" });
            Assert.True(form.HandleDroppedFile(hexPath, showErrors: false));
            Assert.Equal(new[] { "112233", "445566" }, form.Session.Document.Palette);

            string gplPath = dir.File("palette.gpl");
            PaletteFile.Save(gplPath, new[] { "AABBCC", "DDEEFF" });
            Assert.True(form.HandleDroppedFile(gplPath, showErrors: false));
            Assert.Equal(new[] { "AABBCC", "DDEEFF" }, form.Session.Document.Palette);
        });
    }
}
