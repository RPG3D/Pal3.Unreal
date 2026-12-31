namespace Pal5.Core.Formats
{
    using System;
    using System.Buffers.Binary;
    using System.Collections.Generic;
    using System.IO;
    using System.Numerics;

    public sealed class Pal5PathTrack
    {
        public string Name { get; init; } = string.Empty;
        public Vector3[] Points { get; init; } = [];
        public int Type { get; init; }
        public float[] Tail { get; init; } = [];
    }

    /// <summary>
    /// PAL5 <c>Map/&lt;map&gt;/PathFile.pth</c>: a count followed by named
    /// point tracks. The shipped files pair a <c>pathN</c> (player/ground
    /// track) with a <c>cameraN</c> (camera track) of equal point count.
    /// These are used by <c>camera.ChangeCameraPath</c>.
    /// </summary>
    public sealed class Pal5PathFile
    {
        public Dictionary<string, Pal5PathTrack> Tracks { get; } = new(StringComparer.OrdinalIgnoreCase);

        public static Pal5PathFile Read(byte[] raw)
        {
            var file = new Pal5PathFile();
            if (raw.Length < 8) return file;
            int offset = 0;
            uint count = BinaryPrimitives.ReadUInt32LittleEndian(raw);
            offset = 4;
            for (uint i = 0; i < count && offset + 4 <= raw.Length; i++)
            {
                int nameLength = BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(offset));
                offset += 4;
                if (nameLength < 0 || offset + nameLength > raw.Length) break;
                string name = Pal5Gbk.Decode(raw, offset, nameLength);
                offset += nameLength;

                if (offset + 4 > raw.Length) break;
                int pointCount = BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(offset));
                offset += 4;
                if (pointCount < 0 || pointCount > 4096 || offset + pointCount * 12 + 20 > raw.Length) break;

                var points = new Vector3[pointCount];
                for (int p = 0; p < pointCount; p++)
                {
                    points[p] = new Vector3(
                        Pal.Compat.MathUtil.ReadSingleLittleEndian(raw.AsSpan(offset)),
                        Pal.Compat.MathUtil.ReadSingleLittleEndian(raw.AsSpan(offset + 4)),
                        Pal.Compat.MathUtil.ReadSingleLittleEndian(raw.AsSpan(offset + 8)));
                    offset += 12;
                }

                int type = BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(offset));
                offset += 4;
                var tail = new float[4];
                for (int t = 0; t < 4; t++)
                {
                    tail[t] = Pal.Compat.MathUtil.ReadSingleLittleEndian(raw.AsSpan(offset));
                    offset += 4;
                }

                file.Tracks[name] = new Pal5PathTrack
                {
                    Name = name,
                    Points = points,
                    Type = type,
                    Tail = tail,
                };
            }

            return file;
        }
    }
}
