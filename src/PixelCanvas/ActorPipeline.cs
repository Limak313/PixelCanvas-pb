namespace PixelCanvas;

internal static class ActorPipeline
{
    internal static ActorProject Open(string path)
    {
        if (ActorProject.IsActor(path))
            return ActorProject.Load(path);
        using var b = new Bitmap(path);
        if (b.Width > 16384 || b.Height > 16384 || (long)b.Width * b.Height > 16777216)
            throw new InvalidDataException("原图过大");
        return ActorProject.Create(
            b.Width,
            b.Height,
            ImageImport.PixelsFromImage(b, b.Width, b.Height, out _).Pixels
        );
    }

    internal static void Background(ActorProject a, ActorOptions o)
    {
        a.MaskWarning = null;
        switch (o.Background)
        {
            case "Auto":
            case "AI":
                bool ai = o.Background == "AI";
                if (!ai && a.Source.Any(Argb.IsTransparent))
                {
                    Array.Fill(a.Mask, (byte)255);
                    break;
                }
                var candidate = ai ? ActorModel.Predict(a) : null;
                a.Remove(o.Tolerance);
                int removed = a.Mask.Count(v => v == 0);
                if (!ai && removed * 20 >= a.Mask.Length)
                    break;
                if (candidate == null && !File.Exists(ActorModel.FileName))
                {
                    a.MaskWarning = "无法可靠区分背景，请检查蒙版或安装本地模型";
                    Array.Fill(a.Mask, (byte)255);
                    break;
                }
                ChooseMask(a, candidate ?? ActorModel.Predict(a), removed);
                break;
            case "Gradient":
                a.Remove(o.Tolerance);
                break;
            case "Solid":
                a.Remove(o.Tolerance, a.Source[0]);
                break;
            case "Original":
                Array.Fill(a.Mask, (byte)255);
                break;
            default:
                throw new ArgumentException("未知背景");
        }
    }

    internal static void ChooseMask(ActorProject a, byte[] prediction, int removed)
    {
        int n = a.Source.Length;
        bool alpha = a.Source.Any(Argb.IsTransparent);
        if (alpha) Array.Fill(a.Mask, (byte)255);
        bool reliable = alpha || (removed >= n / 2 && removed < n);
        if (!reliable) RecoverPalette(a, prediction);
        int expected = 0, actual = 0, shared = 0;
        for (int i = 0; i < n; i++)
        {
            if (Argb.AlphaOf(a.Source[i]) < 32) continue;
            if (a.Mask[i] >= 128) expected++;
            if (prediction[i] < 128) continue;
            actual++;
            if (a.Mask[i] >= 128) shared++;
        }
        if (reliable && (shared * 5 < expected * 4 || shared * 5 < actual * 4))
        {
            a.MaskWarning = "AI 蒙版疑似主体残缺或背景残留，已回退到原透明度或边缘去背，请复核";
            return;
        }
        if (actual == 0 || actual * 200L < n || actual * 20 > n * 19)
        {
            a.MaskWarning = "主体面积异常，请检查蒙版";
            if (!reliable) Array.Fill(a.Mask, (byte)255);
            return;
        }
        if (!alpha) a.Mask = prediction;
    }

    // Reconnect repeated sprite colours to a confident seed on textured backgrounds.
    // Never grow through an edge colour or an isolated, unrelated palette.
    internal static void RecoverPalette(ActorProject a, byte[] prediction)
    {
        int w = a.Width, n = a.Source.Length;
        if (n > 1048576) return;
        var counts = new Dictionary<int, int>();
        var edge = new HashSet<int>();
        for (int i = 0; i < n; i++)
        {
            int p = a.Source[i];
            if (i < w || i >= n - w || i % w == 0 || i % w == w - 1) edge.Add(p);
            counts[p] = counts.GetValueOrDefault(p) + 1;
        }
        if (counts.Count < n / 8) return;
        var queue = new Queue<int>();
        var seen = new bool[n];
        int confirmed = 0;
        bool Candidate(int i) => counts[a.Source[i]] >= 3 && !edge.Contains(a.Source[i]);
        void Visit(int i)
        {
            if (!seen[i] && Candidate(i))
            {
                seen[i] = true;
                queue.Enqueue(i);
            }
        }
        for (int i = 0; i < n; i++)
            if (prediction[i] >= 160)
            {
                confirmed++;
                Visit(i);
            }
        if (queue.Count < 8 || queue.Count * 3 < confirmed) return;
        int recovered = 0;
        while (queue.TryDequeue(out int i))
        {
            if (prediction[i] < 128) recovered++;
            prediction[i] = 255;
            // All border pixels were excluded above.
            for (int dy = -w; dy <= w; dy += w)
                for (int dx = -1; dx <= 1; dx++)
                    Visit(i + dy + dx);
        }
        if (recovered > confirmed / 3)
            a.MaskWarning = "疑似主体残缺，已按相邻像素调色板补回，请复核";
    }

    internal static void Slice(ActorProject a, ActorOptions o)
    {
        if (o.Layout == "Grid")
            a.Grid(o.Cols, o.Rows);
        else if (o.Layout is "Free" or "Bands")
            a.Detect(o.Threshold, o.Gap, o.Layout == "Bands");
        else
            throw new ArgumentException("未知排布");
        a.Group(o.Group, o.Template);
        if (o.Width > 0)
            a.SizeX = o.Width;
        if (o.Height > 0)
            a.SizeY = o.Height;
        if (o.Mode == "Custom")
            foreach (var p in a.Frames)
            {
                p.AnchorX = o.AnchorX;
                p.AnchorY = o.AnchorY;
            }
        a.Align(o.Mode, o.Preset);
        a.Recipe = o;
    }

    internal static ActorProject Process(ActorJob j)
    {
        var a = Open(j.Input);
        if (!ActorProject.IsActor(j.Input))
        {
            Background(a, j.Options);
            Slice(a, j.Options);
        }
        return a;
    }
}
