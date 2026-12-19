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
        Text = UiText.UpdateTitle;
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        ClientSize = hasUpdate ? new Size(640, 480) : new Size(540, 260);
        BackColor = PixelTheme.ChromeBg;
        ForeColor = PixelTheme.TextPrimary;
        Font = UiText.CreateUiFont(9F);
        PixelTheme.ApplyDarkTitleBar(this);

        var header = new Panel { Dock = DockStyle.Top, Height = 102, Padding = new Padding(24, 16, 24, 0), BackColor = PixelTheme.ChromeBg };
        var title = new Label
        {
            Text = hasUpdate ? UiText.UpdateDialogNewVersion(info!.Version) : UiText.UpdateDialogUpToDate(currentVersion),
            Dock = DockStyle.Top, Height = 40,
            Font = new Font(Font.FontFamily, 15F, FontStyle.Bold),
            ForeColor = PixelTheme.AccentBright,
        };
        var subtitle = new Label
        {
            Text = hasUpdate
                ? UiText.UpdateDialogSubtitleAvailable(currentVersion, info!.Installer.Name, FormatSize(info.Installer.Size))
                : UiText.UpdateDialogSubtitleSource(UpdateService.DefaultRepository),
            Dock = DockStyle.Top, Height = 40,
            ForeColor = PixelTheme.TextSecondary,
        };
        header.Controls.Add(subtitle);
        header.Controls.Add(title);

        Panel? notesPanel = null;
        if (hasUpdate)
        {
            var notesLabel = new Label
            {
                Text = UiText.UpdateDialogReleaseNotes, Dock = DockStyle.Top, Height = 26,
                Padding = new Padding(24, 4, 0, 0),
                ForeColor = PixelTheme.TextSecondary,
            };
            var notes = new TextBox
            {
                Dock = DockStyle.Fill,
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Vertical,
                WordWrap = true,
                BackColor = PixelTheme.InputBg,
                ForeColor = PixelTheme.TextPrimary,
                BorderStyle = BorderStyle.FixedSingle,
                Text = string.IsNullOrWhiteSpace(info!.Notes) ? UiText.UpdateDialogNoNotes : info.Notes.Trim(),
                Margin = new Padding(24, 0, 24, 0),
            };
            PixelTheme.ApplyDarkScrollbars(notes);
            notesPanel = new Panel { Dock = DockStyle.Fill, Padding = new Padding(24, 0, 24, 8), BackColor = PixelTheme.ChromeBg };
            notesPanel.Controls.Add(notes);
            notesPanel.Controls.Add(notesLabel);
        }

        var footer = new Panel { Dock = DockStyle.Bottom, Height = 112, Padding = new Padding(24, 8, 24, 16), BackColor = PixelTheme.ChromeBg };
        _autoCheck = new PixelCheckBox
        {
            Text = UiText.UpdateDialogAutoCheck,
            Checked = autoCheck,
            AutoSize = true,
            Location = new Point(24, 10),
            ForeColor = PixelTheme.TextPrimary,
        };
        var releaseLink = new LinkLabel
        {
            Text = hasUpdate ? UiText.UpdateDialogViewRelease : UiText.UpdateDialogViewReleases,
            AutoSize = true,
            Location = new Point(24, 40),
            LinkColor = PixelTheme.Accent,
            ActiveLinkColor = Color.White,
            VisitedLinkColor = PixelTheme.Accent,
        };
        Uri targetPage = info?.ReleasePage ?? DefaultReleasesPage;
        releaseLink.LinkClicked += (_, _) => OpenReleasePage(targetPage);
        var crashLink = new LinkLabel
        {
            Text = UiText.UpdateDialogOpenCrashReports,
            AutoSize = true,
            Location = new Point(218, 40),
            LinkColor = PixelTheme.TextSecondary,
            ActiveLinkColor = Color.White,
            VisitedLinkColor = PixelTheme.TextSecondary,
        };
        crashLink.LinkClicked += (_, _) => CrashHandler.OpenCrashReportFolder();

        if (hasUpdate)
        {
            var install = MakeButton(UiText.UpdateDialogDownloadInstall, 148, PixelButtonTone.Primary);
            install.Location = new Point(ClientSize.Width - 24 - install.Width, 74);
            install.DialogResult = DialogResult.OK;
            var later = MakeButton(UiText.UpdateDialogLater, 88);
            later.Location = new Point(install.Left - 10 - later.Width, 74);
            later.DialogResult = DialogResult.Cancel;
            footer.Controls.AddRange(new Control[] { _autoCheck, releaseLink, crashLink, later, install });
            AcceptButton = install;
            CancelButton = later;
        }
        else
        {
            var close = MakeButton(UiText.Close, 88, PixelButtonTone.Primary);
            close.Location = new Point(ClientSize.Width - 24 - close.Width, 74);
            close.DialogResult = DialogResult.Cancel;
            footer.Controls.AddRange(new Control[] { _autoCheck, releaseLink, crashLink, close });
            AcceptButton = close;
            CancelButton = close;
        }

        if (notesPanel is not null) Controls.Add(notesPanel);
        Controls.Add(footer);
        Controls.Add(header);
        DialogLayout.Fixed(this, minimumContentHeight: hasUpdate ? 300 : 220);
    }

    private static PixelButton MakeButton(string text, int width, PixelButtonTone tone = PixelButtonTone.Default) => new()
    {
        Text = text,
        Width = width,
        Height = 32,
        Tone = tone,
    };

    private static void OpenReleasePage(Uri uri)
    {
        try { Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true }); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            MessageBox.Show(UiText.UpdateDialogOpenBrowserFailed(ex.Message), "PixelCanvas", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private static string FormatSize(long bytes)
    {
        if (bytes <= 0) return UiText.UpdateDialogUnknownSize;
        if (bytes >= 1024 * 1024) return $"{bytes / 1024.0 / 1024.0:F1} MiB";
        return $"{Math.Max(1, bytes / 1024)} KiB";
    }
}
