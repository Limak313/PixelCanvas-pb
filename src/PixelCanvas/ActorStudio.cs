using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace PixelCanvas;

internal sealed class ActorStudio : Form
{
    readonly PictureBox source = new()
    {
        Dock = DockStyle.Fill,
        BackColor = Color.FromArgb(32, 38, 50),
    };
    readonly PictureBox preview = new()
    {
        Dock = DockStyle.Fill,
        BackColor = Color.FromArgb(50, 57, 72),
    };
    readonly ListBox list = new()
    {
        Dock = DockStyle.Fill,
        IntegralHeight = false,
        HorizontalScrollbar = true,
    };
    readonly System.Windows.Forms.Timer timer = new();
    readonly Label status = new()
    {
        Dock = DockStyle.Bottom,
        AutoEllipsis = true,
        TextAlign = ContentAlignment.MiddleLeft,
        Padding = new Padding(8),
    };
    readonly Stack<string> undo = new();
    readonly Stack<string> redo = new();
    readonly string history = Path.Combine(
        AppPaths.SettingsRoot,
        "actor-recovery",
        Guid.NewGuid().ToString("N")
    );
    ActorProject a = ActorProject.Create(32, 32, new int[1024]);
    Pose F => a.Frames[Math.Max(0, list.SelectedIndex)];
    string? path,
        stamp;
    bool dirty;
    Color pen = Color.White;
    readonly TextBox action = new() { Width = 92 };
    readonly CheckBox loop = new()
    {
        Text = "循环",
        AutoSize = true,
        Margin = new Padding(4, 8, 4, 0),
    };

    static NumericUpDown Num(int value, int max = 1024, int min = 0) =>
        new()
        {
            Minimum = min,
            Maximum = max,
            Value = value,
            Width = 65,
        };

