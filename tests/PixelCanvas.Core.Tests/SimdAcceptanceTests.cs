using System.Runtime.InteropServices;
using Xunit;

namespace PixelCanvas.Tests;

public sealed class SimdAcceptanceTests(Xunit.Abstractions.ITestOutputHelper log)
{
    [Fact]
    public void VerifyNativeRunnerAndVectorWidth()
    {
        log.WriteLine($"OS={RuntimeInformation.OSArchitecture} Process={RuntimeInformation.ProcessArchitecture} Framework={RuntimeInformation.FrameworkDescription} Vector={System.Numerics.Vector.IsHardwareAccelerated} Int32Lanes={System.Numerics.Vector<int>.Count} AdvSimd={System.Runtime.Intrinsics.Arm.AdvSimd.IsSupported}");
        Assert.True(System.Numerics.Vector.IsHardwareAccelerated);
        Assert.True(System.Numerics.Vector<int>.Count >= 4);
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true")
        {
            Assert.Equal(Architecture.Arm64, RuntimeInformation.OSArchitecture);
            Assert.Equal(Architecture.Arm64, RuntimeInformation.ProcessArchitecture);
            Assert.True(System.Runtime.Intrinsics.Arm.AdvSimd.IsSupported);
        }
    }

    [Fact]
    public void EveryAlphaPairMatchesScalarSourceOver()
    {
        var bottom = new Layer("bottom", new PixelGrid(256, 256));
        var top = new Layer("top", new PixelGrid(256, 256));
        var expected = new int[65536];
        var actual = new int[65536];
        var random = new Random(911);
        for (int pass = 0; pass < 8; pass++)
        {
            for (int i = 0; i < expected.Length; i++)
            {
                int rgb1 = pass == 0 ? 0xffffff : pass == 1 ? 0 : random.Next(1 << 24);
                int rgb2 = pass == 0 ? 0 : pass == 1 ? 0xffffff : random.Next(1 << 24);
                int a = bottom.Grid.RawPixels[i] = (i >> 8 << 24) | rgb1;
                int b = top.Grid.RawPixels[i] = (i << 24) | rgb2;
                expected[i] = Argb.Over(b, Argb.Over(a, 0));
            }
            FrameComposite.Flatten([bottom, top], actual);
            Assert.Equal(expected, actual);
        }
    }

    [Fact]
    public void PartialRunsHandleOffsetsTailsHiddenLayersAndReusedBuffers()
    {
        var random = new Random(122);
        var layers = Enumerable.Range(0, 6).Select(i => new Layer(i.ToString(), new PixelGrid(137, 1))).ToArray();
        foreach (var layer in layers) random.NextBytes(MemoryMarshal.AsBytes(layer.Grid.RawPixels.AsSpan()));
        var actual = new int[137];
        var expected = new int[137];
        for (int mask = 0; mask < 64; mask++)
        {
            for (int k = 0; k < layers.Length; k++) layers[k].Visible = (mask & (1 << k)) != 0;
            int offset = mask % 11, width = mask * 2 + 1;
            Array.Fill(actual, -1);
            Array.Fill(expected, -1);
            for (int i = 0; i < width; i++)
            {
                int pixel = 0;
                foreach (var layer in layers)
                    if (layer.Visible) pixel = Argb.Over(layer.Grid.RawPixels[offset + i], pixel);
                expected[i + 3] = pixel;
            }
            FrameComposite.FlattenRun(layers, offset, actual.AsSpan(3, width));
            Assert.Equal(expected, actual);
        }
    }
}
