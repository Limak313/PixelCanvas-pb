using System.Windows.Forms;

namespace PixelCanvas;

public sealed partial class MainForm
{
    // ---------- 画布与工程状态（纯数据，不依赖控件） ----------
    private HistoryBudget _historyBudget = new();
    private AnimationFrame CurrentFrame => _frames[_activeFrame];
    private List<Layer> ActiveLayers => CurrentFrame.Layers;
    private int ActiveLayerIndex { get => CurrentFrame.ActiveLayer; set => CurrentFrame.ActiveLayer = value; }
    private Layer ActiveLayer => ActiveLayers[ActiveLayerIndex];
    private PixelGrid ActiveGrid => ActiveLayer.Grid;
    private bool _updatingLayers;
    private List<string> _palette;
    private int _currentColor;
    private string? _projectPath;
    private byte[]? _projectFingerprint;
    private bool _recoveryPending;
    private bool _dirty;
    private bool _manualZoom;
    private bool _centerCanvas;

    // ---------- 视图模式状态 ----------
    private bool _immersive, _leftWasVisible, _rightWasVisible, _bottomWasVisible;
    private FormBorderStyle _previousBorder;
    private FormWindowState _previousWindowState;

    // ---------- 动画状态 ----------
    private List<AnimationFrame> _frames = new();
    private int _activeFrame;
    private int _fps = 8;
    private bool _updatingFrames, _playing;
    private readonly System.Diagnostics.Stopwatch _playClock = new();
    private int _playStartFrame;
}
