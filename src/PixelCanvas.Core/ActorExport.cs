using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace PixelCanvas;

internal static class ActorExport
{
    internal static string Hash(string path)
    {
        if (!File.Exists(path))
            return "";
        using var s = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(s));
    }

    internal static void Export(
        this ActorProject a,
        string dir,
        bool force = false,
        Action<int>? before = null
    )
    {
        a.Validate();
        int cols = Math.Min(a.Columns, a.Frames.Count);
        if ((long)a.SizeX * a.SizeY * cols * ((a.Frames.Count + cols - 1) / cols) > 16777216)
            throw new InvalidDataException("图集超过 16777216 像素");
        Directory.CreateDirectory(dir);
        using var lease = new FileStream(
            Path.Combine(dir, ".actor.lock"),
            FileMode.OpenOrCreate,
            FileAccess.ReadWrite,
            FileShare.None,
            1,
            FileOptions.DeleteOnClose
        );
        Recover(dir);
        string stage = Directory.CreateTempSubdirectory("pc-").FullName;
        string At(string n) => Path.Combine(stage, n);
        try
        {
            var rendered = a.Frames.Select(a.Render).ToList();
            SpriteSheetExport.Save(At("Actor.png"), rendered, cols, 1);
            for (int i = 0; i < rendered.Count; i++)
                PngExport.Save(
                    At($"frame-{i + 1:D3}.png"),
                    rendered[i].Layers[0].Grid.RawPixels,
                    a.SizeX,
                    a.SizeY,
                    1
                );
            var metadata = a.Frames.Select(
                (p, i) =>
                    new
                    {
                        index = i,
                        x = i % cols * a.SizeX,
                        y = i / cols * a.SizeY,
                        p.Action,
                        p.Ms,
                        p.Loop,
                        p.Dx,
                        p.Dy,
                        p.AnchorX,
                        p.AnchorY,
                        p.Mode,
                        p.Preset,
                    }
            );
            File.WriteAllText(
                At("Actor.json"),
                JsonSerializer.Serialize(
                    new
                    {
                        a.SizeX,
                        a.SizeY,
                        origin = "top-left",
                        offsetApplied = true,
                        frames = metadata,
                    }
                )
            );
            var tres = new StringBuilder(
                "[gd_resource type=\"SpriteFrames\" format=3]\n[ext_resource type=\"Texture2D\" path=\"Actor.png\" id=\"1\"]\n"
            );
            for (int i = 0; i < rendered.Count; i++)
                tres.AppendLine(
                    $"[sub_resource type=\"AtlasTexture\" id=\"F{i}\"]\natlas = ExtResource(\"1\")\nregion = Rect2({i % cols * a.SizeX}, {i / cols * a.SizeY}, {a.SizeX}, {a.SizeY})"
                );
            var anims = new List<string>();
            foreach (var group in a.Frames.Select((p, i) => (p, i)).GroupBy(t => t.p.Action))
            {
                var frames = group.Select(t =>
                    "{\"texture\": SubResource(\"F"
                    + t.i
                    + "\"), \"duration\": "
                    + t.p.Ms.ToString(CultureInfo.InvariantCulture)
                    + ".0}"
                );
                anims.Add(
                    "{\"name\": &"
                        + Quote(group.Key)
                        + ", \"speed\": 1000.0, \"loop\": "
                        + (group.First().p.Loop ? "true" : "false")
                        + ", \"frames\": ["
                        + string.Join(",", frames)
                        + "]}"
                );
                GifExport.Save(
                    At($"preview-{anims.Count:D3}.gif"),
                    group.Select(t => rendered[t.i]).ToList(),
                    8,
                    1
                );
            }
            File.WriteAllText(
                At("Actor.tres"),
                tres.AppendLine("[resource]\nanimations = [" + string.Join(",\n", anims) + "]")
                    .ToString()
            );
            string name = Quote(a.Frames[0].Action);
            File.WriteAllText(
                At("Actor.tscn"),
                $"""
                [gd_scene format=3]
                [ext_resource type="SpriteFrames" path="Actor.tres" id="1"]
                [node name="Actor" type="AnimatedSprite2D"]
                texture_filter = 1
                sprite_frames = ExtResource("1")
                animation = &{name}
                autoplay = {name}
                centered = false
                offset = Vector2({-a.SizeX / 2}, {-a.SizeY})
                """
            );
            var hashes = Directory.GetFiles(stage).ToDictionary(p => Path.GetFileName(p), Hash);
            string manifest = Path.Combine(dir, ".actor.json");
            var old = File.Exists(manifest)
                ? JsonSerializer.Deserialize<Dictionary<string, string>>(
                    File.ReadAllBytes(manifest)
                )!
                : new();
            File.WriteAllText(At(".actor.json"), JsonSerializer.Serialize(hashes));
            var changes = new Dictionary<string, Change>();
            var conflicts = new List<string>();
            // Retire only numbered outputs that still match our previous manifest.
            foreach (var (file, digest) in old)
            {
                if (hashes.ContainsKey(file) || !System.Text.RegularExpressions.Regex.IsMatch(
                    file, @"\A(frame-[0-9]{3}\.png|preview-[0-9]{3}\.gif)\z"))
                    continue;
                var current = Hash(Path.Combine(dir, file));
                if (current != "" && current == digest)
                    changes[file] = new(current, "");
            }
            foreach (var file in hashes.Keys.Append(".actor.json"))
            {
                string current = Hash(Path.Combine(dir, file)),
                    next = Hash(At(file));
                if (current == next)
                    continue;
                if (file != ".actor.json" && current != (old.GetValueOrDefault(file) ?? ""))
                    conflicts.Add(file);
                changes[file] = new(current, next);
            }
            if (!force && conflicts.Count > 0)
                throw new IOException(
                    "外部修改或同名文件，请另存或确认覆盖 " + string.Join(", ", conflicts)
                );
            if (changes.Count > 0)
                Commit(dir, stage, changes, before);
            a.Outputs = hashes;
        }
        finally
        {
            foreach (var file in Directory.GetFiles(stage))
                File.Delete(file);
            Directory.Delete(stage);
        }
    }

    static string Quote(string text) =>
        "\"" + text.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";

    record Change(string Old, string Next);

    static void Commit(
        string dir,
        string stage,
        Dictionary<string, Change> changes,
        Action<int>? before
    )
    {
        string backup = Path.Combine(dir, ".actor-backup-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(backup);
        string journal = Path.Combine(dir, ".actor-pending");
        foreach (var (file, c) in changes)
            if (c.Old != "")
                File.Copy(Path.Combine(dir, file), Path.Combine(backup, file));
        AtomicFile.Write(
            journal,
            s => JsonSerializer.Serialize(s, new Journal(Path.GetFileName(backup), changes)),
            false
        );
        try
        {
            int n = 0;
            foreach (var (file, c) in changes)
            {
                before?.Invoke(n++);
                string path = Path.Combine(dir, file);
                if (c.Next == "")
                {
                    if (Hash(path) != c.Old)
                        throw new IOException("导出期间文件已变化 " + file);
                    File.Delete(path);
                    continue;
                }
                AtomicFile.Write(
                    path,
                    s =>
                    {
                        using var incoming = File.OpenRead(Path.Combine(stage, file));
                        incoming.CopyTo(s);
                        if (Hash(path) != c.Old)
                            throw new IOException("导出期间文件已变化 " + file);
                    },
                    c.Old != ""
                );
            }
            File.Delete(journal);
        }
        catch
        {
            Recover(dir);
            throw;
        }
        Cleanup(backup, changes.Keys);
    }

    record Journal(string Folder, Dictionary<string, Change> Changes);

    static void Recover(string dir)
    {
        string journal = Path.Combine(dir, ".actor-pending");
        if (!File.Exists(journal))
            return;
        var j = JsonSerializer.Deserialize<Journal>(File.ReadAllBytes(journal))!;
        if (
            !j.Folder.StartsWith(".actor-backup-", StringComparison.Ordinal)
            || !Guid.TryParseExact(j.Folder[14..], "N", out _)
        )
            throw new InvalidDataException();
        string backup = Path.Combine(dir, j.Folder);
        bool conflict = false;
        foreach (var (file, c) in j.Changes)
        {
            if (
                !System.Text.RegularExpressions.Regex.IsMatch(
                    file,
                    @"\A(Actor\.(png|json|tres|tscn)|\.actor\.json|frame-\d{3}\.png|preview-\d{3}\.gif)\z"
                )
            )
                throw new InvalidDataException();
            string path = Path.Combine(dir, file),
                copy = Path.Combine(backup, file);
            string current = Hash(path);
            if (current == c.Old)
                continue;
            if (current != c.Next || Hash(copy) != c.Old)
            {
                conflict = true;
                continue;
            }
            if (c.Old == "")
                File.Delete(path);
            else
                AtomicFile.Write(path, s =>
                {
                    using var input = File.OpenRead(copy);
                    input.CopyTo(s);
                });
        }
        if (conflict)
            throw new IOException("恢复时发现外部修改，保留备份 " + backup);
        File.Delete(journal);
        Cleanup(backup, j.Changes.Keys);
    }

    static void Cleanup(string dir, IEnumerable<string> names)
    {
        foreach (string name in names)
            AtomicFile.TryDelete(Path.Combine(dir, name));
        try
        {
            Directory.Delete(dir);
        }
        catch (IOException) { }
    }
}
