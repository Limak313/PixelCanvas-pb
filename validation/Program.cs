using System.Numerics;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.Arm;
using System.Runtime.InteropServices;

namespace PixelCanvas;

class Verify
{
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveOptimization)]
    private static int BlendCheckerVectors(Span<int> row, int phase)
    {
        var mask = new Vector<int>(255);
        var rbMask = new Vector<int>(0x00ff00ff);
        var opaque = new Vector<int>(unchecked((int)0xff000000));
        var odd = (Vector<int>.Indices + new Vector<int>(phase)) & Vector<int>.One;
        var checker = new Vector<int>(204) + odd * 51;
        var background = opaque | checker * 0x010101;
        int i = 0;
        for (; i <= row.Length - Vector<int>.Count; i += Vector<int>.Count)
        {
            var color = new Vector<int>(row[i..]);
            var alpha = color >>> 24;
            if (alpha == mask) continue;
            if (alpha == Vector<int>.Zero)
            {
                background.CopyTo(row[i..]);
                continue;
            }
            var rb = (color & rbMask) * alpha + new Vector<int>(0x00800080);
            rb = ((rb + ((rb >>> 8) & rbMask)) >>> 8) & rbMask;
            var green = ((color >>> 8) & mask) * alpha + new Vector<int>(128);
            green = (green + (green >>> 8)) & new Vector<int>(0xff00);
            var bg = (mask - alpha) * checker + new Vector<int>(128);
            bg = (bg + (bg >>> 8)) >>> 8;
            (opaque | ((rb | green) + bg * 0x010101)).CopyTo(row[i..]);
        }
        return i;
    }

    static void Main(string[] args)
    {
        Console.WriteLine($"OS={RuntimeInformation.OSArchitecture} Process={RuntimeInformation.ProcessArchitecture} AdvSimd={AdvSimd.IsSupported} lanes={Vector<int>.Count} V128={Vector128.IsHardwareAccelerated} V256={Vector256.IsHardwareAccelerated}");
        if (args.Contains("--arm") && (RuntimeInformation.OSArchitecture != Architecture.Arm64 ||
            RuntimeInformation.ProcessArchitecture != Architecture.Arm64 || !AdvSimd.IsSupported ||
            !Vector.IsHardwareAccelerated || !Vector128.IsHardwareAccelerated || Vector256.IsHardwareAccelerated))
            throw new Exception("Expected ARM64 vector path");
        int checks = 0;
        foreach (int phase in new[] { 0, 1 })
        for (int a = 0; a < 256; a++)
        {
            var row = new int[513];
            for (int x = 0; x < row.Length; x++)
                row[x] = (a << 24) | ((x / 2) % 256 << 16) | ((255 - x / 2 & 255) << 8) | (x * 79 & 255);
            var copy = row.ToArray();
            int n = BlendCheckerVectors(row, phase);
            if (n != 512 || row[n] != copy[n]) throw new Exception("Incorrect tail");
            for (int i = 0; i < n; i++)
            {
                int bg = (i + phase) % 2 == 0 ? 204 : 255;
                int Channel(int shift) => (((copy[i] >> shift & 255) * a + 127) / 255 +
                    (bg * (255 - a) + 127) / 255) << shift;
                int expected = (-1 << 24) | Channel(16) | Channel(8) | Channel(0);
                if (row[i] != expected) throw new Exception($"Mismatch {phase} {a} {i}");
                checks++;
            }
        }
        Console.WriteLine($"Checker PASS {checks}");
        var rand = new Random(1216);
        for (int t = 0; t < 128; t++)
        {
            var grid = new PixelGrid(65536 + t, 1);
            var pixels = grid.RawPixels;
            for (int i = 0; i < pixels.Length; i++) pixels[i] = rand.Next();
            var before = grid.Snapshot();
            var stroke = new StrokeSnapshot();
            foreach (var start in new[] { pixels.Length - 128, 16321, 0, 32765, 62 })
            {
                stroke.RecordRun(pixels, start, 128);
                for (int i = start; i < start + 128; i++)
                    if (t % 2 == 0 || rand.Next(3) != 0) pixels[i] ^= unchecked((int)0xff335577);
            }
            var after = grid.Snapshot();
            var expected = Enumerable.Range(0, pixels.Length).Where(i => pixels[i] != before[i])
                .SelectMany(i => new[] { i, before[i] });
            var h = new History();
            stroke.Commit(h, pixels, History.NextSeq());
            if (!expected.SequenceEqual(h.UndoEntries().Single().Pixels)) throw new Exception("Patch");
            h.ApplyTo(grid, false);
            if (!before.SequenceEqual(pixels)) throw new Exception("Undo");
            h.ApplyTo(grid, true);
            if (!after.SequenceEqual(pixels)) throw new Exception("Redo");
        }
        Console.WriteLine("History PASS 128");
    }
}
