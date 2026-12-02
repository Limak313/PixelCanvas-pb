using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;

namespace PixelCanvas;

/// <summary>软件更新与设置提示：支持展示新版本与更新说明，或在已是最新版本时管理自动检查偏好与崩溃报告目录。</summary>
internal sealed class UpdateDialog : Form
{
    private static readonly Uri DefaultReleasesPage =
        new($"https://github.com/{UpdateService.DefaultRepository}/releases");

    private readonly CheckBox _autoCheck;

    internal bool AutoCheck => _autoCheck.Checked;

    internal UpdateDialog(UpdateInfo? info, string currentVersion, bool autoCheck)
    {
        bool hasUpdate = info is not null;
        Text = "软件更新";
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        ClientSize = hasUpdate ? new Size(640, 480) : new Size(520, 260);
        BackColor = Color.FromArgb(31, 35, 43);
        ForeColor = Color.FromArgb(228, 234, 241);
        Font = new Font("Microsoft YaHei UI", 9F);

        var header = new Panel { Dock = DockStyle.Top, Height = 96, Padding = new Padding(24, 16, 24, 0) };
        var title = new Label
        {
            Text = hasUpdate ? $"发现新版本 {info!.Version}" : $"当前已是最新版本（{currentVersion}）",
            Dock = DockStyle.Top, Height = 34,
            Font = new Font(Font.FontFamily, 15F, FontStyle.Bold),
            ForeColor = Color.FromArgb(136, 207, 245),
        };
        var subtitle = new Label
        {
            Text = hasUpdate
                ? $"当前版本 {currentVersion}  ·  {info!.Installer.Name}  ·  {FormatSize(info.Installer.Size)}"
                : $"更新源：{UpdateService.DefaultRepository}",
            Dock = DockStyle.Top, Height = 24,
            ForeColor = Color.FromArgb(171, 185, 202),
        };
        header.Controls.Add(subtitle);
        header.Controls.Add(title);

        Panel? notesPanel = null;
        if (hasUpdate)
        {
            var notesLabel = new Label
            {
                Text = "更新说明", Dock = DockStyle.Top, Height = 26,
                Padding = new Padding(24, 4, 0, 0),
                ForeColor = Color.FromArgb(205, 215, 228),
            };
            var notes = new TextBox
            {
                Dock = DockStyle.Fill,
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Vertical,
                WordWrap = true,
                BackColor = Color.FromArgb(25, 28, 34),
                ForeColor = Color.FromArgb(224, 229, 237),
                BorderStyle = BorderStyle.FixedSingle,
                Text = string.IsNullOrWhiteSpace(info!.Notes) ? "（该版本没有发布说明）" : info.Notes.Trim(),
                Margin = new Padding(24, 0, 24, 0),
            };
            notesPanel = new Panel { Dock = DockStyle.Fill, Padding = new Padding(24, 0, 24, 8) };
            notesPanel.Controls.Add(notes);
            notesPanel.Controls.Add(notesLabel);
        }

        var footer = new Panel { Dock = DockStyle.Bottom, Height = 112, Padding = new Padding(24, 8, 24, 16) };
        _autoCheck = new CheckBox
        {
            Text = "启动时自动检查更新",
            Checked = autoCheck,
            AutoSize = true,
            Location = new Point(24, 10),
            ForeColor = Color.FromArgb(205, 215, 228),
        };
        var releaseLink = new LinkLabel
        {
            Text = hasUpdate ? "查看 Release 页面" : "查看 Releases 页面",
            AutoSize = true,
            Location = new Point(24, 40),
            LinkColor = Color.FromArgb(129, 201, 239),
            ActiveLinkColor = Color.FromArgb(255, 255, 255),
            VisitedLinkColor = Color.FromArgb(129, 201, 239),
        };
        Uri targetPage = info?.ReleasePage ?? DefaultReleasesPage;
        releaseLink.LinkClicked += (_, _) => OpenReleasePage(targetPage);
        var crashLink = new LinkLabel
        {
            Text = "打开崩溃报告目录",
            AutoSize = true,
            Location = new Point(190, 40),
            LinkColor = Color.FromArgb(171, 185, 202),
            ActiveLinkColor = Color.FromArgb(255, 255, 255),
            VisitedLinkColor = Color.FromArgb(171, 185, 202),
        };
        crashLink.LinkClicked += (_, _) => CrashHandler.OpenCrashReportFolder();

        if (hasUpdate)
        {
            var install = MakeButton("下载并安装", 116);
            install.Location = new Point(ClientSize.Width - 24 - install.Width, 74);
            install.DialogResult = DialogResult.OK;
            var later = MakeButton("稍后", 80);
            later.Location = new Point(install.Left - 10 - later.Width, 74);
            later.DialogResult = DialogResult.Cancel;
            footer.Controls.AddRange(new Control[] { _autoCheck, releaseLink, crashLink, later, install });
            AcceptButton = install;
            CancelButton = later;
        }
        else
        {
            var close = MakeButton("关闭", 88);
            close.Location = new Point(ClientSize.Width - 24 - close.Width, 74);
            close.DialogResult = DialogResult.Cancel;
            footer.Controls.AddRange(new Control[] { _autoCheck, releaseLink, crashLink, close });
            AcceptButton = close;
            CancelButton = close;
        }

        if (notesPanel is not null) Controls.Add(notesPanel);
        Controls.Add(footer);
        Controls.Add(header);
    }

    private Button MakeButton(string text, int width)
    {
        var button = new Button
        {
            Text = text, Width = width, Height = 32,
            FlatStyle = FlatStyle.Flat,
            BackColor = Color.FromArgb(49, 55, 66),
            ForeColor = Color.FromArgb(235, 239, 245),
        };
        button.FlatAppearance.BorderColor = Color.FromArgb(72, 82, 98);
        button.FlatAppearance.MouseOverBackColor = Color.FromArgb(58, 66, 80);
        return button;
    }

    private static void OpenReleasePage(Uri uri)
    {
        try { Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true }); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            MessageBox.Show("无法打开浏览器：" + ex.Message, "PixelCanvas", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private static string FormatSize(long bytes)
    {
        if (bytes <= 0) return "大小未知";
        if (bytes >= 1024 * 1024) return $"{bytes / 1024.0 / 1024.0:F1} MiB";
        return $"{Math.Max(1, bytes / 1024)} KiB";
    }
}