    static ComboBox Pick(params string[] values)
    {
        var c = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 92 };
        c.DropDown += (_, _) => PopupLayout.FitList(c);
        c.Items.AddRange(values);
        c.SelectedIndex = 0;
        return c;
    }

    readonly NumericUpDown cols = Num(1, 128, 1),
        rows = Num(1, 128, 1),
        gap = Num(1),
        threshold = Num(32, 255, 1),
        tol = Num(24, 255),
        dx = Num(0, 32768, -32768),
        dy = Num(0, 32768, -32768),
        ms = Num(125, 60000, 10),
        sw = Num(32),
        sh = Num(32),
        ax = Num(0, 16384),
        ay = Num(0, 16384);
    readonly ComboBox bg = Pick("Auto", "Original", "Solid", "Gradient", "AI"),
        layout = Pick("Free", "Bands", "Grid"),
        grouping = Pick("Smart", "Row", "Column"),
        template = Pick("RPG", "四方向", "横版", "八方向"),
        mode = Pick(ActorMotion.Modes),
        preset = Pick(ActorMotion.Presets),
        tool = Pick("选择", "重划切框", "新增帧", "去除背景", "恢复蒙版", "取背景色"),
        brush = Pick("画笔", "擦除", "还原", "设置锚点");

    ActorOptions Options() =>
        new(
            bg.Text,
            layout.Text,
            (int)cols.Value,
            (int)rows.Value,
            (int)gap.Value,
            (int)threshold.Value,
            (int)tol.Value,
            grouping.Text,
            template.SelectedIndex,
            mode.Text,
            preset.Text,
            (int)sw.Value,
            (int)sh.Value,
            AnchorX: (int)ax.Value,
            AnchorY: (int)ay.Value
        );

    static FlowLayoutPanel Strip(string name) =>
        new()
        {
            AccessibleName = name,
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = new Padding(6, 2, 6, 2),
        };

    // The original compact layout was measured at 150%. Always scale from that
    // baseline so rounding on one monitor never becomes input on the next.
    internal static (Size Minimum, Size Preferred) StudioSizes(int dpi, Size workArea)
    {
        Size Fit(int width, int height, int minWidth, int minHeight) =>
            new(
                Math.Min(workArea.Width, Math.Max(minWidth, (int)Math.Round(width * dpi / 144d))),
                Math.Min(workArea.Height, Math.Max(minHeight, (int)Math.Round(height * dpi / 144d)))
            );
        return (Fit(940, 680, 800, 560), Fit(1260, 820, 1024, 700));
    }

    internal ActorStudio(string? initial = null)
    {
        SuspendLayout();
        Text = "PixelCanvas   /   角色动画工作台";
        var sizes = StudioSizes(DeviceDpi, Screen.FromPoint(Cursor.Position).WorkingArea.Size);
        Size = sizes.Preferred;
        MinimumSize = sizes.Minimum;
        StartPosition = FormStartPosition.CenterParent;
        BackColor = Color.FromArgb(23, 28, 39);
        ForeColor = Color.WhiteSmoke;
        Font = new Font("Microsoft YaHei UI", 9);
        var panels = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 3,
            RowCount = 1,
            Padding = new Padding(8),
        };
        panels.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 46));
        panels.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 180));
        panels.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 36));
        void FitFrameList()
        {
            int available = panels.ClientSize.Width;
            if (available <= 0)
                return;
            int typical =
                TextRenderer.MeasureText("128  Attack  125 ms", list.Font).Width
                + list.Margin.Horizontal
                + LogicalToDeviceUnits(8);
            panels.ColumnStyles[1].Width = Math.Min(
                available * 0.29f,
                Math.Max(available * 0.18f, typical)
            );
        }
        panels.Resize += (_, _) => FitFrameList();
        panels.Controls.Add(source);
        panels.Controls.Add(list);
        panels.Controls.Add(preview);
        list.BackColor = BackColor;
        list.ForeColor = ForeColor;
        Controls.Add(panels);
        Controls.Add(status);
        var commands = Strip("常用操作");
        var tabs = Strip("工具分组");
        var pages = new List<FlowLayoutPanel>();
        FlowLayoutPanel Page(string title)
        {
            var page = Strip(title);
            page.BackColor = Color.FromArgb(32, 41, 55);
            page.Visible = false;
            pages.Add(page);
            var tab = new RadioButton
            {
                Text = title,
                Appearance = Appearance.Button,
                AutoSize = true,
                FlatStyle = FlatStyle.Flat,
                TextAlign = ContentAlignment.MiddleCenter,
                ForeColor = Color.White,
                BackColor = BackColor,
                Padding = new Padding(5, 1, 5, 1),
            };
            tab.FlatAppearance.BorderSize = 0;
            tab.FlatAppearance.CheckedBackColor = Color.FromArgb(21, 99, 154);
            tab.FlatAppearance.MouseOverBackColor = Color.FromArgb(48, 77, 108);
            tab.CheckedChanged += (_, _) =>
            {
                if (!tab.Checked)
                    return;
                SuspendLayout();
                foreach (var other in pages)
                    other.Visible = other == page;
                ResumeLayout(true);
            };
            tabs.Controls.Add(tab);
            return page;
        }
        void Row(FlowLayoutPanel strip, params object[] items)
        {
            // Keep every caption with its field even when the strip wraps.
            for (int i = 0; i < items.Length; i++)
            {
                if (items[i] is Control control)
                {
                    strip.Controls.Add(control);
                    continue;
                }
                var pair = new FlowLayoutPanel
                {
                    AutoSize = true,
                    AutoSizeMode = AutoSizeMode.GrowAndShrink,
                    WrapContents = false,
                    Margin = Padding.Empty,
                };
                pair.Controls.Add(
                    new Label
                    {
                        Text = (string)items[i],
                        AutoSize = true,
                        Anchor = AnchorStyles.Left,
                        Margin = new Padding(6, 0, 1, 0),
                    }
                );
                var field = (Control)items[++i];
                pair.Controls.Add(field);
                // Native combo height can change after WinForms measures its parent.
                void FitPair() => pair.MinimumSize = new Size(0, field.Height + field.Margin.Vertical);
                field.SizeChanged += (_, _) => FitPair();
                FitPair();
                strip.Controls.Add(pair);
            }
        }
        Button B(string name, Action click)
        {
            var b = new Button
            {
                Text = name,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Padding = new Padding(4, 1, 4, 1),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(44, 63, 86),
                ForeColor = Color.White,
            };
            b.FlatAppearance.BorderSize = 0;
            b.Click += (_, _) => Guard(click);
            return b;
        }
        Row(
            commands,
            B("导入 / 打开", OpenFile),
            B("保存工程", SaveFile),
            B("撤销", () => Restore(undo, redo)),
            B("重做", () => Restore(redo, undo)),
            B("播放 / 停止", () =>
            {
                timer.Enabled = !timer.Enabled;
                timer.Interval = F.Ms;
            }),
            B("质量检查", () =>
                MessageBox.Show(this, string.Join("\n", a.Inspect().Prepend("检查完成")))
            ),
            B("导出 Godot + 通用", Export),
            B("批量任务", Jobs)
        );
        Row(
            Page("背景"),
            "背景",
            bg,
            "容差",
            tol,
            B("去背", RunMask),
            B("下载模型", () => Install(null)),
            B("导入模型", () =>
            {
                using var d = new OpenFileDialog { Filter = "U2NetP|*.onnx" };
                if (d.ShowDialog() == DialogResult.OK)
                    Install(d.FileName);
            })
        );
        Row(
            Page("切帧"),
            "切帧",
            layout,
            "列",
            cols,
            "行",
            rows,
            "间距",
            gap,
            "阈值",
            threshold,
            B("识别切帧", () =>
                Change(() =>
                {
                    ActorPipeline.Slice(a, Options() with { Width = 0, Height = 0 });
                })
            )
        );
        Row(
            Page("动作"),
            "分组",
            grouping,
            template,
            B("应用模板", () => Change(() => a.Group(grouping.Text, template.SelectedIndex))),
            "动作",
            action,
            "毫秒",
            ms,
            loop,
            B("更新帧", ApplyFrame),
            B("上移", () => MoveFrame(-1)),
            B("下移", () => MoveFrame(1)),
            B("合并下一帧", () =>
                Change(() =>
                {
                    int index = list.SelectedIndex;
                    if (index + 1 >= a.Frames.Count)
                        return;
                    var next = a.Frames[index + 1];
                    if (next.Ink.Count != 0)
                        throw new InvalidOperationException("下一帧含手绘内容，请先手动核对。");
                    int l = Math.Min(F.X, next.X),
                        t = Math.Min(F.Y, next.Y);
                    a.Frames[index] = F.Crop(
                        l,
                        t,
                        Math.Max(F.X + F.W, next.X + next.W) - l,
                        Math.Max(F.Y + F.H, next.Y + next.H) - t
                    );
                    a.Frames.RemoveAt(index + 1);
                })
            ),
            B("删除帧", () =>
                Change(() =>
                {
                    if (a.Frames.Count > 1)
                        a.Frames.Remove(F);
                })
            )
        );
        Row(
            Page("对齐"),
            "画布",
            sw,
            "×",
            sh,
            "对齐",
            mode,
            preset,
            "锚点",
            ax,
            ay,
            B("全部对齐", () =>
                Change(() =>
                {
                    if (sw.Value < 1 || sh.Value < 1)
                        throw new ArgumentException("画布尺寸必须大于零");
                    a.SizeX = (int)sw.Value;
                    a.SizeY = (int)sh.Value;
                    F.AnchorX = (int)ax.Value;
                    F.AnchorY = (int)ay.Value;
                    a.Align(mode.Text, preset.Text, mode.Text == "Custom" ? F : null);
                })
            ),
            B("仅本动作对齐", () =>
                Change(() =>
                {
                    if (mode.Text == "Custom")
                    {
                        F.AnchorX = (int)ax.Value;
                        F.AnchorY = (int)ay.Value;
                    }
                    foreach (var f in a.Frames.Where(p => p.Action == F.Action))
                        a.Align(mode.Text, preset.Text, f);
                })
            )
        );
        Row(Page("精修"), "偏移 X", dx, "Y", dy, B("微调", ApplyFrame), B("对比原图", () =>
            {
                using var popup = new Form { Text = "原始素材", Size = new Size(840, 650) };
                var view = new PictureBox
                {
                    Dock = DockStyle.Fill,
                    SizeMode = PictureBoxSizeMode.Zoom,
                    BackColor = source.BackColor,
                };
                popup.Controls.Add(view);
                UpdateImage(view, a.Width, a.Height, a.Source);
                using var image = view.Image;
                DialogLayout.Resizable(popup, new Size(400, 300));
                popup.ShowDialog(this);
            }), B("颜色", () =>
            {
                using var d = new ColorDialog { Color = pen };
                if (d.ShowDialog() == DialogResult.OK)
                    pen = d.Color;
            }), B("异常恢复", Recover));
        Row(tabs, "原图", tool, "预览", brush);
        var tips = PopupLayout.CreateTip();
        tips.SetToolTip(tool, "在左侧原图拖框，中间列表选帧");
        tips.SetToolTip(brush, "在右侧预览绘制或设置锚点");
        foreach (var dimension in new[] { sw, sh })
            tips.SetToolTip(dimension, "批量处理时，宽度和高度设为 0 可自动计算尺寸");
        Disposed += (_, _) => tips.Dispose();
        foreach (var page in pages)
            Controls.Add(page);
        Controls.Add(tabs);
        Controls.Add(commands);
        tabs.Controls.OfType<RadioButton>().First().Checked = true;
        void FitControls()
        {
            SuspendLayout();
            status.Height = Font.Height + status.Padding.Vertical + 4;
            int Measure(string text) => TextRenderer.MeasureText(text, Font).Width;
            int arrow = LogicalToDeviceUnits(24);
            foreach (var c in new[] { bg, layout, grouping, template, mode, preset, tool, brush })
                c.Width = c.Items.Cast<string>().Max(Measure) + arrow;
            foreach (
                var number in new[] { cols, rows, gap, threshold, tol, dx, dy, ms, sw, sh, ax, ay }
            )
                number.Width =
                    Math.Max(Measure(number.Minimum.ToString()), Measure(number.Maximum.ToString()))
                    + arrow;
            action.Width = Measure("Animation") + arrow;
            FitFrameList();
            ResumeLayout(true);
        }
        FontChanged += (_, _) => FitControls();
        WindowRequest.Track(this, (dpi, area) => StudioSizes(dpi, area).Minimum, FitControls);
        FitControls();
        ResumeLayout(true);
        list.AllowDrop = true;
        int drag = -1;
        list.MouseDown += (_, e) => drag = list.IndexFromPoint(e.Location);
        list.MouseMove += (_, e) =>
        {
            if (
                e.Button == MouseButtons.Left
                && drag >= 0
                && list.IndexFromPoint(e.Location) != drag
            )
            {
                list.DoDragDrop(drag, DragDropEffects.Move);
                drag = -1;
            }
        };
        list.DragOver += (_, e) =>
            e.Effect =
                e.Data?.GetDataPresent(typeof(int)) == true
                    ? DragDropEffects.Move
                    : DragDropEffects.None;
        list.DragDrop += (_, e) =>
        {
            int target = list.IndexFromPoint(list.PointToClient(new Point(e.X, e.Y)));
            if (target < 0 || drag < 0 || target == drag)
                return;
            Guard(() =>
                Change(
                    () =>
                    {
                        var item = a.Frames[drag];
                        var group = a.Frames[target];
                        item.Action = group.Action;
                        item.Loop = group.Loop;
                        a.Frames.RemoveAt(drag);
                        a.Frames.Insert(target, item);
                    },
                    target
                )
            );
        };
        list.SelectedIndexChanged += (_, _) =>
        {
            if (list.SelectedIndex >= 0)
                ShowFrame();
        };
        timer.Tick += (_, _) =>
        {
            var frames = a.Frames.Where(p => p.Action == F.Action).ToList();
            int next = frames.IndexOf(F) + 1;
            if (next == frames.Count && !F.Loop)
            {
                timer.Stop();
                return;
            }
            list.SelectedIndex = a.Frames.IndexOf(frames[next % frames.Count]);
            timer.Interval = F.Ms;
        };
        source.Paint += (_, e) => PaintBox(source, e.Graphics, true);
        preview.Paint += (_, e) => PaintBox(preview, e.Graphics, false);
        source.MouseDown += (_, e) =>
        {
            timer.Stop();
            start = Map(source, e.Location);
        };
        source.MouseMove += (_, e) =>
        {
            if (e.Button == MouseButtons.Left)
            {
                end = Map(source, e.Location);
                source.Invalidate();
            }
        };
        source.MouseUp += (_, e) => Guard(() => SelectArea(Map(source, e.Location)));
        preview.MouseDown += (_, e) =>
            Guard(() =>
            {
                timer.Stop();
                if (!BoundsOf(preview).Contains(e.Location))
                    return;
                BeginStroke(Map(preview, e.Location));
            });
        preview.MouseMove += (_, e) =>
        {
            if (stroke != null && e.Button == MouseButtons.Left)
                Guard(() => StrokeTo(Map(preview, e.Location)));
        };
        preview.MouseUp += (_, e) => Guard(EndStroke);
        preview.MouseCaptureChanged += (_, _) =>
        {
            if (!preview.Capture)
                Guard(EndStroke);
        };
        FormClosing += (_, e) =>
        {
            if (!Discard())
                e.Cancel = true;
        };
        FormClosed += (_, _) =>
        {
            timer.Dispose();
            source.Image?.Dispose();
            preview.Image?.Dispose();
            Clean();
        };
        if (initial != null)
            LoadPath(initial);
        else
        {
            RefreshAll();
            sw.Value = sh.Value = 0;
        }
    }

    void Guard(Action actionToRun)
    {
        try
        {
            actionToRun();
        }
        catch (Exception e)
        {
            MessageBox.Show(this, e.Message, Text);
        }
    }

    async void RunMask()
    {
        timer.Stop();
        Enabled = false;
        try
        {
            var options = Options();
            status.Text = "正在生成蒙版…";
            var temp = ActorProject.Create(a.Width, a.Height, a.Source);
            await Task.Run(() => ActorPipeline.Background(temp, options));
            if (!IsDisposed)
            {
                Change(() =>
                {
                    a.MaskWarning = temp.MaskWarning;
                    a.Mask = temp.Mask;
                    a.Recipe = options;
                });
                if (a.MaskWarning != null)
                    MessageBox.Show(this, a.MaskWarning);
            }
        }
        catch (Exception ex)
        {
            if (!IsDisposed)
                MessageBox.Show(this, ex.Message);
        }
        finally
        {
            if (!IsDisposed)
                Enabled = true;
        }
    }

    async void Install(string? local)
    {
        if (
            local == null
            && MessageBox.Show(
                this,
                "下载 U²-Net P（约 4.5 MB）？\n" + ActorModel.Url,
                Text,
                MessageBoxButtons.OKCancel
            ) != DialogResult.OK
        )
            return;
        try
        {
            await ActorModel.Install(local);
            status.Text = "模型已校验并安装";
        }
        catch (Exception e)
        {
            status.Text = e.Message;
        }
    }

    bool Discard() =>
        !dirty
        || MessageBox.Show(this, "放弃未保存的修改？", Text, MessageBoxButtons.YesNo)
            == DialogResult.Yes;

    void OpenFile()
    {
        using var d = new OpenFileDialog
        {
            Filter = "角色工程与图像|*.pxproj;*.png;*.bmp;*.jpg;*.jpeg;*.gif",
        };
        if (d.ShowDialog(this) == DialogResult.OK && Discard())
            LoadPath(d.FileName);
    }

    void LoadPath(string file)
    {
        var opened = ActorPipeline.Open(file);
        Clean();
        timer.Stop();
        a = opened;
        path = ActorProject.IsActor(file) ? file : null;
        stamp = path == null ? null : ActorExport.Hash(path);
        dirty = false;
        var o = a.Recipe;
        bg.Text = o.Background;
        layout.Text = o.Layout;
        cols.Value = Math.Clamp(o.Cols, 1, 128);
        rows.Value = Math.Clamp(o.Rows, 1, 128);
        gap.Value = Math.Clamp(o.Gap, 0, 1024);
        threshold.Value = Math.Clamp(o.Threshold, 1, 255);
        tol.Value = Math.Clamp(o.Tolerance, 0, 255);
        grouping.Text = o.Group;
        template.SelectedIndex = Math.Clamp(o.Template, 0, 3);
        mode.Text = o.Mode;
        preset.Text = o.Preset;
        RefreshAll(0);
    }

    void SaveFile()
    {
        using var d = new SaveFileDialog
        {
            Filter = "PixelCanvas|*.pxproj",
            FileName = path == null ? "Actor.pxproj" : Path.GetFileName(path),
        };
        if (d.ShowDialog(this) != DialogResult.OK)
            return;
        if (path == d.FileName && stamp != ActorExport.Hash(path))
            throw new IOException("文件已被外部修改，请另存");
        a.Recipe = Options();
        a.Save(d.FileName);
        path = d.FileName;
        stamp = ActorExport.Hash(path);
        dirty = false;
        status.Text = "已保存 " + path;
    }

    void Export()
    {
        using var d = new FolderBrowserDialog { Description = "选择角色专属导出目录" };
        if (d.ShowDialog(this) != DialogResult.OK)
            return;
        try
        {
            a.Export(d.SelectedPath);
        }
        catch (IOException ex) when (ex.Message.StartsWith("外部修改", StringComparison.Ordinal))
        {
            if (
                MessageBox.Show(
                    this,
                    ex.Message + "\n确认覆盖整组冲突文件？",
                    Text,
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Warning,
                    MessageBoxDefaultButton.Button2
                ) != DialogResult.Yes
            )
                return;
            a.Export(d.SelectedPath, true);
        }
        dirty = true;
        status.Text = "已导出 " + d.SelectedPath;
    }

    void ApplyFrame() =>
        Change(() =>
        {
            if (!AnimationFrame.ValidDetails(action.Text, (int)ms.Value))
                throw new ArgumentException("动作名称无效");
            F.Action = action.Text;
            F.Ms = (int)ms.Value;
            F.Dx = (int)dx.Value;
            F.Dy = (int)dy.Value;
            foreach (var f in a.Frames.Where(f => f.Action == F.Action))
                f.Loop = loop.Checked;
        });

    void MoveFrame(int delta)
    {
        int i = list.SelectedIndex,
            j = i + delta;
        if (j >= 0 && j < a.Frames.Count)
            Change(() => (a.Frames[i], a.Frames[j]) = (a.Frames[j], a.Frames[i]), j);
    }

    void Clean()
    {
        foreach (var file in undo.Concat(redo).Append(Path.Combine(history, "current.pxproj")))
            AtomicFile.TryDelete(file);
        undo.Clear();
        redo.Clear();
    }

    void Recover()
    {
        using var d = new OpenFileDialog
        {
            InitialDirectory = Path.GetDirectoryName(history),
            Filter = "角色快照|*.pxproj",
        };
        if (d.ShowDialog(this) == DialogResult.OK && Discard())
        {
            LoadPath(d.FileName);
            path = null;
            dirty = true;
        }
    }

    string Snapshot()
    {
        Directory.CreateDirectory(history);
        var file = Path.Combine(history, Guid.NewGuid() + ".pxproj");
        a.Save(file, false);
        return file;
    }

    void Change(Action edit, int? select = null)
    {
        timer.Stop();
        string previous = Snapshot();
        try
        {
            edit();
            a.Validate();
            a.Save(Path.Combine(history, "current.pxproj"));
            undo.Push(previous);
            foreach (var f in redo)
                AtomicFile.TryDelete(f);
            redo.Clear();
            if (undo.Count > 24)
            {
                var keep = undo.Take(24).Reverse().ToList();
                foreach (string old in undo.Skip(24))
                    AtomicFile.TryDelete(old);
                undo.Clear();
                foreach (string item in keep)
                    undo.Push(item);
            }
            dirty = true;
            RefreshAll(select);
        }
        catch
        {
            a = ActorProject.Load(previous);
            AtomicFile.TryDelete(previous);
            RefreshAll();
            throw;
        }
    }

    void Restore(Stack<string> from, Stack<string> to)
    {
        if (!from.TryPeek(out string? file))
            return;
        timer.Stop();
        var restored = ActorProject.Load(file);
        to.Push(Snapshot());
        a = restored;
        AtomicFile.TryDelete(from.Pop());
        dirty = true;
        a.Save(Path.Combine(history, "current.pxproj"));
        RefreshAll();
    }

    static void UpdateImage(PictureBox box, int w, int h, int[] pixels)
    {
        var b = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        var data = b.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, b.PixelFormat);
        Marshal.Copy(pixels, 0, data.Scan0, pixels.Length);
        b.UnlockBits(data);
        var old = box.Image;
        box.Image = b;
        old?.Dispose();
        box.Invalidate();
    }

    void RefreshAll(int? index = null)
    {
        int i = Math.Clamp(index ?? list.SelectedIndex, 0, a.Frames.Count - 1);
        sw.Value = a.SizeX;
        sh.Value = a.SizeY;
        list.BeginUpdate();
        list.Items.Clear();
        int n = 0;
        foreach (var f in a.Frames)
            list.Items.Add($"{++n:D3}  {f.Action}  {f.Ms} ms");
        list.EndUpdate();
        list.SelectedIndex = i;
        UpdateImage(
            source,
            a.Width,
            a.Height,
            Enumerable.Range(0, a.Source.Length).Select(a.Pixel).ToArray()
        );
    }

    void ShowFrame()
    {
        var f = F;
        dx.Value = f.Dx;
        dy.Value = f.Dy;
        ms.Value = f.Ms;
        action.Text = f.Action;
        loop.Checked = f.Loop;
        ax.Value = f.AnchorX;
        ay.Value = f.AnchorY;
        status.Text =
            $"{a.Frames.Count} 帧   ·   {f.Action}   ·   切框 {f.X}, {f.Y}   {f.W} × {f.H}   ·   {f.Mode} / {f.Preset}";
        UpdateImage(preview, a.SizeX, a.SizeY, a.Render(f).Layers[0].Grid.RawPixels);
        source.Invalidate();
    }

    Point start;
    Point? end;

    static Rectangle BoundsOf(PictureBox b)
    {
        var image = b.Image!;
        double scale = Math.Min((double)b.Width / image.Width, (double)b.Height / image.Height);
        int w = Math.Max(1, (int)(image.Width * scale)),
            h = Math.Max(1, (int)(image.Height * scale));
        return new((b.Width - w) / 2, (b.Height - h) / 2, w, h);
    }

    static Point Map(PictureBox b, Point p)
    {
        var bounds = BoundsOf(b);
        return new(
            Math.Clamp((p.X - bounds.X) * b.Image!.Width / bounds.Width, 0, b.Image.Width - 1),
            Math.Clamp((p.Y - bounds.Y) * b.Image.Height / bounds.Height, 0, b.Image.Height - 1)
        );
    }

    void PaintBox(PictureBox box, Graphics g, bool original)
    {
        if (box.Image == null)
            return;
        g.Clear(box.BackColor);
        var bounds = BoundsOf(box);
        g.InterpolationMode = InterpolationMode.NearestNeighbor;
        g.PixelOffsetMode = PixelOffsetMode.Half;
        g.DrawImage(box.Image, bounds);
        if (!original)
            return;
        float sx = (float)bounds.Width / a.Width,
            sy = (float)bounds.Height / a.Height;
        void Outline(Pose f, Pen p) =>
            g.DrawRectangle(p, bounds.X + sx * f.X, bounds.Y + sy * f.Y, sx * f.W, sy * f.H);
        foreach (var f in a.Frames)
            Outline(f, Pens.SlateGray);
        Outline(F, Pens.Aquamarine);
        if (end is Point pt)
            Outline(Rect(pt), Pens.Gold);
    }

    Pose Rect(Point p) =>
        new(
            Math.Min(start.X, p.X),
            Math.Min(start.Y, p.Y),
            Math.Abs(start.X - p.X) + 1,
            Math.Abs(start.Y - p.Y) + 1
        );

    void SelectArea(Point point)
    {
        end = null;
        source.Invalidate();
        var rect = Rect(point);
        int i = list.SelectedIndex;
        switch (tool.SelectedIndex)
        {
            case 0:
                int found = a.Frames.FindIndex(f =>
                    new Rectangle(f.X, f.Y, f.W, f.H).Contains(point)
                );
                if (found >= 0)
                    list.SelectedIndex = found;
                break;
            case 1:
                Change(() => a.Frames[i] = F.Crop(rect.X, rect.Y, rect.W, rect.H));
                break;
            case 2:
                Change(() => a.Frames.Add(rect), a.Frames.Count);
                break;
            case 3:
            case 4:
                Change(() =>
                {
                    for (int y = rect.Y; y < rect.Y + rect.H; y++)
                        Array.Fill(
                            a.Mask,
                            tool.SelectedIndex == 3 ? (byte)0 : (byte)255,
                            y * a.Width + rect.X,
                            rect.W
                        );
                });
                break;
            case 5:
                Change(() => a.Remove((int)tol.Value, a.Source[point.Y * a.Width + point.X]));
                break;
        }
    }

    Dictionary<long, int>? stroke;
    Point previousPixel;

    void BeginStroke(Point p)
    {
        if (brush.SelectedIndex == 3)
        {
            ax.Value = Math.Clamp(p.X - F.Dx, 0, 16384);
            ay.Value = Math.Clamp(p.Y - F.Dy, 0, 16384);
            mode.Text = "Custom";
            return;
        }
        stroke = new(F.Ink);
        previousPixel = p;
        StrokeTo(p);
    }

    void StrokeTo(Point target)
    {
        int x = target.X - previousPixel.X,
            y = target.Y - previousPixel.Y;
        int steps = Math.Max(1, Math.Max(Math.Abs(x), Math.Abs(y)));
        for (int i = 1; i <= steps; i++)
        {
            long key = F.Key(previousPixel.X + x * i / steps, previousPixel.Y + y * i / steps);
            if (brush.SelectedIndex == 2)
                stroke!.Remove(key);
            else
                stroke![key] = brush.SelectedIndex == 0 ? pen.ToArgb() : 0;
        }
        previousPixel = target;
        UpdateImage(
            preview,
            a.SizeX,
            a.SizeY,
            a.Render(F with { Ink = stroke! }).Layers[0].Grid.RawPixels
        );
    }

    void EndStroke()
    {
        if (stroke == null)
            return;
        var ink = stroke;
        stroke = null;
        Change(() => a.Frames[list.SelectedIndex] = F with { Ink = ink });
    }

    void Jobs()
    {
        using var win = new Form
        {
            Text = "角色任务 · 双击查看报告",
            Size = new Size(880, 480),
            StartPosition = FormStartPosition.CenterParent,
        };
        var jobs = new ListBox { Dock = DockStyle.Fill, HorizontalScrollbar = true };
        var actions = Strip("任务操作");
        win.Controls.Add(jobs);
        win.Controls.Add(actions);
        var current = new List<ActorJob>();
        void UpdateJobs()
        {
            int n = jobs.SelectedIndex;
            current = ActorQueue.All().OrderBy(j => j.Input).ToList();
            jobs.BeginUpdate();
            jobs.Items.Clear();
            foreach (var j in current)
                jobs.Items.Add(
                    $"{j.State,-12}   {Path.GetFileName(j.Input)}   →   {j.Destination}"
                );
            if (n >= 0 && n < current.Count)
                jobs.SelectedIndex = n;
            jobs.EndUpdate();
        }
        void ButtonFor(string text, Action click)
        {
            var b = new Button { AutoSize = true, Text = text };
            b.Click += (_, _) =>
                Guard(() =>
                {
                    click();
                    UpdateJobs();
                });
            actions.Controls.Add(b);
        }
        ButtonFor("按当前参数批量提交", () =>
        {
            using var files = new OpenFileDialog
            {
                Multiselect = true,
                Filter = "图像或角色工程|*.png;*.bmp;*.jpg;*.jpeg;*.pxproj",
            };
            using var folder = new FolderBrowserDialog();
            if (
                files.ShowDialog(win) != DialogResult.OK
                || folder.ShowDialog(win) != DialogResult.OK
            )
                return;
            try
            {
                foreach (var input in files.FileNames)
                    ActorQueue.Submit(
                        input,
                        Path.Combine(folder.SelectedPath, Path.GetFileNameWithoutExtension(input)),
                        Options()
                    );
            }
            finally
            {
                ActorQueue.Start(true);
            }
        });
        foreach (var cmd in new[] { "pause", "retry", "cancel" })
            ButtonFor(cmd, () =>
            {
                if (jobs.SelectedIndex < 0)
                    return;
                ActorQueue.Control(current[jobs.SelectedIndex].Id, cmd);
                ActorQueue.Start(true);
            });
        jobs.DoubleClick += (_, _) =>
        {
            if (jobs.SelectedIndex >= 0)
                MessageBox.Show(
                    win,
                    string.Join("\n", current[jobs.SelectedIndex].Report ?? ["等待任务完成"])
                );
        };
        ButtonFor("打开待修工程", () =>
        {
            if (
                jobs.SelectedIndex >= 0
                && current[jobs.SelectedIndex].Report is [var file, ..]
                && File.Exists(file)
                && Discard()
            )
            {
                LoadPath(file);
                path = null;
                win.Close();
            }
        });
        using var refresh = new System.Windows.Forms.Timer { Interval = 1500 };
        refresh.Tick += (_, _) => Guard(UpdateJobs);
        UpdateJobs();
        refresh.Start();
        DialogLayout.Resizable(win, new Size(560, 300));
        win.ShowDialog(this);
    }
}
