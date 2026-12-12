using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace PixelCanvas;

internal static class DocumentContent
{
    // Frame and layer selection are view state. Only content determines whether a save is needed.
    internal static byte[] Digest(IReadOnlyList<AnimationFrame> frames, IReadOnlyList<string> palette, int fps)
    {
        using var hash = SHA256.Create();
        using var sink = new CryptoStream(Stream.Null, hash, CryptoStreamMode.Write);
        using var writer = new BinaryWriter(sink);
        writer.Write(fps);
        writer.Write(palette.Count);
        foreach (string color in palette) writer.Write(color);
        writer.Write(frames.Count);
        foreach (var frame in frames)
        {
            writer.Write(frame.Tag ?? "");
            writer.Write(frame.DurationMs ?? 0);
            writer.Write(frame.Layers.Count);
            foreach (var layer in frame.Layers)
            {
                writer.Write(layer.Name);
                writer.Write(layer.Visible);
                writer.Write(layer.Grid.Width);
                writer.Write(layer.Grid.Height);
                writer.Write(MemoryMarshal.AsBytes(layer.Grid.RawPixels.AsSpan()));
            }
        }
        sink.FlushFinalBlock();
        return hash.Hash!;
    }
}
