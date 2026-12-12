namespace PixelCanvas;

internal static class ActorAnalysis
{
    // Compare against a bilinear background fitted to corners; only clear edge-connected pixels.
    internal static void Remove(this ActorProject a, int tolerance, int? key = null)
    {
        int w = a.Width,
            h = a.Height;
        var mask = new byte[w * h];
        Array.Fill(mask, (byte)255);
        var q = new Queue<int>();
        void Visit(int i)
        {
            if (mask[i] == 0)
                return;
            double x = (i % w) / (double)Math.Max(1, w - 1),
                y = (i / w) / (double)Math.Max(1, h - 1);
            for (int shift = 0; shift <= 16; shift += 8)
            {
                int C(int j) => a.Source[j] >> shift & 255;
                double expected = key is int k
                    ? (k >> shift & 255)
                    : ((1 - x) * C(0) + x * C(w - 1)) * (1 - y)
                        + ((1 - x) * C(w * h - w) + x * C(w * h - 1)) * y;
                if (!Argb.IsTransparent(a.Source[i]) && Math.Abs(C(i) - expected) > tolerance)
                    return;
            }
            mask[i] = 0;
            q.Enqueue(i);
        }
        for (int x = 0; x < w; x++)
        {
            Visit(x);
            Visit(w * h - w + x);
        }
        for (int y = 0; y < h; y++)
        {
            Visit(y * w);
            Visit(y * w + w - 1);
        }
        while (q.TryDequeue(out int i))
        {
            if (i % w != 0)
                Visit(i - 1);
            if (i % w != w - 1)
                Visit(i + 1);
            if (i >= w)
                Visit(i - w);
            if (i < w * h - w)
                Visit(i + w);
        }
        a.Mask = mask;
    }

    internal static void Detect(
        this ActorProject a,
        int threshold = 32,
        int gap = 1,
        bool bands = false
    )
    {
        int w = a.Width,
            h = a.Height;
        var seen = new bool[w * h];
        var q = new Queue<int>();
        var boxes = new List<Pose>();
        bool Solid(int i) => Argb.AlphaOf(a.Pixel(i)) >= threshold;
        void Add(int l, int t, int r, int b)
        {
            for (int k = boxes.Count - 1; k >= 0; k--)
            {
                var p = boxes[k];
                if (
                    p.X > r + gap + 1
                    || p.Y > b + gap + 1
                    || p.X + p.W + gap < l
                    || p.Y + p.H + gap < t
                )
                    continue;
                boxes.RemoveAt(k);
                l = Math.Min(l, p.X);
                t = Math.Min(t, p.Y);
                r = Math.Max(r, p.X + p.W - 1);
                b = Math.Max(b, p.Y + p.H - 1);
                k = boxes.Count;
            }
            if (boxes.Count >= 512)
                throw new InvalidDataException("碎片过多，请先去背或提高阈值");
            boxes.Add(new(l, t, r - l + 1, b - t + 1));
        }
        if (bands)
        {
            static IEnumerable<(int, int)> Runs(int length, Func<int, bool> any)
            {
                int start = -1;
                for (int i = 0; i <= length; i++)
                {
                    if (i < length && any(i))
                    {
                        if (start < 0)
                            start = i;
                    }
                    else if (start >= 0)
                    {
                        yield return (start, i - 1);
                        start = -1;
                    }
                }
            }
            foreach (var (t, b) in Runs(h, y => Enumerable.Range(0, w).Any(x => Solid(y * w + x))))
                foreach (
                    var (l, r) in Runs(w, x =>
                        Enumerable.Range(t, b - t + 1).Any(y => Solid(y * w + x))
                    )
                )
                    Add(l, t, r, b);
        }
        else
        {
            void Push(int i)
            {
                if (!seen[i] && Solid(i))
                {
                    seen[i] = true;
                    q.Enqueue(i);
                }
            }
            for (int j = 0; j < seen.Length; j++)
            {
                Push(j);
                if (q.Count == 0)
                    continue;
                int l = w,
                    t = h,
                    r = 0,
                    b = 0;
                while (q.TryDequeue(out int i))
                {
                    int x = i % w,
                        y = i / w;
                    l = Math.Min(l, x);
                    t = Math.Min(t, y);
                    r = Math.Max(r, x);
                    b = Math.Max(b, y);
                    if (x > 0)
                        Push(i - 1);
                    if (x < w - 1)
                        Push(i + 1);
                    if (y > 0)
                        Push(i - w);
                    if (y < h - 1)
                        Push(i + w);
                }
                Add(l, t, r, b);
            }
        }
        a.Replace(boxes.OrderBy(p => p.Y).ThenBy(p => p.X).ToList());
    }

    internal static readonly string[][] Templates =
    [
        ["Idle", "Walk", "Run", "Jump", "Attack", "Hit", "Death"],
        ["Down", "Left", "Right", "Up"],
        ["Idle", "Walk", "Jump", "Attack", "Hit"],
        ["N", "NE", "E", "SE", "S", "SW", "W", "NW"],
    ];

    internal static void Group(this ActorProject a, string by, int template)
    {
        if (by is not ("Smart" or "Row" or "Column"))
            throw new ArgumentException("未知分组方式");
        // Compare low-resolution silhouettes, independent of absolute cell size.
        ulong Shape(Pose p)
        {
            ulong mask = 0;
            for (int y = 0; y < 8; y++)
                for (int x = 0; x < 8; x++)
                    if (
                        Argb.AlphaOf(
                            a.Pixel(
                                (p.Y + (2 * y + 1) * p.H / 16) * a.Width + p.X + (2 * x + 1) * p.W / 16
                            )
                        ) > 63
                    )
                        mask |= 1UL << (y * 8 + x);
            return mask;
        }
        var names = Templates[template];
        bool col = by == "Column";
        int U(Pose p) => col ? p.Y : p.X;
        int V(Pose p) => col ? p.X : p.Y;
        int Height(Pose p) => col ? p.W : p.H;
        var groups = new List<List<Pose>>();
        foreach (var p in a.Frames.OrderBy(V))
        {
            var row = groups.LastOrDefault();
            if (row == null || V(p) >= row.Max(f => V(f) + Height(f)))
                groups.Add(row = []);
            row.Add(p);
        }
        int n = 0;
        foreach (var group in groups)
        {
            Pose? prev = null;
            foreach (var f in group.OrderBy(U))
            {
                if (
                    by == "Smart"
                    && prev != null
                    && (
                        U(f) - U(prev) > 2.5 * prev.W
                        || System.Numerics.BitOperations.PopCount(Shape(f) ^ Shape(prev)) > 36
                        || Math.Abs((double)f.W / f.H - (double)prev.W / prev.H) > 1.5
                    )
                )
                    n++;
                f.Action = n < names.Length ? names[n] : "Action" + n;
                f.Loop = f.Action is not ("Jump" or "Attack" or "Hit" or "Death");
                prev = f;
            }
            n++;
        }
        a.Frames = groups.SelectMany(g => g.OrderBy(U)).ToList();
    }
}
