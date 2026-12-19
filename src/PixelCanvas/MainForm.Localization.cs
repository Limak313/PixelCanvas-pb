using System.Drawing;
using System.Windows.Forms;

namespace PixelCanvas;

/// <summary>主窗口双语热切换：集中管理控件本地化回调与状态栏语言菜单。</summary>
public sealed partial class MainForm
{
    private readonly List<Action> _localizers = new();
    private bool _applyingLocalization;
    private LinkLabel _languageLink = null!;
    private ContextMenuStrip? _languageMenu;
    private ToolStripMenuItem? _langAutoItem;
    private ToolStripMenuItem? _langZhItem;
    private ToolStripMenuItem? _langEnItem;

    /// <summary>注册一个本地化刷新动作并立即执行一次。</summary>
    private void RegisterLocalizer(Action apply)
    {
        _localizers.Add(apply);
        apply();
    }

    private LinkLabel BuildLanguageLink()
    {
        _languageMenu = new ContextMenuStrip
        {
            Renderer = new PixelTheme.PixelMenuRenderer(),
            BackColor = PixelTheme.CardBg,
            ForeColor = PixelTheme.TextPrimary,
            ShowImageMargin = true,
        };
        _langAutoItem = new ToolStripMenuItem();
        _langZhItem = new ToolStripMenuItem(UiText.LanguageZhCn);
        _langEnItem = new ToolStripMenuItem(UiText.LanguageEn);

        _langAutoItem.Click += (_, _) => SetLanguagePreference(UiLanguagePreference.Auto);
        _langZhItem.Click += (_, _) => SetLanguagePreference(UiLanguagePreference.ZhCn);
        _langEnItem.Click += (_, _) => SetLanguagePreference(UiLanguagePreference.En);

        _languageMenu.Items.AddRange(new ToolStripItem[] { _langAutoItem, new ToolStripSeparator(), _langZhItem, _langEnItem });

        _languageLink = new LinkLabel
        {
            Dock = DockStyle.Right,
            AutoSize = true,
            Padding = new Padding(8, 0, 4, 0),
            TextAlign = ContentAlignment.MiddleCenter,
            LinkColor = PixelTheme.Accent,
            ActiveLinkColor = Color.White,
            VisitedLinkColor = PixelTheme.Accent,
        };
        _languageLink.LinkClicked += (_, _) =>
        {
            SyncLanguageMenuChecks();
            _languageMenu.Show(_languageLink, new Point(_languageLink.Width, 0), ToolStripDropDownDirection.AboveLeft);
        };
        RegisterLocalizer(() =>
        {
            _languageLink.Text = UiText.LanguageMenuButton;
            _languageLink.AccessibleName = UiText.LanguageMenuAccessibleName;
            _toolTip.SetToolTip(_languageLink, UiText.LanguageMenuToolTip);
            if (_langAutoItem is not null) _langAutoItem.Text = UiText.LanguageAuto;
            SyncLanguageMenuChecks();
        });
        return _languageLink;
    }

    private void SyncLanguageMenuChecks()
    {
        UiLanguagePreference pref = UiText.CurrentPreference;
        if (_langAutoItem is not null) _langAutoItem.Checked = pref == UiLanguagePreference.Auto;
        if (_langZhItem is not null) _langZhItem.Checked = pref == UiLanguagePreference.ZhCn;
        if (_langEnItem is not null) _langEnItem.Checked = pref == UiLanguagePreference.En;
    }

    /// <summary>切换语言偏好并立即热刷新整个主窗口。</summary>
    internal void SetLanguagePreference(UiLanguagePreference preference, bool save = true)
    {
        UiText.SetPreference(preference, save && _preferencesRoot is not null, _preferencesRoot);
        ApplyLocalization();
    }

    /// <summary>按当前 <see cref="UiText.CurrentLanguage"/> 刷新主窗口全部文案、字体、提示与无障碍名称。</summary>
    internal void ApplyLocalization()
    {
        if (IsDisposed || Disposing) return;
        _applyingLocalization = true;
        SuspendLayout();
        try
        {
            if (!string.Equals(Font.FontFamily.Name, UiText.FontFamilyName, StringComparison.OrdinalIgnoreCase))
            {
                var oldFont = Font;
                Font = UiText.CreateUiFont(9F);
                oldFont.Dispose();
            }

            foreach (var apply in _localizers) apply();

            foreach (var swatch in _swatches)
            {
                if (swatch.Tag is string hex) _toolTip.SetToolTip(swatch, UiText.SwatchToolTip(hex));
            }

            _timeline?.ApplyLocalization();
            UpdateSizeLabel();
            UpdateTitle();
            UpdateStatus();
        }
        finally
        {
            _applyingLocalization = false;
            ResumeLayout(true);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            StopMcpPipe();
            if (_sidebarWheelFilter is not null)
            {
                Application.RemoveMessageFilter(_sidebarWheelFilter);
                _sidebarWheelFilter = null;
            }
            _languageMenu?.Dispose();
            _languageMenu = null;
            _recentMenu?.Dispose();
            _recentMenu = null;
            ReleaseRecoveryLockOnly();
            _autosaveTimer.Dispose();
            _alphaNoticeTimer.Dispose();
            _previewTimer.Stop();
            _previewTimer.Dispose();
            _brandIcon?.Dispose();
            _brandIcon = null;
            _workspaceTip.Dispose();
            _toolTip.Dispose();
        }
        base.Dispose(disposing);
    }
}
