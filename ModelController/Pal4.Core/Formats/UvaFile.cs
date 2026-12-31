namespace Pal4.Core.Formats
{
    using System;
    using System.Buffers.Binary;
    using System.Collections.Generic;
    using System.IO;
    using System.Text;

    /// <summary>One UV keyframe: affine scale and offset applied to texture coordinates.</summary>
    public readonly record struct Pal4UvKey(float ScaleX, float ScaleY, float OffsetX, float OffsetY);

    /// <summary>Ordered, looping scale/offset keys. A repeated value can hold the end of a scroll.</summary>
    public sealed class Pal4UvAnimation
    {
        private readonly (float Time, Pal4UvKey Key)[] _keys;
        public string Name { get; }
        public float Duration { get; }
        public int KeyCount => _keys.Length;
        public Pal4UvKey Key0 => _keys[0].Key;
        public Pal4UvKey Key1 => _keys[1].Key;

        public Pal4UvAnimation(string name, float duration, Pal4UvKey key0, Pal4UvKey key1)
            : this(name, duration, [(0, key0), (duration, key1)]) { }

        internal Pal4UvAnimation(string name, float duration, (float, Pal4UvKey)[] keys)
            => (Name, Duration, _keys) = (name, duration, keys);

        public Pal4UvKey Sample(double seconds)
        {
            if (Duration <= 0 || !double.IsFinite(seconds)) return Key0;
            double time = seconds % Duration;
            if (time < 0) time += Duration;
            int left = 0, right = _keys.Length - 1;
            while (right - left > 1)
            {
                int middle = (left + right) / 2;
                if (time < _keys[middle].Time) right = middle;
                else left = middle;
            }
            var (start, a) = _keys[left];
            var (end, b) = _keys[right];
            float t = (float)((time - start) / (end - start));
            return new(a.ScaleX + (b.ScaleX - a.ScaleX) * t, a.ScaleY + (b.ScaleY - a.ScaleY) * t,
                a.OffsetX + (b.OffsetX - a.OffsetX) * t, a.OffsetY + (b.OffsetY - a.OffsetY) * t);
        }
    }

    /// <summary>RenderWare UV animation dictionaries keyed by DFF material userdata.</summary>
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

            float duration = Pal.Compat.MathUtil.ReadSingleLittleEndian(data.AsSpan(offset + 16));
            if (!float.IsFinite(duration))
            {
                throw new InvalidDataException("UVA animation duration is not finite");
            }

            ReadOnlySpan<byte> nameBytes = data.AsSpan(offset + 24, NameLength);
            int nul = nameBytes.IndexOf((byte)0);
            string name = NameEncoding.GetString(nul >= 0 ? nameBytes[..nul] : nameBytes).Trim();
            const int first = 88, stride = 32;
            int count = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(offset + 8));
            if (count < 2 || length != first + (long)count * stride || duration <= 0)
                throw new InvalidDataException($"Unsupported UVA key layout for {name}");

            var keys = new (float Time, Pal4UvKey Key)[count];
            for (int i = 0; i < count; i++)
            {
                var record = data.AsSpan(offset + first + i * stride, stride);
                float time = Pal.Compat.MathUtil.ReadSingleLittleEndian(record);
                var key = ParseFrame(record[4..]);
                if (!float.IsFinite(time) || (i == 0 ? time != 0 : time <= keys[i - 1].Time) ||
                    !float.IsFinite(key.ScaleX) || !float.IsFinite(key.ScaleY) ||
                    !float.IsFinite(key.OffsetX) || !float.IsFinite(key.OffsetY))
                    throw new InvalidDataException($"Invalid UVA key {i} in {name}");
                keys[i] = (time, key);
            }
            if (keys[^1].Time != duration) throw new InvalidDataException($"UVA duration mismatch in {name}");
            return new Pal4UvAnimation(name, duration, keys);
        }

        private static Pal4UvKey ParseFrame(ReadOnlySpan<byte> frame)
        {
            // Layout: [?, sx, sy, ?, tx, ty, ?] (7 × f32).
            float scaleX = Pal.Compat.MathUtil.ReadSingleLittleEndian(frame[4..]);
            float scaleY = Pal.Compat.MathUtil.ReadSingleLittleEndian(frame[8..]);
            float offsetX = Pal.Compat.MathUtil.ReadSingleLittleEndian(frame[16..]);
            float offsetY = Pal.Compat.MathUtil.ReadSingleLittleEndian(frame[20..]);
            if (MathF.Abs(scaleX) < 1e-6f) scaleX = 1;
            if (MathF.Abs(scaleY) < 1e-6f) scaleY = 1;
            return new Pal4UvKey(scaleX, scaleY, offsetX, offsetY);
        }

        private static Encoding CreateEncoding()
        {
            return Pal.Compat.TextEncodingCompat.GetEncoding(936);
        }
    }
}
