namespace PixelCanvas;

internal static class ActorMotion
{
    internal static readonly string[] Modes = ["Smart", "Feet", "Center", "Custom", "Original"];
    internal static readonly string[] Presets =
    [
        "Auto",
        "Idle",
        "Walk",
        "Run",
        "Jump",
        "Attack",
        "Hit",
        "VFX",
    ];

    internal static void Align(
        this ActorProject a,
        string mode,
        string preset = "Auto",
        Pose? only = null
    )
    {
        if (!Modes.Contains(mode) || !Presets.Contains(preset))
            throw new ArgumentException("未知对齐方式");
        foreach (var group in a.Frames.GroupBy(f => f.Action))
        {
            string type = preset == "Auto" ? group.Key : preset;
            var points = group
                .Select(f =>
                {
                    var xs = new int[f.W];
                    int foot = 0;
                    for (int y = 0; y < f.H; y++)
                        for (int x = 0; x < f.W; x++)
                            if (Argb.AlphaOf(a.Pixel((y + f.Y) * a.Width + f.X + x)) >= 96)
                            {
                                xs[x]++;
                                foot = y + 1;
                            }
                    // Heavier columns favour the torso over outstretched limbs.
                    long mass = xs.Sum(x => (long)x * x),
                        sum = 0;
                    int mid = f.W / 2;
                    for (int x = 0; x < xs.Length && mass > 0; x++)
                    {
                        sum += (long)xs[x] * xs[x];
                        if (sum * 2 > mass)
                        {
                            mid = x;
                            break;
                        }
                    }
                    return (f, mid, foot);
                })
                .ToArray();
            int baseY = points.Max(p => p.foot),
                baseX = points[0].mid;
            foreach (var (f, mid, foot) in points)
            {
                if (only != null && f.Id != only.Id)
                    continue;
                f.Mode = mode;
                f.Preset = preset;
                var (ax, ay) = mode switch
                {
                    "Original" => (a.SizeX / 2, a.SizeY),
                    "Center" => (f.W / 2, (f.H + a.SizeY) / 2),
                    "Feet" => (f.W / 2, foot),
                    "Custom" => (f.AnchorX, f.AnchorY),
                    _ => type switch
                    {
                        "Run" or "Jump" => (mid, baseY),
                        "Hit" => (baseX, baseY),
                        "VFX" => (f.W / 2, (f.H + a.SizeY) / 2),
                        "Attack" => (mid, baseY),
                        _ => (mid, foot),
                    },
                };
                f.Dx = a.SizeX / 2 - ax;
                f.Dy = a.SizeY - ay;
            }
        }
    }

    internal static List<string> Inspect(this ActorProject a)
    {
        var issues = new List<string>();
        if (a.MaskWarning != null) issues.Add(a.MaskWarning);
        var last = new Dictionary<string, (int x, int y, int count, int color)>();
        uint? previous = null;
        int index = 0;
        foreach (var f in a.Frames)
        {
            index++;
            void Flag(string why) => issues.Add($"{index} {f.Action} · {why}");
            int count = 0;
            long x = 0,
                y = 0,
                r = 0,
                g = 0,
                b = 0;
            bool edge = false;
            var pixels = a.Render(f).Layers[0].Grid.RawPixels;
            for (int i = 0; i < pixels.Length; i++)
            {
                int p = pixels[i];
                if (Argb.AlphaOf(p) < 32)
                    continue;
                count++;
                x += i % a.SizeX;
                y += i / a.SizeX;
                r += p >> 16 & 255;
                g += p >> 8 & 255;
                b += p & 255;
                if (
                    i % a.SizeX == 0
                    || i % a.SizeX == a.SizeX - 1
                    || i < a.SizeX
                    || i >= pixels.Length - a.SizeX
                )
                    edge = true;
            }
            uint fingerprint = 2166136261;
            foreach (int p in pixels)
                fingerprint = unchecked((fingerprint ^ (uint)p) * 16777619);
            if (previous == fingerprint)
                Flag("疑似重复帧");
            previous = fingerprint;

            if (f.Dx < 0 || f.Dy < 0 || f.W + f.Dx > a.SizeX || f.H + f.Dy > a.SizeY)
            {
                bool clipped = false;
                for (int row = 0; row < f.H && !clipped; row++)
                    for (int column = 0; column < f.W; column++)
                    {
                        if ((uint)(column + f.Dx) < a.SizeX && (uint)(row + f.Dy) < a.SizeY)
                            continue;
                        if (Argb.AlphaOf(a.Pixel((row + f.Y) * a.Width + f.X + column)) > 0)
                        {
                            clipped = true;
                            break;
                        }
                    }
                if (clipped)
                    Flag("主体越界");
            }
            if (count == 0)
            {
                Flag("空帧");
                continue;
            }
            if (edge)
                Flag("贴边，请检查裁切");
            if (count > pixels.Length * .95)
                Flag("疑似背景残留");
            int cx = (int)(x / count),
                cy = (int)(y / count),
                color = (int)((r + g + b) / (3 * count));
            if (last.TryGetValue(f.Action, out var prev))
            {
                if (Math.Abs(cx - prev.x) > a.SizeX / 4 || Math.Abs(cy - prev.y) > a.SizeY / 3)
                    Flag("位置突变");
                if (count * 2 < prev.count || count > prev.count * 2)
                    Flag("面积突变，检查部件");
                if (Math.Abs(prev.color - color) > 70)
                    Flag("亮度突变");
            }
            last[f.Action] = (cx, cy, count, color);
        }
        return issues;
    }
}
