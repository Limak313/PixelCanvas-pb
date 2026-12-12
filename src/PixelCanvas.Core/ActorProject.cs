using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace PixelCanvas;

internal sealed record Pose(int X, int Y, int W, int H)
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public string Action { get; set; } = "Idle";
    public int Ms { get; set; } = 125;
    public bool Loop { get; set; } = true;
    public int Dx { get; set; }
    public int Dy { get; set; }
    public string Mode { get; set; } = "Original";
    public string Preset { get; set; } = "Auto";
    public int AnchorX { get; set; }
    public int AnchorY { get; set; }

    // Signed source coordinates survive re-cropping. Zero paint is an explicit erase.
    public Dictionary<long, int> Ink { get; init; } = new();

    public long Key(int x, int y) => ((long)(y + Y - Dy) << 32) | (uint)(x + X - Dx);

    public Pose Crop(int x, int y, int w, int h) =>
        this with
        {
            X = x,
            Y = y,
            W = w,
            H = h,
            Dx = Dx + x - X,
            Dy = Dy + y - Y,
        };
}

internal sealed class ActorProject
{
    public int Width { get; set; }
    public int Height { get; set; }
    public int SizeX { get; set; }
    public int SizeY { get; set; }
    public List<Pose> Frames { get; set; } = [];
    public int Columns { get; set; } = 4;
    public string? MaskWarning { get; set; }
    public ActorOptions Recipe { get; set; } = new();
    public Dictionary<string, string> Outputs { get; set; } = new();
    internal int[] Source = [];
    internal byte[] Mask = [];

    internal static ActorProject Create(int w, int h, int[] pixels)
    {
        var a = new ActorProject
        {
            Width = w,
            Height = h,
            Source = pixels,
            Mask = new byte[pixels.Length],
        };
        Array.Fill(a.Mask, (byte)255);
        a.Grid(1, 1);
        return a;
    }

    internal void Grid(int cols, int rows)
    {
        if (cols < 1 || rows < 1 || cols > Width || rows > Height || (long)rows * cols > 128)
            throw new ArgumentException("行列超限");
        var list = new List<Pose>();
        for (int j = 0; j < rows; j++)
            for (int i = 0; i < cols; i++)
            {
                int x = i * Width / cols,
                    y = j * Height / rows;
                list.Add(new(x, y, (i + 1) * Width / cols - x, (j + 1) * Height / rows - y));
            }
        Replace(list);
    }

    internal void Replace(List<Pose> list)
    {
        if (list.Count is < 1 or > 128)
            throw new InvalidDataException("未找到角色或超过 128 帧，请调整阈值或手动切帧。");
        // Only migrate paint when both directions have a unique spatial match.
        static bool Overlap(Pose p, Pose q) =>
            p.X < q.X + q.W && q.X < p.X + p.W && p.Y < q.Y + q.H && q.Y < p.Y + p.H;
        foreach (var old in Frames.Where(f => f.Ink.Count != 0))
        {
            var candidates = list.Where(f => Overlap(f, old)).ToList();
            if (candidates.Count != 1 || Frames.Count(f => Overlap(f, candidates[0])) != 1)
                throw new InvalidOperationException(
                    $"第 {Frames.IndexOf(old) + 1} 帧 {old.Action} 与 {candidates.Count} 个新区域相交，精修内容无法唯一匹配。已保留原图，请使用重划切框。"
                );
            var next = candidates[0];
            list[list.IndexOf(next)] = old.Crop(next.X, next.Y, next.W, next.H);
        }
        Frames = list;
        SizeX = Math.Min(1024, list.Max(f => f.W));
        SizeY = Math.Min(1024, list.Max(f => f.H));
    }

    internal int Pixel(int i)
    {
        int p = Source[i],
            a = (Argb.AlphaOf(p) * Mask[i] + 127) / 255;
        return a == 0 ? 0 : (p & 0xffffff) | (a << 24);
    }

