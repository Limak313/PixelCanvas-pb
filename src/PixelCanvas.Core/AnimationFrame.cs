namespace PixelCanvas;

/// <summary>动画中的一帧；每帧拥有独立图层与撤销历史。</summary>
public sealed class AnimationFrame
{
    internal const int MaxTagLength = 64;
    internal const int MinDurationMs = 10;
    internal const int MaxDurationMs = 60_000;

    public List<Layer> Layers { get; set; }
    public int ActiveLayer { get; set; }
    internal string? Tag { get; set; }
    internal int? DurationMs { get; set; }
    public AnimationFrame(List<Layer> layers, int activeLayer = 0) { Layers = layers; ActiveLayer = activeLayer; }

    internal static bool ValidDetails(string? tag, int? durationMs) =>
        (tag is null || (tag.Length <= MaxTagLength && !string.IsNullOrWhiteSpace(tag) && !tag.Any(char.IsControl))) &&
        (durationMs is null or >= MinDurationMs and <= MaxDurationMs);
}
