using System.Security.Cryptography;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace PixelCanvas;

internal static class ActorModel
{
    internal const string Url =
        "https://github.com/danielgatis/rembg/releases/download/v0.0.0/u2netp.onnx";
    internal static string FileName => Path.Combine(AppPaths.SettingsRoot, "models", "u2netp.onnx");

    private static byte[] Verify(byte[] data) =>
        Convert.ToHexString(SHA256.HashData(data))
        == "309C8469258DDA742793DCE0EBEA8E6DD393174F89934733ECC8B14C76F4DDD8"
            ? data
            : throw new InvalidDataException("请使用 rembg 发布的 u2netp.onnx，文件校验失败");

    internal static async Task Install(string? path)
    {
        using var client = new HttpClient { MaxResponseContentBufferSize = 8000000 };
        if (path != null && new FileInfo(path).Length > 8000000)
            throw new InvalidDataException();
        var bytes = Verify(
            path == null ? await client.GetByteArrayAsync(Url) : await File.ReadAllBytesAsync(path)
        );
        Directory.CreateDirectory(Path.GetDirectoryName(FileName)!);
        AtomicFile.Write(FileName, s => s.Write(bytes));
    }

    static readonly Lazy<InferenceSession> Session = new(() =>
    {
        using var options = new SessionOptions
        {
            IntraOpNumThreads = Math.Clamp(Environment.ProcessorCount / 2, 1, 4),
            InterOpNumThreads = 1,
            EnableCpuMemArena = false,
        };
        options.AddSessionConfigEntry("session.intra_op.allow_spinning", "0");
        return new InferenceSession(Verify(File.ReadAllBytes(FileName)), options);
    }, LazyThreadSafetyMode.PublicationOnly);
    static readonly object Gate = new();
    static readonly DenseTensor<float> Input = new([1, 3, 320, 320]);

    internal static byte[] Predict(ActorProject a)
    {
        if (!File.Exists(FileName))
            throw new InvalidOperationException("请先下载或导入 u2netp.onnx");
        lock (Gate) return Run(a);
    }

    static byte[] Run(ActorProject a)
    {
        var model = Session.Value;
        var input = Input;
        float[] mean = [.485f, .456f, .406f],
            std = [.229f, .224f, .225f];
        for (int y = 0; y < 320; y++)
            for (int x = 0; x < 320; x++)
            {
                int p = a.Source[y * a.Height / 320 * a.Width + x * a.Width / 320];
                for (int c = 0; c < 3; c++)
                    input[0, c, y, x] = (((p >> (16 - c * 8)) & 255) / 255f - mean[c]) / std[c];
            }
        using var results = model.Run([
            NamedOnnxValue.CreateFromTensor(model.InputMetadata.Keys.First(), input),
        ], [model.OutputMetadata.Keys.First()]);
        var o = ((DenseTensor<float>)results.First().AsTensor<float>()).Buffer.Span;
        float min = float.PositiveInfinity, max = float.NegativeInfinity;
        foreach (float value in o)
        {
            min = Math.Min(min, value);
            max = Math.Max(max, value);
        }
        float range = max - min;
        if (range < .01f)
            throw new InvalidDataException("未识别出主体");
        var mask = new byte[a.Source.Length];
        for (int i = 0; i < mask.Length; i++)
            mask[i] = (byte)
                Math.Clamp(
                    (int)
                        Math.Round(
                            255
                                * (
                                    o[
                                        i / a.Width * 320 / a.Height * 320
                                            + i % a.Width * 320 / a.Width
                                    ] - min
                                )
                                / range
                        ),
                    0,
                    255
                );
        return mask;
    }
}
