namespace PixelCanvas;

/// <summary>
/// 播放时钟：按累计耗时直接算出应显示的帧号，而不是每次 Tick 累加一帧。
/// WinForms 定时器实际精度约 15 ms，逐帧累加会让 30/60 fps 越播越慢；
/// 用已过时间反推帧号可让播放速率与设定帧率一致，仅受定时器单次精度限制。
/// </summary>
internal static class AnimationClock
{
    /// <summary>
    /// 从 <paramref name="startFrame"/> 起，播放 <paramref name="elapsedMs"/> 毫秒后应显示的帧索引（循环取模）。
    /// </summary>
    internal static int FrameIndex(long elapsedMs, int fps, int frameCount, int startFrame)
    {
        if (frameCount <= 1 || fps <= 0 || elapsedMs <= 0) return Math.Clamp(startFrame, 0, Math.Max(0, frameCount - 1));
        long advanced = (long)((double)elapsedMs * fps / 1000.0);
        long index = (startFrame + advanced) % frameCount;
        return (int)(index < 0 ? index + frameCount : index);
    }

    // Counting in 1/fps of a millisecond keeps default frame periods exact at fractional rates.
    internal static long DurationUnits(AnimationFrame frame, int fps) => frame.DurationMs is { } ms ? (long)ms * fps : 1000L;

    internal static int FrameIndex(long elapsedMs, int fps, IReadOnlyList<AnimationFrame> frames, int startFrame)
    {
        int start = Math.Clamp(startFrame, 0, Math.Max(0, frames.Count - 1));
        if (frames.Count <= 1 || fps <= 0 || elapsedMs <= 0) return start;
        if (frames.All(frame => frame.DurationMs is null)) return FrameIndex(elapsedMs, fps, frames.Count, start);

        long cycle = frames.Sum(frame => DurationUnits(frame, fps));
        long time = elapsedMs % cycle * fps % cycle;
        for (int offset = 0; offset < frames.Count; offset++)
        {
            int index = (start + offset) % frames.Count;
            long duration = DurationUnits(frames[index], fps);
            if (time < duration) return index;
            time -= duration;
        }
        return start;
    }

    /// <summary>
    /// 定时器轮询间隔：取半个帧周期，让帧号计算有机会落在正确时刻；
    /// 下限 5 ms（不空转 CPU），上限 60 ms（低帧率时也保持响应）。
    /// </summary>
    internal static int PollIntervalMs(int fps) => Math.Clamp(500 / Math.Max(1, fps), 5, 60);

    internal static int PollIntervalMs(int fps, IReadOnlyList<AnimationFrame> frames)
    {
        int interval = PollIntervalMs(fps);
        foreach (var frame in frames)
            if (frame.DurationMs is { } ms) interval = Math.Min(interval, Math.Max(5, ms / 2));
        return interval;
    }
}
