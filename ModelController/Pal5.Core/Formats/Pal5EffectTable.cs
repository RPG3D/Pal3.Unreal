namespace Pal5.Core.Formats;

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Numerics;
using Pal5.Core.Archive;

/// <summary>One 48-byte state keyframe inside a type-3 scene effect component.</summary>
public sealed class Pal5EffectKeyframe
{
    public float Time { get; init; }
    public Vector4 Color { get; init; }
    public Vector3 Scale { get; init; }
    /// <summary>PAL rotation tuple applied around local (Z, X, Y) in that order.</summary>
    public Vector3 Rotation { get; init; }
    public Vector3 Position { get; init; }
    public float Extra { get; init; }
}

/// <summary>One 216-byte component record of a type-3 SETable effect.</summary>
public sealed class Pal5EffectComponent
{
    public int Id { get; init; }
    /// <summary>1 = model, 2 = particle/prt, 3 = nested SETable effect, others not consumed.</summary>
    public int Kind { get; init; }
    public float Delay { get; init; }
    public Vector3 Offset { get; init; }
    public float Life { get; init; }
    public int Flags28 { get; init; }
    public int Flags32 { get; init; }
    public int Flags36 { get; init; }
    public int Flags40 { get; init; }
    public byte Flags44 { get; init; }
    public int Flags48 { get; init; }
    public float Interval { get; init; }
    public int ExtraKeyframeCount { get; init; }
    public bool ColorStatic { get; init; }
    public bool ScaleStatic { get; init; }
    public bool RotationStatic { get; init; }
    public bool PositionStatic { get; init; }
    public int Flags72 { get; init; }
    public Vector4 InitialColor { get; init; }
    public Vector3 InitialScale { get; init; }
    public Vector3 InitialRotation { get; init; }
    public Vector3 InitialPosition { get; init; }
    public Pal5EffectKeyframe FinalKeyframe { get; init; } = null!;
    public List<Pal5EffectKeyframe> Keyframes { get; } = new();
    public int SoundId { get; init; }
    public int SoundVolume { get; init; }
    public float SoundDelay { get; init; }
    public Vector3 RandomRange { get; init; }
    public int Flags212 { get; init; }
}

/// <summary>
/// Type-3 record from <c>Config/SETable.tb</c>. The header's duration is 0
/// for persistent scene effects such as the rest-point pillar (2259).
/// </summary>
public sealed class Pal5EffectDefinition
{
    public int Id { get; init; }
    public float Duration { get; init; }
    public List<Pal5EffectComponent> Components { get; } = new();
}

/// <summary>
/// Parser for PAL5 scene effect records (SETable type 3). The file stores
/// 12-byte (offset, length, id) entries in a trailing index; record offsets
/// are relative to the 16-byte SED header and actual payloads begin 4 bytes
/// later at the shared record prefix. Type-3 payloads are a 40-byte header
/// followed by fixed 216-byte components; each component with a positive
/// extra-key count is followed by that many 48-byte keyframe records.
/// </summary>
public sealed class Pal5EffectTable
{
    private readonly Dictionary<int, Pal5EffectDefinition> _effects = new();

    public IReadOnlyDictionary<int, Pal5EffectDefinition> Effects => _effects;

    public Pal5EffectDefinition? Find(int id) =>
        _effects.TryGetValue(id, out Pal5EffectDefinition? effect) ? effect : null;

    public bool Has(int id) => _effects.ContainsKey(id);

    public static Pal5EffectTable Load(Pal5Vfs vfs)
    {
        var table = new Pal5EffectTable();
        if (!vfs.Exists("/Config/SETable.tb")) return table;
        byte[] data;
        try { data = vfs.ReadAllBytes("/Config/SETable.tb"); }
        catch (Exception) { return table; }
        table.Parse(data);
        return table;
    }

