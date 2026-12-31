namespace Pal5.Core.Formats
{
    using System;
    using System.Buffers.Binary;
    using System.Collections.Generic;
    using System.IO;
    using System.Numerics;

    public sealed record Pal5WaterPlane(Vector3 Position, Vector3 RotationDegrees, Vector3 Scale,
        Vector3 Color, float WaveScroll, float WaveTiling, Vector3 WaveColor, float TransScale, float Crest, uint ModelId)
    {
        // ENV water uses a RenderWare frame, not NOD's axis remapping.
        // Pre-scale about the exported pivot, then post-rotate Y, X, Z.
        public Matrix4x4 Transform(Vector3 root)
        {
            var a = RotationDegrees * (MathF.PI / 180f);
            return Matrix4x4.CreateScale(Scale, root) *
                   Matrix4x4.CreateRotationY(a.Y) * Matrix4x4.CreateRotationX(a.X) *
                   Matrix4x4.CreateRotationZ(a.Z) * Matrix4x4.CreateTranslation(Position);
        }
    }

    public readonly record struct Pal5Glow(int Resolution, int Iterations, Vector3 Gain, Vector3 Threshold);

    /// <summary>
    /// PAL5 <c>Map/&lt;map&gt;/envinfo.env</c>: ambient + sun colour, fog
    /// colour and linear-fog range fractions, and the skybox role-asset id.
    /// Body starts at file offset 12 (GameBox header) and is uncompressed.
    /// </summary>
    public sealed class Pal5EnvFile
    {
        private const uint GameBoxMagic = 0x0001e240;
        private const int GameBoxHeader = 12;
        private const int FixedHeaderLength = 0x44;

        public Vector3 Ambient { get; private init; }
        public Vector3 SunColor { get; private init; }
        public float SunAzimuth { get; private init; }
        public float SunElevation { get; private init; }
        public float ShadowElevation { get; private init; }
        public Vector3 SunRay => Ray(SunElevation);
        public Vector3 ShadowRay => Ray(ShadowElevation);

        private Vector3 Ray(float elevation)
        {
            float yaw = SunAzimuth * (MathF.PI / 180f);
            float pitch = elevation * (MathF.PI / 180f);
            return new Vector3(MathF.Sin(yaw) * MathF.Cos(pitch), -MathF.Sin(pitch),
                MathF.Cos(yaw) * MathF.Cos(pitch));
        }

        public Vector4 FogColor { get; private init; }
        public float FogParamA { get; private init; }
        public float FogParamB { get; private init; }
        public Pal5Glow? Glow { get; private init; }
        public int? SkyHeight { get; private init; }
        public uint SkyboxId { get; private init; }
        public Pal5WaterPlane[] WaterPlanes { get; private init; } = [];

        public uint? SkyboxAssetId => SkyboxId is >= 2001 and <= 2026 or >= 28001 and <= 28010 ? SkyboxId : null;

        public static Pal5EnvFile Read(byte[] raw)
        {
            if (raw.Length < GameBoxHeader + FixedHeaderLength)
            {
                throw new InvalidDataException($"PAL5 envinfo.env too small: {raw.Length} bytes");
            }

            uint magic = BinaryPrimitives.ReadUInt32LittleEndian(raw);
            if (magic != GameBoxMagic) throw new InvalidDataException($"PAL5 envinfo.env bad magic 0x{magic:x8}");

            float F(int offset) => Pal.Compat.MathUtil.ReadSingleLittleEndian(raw.AsSpan(GameBoxHeader + offset));
            uint U(int offset) => BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(GameBoxHeader + offset));
            byte B(int offset) => raw[GameBoxHeader + offset];

            // The light uses the heading from the fixed header for both passes.
            // Version 13 added a separate shadow elevation in the environment trailer.
            uint version = BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(4));
            float elevation = F(0x1c) is >= 0 and <= 90 ? F(0x1c) : 45f;
            int trailer = 8 + (version >= 14 ? 16 : 0) + (version >= 15 ? 8 : 0) + (version >= 16 ? 4 : 0);
            int shadow = version is >= 13 and <= 21 && raw.Length >= GameBoxHeader + FixedHeaderLength + trailer
                ? BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(raw.Length - trailer + 4))
                : -1;
            // Sky placement uses the signed height after the shadow parameters.
            // Leave older or shortened trailers on the original origin fallback.
            int? height = version is 19 or 20 or 21 && raw.Length >= GameBoxHeader + FixedHeaderLength + trailer
                ? BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(raw.Length - 4)) : null;
            return new Pal5EnvFile
            {
                Ambient = new Vector3(F(0x00), F(0x04), F(0x08)),
                SunColor = new Vector3(F(0x0c), F(0x10), F(0x14)),
                SunAzimuth = float.IsFinite(F(0x18)) ? F(0x18) : 0f,
                SunElevation = elevation,
                ShadowElevation = shadow is >= 0 and <= 90 ? shadow : elevation,
                // Packed D3DCOLOR (BGRA in the little-endian file).
                FogColor = new Vector4(B(0x32) / 255f, B(0x31) / 255f, B(0x30) / 255f, B(0x33) / 255f),
                FogParamA = F(0x38),
                FogParamB = F(0x3c),
                Glow = ReadGlow(raw, version),
                SkyboxId = U(0x40),
                SkyHeight = height is >= -10000 and <= 10000 ? height : null,
                WaterPlanes = ReadWaterPlanes(raw),
            };
        }

        // First optional group after the fixed header. D3D9 extracts
        // (scene - threshold) / (1 - threshold) per channel, blurs the
        // result and adds it back with the first D3DCOLOR as blend factor.
        private static Pal5Glow? ReadGlow(byte[] raw, uint version)
        {
            const int offset = GameBoxHeader + FixedHeaderLength;
            if (version is < 14 or > 21 || raw.Length < offset + 21 || raw[offset] == 0) return null;
            int size = BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(offset + 5));
            int iterations = BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(offset + 9));
            if (size is <= 0 or > 16384 || iterations is <= 0 or > 64) return null;
            Vector3 Color(int i) => new Vector3(raw[i + 2], raw[i + 1], raw[i]) / 255f;
            return new Pal5Glow(size, iterations, Color(offset + 13), Color(offset + 17));
        }

        private static Pal5WaterPlane[] ReadWaterPlanes(byte[] raw)
        {
            uint version = BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(4));
            if (version is < 12 or > 21) return [];

            // Three optional environment groups precede the water list.
            int offset = GameBoxHeader + FixedHeaderLength;
            if (!SkipOptional(20) || !SkipOptional(12) || offset >= raw.Length) return [];
            if (raw[offset++] != 0)
            {
                if (offset + 4 > raw.Length) return [];
                uint count = BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(offset));
                offset += 4;
                if (count > (raw.Length - offset) / 28) return [];
                offset += (int)count * 28;
            }

            if (offset + 4 > raw.Length) return [];
            uint waterCount = BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(offset));
            offset += 4;
            const int baseRecordSize = 108;
            // v21 inserts a model ID before the crest and adds 20 bytes
            // after the v20 fields. All 46 water-bearing v21 maps end
            // with the same 36-byte environment trailer as v20.
            int recordSize = version switch { 21 => 140, >= 18 => 116, 17 => 112, _ => baseRecordSize };
            if (waterCount > (raw.Length - offset) / recordSize) return [];
            var planes = new List<Pal5WaterPlane>((int)waterCount);
            var seen = new HashSet<uint>();
            for (int i = 0; i < waterCount; i++, offset += recordSize)
            {
                uint id = BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(offset));
                if (!seen.Add(id)) continue;

                Vector3 scale = VectorAt(offset + 72);
                if (!float.IsFinite(scale.X + scale.Y + scale.Z) ||
                    scale.X == 0f || scale.Z == 0f) break;
                Vector3 position = VectorAt(offset + 48);
                Vector3 rotation = VectorAt(offset + 60);
                Vector3 color = VectorAt(offset + 36);
                // waterX2 vertex constants. +28/+32 are distortion strengths.
                float scroll = FloatAt(offset + 16);
                float tiling = FloatAt(offset + 20);
                Vector3 wave = VectorAt(offset + 4);
                float transScale = FloatAt(offset + 24);
                uint modelId = version == 21 ? BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(offset + 108)) : 29001u;
                float crest = version >= 17 ? FloatAt(offset + (version == 21 ? 112 : 108)) : 0f;
                if (!float.IsFinite(position.X + position.Y + position.Z + rotation.X + rotation.Y + rotation.Z +
                                    color.X + color.Y + color.Z + scroll + tiling +
                                      wave.X + wave.Y + wave.Z + transScale + crest)) break;
                planes.Add(new Pal5WaterPlane(position, rotation, scale, color, scroll, tiling, wave, transScale, crest, modelId));
            }

            return planes.ToArray();

            bool SkipOptional(int size)
            {
                if (offset >= raw.Length) return false;
                if (raw[offset++] != 0) offset += size;
                return offset <= raw.Length;
            }

            float FloatAt(int position) => Pal.Compat.MathUtil.ReadSingleLittleEndian(raw.AsSpan(position));
            Vector3 VectorAt(int position) =>
                new(FloatAt(position), FloatAt(position + 4), FloatAt(position + 8));
        }
    }
}
