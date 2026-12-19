using System.Numerics;

namespace PixelCanvas;

/// <summary>可见图层合成：自底向上覆盖，透明像素不遮挡下层。导出与预览共用同一规则。</summary>
internal static class FrameComposite
{
    internal static int[] Flatten(IReadOnlyList<Layer> layers, int width, int height)
    {
        var pixels = new int[width * height];
        Flatten(layers, pixels);
        return pixels;
    }

    internal static void Flatten(IReadOnlyList<Layer> layers, Span<int> pixels)
    {
        for (int i = 0; i < layers.Count; i++)
            if (layers[i].Visible && layers[i].Grid.RawPixels.Length != pixels.Length)
                throw new ArgumentException("图层尺寸与画布不一致。");
        FlattenRun(layers, 0, pixels);
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveOptimization)]
    internal static void FlattenRun(IReadOnlyList<Layer> layers, int offset, Span<int> pixels)
    {
        bool first = true;
        for (int i = 0; i < layers.Count; i++)
        {
            var layer = layers[i];
            if (!layer.Visible) continue;
            Composite(layer.Grid.RawPixels.AsSpan(offset, pixels.Length), pixels, first);
            first = false;
        }
        if (first) pixels.Clear();
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveOptimization)]
    private static void Composite(ReadOnlySpan<int> source, Span<int> pixels, bool first)
    {
        int i = 0;
        if (Vector.IsHardwareAccelerated)
        {
            var max = new Vector<int>(255);
            for (; i <= pixels.Length - Vector<int>.Count; i += Vector<int>.Count)
            {
                var top = new Vector<int>(source[i..]);
                var alpha = top >>> 24;
                if (first)
                {
                    // 全透明但带 RGB 的像素在透明底上必须归零。
                    Vector.AndNot(top, Vector.Equals(alpha, Vector<int>.Zero)).CopyTo(pixels[i..]);
                    continue;
                }
                if (alpha == Vector<int>.Zero) continue;
                if (alpha == max)
                {
                    top.CopyTo(pixels[i..]);
                    continue;
                }

                var bottom = new Vector<int>(pixels[i..]);
                var a = alpha * max;
                var b = (bottom >>> 24) * (max - alpha);
                var sum = a + b;
                var divisor = Vector.ConvertToSingle(Vector.Max(sum, Vector<int>.One));
                var bias = sum >> 1;
                // 与 Argb.Over 使用同一整数分子。最大值小于 2^24，可被 float 精确表示。
                // 商不超过 255.5，非整数离整数至少 1/65025，大于半个 ULP，截断结果不变。
                Vector<int> Channel(int shift)
                {
                    var numerator = ((top >>> shift) & max) * a + ((bottom >>> shift) & max) * b + bias;
                    return Vector.ConvertToInt32(Vector.ConvertToSingle(numerator) / divisor);
                }
                var opacity = Vector.ConvertToInt32(Vector.ConvertToSingle(sum + new Vector<int>(127)) / new Vector<float>(255));
                ((opacity << 24) | (Channel(16) << 16) | (Channel(8) << 8) | Channel(0)).CopyTo(pixels[i..]);
            }
        }
        for (; i < pixels.Length; i++)
            pixels[i] = Argb.Over(source[i], first ? 0 : pixels[i]);
    }

    internal static int[] Flatten(AnimationFrame frame, int width, int height) => Flatten(frame.Layers, width, height);
}
