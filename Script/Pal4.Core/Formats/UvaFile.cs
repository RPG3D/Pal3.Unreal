namespace Pal4.Core.Formats
{
    using System;
    using System.Buffers.Binary;
    using System.Collections.Generic;
    using System.IO;
    using System.Text;

    /// <summary>One UV keyframe: affine scale and offset applied to texture coordinates.</summary>
    public sealed record Pal4UvKey(float ScaleX, float ScaleY, float OffsetX, float OffsetY);

    /// <summary>
    /// A PAL4 `.uva` two-keyframe UV animation. The transform is sampled as a
    /// linear sawtooth over <see cref="Duration"/> seconds and applied as
    /// <c>uv * scale + offset</c> (textures use REPEAT addressing).
    /// </summary>
    public sealed record Pal4UvAnimation(string Name, float Duration, Pal4UvKey Key0, Pal4UvKey Key1)
    {
        public Pal4UvKey Sample(float seconds)
        {
            float alpha = seconds / MathF.Max(0.001f, Duration);
            alpha -= MathF.Floor(alpha);
            return new Pal4UvKey(
                Key0.ScaleX + (Key1.ScaleX - Key0.ScaleX) * alpha,
                Key0.ScaleY + (Key1.ScaleY - Key0.ScaleY) * alpha,
                Key0.OffsetX + (Key1.OffsetX - Key0.OffsetX) * alpha,
                Key0.OffsetY + (Key1.OffsetY - Key0.OffsetY) * alpha);
        }
    }

    /// <summary>
    /// Reads PAL4 UV animation dictionaries: a <c>UVANIMDICT</c> chunk holding
    /// <c>ANIM_ANIMATION</c> entries keyed by the DFF material's userdata name.
    /// The keyframe blob has no published layout; the two 28-byte records are
    /// located around the re-encoded duration, matching OpenPAL3's heuristic.
    /// </summary>
    public static class UvaFile
    {
        private const uint UvAnimDict = 0x2B;
        private const uint AnimAnimation = 0x1B;
        private const int NameLength = 32;
        private const int AnimationPrefix = 4 * 4 + 4 + 4 + NameLength;

        private static readonly Encoding NameEncoding = CreateEncoding();

        public static IReadOnlyList<Pal4UvAnimation> Read(byte[] data)
        {
            var animations = new List<Pal4UvAnimation>();
            Collect(data, 0, data.Length, animations);
            return animations;
        }

        private static void Collect(byte[] data, int offset, int end, List<Pal4UvAnimation> animations,
            int depth = 0)
        {
            if (depth > 16)
            {
                throw new InvalidDataException("UVA chunk nesting is too deep");
            }

            while ((long)offset + RwbsReader.HeaderSize <= end)
            {
                uint type = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(offset));
                uint size = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(offset + 4));
                long body = (long)offset + RwbsReader.HeaderSize;
                long next = body + size;
                if (next > end)
                {
                    throw new InvalidDataException("UVA chunk overruns its parent");
                }

                if (type == UvAnimDict)
                {
                    Collect(data, (int)body, (int)next, animations, depth + 1);
                }
                else if (type == AnimAnimation)
                {
                    animations.Add(ReadAnimation(data, (int)body, (int)size));
                }

                offset = (int)next;
            }
        }

        private static Pal4UvAnimation ReadAnimation(byte[] data, int offset, int length)
        {
            if (length < AnimationPrefix)
            {
                throw new InvalidDataException("UVA animation body is truncated");
            }

            float duration = BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan(offset + 16));
            if (!float.IsFinite(duration))
            {
                throw new InvalidDataException("UVA animation duration is not finite");
            }

            ReadOnlySpan<byte> nameBytes = data.AsSpan(offset + 24, NameLength);
            int nul = nameBytes.IndexOf((byte)0);
            string name = NameEncoding.GetString(nul >= 0 ? nameBytes[..nul] : nameBytes).Trim();
            ReadOnlySpan<byte> raw = data.AsSpan(offset + AnimationPrefix, length - AnimationPrefix);
            (Pal4UvKey key0, Pal4UvKey key1) = DecodeKeyframes(raw, duration);
            if (!IsFinite(key0) || !IsFinite(key1))
            {
                throw new InvalidDataException("UVA animation keyframes are not finite");
            }

            return new Pal4UvAnimation(name, duration, key0, key1);
        }

        private static bool IsFinite(Pal4UvKey key) =>
            float.IsFinite(key.ScaleX) && float.IsFinite(key.ScaleY) &&
            float.IsFinite(key.OffsetX) && float.IsFinite(key.OffsetY);

        private static (Pal4UvKey Key0, Pal4UvKey Key1) DecodeKeyframes(
            ReadOnlySpan<byte> raw, float duration)
        {
            var identity = new Pal4UvKey(1, 1, 0, 0);
            if (duration == 0) return (identity, identity);

            Span<byte> marker = stackalloc byte[4];
            BinaryPrimitives.WriteSingleLittleEndian(marker, duration);
            int found = Find(raw, marker);
            if (found < 0) return (identity, identity);

            Pal4UvKey key0 = found >= 28 ? ParseFrame(raw.Slice(found - 28, 28)) : identity;
            Pal4UvKey key1 = found + 4 + 28 <= raw.Length
                ? ParseFrame(raw.Slice(found + 4, 28))
                : identity;
            return (key0, key1);
        }

        private static int Find(ReadOnlySpan<byte> haystack, ReadOnlySpan<byte> needle)
        {
            for (int i = 0; i <= haystack.Length - needle.Length; i++)
            {
                if (haystack.Slice(i, needle.Length).SequenceEqual(needle)) return i;
            }

            return -1;
        }

        private static Pal4UvKey ParseFrame(ReadOnlySpan<byte> frame)
        {
            // Layout: [?, sx, sy, ?, tx, ty, ?] (7 × f32).
            float scaleX = BinaryPrimitives.ReadSingleLittleEndian(frame[4..]);
            float scaleY = BinaryPrimitives.ReadSingleLittleEndian(frame[8..]);
            float offsetX = BinaryPrimitives.ReadSingleLittleEndian(frame[16..]);
            float offsetY = BinaryPrimitives.ReadSingleLittleEndian(frame[20..]);
            if (MathF.Abs(scaleX) < 1e-6f) scaleX = 1;
            if (MathF.Abs(scaleY) < 1e-6f) scaleY = 1;
            return new Pal4UvKey(scaleX, scaleY, offsetX, offsetY);
        }

        private static Encoding CreateEncoding()
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            return Encoding.GetEncoding(936);
        }
    }
}
