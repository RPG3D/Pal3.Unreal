using System.Buffers.Binary;

namespace Pal.UI;

/// <summary>CUR and RIFF ACON cursors used by the games. Uncompressed 8/24/32-bit DIBs.</summary>
public sealed class WindowsCursor
{
    public sealed record Frame(int Width, int Height, int HotX, int HotY, byte[] Rgba);
    public readonly record struct Step(int FrameIndex, int Jiffies);
    public IReadOnlyList<Frame> Frames { get; }
    public IReadOnlyList<Step> Steps { get; }

    private WindowsCursor(List<Frame> frames, Step[] steps) => (Frames, Steps) = (frames, steps);

    private static int Int(ReadOnlySpan<byte> data, int offset) =>
        BinaryPrimitives.ReadInt32LittleEndian(data[offset..]);

    public static WindowsCursor Read(ReadOnlySpan<byte> file)
    {
        if (!file.StartsWith("RIFF"u8)) return new([ReadFrame(file)], [new(0, 1)]);
        if (file.Length < 12 || !file[8..].StartsWith("ACON"u8) || Int(file, 4) != file.Length - 8)
            throw new InvalidDataException("Invalid ANI header");
        var chunks = file[12..];
        List<Frame> frames = [];
        ReadOnlySpan<byte> header = default, rates = default, sequence = default;
        while (!chunks.IsEmpty)
        {
            var block = NextChunk(ref chunks);
            if (block.StartsWith("anih"u8)) header = block[8..];
            else if (block.StartsWith("rate"u8)) rates = block[8..];
            else if (block.StartsWith("seq "u8)) sequence = block[8..];
            else if (block.StartsWith("LIST"u8) && block[8..].StartsWith("fram"u8))
            {
                var list = block[12..];
                while (!list.IsEmpty)
                {
                    var icon = NextChunk(ref list);
                    if (icon.StartsWith("icon"u8)) frames.Add(ReadFrame(icon[8..]));
                }
            }
        }
        if (header.Length < 36 || frames.Count == 0 || Int(header, 4) != frames.Count)
            throw new InvalidDataException("Missing ANI frames");
        int count = Int(header, 8);
        bool sequenced = (Int(header, 32) & 2) != 0;
        if (count <= 0 || count > (sequenced ? sequence.Length / 4 : frames.Count) ||
            (!rates.IsEmpty && rates.Length / 4 < count))
            throw new InvalidDataException("Invalid ANI timeline");
        var steps = new Step[count];
        for (int i = 0; i < steps.Length; i++)
        {
            int index = sequenced ? Int(sequence, i * 4) : i;
            int rate = rates.IsEmpty ? Int(header, 28) : Int(rates, i * 4);
            if ((uint)index >= frames.Count || rate <= 0) throw new InvalidDataException("Invalid ANI step");
            steps[i] = new(index, rate);
        }
        return new(frames, steps);
    }

    private static ReadOnlySpan<byte> NextChunk(scoped ref ReadOnlySpan<byte> remaining)
    {
        if (remaining.Length < 8) throw new InvalidDataException("Missing ANI chunk");
        int size = Int(remaining, 4);
        if (size < 0 || size > remaining.Length - 8 - (size & 1))
            throw new InvalidDataException("Truncated ANI chunk");
        var chunk = remaining[..(8 + size)];
        remaining = remaining[(chunk.Length + (size & 1))..];
        return chunk;
    }

    private static Frame ReadFrame(ReadOnlySpan<byte> file)
    {
        if (file.Length < 22 || BinaryPrimitives.ReadUInt16LittleEndian(file) != 0 ||
            BinaryPrimitives.ReadUInt16LittleEndian(file[2..]) != 2 || file[4] == 0)
            throw new InvalidDataException("Expected CUR directory");
        int offset = Int(file, 18), length = Int(file, 14);
        if (offset < 22 || length < 40 || offset > file.Length - length)
            throw new InvalidDataException("Invalid CUR image bounds");
        var dib = file.Slice(offset, length);
        int width = file[6] == 0 ? 256 : file[6], height = file[7] == 0 ? 256 : file[7];
        int bits = BinaryPrimitives.ReadUInt16LittleEndian(dib[14..]);
        if (Int(dib, 0) != 40 || Int(dib, 4) != width || Int(dib, 8) != height * 2 ||
            Int(dib, 16) != 0 || bits is not (8 or 24 or 32))
            throw new InvalidDataException("Unsupported CUR bitmap");

        int stride = (width * bits + 31) / 32 * 4;
        int maskStride = (width + 31) / 32 * 4;
        int palette = bits == 8 ? Int(dib, 32) : 0;
        if (bits == 8 && palette == 0) palette = 256;
        int start = 40 + palette * 4;
        if ((uint)palette > 256 || dib.Length < start + (stride + maskStride) * height)
            throw new InvalidDataException("Truncated CUR bitmap");
        var colors = dib.Slice(start, stride * height);
        var mask = dib[(start + colors.Length)..];
        var rgba = new byte[width * height * 4];
        bool hasAlpha = false;
        if (bits == 32)
            for (int i = 3; i < colors.Length && !hasAlpha; i += 4) hasAlpha = colors[i] != 0;
        for (int y = 0; y < height; ++y)
        for (int x = 0; x < width; ++x)
        {
            if (!hasAlpha && (mask[y * maskStride + x / 8] & (128 >> (x % 8))) != 0) continue;
            int source = y * stride + x * (bits / 8);
            if (bits == 8 && colors[source] >= palette) throw new InvalidDataException("Invalid CUR palette index");
            var pixel = bits == 8 ? dib[(40 + colors[source] * 4)..] : colors[source..];
            int dest = ((height - y - 1) * width + x) * 4;
            rgba[dest] = pixel[2];
            rgba[dest + 1] = pixel[1];
            rgba[dest + 2] = pixel[0];
            rgba[dest + 3] = hasAlpha ? pixel[3] : (byte)255;
        }
        return new(width, height, BinaryPrimitives.ReadUInt16LittleEndian(file[10..]),
            BinaryPrimitives.ReadUInt16LittleEndian(file[12..]), rgba);
    }
}
