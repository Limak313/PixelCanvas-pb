using System.Windows.Forms;

namespace PixelCanvas;

public sealed partial class MainForm
{
    // ---------- 画布与工程状态（纯数据，不依赖控件） ----------
    internal EditorSession Session { get; } = new();
    private CanvasDocument Document => Session.Document;
    private HistoryBudget _historyBudget { get => Session.Budget; set => Session.Budget = value; }
    private StructureUndo _structureUndo => Session.History.Structure;
    private AnimationFrame CurrentFrame => _frames[_activeFrame];
    private List<Layer> ActiveLayers => CurrentFrame.Layers;
    private int ActiveLayerIndex { get => CurrentFrame.ActiveLayer; set => CurrentFrame.ActiveLayer = value; }
    private Layer ActiveLayer => ActiveLayers[ActiveLayerIndex];
    private PixelGrid ActiveGrid => ActiveLayer.Grid;
    private bool _updatingLayers;
    private List<string> _palette { get => Document.Palette; set => Document.Palette = value; }
    private int _currentColor;
    private string? _projectPath => Session.Path;
    private byte[]? _projectFingerprint => Session.Fingerprint;
    private bool _recoveryPending;
    private bool _dirty { get => Session.Dirty; set => Session.Dirty = value; }
    private bool _manualZoom;
    private bool _centerCanvas;

    // ---------- 视图模式状态 ----------
    private bool _immersive, _leftWasVisible, _rightWasVisible, _bottomWasVisible;
    private FormBorderStyle _previousBorder;
    private FormWindowState _previousWindowState;

    // ---------- 动画状态 ----------
    private List<AnimationFrame> _frames { get => Document.Frames; set => Document.Frames = value; }
    private int _activeFrame { get => Document.ActiveFrame; set => Document.ActiveFrame = value; }
    private int _fps { get => Document.Fps; set => Document.Fps = value; }
    private bool _updatingFrames, _playing;
    private readonly System.Diagnostics.Stopwatch _playClock = new();
    private int _playStartFrame;
}