    private void Parse(byte[] data)
    {
        if (data.Length < 28 || data[0] != 'S' || data[1] != 'E' || data[2] != 'D' || data[3] != 0)
            return;
        int recordCount = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(4));
        uint tableField = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(12));
        long tableOffset = 16L + tableField;
        if (tableOffset < 20 || tableOffset + 12L * recordCount > data.Length) return;

        for (int i = 0; i < recordCount; i++)
        {
            int entry = (int)tableOffset + i * 12;
            uint offset = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(entry));
            uint length = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(entry + 4));
            int id = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(entry + 8));
            long startLong = (long)offset + 4;
            if (startLong < 20 || length < 8 || startLong + length > data.Length) continue;
            int start = (int)startLong;
            int type = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(start));
            if (type != 3) continue;
            if (TryParseType3(data, start, (int)length, id, out Pal5EffectDefinition? effect))
                _effects.TryAdd(id, effect!);
        }
    }

    private static bool TryParseType3(byte[] data, int start, int length, int id,
        out Pal5EffectDefinition? effect)
    {
        effect = null;
        if (length < 40 || start + 40 > data.Length) return false;
        int end = start + length;
        if (end > data.Length) end = data.Length;
        float duration = BitConverter.ToSingle(data, start + 8);
        int count = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(start + 12));
        if (count < 0 || count > 2048) return false;
        int pos = start + 40;
        var result = new Pal5EffectDefinition
        {
            Id = id,
            Duration = float.IsFinite(duration) && duration > 0 ? duration : 0f,
        };
        for (int i = 0; i < count; i++)
        {
            if (pos + 216 > end) return false;
            Pal5EffectComponent component = ReadComponent(data, pos);
            pos += 216;
            if (component.ExtraKeyframeCount > 0)
            {
                if (component.ExtraKeyframeCount > 256) return false;
                for (int k = 0; k < component.ExtraKeyframeCount; k++)
                {
                    if (pos + 48 > end) return false;
                    component.Keyframes.Add(ReadKeyframe(data, pos));
                    pos += 48;
                }
            }
            result.Components.Add(component);
        }
        effect = result;
        return true;
    }

    private static Pal5EffectComponent ReadComponent(byte[] data, int pos)
    {
        int I(int offset) => BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(pos + offset));
        float F(int offset) => BitConverter.ToSingle(data, pos + offset);
        Vector4 Color(int offset) => new(data[pos + offset] / 255f, data[pos + offset + 1] / 255f,
            data[pos + offset + 2] / 255f, data[pos + offset + 3] / 255f);
        return new Pal5EffectComponent
        {
            Id = I(0),
            Kind = I(4),
            Delay = F(8),
            Offset = new Vector3(F(12), F(16), F(20)),
            Life = F(24),
            Flags28 = I(28),
            Flags32 = I(32),
            Flags36 = I(36),
            Flags40 = I(40),
            Flags44 = data[pos + 44],
            Flags48 = I(48),
            Interval = F(52),
            ExtraKeyframeCount = I(56),
            ColorStatic = I(60) != 0,
            ScaleStatic = I(64) != 0,
            RotationStatic = I(68) != 0,
            Flags72 = I(72),
            InitialColor = Color(80),
            InitialScale = new Vector3(F(84), F(88), F(92)),
            InitialRotation = new Vector3(F(96), F(100), F(104)),
            InitialPosition = new Vector3(F(108), F(112), F(116)),
            FinalKeyframe = ReadKeyframe(data, pos + 124),
            SoundId = I(188),
            SoundVolume = I(192),
            SoundDelay = F(196),
            PositionStatic = I(176) != 0,
            RandomRange = new Vector3(F(200), F(204), F(208)),
            Flags212 = I(212),
        };
    }

    private static Pal5EffectKeyframe ReadKeyframe(byte[] data, int pos)
    {
        float F(int offset) => BitConverter.ToSingle(data, pos + offset);
        float C(int offset) => data[pos + offset] / 255f;
        return new Pal5EffectKeyframe
        {
            Time = F(0),
            Color = new Vector4(C(4), C(5), C(6), C(7)),
            Scale = new Vector3(F(8), F(12), F(16)),
            Rotation = new Vector3(F(20), F(24), F(28)),
            Position = new Vector3(F(32), F(36), F(40)),
            Extra = F(44),
        };
    }
}
