using System.Runtime.InteropServices;
using Xunit;

namespace PixelCanvas.Tests;

public class ActorAcceptanceTests
{
    private sealed class NativeFactAttribute : FactAttribute
    {
        public NativeFactAttribute()
        {
            if (Environment.GetEnvironmentVariable("PC_ACTOR_ACCEPTANCE") == null)
                Skip = "Requires verified actor fixtures and PC_ACTOR_ACCEPTANCE";
        }
    }

    [NativeFact]
    public void NativeInferenceAndExport()
    {
        string? expected = Environment.GetEnvironmentVariable("PC_ACTOR_ACCEPTANCE");
        Assert.NotNull(expected);

        Assert.Equal(expected, RuntimeInformation.OSArchitecture.ToString());
        Assert.Equal(expected, RuntimeInformation.ProcessArchitecture.ToString());
        Assert.True(File.Exists(ActorModel.FileName));
        string root = Path.Combine(AppPaths.SettingsRoot, "cases");
        var inputs = Directory.GetFiles(root, "*.png").Order().ToArray();
        Assert.Equal(100, inputs.Length);
        var results = new List<string> { "file,mode,iou,warning" };
        var singles = new List<double>();
        var sheets = new List<double>();
        using var dir = new TempDir();
        foreach (var file in inputs)
        {
            var truth = File.ReadAllBytes(file[..file.LastIndexOf('-')] + ".mask");
            foreach (string mode in new[] { "Auto", "AI" })
            {
                var a = ActorPipeline.Open(file);
                ActorPipeline.Background(a, new(Background: mode));
                Assert.Equal(truth.Length, a.Source.Length);
                int intersection = 0, union = 0;
                for (int i = 0; i < truth.Length; i++)
                {
                    bool fg = Argb.AlphaOf(a.Pixel(i)) >= 128;
                    if (fg && truth[i] >= 128) intersection++;
                    if (fg || truth[i] >= 128) union++;
                }
                double score = (double)intersection / union;
                results.Add(FormattableString.Invariant($"{Path.GetFileName(file)},{mode},{score:F6},{a.MaskWarning != null}"));
                Assert.True(score >= .70, results[^1]);
                if (file.EndsWith("-texture.png") && mode == "Auto")
                    (a.Width == 96 ? singles : sheets).Add(score);
                if (mode == "AI" && file.EndsWith("-texture.png"))
                {
                    var repeated = ActorPipeline.Open(file);
                    ActorPipeline.Background(repeated, new(Background: mode));
                    Assert.Equal(a.Mask, repeated.Mask);
                    ActorPipeline.Slice(a, new(Layout: "Grid", Cols: a.Width / 96, Rows: a.Height / 96));
                    a.Save(dir.File("check.pxproj"));
                    var restored = ActorProject.Load(dir.File("check.pxproj"));
                    Assert.Equal(a.Mask, restored.Mask);
                    restored.Export(dir.Path);
                    Assert.True(File.Exists(dir.File("Actor.tscn")));
                }
            }
        }
        File.WriteAllLines(Path.Combine(AppPaths.SettingsRoot, "scores.csv"), results);
        Assert.Equal(19, singles.Count);
        Assert.Equal(6, sheets.Count);
        Assert.True(singles.Average() >= .87);
        Assert.True(sheets.Average() >= .86);
    }
}
