using System.Buffers.Binary;
using System.IO.Compression;
using Pal.Rendering;

namespace DotNetPal.Cli;

/// <summary>Non-interlaced 8-bit RGB and RGBA found in world prop archives.
/// Keep the headless path independent of native image codecs.</summary>
internal static class PngTexture
{
    public static ReadOnlySpan<byte> Signature => [137, 80, 78, 71, 13, 10, 26, 10];

    public static RgbaTexture Read(ReadOnlySpan<byte> file)
    {
        if (file.Length < 33 || !file.StartsWith(Signature) || !file.Slice(12, 4).SequenceEqual("IHDR"u8) ||
            BinaryPrimitives.ReadInt32BigEndian(file[8..]) != 13)
            throw new InvalidDataException("Invalid PNG header");
        int width = BinaryPrimitives.ReadInt32BigEndian(file[16..]);
        int height = BinaryPrimitives.ReadInt32BigEndian(file[20..]);
        if (width <= 0 || height <= 0 || (long)width * height > 64 * 1024 * 1024 ||
            file[24] != 8 || file[25] is not (2 or 6) || file[26] != 0 || file[27] != 0 || file[28] != 0)
            throw new InvalidDataException("Expected non-interlaced RGB8 or RGBA8 PNG");
        int channels = file[25] == 6 ? 4 : 3;
        using var compressed = new MemoryStream();
        ReadOnlySpan<byte> transparent = default;
        bool ended = false;
        for (int pos = 33; pos <= file.Length - 12;)
        {
            int length = BinaryPrimitives.ReadInt32BigEndian(file[pos..]);
            if ((uint)length > file.Length - pos - 12) throw new InvalidDataException("Truncated PNG chunk");
            var type = file.Slice(pos + 4, 4);
            var payload = file.Slice(pos + 8, length);
            if (type.SequenceEqual("IDAT"u8)) compressed.Write(payload);
            else if (type.SequenceEqual("tRNS"u8) && channels == 3 && length == 6) transparent = payload;
            else if (type.SequenceEqual("IEND"u8)) { ended = true; break; }
            pos += length + 12;
        }
        if (!ended || compressed.Length == 0) throw new InvalidDataException("Incomplete PNG");
        compressed.Position = 0;
        using var zlib = new ZLibStream(compressed, CompressionMode.Decompress);
        var pixels = new byte[checked(width * height * 4)];
        var row = new byte[channels * width];
        var above = new byte[row.Length];
        for (int y = 0; y < height; y++)
        {
            int filter = zlib.ReadByte();
            zlib.ReadExactly(row);
            for (int i = 0; i < row.Length; i++)
            {
                int left = i < channels ? 0 : row[i - channels];
                int up = above[i];
                int prior = i < channels ? 0 : above[i - channels];
                int prediction = filter switch
                {
                    0 => 0, 1 => left, 2 => up, 3 => (left + up) / 2, 4 => Paeth(left, up, prior),
                    _ => throw new InvalidDataException($"Invalid PNG filter {filter}")
                };
                row[i] = unchecked((byte)(row[i] + prediction));
            }
            if (channels == 4) row.CopyTo(pixels, y * row.Length);
            else
            {
                for (int x = 0; x < width; x++)
                {
                    int src = 3 * x, dst = (y * width + x) * 4;
                    row.AsSpan(src, 3).CopyTo(pixels.AsSpan(dst));
                    bool clear = !transparent.IsEmpty && row[src] == transparent[1] &&
                        row[src + 1] == transparent[3] && row[src + 2] == transparent[5];
                    pixels[dst + 3] = clear ? (byte)0 : (byte)255;
                }
            }
            (row, above) = (above, row);
        }
        if (zlib.ReadByte() != -1) throw new InvalidDataException("Extra PNG scanlines");
        return new RgbaTexture(width, height, pixels, true);
    }

    private static int Paeth(int left, int above, int prior)
    {
        int p = left + above - prior;
        int a = Math.Abs(p - left), b = Math.Abs(p - above), c = Math.Abs(p - prior);
        return a <= b && a <= c ? left : b <= c ? above : prior;
    }
}
