using System.Text.Json;
using Xunit;

namespace PixelCanvas.Tests;

public class DocumentRegressionTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void LegacyDocumentRoundTrip(int version)
    {
        using var dir = new TempDir();
        string path = dir.File("legacy.pxproj");
        string[] pixels = ["1xAABBCCFF,1x00000000"];
        var layers = new[] { new { name = "base", visible = true, pixels } };
        var frames = new[] { new { layers, activeLayer = 0, tag = "idle", durationMs = 120 } };
        File.WriteAllText(path, JsonSerializer.Serialize(new
        {
            format = ProjectFile.FormatName, version, width = 2, height = 1, palette = new[] { "AABBCC" },
            pixels, layers, activeLayer = 0, frames, activeFrame = 0, fps = 15
        }));
        var original = CanvasDocument.FromProject(ProjectFile.TryLoad(path, out _)!);
        Assert.Equal(Argb.FromRgb(0xAABBCC), original.Current.Layers[0].Grid.Get(0, 0));
        Assert.Equal(0, original.Current.Layers[0].Grid.Get(1, 0));
        if (version == 3) Assert.Equal(120, original.Current.DurationMs);
        original.Write(dir.File("new.pxproj"), false);
        Assert.Equal(original.Digest(), CanvasDocument.FromProject(ProjectFile.TryLoad(dir.File("new.pxproj"), out _)!).Digest());
    }

    [Theory]
    [InlineData(42)]
    [InlineData(713)]
    [InlineData(1212)]
    public void MixedEditsCanBeReplayedAndRecovered(int seed)
    {
        using var temp = new TempDir();
        var random = new Random(seed);
        var session = new EditorSession();
        var doc = session.Document;
        doc.Palette.Add("ABCDEF");
        doc.Frames.Add(new AnimationFrame([new Layer("base", new PixelGrid(8, 8))]));
        var history = session.History;
        var states = new List<byte[]> { doc.Digest() };
        for (int i = 0; i < 30; i++)
        {
            var frame = doc.Current;
            var layer = frame.Layers[frame.ActiveLayer];
            switch (random.Next(6))
            {
                case 0:
                    history.RecordStructure(true);
                    doc.Fps = doc.Fps % 60 + 1;
                    doc.Frames.Add(new AnimationFrame([new Layer("frame", new PixelGrid(layer.Grid.Width, layer.Grid.Height))]));
                    doc.ActiveFrame = doc.Frames.Count - 1;
                    break;
                case 1:
                    history.RecordStructure(false);
                    frame.ActiveLayer = EditorService.Insert(frame.Layers, frame.ActiveLayer, new Layer("copy" + i,
                        new PixelGrid(layer.Grid.Width, layer.Grid.Height)));
                    break;
                case 2 when frame.Layers.Count > 1:
                    history.RecordStructure(false);
                    frame.ActiveLayer = EditorService.Delete(frame.Layers, frame.ActiveLayer, frame.ActiveLayer, null).Active;
                    break;
                case 3:
                    history.RecordStructure(false);
                    doc.Frames = CanvasResize.ResizeFrames(doc.Frames, random.Next(4, 12), random.Next(4, 12), CanvasAnchor.Center);
                    break;
                default:
                    var transaction = history.Transaction();
                    foreach (var target in frame.Layers)
                    {
                        var before = target.Grid.Snapshot();
                        target.Grid.Set(0, 0, 0x40000000 + i);
                        transaction(target, before);
                    }
                    break;
            }
            states.Add(doc.Digest());
        }
        for (int i = 29; i >= 0; i--)
        {
            Assert.True(history.Step(false));
            Assert.Equal(states[i], doc.Digest());
        }
        for (int i = 1; i < states.Count; i++)
        {
            Assert.True(history.Step(true));
            Assert.Equal(states[i], doc.Digest());
        }
        string path = temp.File("auto.pxproj");
        var store = new RecoveryStore();
        Assert.True(store.Write(path, RecoveryStore.Capture(doc.Frames, doc.Palette, doc.ActiveFrame, doc.Fps), store.Epoch));
        var recovered = ProjectFile.TryLoad(path, out _)!;
        Assert.Equal(states[^1], CanvasDocument.FromProject(recovered).Digest());
        Assert.True(UndoJournal.TryLoad(temp.File("auto.undo"), recovered.Frames, out _, recovered.RecoveryGeneration));
    }
}
