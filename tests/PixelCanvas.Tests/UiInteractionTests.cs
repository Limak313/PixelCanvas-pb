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
    public void ButtonFaceKeepsBufferedPixelsAndTracksVisualChanges() => UiTestSupport.RunInSta(() =>
    {
        using var panel = new Panel { BackColor = Color.Navy };
        using var button = new PixelButton { Size = new Size(121, 35), Text = "预览 Preview" };
        panel.Controls.Add(button);
        using var target = new Bitmap(button.Width, button.Height, PixelFormat.Format32bppRgb);
        using (var graphics = Graphics.FromImage(target))
        using (var context = new BufferedGraphicsContext())
        using (var buffer = context.Allocate(graphics, button.ClientRectangle))
        using (var args = new PaintEventArgs(buffer.Graphics, button.ClientRectangle))
        {
            UiTestSupport.Invoke(button, "OnPaint", args);
            UiTestSupport.Invoke(button, "CaptureFace", buffer.Graphics);
            buffer.Render();
        }
        var pixels = UiTestSupport.Field<int[]>(button, "_face");
        Assert.Equal(button.Width * button.Height, pixels.Length);
        for (int y = 0; y < button.Height; y++)
            for (int x = 0; x < button.Width; x++)
                Assert.Equal(target.GetPixel(x, y).ToArgb() & 0xffffff, pixels[y * button.Width + x] & 0xffffff);

        object Key() => typeof(PixelButton).GetProperty("CurrentFace", Flags)!.GetValue(button)!;
        var key = UiTestSupport.Field<object>(button, "_faceKey");
        Assert.Equal(key, Key());
        button.Text = "Export";
        Assert.NotEqual(key, Key());
        button.Text = "预览 Preview";
        button.Active = true;
        Assert.NotEqual(key, Key());
        button.Active = false;
        panel.BackColor = Color.White;
        Assert.NotEqual(key, Key());
        UiTestSupport.Invoke(button, "OnSystemColorsChanged", EventArgs.Empty);
        Assert.Null(UiTestSupport.Field<int[]?>(button, "_face"));
    });

    [Theory]
    [InlineData(24, 1)]
    [InlineData(29, 3)]
    [InlineData(48, 3)]
    [Trait("Category", "UiHost")]
    public void PaletteSwatchMatchesFlatButton(int size, int border)
    {
        UiTestSupport.RunInSta(() =>
        {
            using var expected = new Button();
            using var actual = new PaletteSwatch();
            Button[] buttons = [expected, actual];
            foreach (var b in buttons)
            {
                b.Size = new Size(size, size + 1);
                b.FlatStyle = FlatStyle.Flat;
                b.BackColor = Color.FromArgb(45, 91, 227);
                b.FlatAppearance.BorderColor = border == 3 ? PixelTheme.AccentBright : PixelTheme.CardBorderDark;
                b.FlatAppearance.BorderSize = border;
            }
            void Compare()
            {
                using var a = new Bitmap(size, size + 1);
                using var b = new Bitmap(size, size + 1);
                expected.DrawToBitmap(a, expected.ClientRectangle);
                actual.DrawToBitmap(b, actual.ClientRectangle);
                for (int y = 0; y < a.Height; y++)
                    for (int x = 0; x < a.Width; x++)
                        Assert.Equal(a.GetPixel(x, y), b.GetPixel(x, y));
            }
            Compare();
            foreach (var b in buttons) UiTestSupport.Invoke(b, "OnMouseEnter", EventArgs.Empty);
            Compare();
            foreach (var b in buttons) MouseDown(b, 5, 5);
            Compare();
            foreach (var b in buttons)
            {
                MouseUp(b, 5, 5);
                UiTestSupport.Invoke(b, "OnMouseLeave", EventArgs.Empty);
                b.Enabled = false;
            }
            Compare();
            foreach (var b in buttons) { b.Enabled = true; b.BackColor = Color.White; }
            Compare();
        });
    }

    [Fact]
    [Trait("Category", "UiHost")]
    public void UnitZoomCheckerMatchesTwoPixelTileAcrossCacheChanges()
    {
        UiTestSupport.RunInSta(() =>
        {
            var grid = new PixelGrid(259, 133);
            using var canvas = new CanvasControl(grid);
            using var bitmap = new Bitmap(grid.Width, grid.Height);
            foreach (int zoom in new[] { 1, 3, 1 })
            {
                canvas.SetZoom(zoom);
                using var g = Graphics.FromImage(bitmap);
                using var args = new PaintEventArgs(g, new Rectangle(Point.Empty, bitmap.Size));
                UiTestSupport.Invoke(canvas, "OnPaint", args);
                for (int y = 0; y < bitmap.Height; y++)
                    for (int x = 0; x < bitmap.Width; x++)
                    {
                        int expected = (x / zoom + y / zoom) % 2 == 0
                            ? Color.FromArgb(204, 204, 204).ToArgb() : Color.White.ToArgb();
                        Assert.Equal(expected, bitmap.GetPixel(x, y).ToArgb());
                    }
            }
        });
    }

    [Theory]
    [InlineData(ToolKind.Pencil, false)]
    [InlineData(ToolKind.Eraser, true)]
    [Trait("Category", "UiHost")]
    public void BrushCommitsOnceWithLegacySnapshotAndWindowHistory(ToolKind tool, bool interrupted)
    {
        UiTestSupport.RunInSta(() =>
        {
            using var form = new MainForm(512, 512);
            var canvas = UiTestSupport.Field<CanvasControl>(form, "_canvas");
            var grid = UiTestSupport.ActiveGrid(form);
            if (tool == ToolKind.Eraser) Array.Fill(grid.RawPixels, 0x6a112233);
            canvas.RefreshFromData();
            canvas.SetZoom(1);
            canvas.Tool = tool;
            canvas.CurrentColor = 0x48234567;
            canvas.MirrorH = canvas.MirrorV = true;
            var before = grid.Snapshot();
            int commits = 0;
            canvas.StrokeCommitted += original =>
            {
                Assert.Equal(before, original);
                commits++;
            };
            MouseDown(canvas, 3, 5);
            Assert.Null(UiTestSupport.Field<int[]?>(canvas, "_strokeBefore"));
            MouseMove(canvas, 380, 407);
            canvas.CurrentColor = 0x40abcdef;
            MouseMove(canvas, 3, 5);
            if (interrupted) UiTestSupport.Invoke(canvas, "FinishInterruptedInteraction");
            MouseUp(canvas, 3, 5);
            Assert.Equal(1, commits);
            Assert.False(canvas.InteractionInProgress);
            var after = grid.Snapshot();
            Assert.NotEqual(before, after);
            UiTestSupport.Invoke(form, "DoUndo");
            Assert.Equal(before, UiTestSupport.ActiveGrid(form).RawPixels);
            Assert.False(form.Session.History.CanStep(false));
            UiTestSupport.Invoke(form, "DoRedo");
            Assert.Equal(after, UiTestSupport.ActiveGrid(form).RawPixels);
            form.Session.Dirty = false;
        });
    }

    [Theory]
    [InlineData(ToolKind.Pencil, 1)]
    [InlineData(ToolKind.Pencil, PaintOps.MaxBrushSize)]
    [InlineData(ToolKind.Eraser, 12)]
    [Trait("Category", "UiHost")]
    public void BrushInvalidationMatchesFullPaintAcrossEdges(ToolKind tool, int size)
    {
        UiTestSupport.RunInSta(() =>
        {
            var grid = new PixelGrid(185, 137);
            if (tool == ToolKind.Eraser) Array.Fill(grid.RawPixels, 0x68223344);
            using var canvas = new CanvasControl(grid) { Tool = tool, BrushSize = size, CurrentColor = 0x55448811 };
            canvas.SetZoom(1);
            _ = canvas.Handle;
            using var incremental = new Bitmap(grid.Width, grid.Height);
            using var full = new Bitmap(grid.Width, grid.Height);
            var paint = typeof(CanvasControl).GetMethod("OnPaint", Flags)!.CreateDelegate<Action<PaintEventArgs>>(canvas);
            var dirty = canvas.ClientRectangle;
            canvas.Invalidated += (_, e) => dirty = dirty.IsEmpty ? e.InvalidRect : Rectangle.Union(dirty, e.InvalidRect);
            void Render(Bitmap bitmap, Rectangle clip)
            {
                using var g = Graphics.FromImage(bitmap);
                g.SetClip(clip);
                using var args = new PaintEventArgs(g, clip);
                paint(args);
            }
            void Compare()
            {
                Render(incremental, dirty);
                Render(full, canvas.ClientRectangle);
                for (int y = 0; y < grid.Height; y++)
                    for (int x = 0; x < grid.Width; x++)
                        Assert.Equal(full.GetPixel(x, y).ToArgb(), incremental.GetPixel(x, y).ToArgb());
                dirty = Rectangle.Empty;
            }

            MouseMove(canvas, 12, 13);
            Compare();
            MouseDown(canvas, 12, 13);
            Compare();
            MouseMove(canvas, 25, 19);
            Assert.True(dirty.Width < grid.Width && dirty.Height < grid.Height);
            Compare();
            MouseMove(canvas, 184, 136);
            Compare();
            MouseMove(canvas, 132, 46);
            MouseMove(canvas, 0, 0);
            MouseUp(canvas, 0, 0);
            Compare();
        });
    }

    [Fact]
    [Trait("Category", "UiHost")]
    public void PopupsRemeasureLongLabelsAndHintsAfterFontChanges()
    {
        UiTestSupport.RunInSta(() =>
        {
            using var small = new Font("Microsoft YaHei UI", 9);
            using var large = new Font("Microsoft YaHei UI", 18);
            using var combo = new PixelComboBox { Width = 120 };
            using var tip = PopupLayout.CreateTip();
            string name = new string('宽', 16) + "&Hero";
            combo.Items.Add(name);
            tip.SetToolTip(combo, string.Concat(Enumerable.Repeat("Long tooltip example. ", 6)));
            int firstWidth = 0;
            foreach (Font font in new[] { small, large, small })
            {
                combo.Font = font;
                PopupLayout.FitList(combo);
                Assert.True(combo.DropDownWidth >= TextRenderer.MeasureText(name, font).Width);
                if (firstWidth == 0) firstWidth = combo.DropDownWidth;
                if (font == large) Assert.True(combo.DropDownWidth > firstWidth);
                else Assert.Equal(firstWidth, combo.DropDownWidth);

                var popup = new PopupEventArgs(combo, combo, false, Size.Empty);
                UiTestSupport.Invoke(tip, "OnPopup", popup);
                Assert.True(popup.ToolTipSize.Height >= 2 * font.Height);
                Assert.True(popup.ToolTipSize.Width <= 21 * font.Height);
                string label = PopupLayout.RecentLabel(0, [Path.Combine(name, name + ".pxproj")], font, 640);
                Assert.True(TextRenderer.MeasureText(label, font).Width <= 640 - 5 * font.Height);
            }
        });
    }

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

    [Theory]
    [InlineData(0x40123456, true, false)]
    [InlineData(0x00123456, true, false)]
    [InlineData(0x40123456, false, false)]
    [InlineData(0x40123456, true, true)]
    public void ClippedStampAndDragMatchFullComposite(int color, bool visible, bool layered)
    {
        UiTestSupport.RunInSta(() =>
        {
            var grid = new PixelGrid(65, 67);
            var layer = new Layer("ink", grid, visible);
            var back = new Layer("base", new PixelGrid(65, 67));
            Array.Fill(back.Grid.RawPixels, 0x61234567);
            Layer[] layers = layered ? [back, layer] : [layer];
            using var canvas = new CanvasControl(grid)
            {
                Layers = layers, BrushSize = 32, CurrentColor = color, Tool = ToolKind.Pencil,
            };
            canvas.SetZoom(1);
            canvas.RefreshFromData();
            MouseDown(canvas, 53, 49);
            Assert.Equal(color, grid.Get(64, 66));
            Check();
            MouseMove(canvas, 8, 2);
            MouseUp(canvas, 8, 2);
            Check();
            void Check()
            {
                var expected = FrameComposite.Flatten(layers, grid.Width, grid.Height);
                for (int y = 0; y < grid.Height; y++)
                    for (int x = 0; x < grid.Width; x++)
                        Assert.Equal(expected[y * grid.Width + x], canvas.NativeBitmap.GetPixel(x, y).ToArgb());
            }
        });
    }

    [Fact]
    public void DistantStrokeClearsOldHoverWithoutInvalidatingGap() => UiTestSupport.RunInSta(() =>
    {
        var grid = new PixelGrid(512, 256);
        using var canvas = new CanvasControl(grid) { Tool = ToolKind.Pencil, BrushSize = 32, CurrentColor = 0x51123456 };
        canvas.SetZoom(1);
        _ = canvas.Handle;
        MouseMove(canvas, 450, 207);
        using var incremental = new Bitmap(512, 256);
        using var full = new Bitmap(512, 256);
        void Render(Bitmap bitmap, Rectangle clip)
        {
            using var g = Graphics.FromImage(bitmap);
            g.SetClip(clip);
            using var e = new PaintEventArgs(g, clip);
            UiTestSupport.Invoke(canvas, "OnPaint", e);
        }
        Render(incremental, canvas.ClientRectangle);
        var dirty = new List<Rectangle>();
        canvas.Invalidated += (_, e) => dirty.Add(e.InvalidRect);
        MouseDown(canvas, 7, 9);
        MouseMove(canvas, 52, 60);
        MouseUp(canvas, 52, 60);
        Assert.Contains(dirty, r => r.Contains(450, 207));
        Assert.DoesNotContain(dirty, r => r.Contains(256, 128));
        foreach (var clip in dirty) Render(incremental, clip);
        Render(full, canvas.ClientRectangle);
        for (int y = 0; y < 256; y++)
            for (int x = 0; x < 512; x++)
                Assert.Equal(full.GetPixel(x, y), incremental.GetPixel(x, y));
    });

    [Theory]
    [InlineData(17)]
    [InlineData(131)]
    [InlineData(515)]
    public void ClippedUnitZoomMatchesOriginalRendererForAllAlphaValues(int step) => UiTestSupport.RunInSta(() =>
    {
        var grid = new PixelGrid(515, 257);
        for (int y = 0; y < grid.Height; y++)
            for (int x = 0; x < grid.Width; x++)
            {
                int c = x / 2 & 255;
                grid.Set(x, y, y << 24 | c << 16 | (255 - c) << 8 | ((c + 73) & 255));
            }
        using var canvas = new CanvasControl(grid);
        canvas.SetZoom(1);
        using var actual = new Bitmap(grid.Width, grid.Height);
        using var expected = new Bitmap(grid.Width, grid.Height);
        using (var g = Graphics.FromImage(expected))
        {
            g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.NearestNeighbor;
            g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.None;
            g.FillRectangle((Brush)UiTestSupport.Invoke(canvas, "GetCheckerBrush"), canvas.ClientRectangle);
            g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.Half;
            g.DrawImage(canvas.NativeBitmap, canvas.ClientRectangle, 0, 0, grid.Width, grid.Height, GraphicsUnit.Pixel);
        }
        for (int x = 0; x < grid.Width; x += step)
        {
            var clip = new Rectangle(x, 0, Math.Min(step, grid.Width - x), grid.Height);
            using var g = Graphics.FromImage(actual);
            g.SetClip(clip);
            using var e = new PaintEventArgs(g, clip);
            UiTestSupport.Invoke(canvas, "OnPaint", e);
        }
        for (int y = 0; y < grid.Height; y++)
            for (int x = 0; x < grid.Width; x++)
                Assert.Equal(expected.GetPixel(x, y), actual.GetPixel(x, y));
    });

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(8)]
    [InlineData(16)]
    public void ZoomedBrushMatchesFullPaintAfterWidthChangesAndErase(int zoom) => UiTestSupport.RunInSta(() =>
    {
        var grid = new PixelGrid(47, 35);
        using var canvas = new CanvasControl(grid) { BrushSize = 12, Tool = ToolKind.Pencil, CurrentColor = 0x54112233 };
        canvas.SetZoom(zoom);
        _ = canvas.Handle;
        using var incremental = new Bitmap(canvas.Width, canvas.Height);
        using var full = new Bitmap(canvas.Width, canvas.Height);
        var dirty = new List<Rectangle> { canvas.ClientRectangle };
        canvas.Invalidated += (_, e) => dirty.Add(Rectangle.Intersect(canvas.ClientRectangle, e.InvalidRect));
        void Render(Bitmap target, Rectangle clip)
        {
            using var g = Graphics.FromImage(target);
            g.SetClip(clip);
            using var e = new PaintEventArgs(g, clip);
            UiTestSupport.Invoke(canvas, "OnPaint", e);
        }
        void Compare()
        {
            Assert.NotEmpty(dirty);
            foreach (var clip in dirty) Render(incremental, clip);
            Render(full, canvas.ClientRectangle);
            for (int y = 0; y < canvas.Height; y++)
                for (int x = 0; x < canvas.Width; x++)
                    Assert.Equal(full.GetPixel(x, y), incremental.GetPixel(x, y));
            dirty.Clear();
        }
        MouseMove(canvas, 24 * zoom, 16 * zoom);
        Compare();
        canvas.BrushSize = 1;
        MouseDown(canvas, 0, 0);
        MouseMove(canvas, 6 * zoom, 3 * zoom);
        Assert.DoesNotContain(canvas.ClientRectangle, dirty);
        Compare();
        canvas.BrushSize = 8;
        MouseMove(canvas, 17 * zoom, 13 * zoom);
        Compare();
        MouseMove(canvas, canvas.Width - 1, canvas.Height - 1);
        MouseUp(canvas, canvas.Width - 1, canvas.Height - 1);
        Compare();
        canvas.Tool = ToolKind.Eraser;
        MouseDown(canvas, 17 * zoom, 13 * zoom);
        MouseMove(canvas, 19 * zoom, 15 * zoom);
        MouseUp(canvas, 19 * zoom, 15 * zoom);
        Compare();
        Assert.Equal(0, canvas.NativeBitmap.GetPixel(17, 13).ToArgb());
    });

    [Theory]
    [InlineData(4, false, 1)]
    [InlineData(4, true, 8)]
    [InlineData(5, true, 3)]
    [InlineData(7, false, 10)]
    [InlineData(8, true, 7)]
    [InlineData(16, false, 5)]
    public void BrushScanlinesMatchCanvasAcrossClipAndHoverEdges(int zoom, bool lines, int brush) => UiTestSupport.RunInSta(() =>
    {
        var grid = new PixelGrid(33, 31);
        for (int i = 0; i < grid.RawPixels.Length; i++)
            grid.RawPixels[i] = (i << 24) | ((i * 372731) & 0xffffff);
        var original = grid.Snapshot();
        using var canvas = new CanvasControl(grid) { BrushSize = brush, ShowGrid = lines };
        canvas.SetZoom(zoom);
        using var full = new Bitmap(canvas.Width, canvas.Height, PixelFormat.Format32bppRgb);
        var tile = new int[128 * 128];
        foreach (var point in new[] { Point.Empty, new Point(59, 37), new Point(canvas.Width - 1, canvas.Height - 1) })
        {
            MouseMove(canvas, point.X, point.Y);
            using (var g = Graphics.FromImage(full))
            using (var e = new PaintEventArgs(g, canvas.ClientRectangle))
                UiTestSupport.Invoke(canvas, "OnPaint", e);

            for (int y = 0; y < full.Height; y += 79)
            for (int x = 0; x < full.Width; x += 63)
            {
                var clip = Rectangle.Intersect(canvas.ClientRectangle, new Rectangle(x, y, 63, 79));
                canvas.RenderBrushTile(clip, tile);
                for (int j = 0; j < clip.Height; j++)
                for (int i = 0; i < clip.Width; i++)
                    if (tile[j * clip.Width + i] != full.GetPixel(x + i, y + j).ToArgb())
                        Assert.Fail($"Pixel mismatch at {x+i},{y+j} ({zoom}x, grid {lines})");
            }
        }
        Assert.True(original.AsSpan().SequenceEqual(grid.RawPixels));
    });

    [Theory]
    [InlineData(1, false)]
    [InlineData(2, false)]
    [InlineData(2, true)]
    [InlineData(3, true)]
    [InlineData(4, false)]
    [InlineData(8, true)]
    [InlineData(16, false)]
    public void LocalBufferMatchesFullCanvasAtOffsetAndClippedEdges(int zoom, bool overlays) => UiTestSupport.RunInSta(() =>
    {
        int w = 1140 / zoom + 1, h = 560 / zoom + 1;
        var grid = new PixelGrid(w, h);
        for (int i = 0; i < grid.RawPixels.Length; i++)
            grid.RawPixels[i] = (i << 24) | (i * 779 & 0xffffff);
        using var canvas = new CanvasControl(grid) { BrushSize = 7, CurrentColor = 0x513789ab };
        canvas.SetZoom(zoom);
        if (overlays)
        {
            var reference = new Bitmap(73, 53);
            using (var g = Graphics.FromImage(reference)) g.Clear(Color.FromArgb(179, 12, 127, 241));
            canvas.SetReferenceImage(reference);
            canvas.SetOnionFrames(new AnimationFrame([new Layer("previous", grid)]), null);
        }
        MouseMove(canvas, 127, 83);
        var original = grid.Snapshot();
        using var full = new Bitmap(canvas.Width, canvas.Height, PixelFormat.Format32bppRgb);
        using var actual = new Bitmap(canvas.Width, canvas.Height, PixelFormat.Format32bppRgb);
        using (var g = Graphics.FromImage(full))
        using (var e = new PaintEventArgs(g, canvas.ClientRectangle))
            UiTestSupport.Invoke(canvas, "OnPaint", e);
        using (var g = Graphics.FromImage(actual))
        {
            g.Clear(Color.Magenta);
            canvas.PaintBuffered(g, Rectangle.Empty);
            for (int y = 0; y < canvas.Height; y += 137)
                for (int x = 0; x < canvas.Width; x += 271)
                    canvas.PaintBuffered(g, new Rectangle(x, y, 271, 137));
        }
        void Compare()
        {
            for (int y = 0; y < full.Height; y++)
                for (int x = 0; x < full.Width; x++)
                    if (full.GetPixel(x, y) != actual.GetPixel(x, y))
                        Assert.Fail($"Different pixel at {x},{y}, zoom {zoom}");
        }
        Compare();
        using (var g = Graphics.FromImage(actual))
        {
            g.Clear(Color.Magenta);
            canvas.PaintBuffered(g, canvas.ClientRectangle);
        }
        Compare();
        Assert.True(original.AsSpan().SequenceEqual(grid.RawPixels));
    });

    [System.Runtime.InteropServices.DllImport("gdi32.dll")]
    private static extern int SelectClipRgn(nint dc, nint region);

    [System.Runtime.InteropServices.DllImport("gdi32.dll")]
    private static extern bool PtVisible(nint dc, int x, int y);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SplitBrushPaintKeepsExtraInvalidationsAndRestoresClip(bool vertical)
    {
        using var bitmap = new Bitmap(350, 350);
        using var g = Graphics.FromImage(bitmap);
        var clip = new Rectangle(11, 17, vertical ? 123 : 301, vertical ? 301 : 123);
        var start = new Rectangle(clip.Location, new Size(37, 39));
        var end = new Rectangle(clip.Right - 41, clip.Bottom - 29, 41, 29);
        var extra = new Rectangle(clip.Left + clip.Width / 3, clip.Top + clip.Height / 3, 7, 7);
        using var region = new Region(start);
        region.Union(end);
        region.Union(extra);
        var handle = region.GetHrgn(g);
        var dc = g.GetHdc();
        try
        {
            Assert.False(CanvasControl.TrySplitPaintBounds(dc, clip, out _, out _));
            Assert.Equal(3, SelectClipRgn(dc, handle));
            Assert.True(CanvasControl.TrySplitPaintBounds(dc, clip, out var a, out var b));
            Assert.False(a.IntersectsWith(b));
            for (int y = clip.Top; y < clip.Bottom; y++)
                for (int x = clip.Left; x < clip.Right; x++)
                {
                    bool visible = start.Contains(x, y) || end.Contains(x, y) || extra.Contains(x, y);
                    Assert.Equal(visible, PtVisible(dc, x, y));
                    if (visible) Assert.True(a.Contains(x, y) || b.Contains(x, y));
                }
        }
        finally
        {
            SelectClipRgn(dc, 0);
            g.ReleaseHdc(dc);
            region.ReleaseHrgn(handle);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [Trait("Category", "UiHost")]
    public void NewStrokeBeforeDeferredCaptureCallbackPreservesBothEdits(bool normalRelease) => UiTestSupport.RunInSta(() =>
    {
        using var form = new MainForm(64, 64);
        var canvas = UiTestSupport.Field<CanvasControl>(form, "_canvas");
        canvas.SetZoom(16);
        canvas.Tool = ToolKind.Pencil;
        canvas.BrushSize = 2;
        _ = canvas.Handle;
        int commits = 0;
        canvas.EditCommitted += _ => commits++;
        var grid = UiTestSupport.ActiveGrid(form);
        var before = grid.Snapshot();
        canvas.CurrentColor = 0x55123456;
        MouseDown(canvas, 16, 16);
        MouseMove(canvas, 48, 16);
        var first = grid.Snapshot();
        UiTestSupport.Invoke(canvas, "OnMouseCaptureChanged", EventArgs.Empty);
        if (normalRelease) MouseUp(canvas, 48, 16);
        canvas.CurrentColor = 0x77112233;
        MouseDown(canvas, 240, 160);
        Application.DoEvents();
        Assert.True(canvas.InteractionInProgress);
        Assert.Equal(1, commits);
        MouseMove(canvas, 272, 160);
        MouseUp(canvas, 272, 160);
        var second = grid.Snapshot();
        Assert.Equal(2, commits);
        Assert.Equal(0x55123456, grid.Get(1, 1));
        Assert.Equal(0x77112233, grid.Get(15, 10));
        UiTestSupport.Invoke(form, "DoUndo");
        Assert.Equal(first, grid.RawPixels);
        UiTestSupport.Invoke(form, "DoUndo");
        Assert.Equal(before, grid.RawPixels);
        Assert.False(form.Session.History.CanStep(false));
        UiTestSupport.Invoke(form, "DoRedo");
        Assert.Equal(first, grid.RawPixels);
        UiTestSupport.Invoke(form, "DoRedo");
        Assert.Equal(second, grid.RawPixels);
        form.Session.Dirty = false;
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [Trait("Category", "UiHost")]
    public void CoordinateLabelFitsAndTracksDigitChanges(bool english) => UiTestSupport.RunInSta(() =>
    {
        var previous = UiText.CurrentPreference;
        try
        {
            using var form = new MainForm(256, 256);
            form.SetLanguagePreference(english ? UiLanguagePreference.En : UiLanguagePreference.ZhCn, save: false);
            form.Show();
            Application.DoEvents();
            var canvas = UiTestSupport.Field<CanvasControl>(form, "_canvas");
            var hint = UiTestSupport.Field<Label>(form, "_statusHint");
            foreach (int x in new[] { 0, 9, 10, 11, 98, 99, 100, 255, 9 })
            {
                MouseMove(canvas, x * canvas.Zoom, x * canvas.Zoom);
                Assert.Equal(UiText.StatusCoordinates(x, x), hint.Text);
                Assert.True(hint.Width >= TextRenderer.MeasureText(hint.Text, hint.Font).Width);
                Assert.True(hint.Right <= hint.Parent!.ClientSize.Width);
            }
            UiTestSupport.Invoke(canvas, "OnMouseLeave", EventArgs.Empty);
            Assert.Equal(UiText.StatusHintDefault, hint.Text);
        }
        finally { UiText.SetPreference(previous, save: false); }
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [Trait("Category", "UiHost")]
    public void ComboPrintKeepsChromeAndSelection(bool enabled) => UiTestSupport.RunInSta(() =>
    {
        using var combo = new PixelComboBox { Width = 190, Enabled = enabled };
        combo.Items.AddRange(["Alpha 1×", "像素画布 2×"]);
        using var image = new Bitmap(combo.Width, combo.Height);
        combo.DrawToBitmap(image, combo.ClientRectangle);
        var background = enabled ? PixelTheme.InputBg : PixelTheme.ControlDisabledBg;
        Assert.Equal(background.ToArgb(), image.GetPixel(5, 5).ToArgb());
        combo.SelectedIndex = 1;
        UiTestSupport.Invoke(combo, "OnMouseEnter", EventArgs.Empty);
        combo.DrawToBitmap(image, combo.ClientRectangle);
        Assert.Equal((enabled ? PixelTheme.Accent : PixelTheme.ChromeDivider).ToArgb(),
            image.GetPixel(combo.Width / 2, 0).ToArgb());
        Assert.Contains(Enumerable.Range(3, image.Height - 6), y =>
            Enumerable.Range(8, 90).Any(x => image.GetPixel(x, y).ToArgb() != background.ToArgb()));
        UiTestSupport.Invoke(combo, "OnMouseLeave", EventArgs.Empty);
        combo.DrawToBitmap(image, combo.ClientRectangle);
        Assert.Equal((enabled ? PixelTheme.ControlBorder : PixelTheme.ChromeDivider).ToArgb(),
            image.GetPixel(combo.Width / 2, 0).ToArgb());
    });

    [Fact]
    [Trait("Category", "UiHost")]
    public void MinimizeKeepsDockSizesAndRestoreAllowsResize() => UiTestSupport.RunInSta(() =>
    {
        using var form = new MainForm(64, 64);
        form.Show();
        form.WindowState = FormWindowState.Normal;
        Application.DoEvents();
        var workspace = UiTestSupport.Field<Control>(form, "_canvasPanel");
        var original = workspace.Bounds;
        var bar = UiTestSupport.Field<Control>(form, "_commandBar");
        int changes = 0;
        bar.SizeChanged += (_, _) => changes++;
        form.WindowState = FormWindowState.Minimized;
        Application.DoEvents();
        Assert.Equal(original, workspace.Bounds);
        form.WindowState = FormWindowState.Normal;
        Application.DoEvents();
        Assert.Equal(0, changes);
        Assert.Equal(original, workspace.Bounds);
        form.Width += 32;
        Application.DoEvents();
        Assert.True(workspace.Width > original.Width);
        Assert.True(workspace.Top >= bar.Bottom);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [Trait("Category", "UiHost")]
    public void CoordinateChangesLeaveStatusLinksInPlace(bool english) => UiTestSupport.RunInSta(() =>
    {
        var previous = UiText.CurrentPreference;
        try
        {
            using var form = new MainForm(256, 256);
            form.SetLanguagePreference(english ? UiLanguagePreference.En : UiLanguagePreference.ZhCn, save: false);
            form.Show();
            Application.DoEvents();
            var canvas = UiTestSupport.Field<CanvasControl>(form, "_canvas");
            var hint = UiTestSupport.Field<Label>(form, "_statusHint");
            var status = UiTestSupport.Field<Label>(form, "_statusText");
            var update = UiTestSupport.Field<LinkLabel>(form, "_updateLink");
            var language = UiTestSupport.Field<LinkLabel>(form, "_languageLink");
            var links = (update.Bounds, language.Bounds);
            int layouts = 0;
            update.Parent!.Layout += (_, _) => layouts++;
            foreach (int value in new[] { 1, 10, 100, 9 })
            {
                MouseMove(canvas, value * canvas.Zoom, value * canvas.Zoom);
                Assert.Equal(UiText.StatusCoordinates(value, value), hint.Text);
                Assert.Equal(links, (update.Bounds, language.Bounds));
                Assert.Equal(update.PointToScreen(Point.Empty).X,
                    hint.PointToScreen(new Point(hint.Width, 0)).X);
                Assert.Equal(status.Right, hint.Left);
            }
            Assert.Equal(0, layouts);
        }
        finally { UiText.SetPreference(previous, save: false); }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [Trait("Category", "UiHost")]
    public void CoordinatesKeepWidthAcrossDigitBoundariesUntilMouseLeave(bool english) => UiTestSupport.RunInSta(() =>
    {
        var previous = UiText.CurrentPreference;
        try
        {
            using var form = new MainForm(256, 256);
            form.SetLanguagePreference(english ? UiLanguagePreference.En : UiLanguagePreference.ZhCn, save: false);
            form.Show();
            Application.DoEvents();
            var canvas = UiTestSupport.Field<CanvasControl>(form, "_canvas");
            var hint = UiTestSupport.Field<Label>(form, "_statusHint");
            UiTestSupport.Invoke(canvas, "OnMouseLeave", EventArgs.Empty);
            int original = hint.Width;
            MouseMove(canvas, 100 * canvas.Zoom, 100 * canvas.Zoom);
            int wide = hint.Width;
            Assert.True(wide > original);
            int changes = 0, layouts = 0;
            hint.TextChanged += (_, _) => changes++;
            hint.Parent!.Layout += (_, _) => layouts++;
            foreach (int x in new[] { 9, 10, 10, 9, 100 })
            {
                MouseMove(canvas, x * canvas.Zoom, x * canvas.Zoom);
                Assert.Equal(UiText.StatusCoordinates(x, x), hint.Text);
                Assert.Equal(wide, hint.Width);
            }
            Assert.Equal(4, changes);
            Assert.Equal(0, layouts);
            UiTestSupport.Invoke(canvas, "OnMouseLeave", EventArgs.Empty);
            Assert.Equal(UiText.StatusHintDefault, hint.Text);
            Assert.Equal(original, hint.Width);
        }
        finally { UiText.SetPreference(previous, save: false); }
    });

    [Fact]
    [Trait("Category", "UiHost")]
    public void ComboChromePrintRespectsParentOffset() => UiTestSupport.RunInSta(() =>
    {
        using var host = new Panel { Size = new Size(330, 96), BackColor = Color.Magenta };
        using var combo = new PixelComboBox { Location = new Point(23, 17), Width = 198 };
        host.Controls.Add(combo);
        combo.Items.Add("Alpha 2×");
        combo.SelectedIndex = 0;
        host.CreateControl();
        using var image = new Bitmap(host.Width, host.Height);
        host.DrawToBitmap(image, host.ClientRectangle);
        Assert.Equal(Color.Magenta.ToArgb(), image.GetPixel(2, 2).ToArgb());
        Assert.Equal(PixelTheme.InputBg.ToArgb(), image.GetPixel(combo.Left + 5, combo.Top + 5).ToArgb());
        Assert.Equal(PixelTheme.ControlBorder.ToArgb(), image.GetPixel(combo.Left + 30, combo.Top).ToArgb());
    });

    [Theory]
    [InlineData(1030, 514)]
    [InlineData(259, 137)]
    [InlineData(73, 113)]
    public void DoubleZoomTilesMatchGdiAcrossAllAlphaValues(int stepX, int stepY) => UiTestSupport.RunInSta(() =>
    {
        var grid = new PixelGrid(515, 257);
        for (int y = 0; y < grid.Height; y++)
            for (int x = 0; x < grid.Width; x++)
            {
                int c = x / 2 & 255;
                grid.Set(x, y, y << 24 | c << 16 | (255 - c) << 8 | ((c + 73) & 255));
            }
        var original = grid.Snapshot();
        using var canvas = new CanvasControl(grid);
        canvas.SetZoom(2);
        using var actual = new Bitmap(canvas.Width, canvas.Height);
        using var expected = new Bitmap(canvas.Width, canvas.Height);
        using (var g = Graphics.FromImage(expected))
        {
            g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.NearestNeighbor;
            g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.None;
            g.FillRectangle((Brush)UiTestSupport.Invoke(canvas, "GetCheckerBrush"), canvas.ClientRectangle);
            g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.Half;
            g.DrawImage(canvas.NativeBitmap, canvas.ClientRectangle, 0, 0, grid.Width, grid.Height, GraphicsUnit.Pixel);
        }
        using (var g = Graphics.FromImage(actual))
            for (int y = 0; y < canvas.Height; y += stepY)
            for (int x = 0; x < canvas.Width; x += stepX)
            {
                var clip = Rectangle.Intersect(canvas.ClientRectangle, new Rectangle(x, y, stepX, stepY));
                g.SetClip(clip);
                using var e = new PaintEventArgs(g, clip);
                UiTestSupport.Invoke(canvas, "OnPaint", e);
            }
        for (int y = 0; y < canvas.Height; y++)
            for (int x = 0; x < canvas.Width; x++)
                if (actual.GetPixel(x, y) != expected.GetPixel(x, y))
                    Assert.Fail($"Different double zoom pixel at {x},{y}");
        Assert.True(original.AsSpan().SequenceEqual(grid.RawPixels));
    });
}