    internal AnimationFrame Render(Pose f)
    {
        var g = new PixelGrid(SizeX, SizeY);
        for (int y = 0; y < SizeY; y++)
            for (int x = 0; x < SizeX; x++)
            {
                int sx = x - f.Dx,
                    sy = y - f.Dy;
                if (!f.Ink.TryGetValue(f.Key(x, y), out int p) && (uint)sx < f.W && (uint)sy < f.H)
                    p = Pixel((sy + f.Y) * Width + sx + f.X);
                g.RawPixels[y * SizeX + x] = p;
            }
        return new([new Layer("Composite", g)]) { Tag = f.Action, DurationMs = f.Ms };
    }

    internal void Validate()
    {
        if (
            Width is < 1 or > 16384
            || Height is < 1 or > 16384
            || (long)Width * Height > 16777216
            || SizeX is < 1 or > 1024
            || SizeY is < 1 or > 1024
            || Columns is < 1 or > 128
            || Recipe == null
            || Frames == null
            || Frames.Any(f => f == null || f.Ink == null)
            || Frames.Count is < 1 or > 128
            || Frames.Select(f => f.Id).Distinct().Count() != Frames.Count
            || Frames.Any(f =>
                f.X < 0
                || f.Y < 0
                || f.W < 1
                || f.H < 1
                || f.X > Width - f.W
                || f.Y > Height - f.H
                || f.AnchorX is < 0 or > 16384
                || f.AnchorY is < 0 or > 16384
                || Math.Abs((long)f.Dx) > 32768
                || Math.Abs((long)f.Dy) > 32768
                || !AnimationFrame.ValidDetails(f.Action, f.Ms)
                || string.IsNullOrWhiteSpace(f.Action)
            )
        )
            throw new InvalidDataException("角色工程尺寸、动作或切框不合法");
    }

    const string Header = "PC-ACTOR-5";

    internal static bool IsActor(string path)
    {
        try
        {
            using var s = File.OpenRead(path);
            Span<byte> b = stackalloc byte[10];
            return s.Read(b) == 10 && b.SequenceEqual("PC-ACTOR-5"u8);
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    internal void Save(string path, bool overwrite = true)
    {
        Validate();
        AtomicFile.Write(
            path,
            s =>
            {
                s.Write("PC-ACTOR-5"u8);
                using var z = new BrotliStream(s, CompressionLevel.Fastest, true);
                using var w = new BinaryWriter(z);
                var json = JsonSerializer.SerializeToUtf8Bytes(this);
                if (
                    json.Length > 32 * 1024 * 1024
                    || Source.Length != Width * Height
                    || Mask.Length != Source.Length
                )
                    throw new InvalidDataException("精修数据超限或源图无效");
                w.Write(json.Length);
                w.Write(json);
                w.Write(MemoryMarshal.AsBytes(Source.AsSpan()));
                w.Write(Mask);
            },
            overwrite
        );
    }

    internal static ActorProject Load(string path)
    {
        using var s = File.OpenRead(path);
        Span<byte> h = stackalloc byte[Header.Length];
        s.ReadExactly(h);
        if (!h.SequenceEqual("PC-ACTOR-5"u8) || s.Length > ProjectFile.MaxFileBytes)
            throw new InvalidDataException("请选择角色工程");
        using var z = new BrotliStream(s, CompressionMode.Decompress);
        using var r = new BinaryReader(z);
        int n = r.ReadInt32();
        if (n is < 1 or > 33554432)
            throw new InvalidDataException();
        var a = JsonSerializer.Deserialize<ActorProject>(r.ReadBytes(n))
            ?? throw new InvalidDataException();
        a.Validate();
        a.Source = new int[a.Width * a.Height];
        a.Mask = new byte[a.Source.Length];
        z.ReadExactly(MemoryMarshal.AsBytes(a.Source.AsSpan()));
        z.ReadExactly(a.Mask);
        return a;
    }
}
