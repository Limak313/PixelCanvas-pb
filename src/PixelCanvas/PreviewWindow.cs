using System.Drawing;
using System.Windows.Forms;

namespace PixelCanvas;

internal sealed class PreviewWindow : Form
{
    private readonly CanvasPreviewControl _view = new() { Dock = DockStyle.Fill, FitMode = true };
    private readonly Label _info = new()
    {
        Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft,
        ForeColor = PixelTheme.TextMuted, AutoEllipsis = true
    };
    private readonly PixelButton _mode = new() { Dock = DockStyle.Right, Width = 68 };
    private readonly PixelButton _play = new() { Dock = DockStyle.Right, Width = 76 };
    private Size _sourceSize;
    private string _details = "";

    internal PreviewWindow(Func<Bitmap?> source, Action togglePlayback)
    {
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        ClientSize = LogicalToDeviceUnits(new Size(480, 368));
        Padding = new Padding(8);
        var bar = new Panel { Dock = DockStyle.Bottom, Height = 38, Padding = new Padding(0, 8, 0, 0) };
        bar.Controls.AddRange([_info, _mode, _play]);
        Controls.AddRange([_view, bar]);
        _view.SetLiveSource(source);
        _view.Resize += (_, _) => UpdateScale();
        _mode.Click += (_, _) =>
        {
            _view.FitMode = !_view.FitMode;
            UpdateScale();
            RefreshPixels();
        };
        _play.Click += (_, _) => togglePlayback();
        PixelTheme.ApplyThemeTree(this);
        void FitBar()
        {
            Padding = new Padding(LogicalToDeviceUnits(6));
            bar.Height = Font.Height + 18;
            _mode.Width = Math.Max(64, LogicalToDeviceUnits(56));
            _play.Width = Math.Max(72, LogicalToDeviceUnits(60));
            UpdateScale();
        }
        FontChanged += (_, _) => FitBar();
        WindowRequest.Track(this, (dpi, area) => new Size(
            Math.Min(area.Width, Math.Max(360, 300 * dpi / 96)),
            Math.Min(area.Height, Math.Max(210, 160 * dpi / 96))), FitBar);
        FitBar();
    }

    internal void ApplyLocalization(Font font)
    {
        Font = font;
        Text = $"{UiText.GroupPreview} · PixelCanvas";
        _view.AccessibleName = UiText.GroupPreview;
        _mode.AccessibleDescription = UiText.PreviewModeTip;
        _play.AccessibleDescription = UiText.PreviewPlayTip;
    }

    internal void RefreshPixels(Rectangle region = default) => _view.InvalidatePixels(region);

    internal void Sync(Size size, int frame, int count, bool previewPlaying, bool mainPlaying)
    {
        _sourceSize = size;
        _details = $"{size.Width}×{size.Height}" + (count > 1 ? $" · {frame + 1}/{count}" : "");
        _play.Enabled = count > 1 && !mainPlaying;
        _play.Text = previewPlaying ? UiText.FrameStop : UiText.FramePlay;
        _play.Tone = previewPlaying ? PixelButtonTone.Danger : PixelButtonTone.Success;
        UpdateScale();
        RefreshPixels();
    }

    private void UpdateScale()
    {
        _mode.Text = _view.FitMode ? UiText.PreviewModeFit : UiText.PreviewModeOneToOne;
        _mode.Active = _view.FitMode;
        _info.Text = $"{_view.GetScaleBadge(_sourceSize)} · {_details}";
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData != Keys.Escape) return base.ProcessCmdKey(ref msg, keyData);
        Close();
        return true;
    }
}
