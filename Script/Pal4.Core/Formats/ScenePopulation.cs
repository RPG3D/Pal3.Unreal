using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Text;

namespace Pal4.Core.Formats;

public enum GobKind : uint
{
    Generic = 0,
    Floating = 2,
    Sound = 3,
    Machine = 5,
    Animated = 6,
    Pickup = 7,
    Effect = 8,
    Marker = 9,
    Touch = 10,
}

public sealed record GobPlacement(
    string Name, string Folder, string Model, Vector3 Position, Vector3 Rotation, float Scale,
    GobKind Kind, bool InitiallyVisible, string ExamineFunction, bool InitiallyResearchable, float InteractionDistance,
    IReadOnlyDictionary<string, object?>? Parameters = null,
    IReadOnlyDictionary<string, object?>? Properties = null)
{
    // Effect entries carry editor reference models; their actual geometry is
    // declared by the EFT (for example a ClumpObject), not this GOB mesh.
    public bool HasMesh => Kind is not (GobKind.Sound or GobKind.Effect or GobKind.Marker) && Model.Length != 0;

    /// <summary>
    /// Pickups are built-in GET_ITEM objects: their reward lives in the GOB
    /// parameter block, not in an ExamineFunction. E grants the item and hides
    /// the object, matching the engine's touch pickup.
    /// </summary>
    public bool HasPickupReward => Kind == GobKind.Pickup &&
        (PickupPropertyId > 0 || PickupEquipmentId > 0);

    public int PickupPropertyId => ParameterInt("PAL4_GameObject-getItem-PropID");
    public int PickupEquipmentId => ParameterInt("PAL4_GameObject-getItem-EquipID");
    public int PickupCount => Math.Max(1, ParameterInt("PAL4_GameObject-getItem-num", 1));

    private int ParameterInt(string key, int fallback = 0)
    {
        if (Parameters != null && Parameters.TryGetValue(key, out object? value))
        {
            return value switch
            {
                int number => number,
                float number => (int)number,
                _ => fallback,
            };
        }
        return fallback;
    }
}

public sealed record NpcPlacement(
    string Name, string Model, string TalkFunction, Vector3 Position, Vector3 Rotation, bool InitiallyVisible,
    string IdleAnimation);

public sealed record Pal4ScenePopulation(IReadOnlyList<GobPlacement> Objects, IReadOnlyList<NpcPlacement> Npcs)
{
    public static Pal4ScenePopulation Empty { get; } = new(Array.Empty<GobPlacement>(), Array.Empty<NpcPlacement>());
}

public static class GobReader
{
    public static IReadOnlyList<GobPlacement> Read(byte[] data)
    {
        using var r = new PlacementReader(data);
        int count = r.ReadCount(4);
        var kinds = new GobKind[count];
        for (int i = 0; i < count; i++)
        {
            kinds[i] = (GobKind)r.ReadUInt32();
        }

        var objects = new List<GobPlacement>(count);
        foreach (GobKind kind in kinds)
        {
            string name = r.ReadText();
            string folder = r.ReadText();
            string model = r.ReadText();
            r.ReadText(); // Atomic name in the DFF.
            Vector3 position = r.ReadVector();
            Vector3 rotation = r.ReadVector();
            string examineFunction = r.ReadText();
            bool scripted = r.ReadUInt32() != 0;
            r.ReadUInt32(); // Save tracked flag
            bool researchable = r.ReadUInt32() != 0;
            float interactionDistance = r.ReadSingle();
            bool active = r.ReadUInt32() != 0;

            r.SkipScalarName();
            int propertyCount = r.ReadCount(12);
            float scale = 1f;
            bool hidden = false;
            var properties = new Dictionary<string, object?>(StringComparer.Ordinal);
            for (int i = 0; i < propertyCount; i++)
            {
                var (key, value) = r.ReadProperty();
                properties[key] = value;
                if (key == "PAL4-GameObject-object-hide" && value is int hide)
                {
                    hidden = hide != 0;
                }
                else if (key == "PAL4-GameObject-object-scale" && value is float valueScale && float.IsFinite(valueScale))
                {
                    scale = valueScale;
                }
            }

            r.SkipScalarName();
            r.ReadInt32(); // Parameter block marker value
            var parameters = new Dictionary<string, object?>(StringComparer.Ordinal);
            while (r.HasGobParameter())
            {
                var (key, value) = r.ReadProperty();
                parameters[key] = value;
            }

            bool visible = active && !hidden && (kind != GobKind.Generic || scripted);
            objects.Add(new GobPlacement(name, folder, model, position, rotation, scale, kind, visible, examineFunction,
                researchable, interactionDistance, parameters, properties));
        }

        r.RequireEnd();
        return objects;
    }
}

public static class NpcPlacementReader
{
    public static IReadOnlyList<NpcPlacement> Read(byte[] data)
    {
        using var r = new PlacementReader(data);
        int count = r.ReadCount(12);
        var placements = new List<NpcPlacement>(count);
        for (int i = 0; i < count; i++)
        {
            string name = r.ReadText();
            string model = r.ReadText();
            string talk = r.ReadText();
            Vector3 position = r.ReadVector();
            Vector3 rotation = r.ReadVector();
            bool visible = r.ReadInt32() != 0;
            r.ReadInt32();
            r.ReadSingle();
            r.ReadNodeSection(); // Behaviour metadata
            string? idle = r.ReadNodeSection();
            placements.Add(new NpcPlacement(name, model, talk, position, rotation, visible, idle ?? "C01"));
        }

        r.RequireEnd();
        return placements;
    }
}

internal sealed class PlacementReader : BinaryReader
{
    private static readonly Encoding Gbk = CreateGbk();

    public PlacementReader(byte[] data) : base(new MemoryStream(data, writable: false))
    {
    }

    private static Encoding CreateGbk()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(936);
    }

    private long Remaining => BaseStream.Length - BaseStream.Position;

    public int ReadCount(int minimumRecordSize)
    {
        uint count = ReadUInt32();
        if (count > Remaining / minimumRecordSize)
        {
            throw new InvalidDataException($"PAL4 scene record count overruns the file at {BaseStream.Position}");
        }

        return (int)count;
    }

    public string ReadText()
    {
        int length = ReadCount(1);
        return Gbk.GetString(ReadBytes(length)).TrimEnd('\0');
    }

    public Vector3 ReadVector() => new(ReadSingle(), ReadSingle(), ReadSingle());

    public void RequireEnd()
    {
        if (Remaining != 0)
        {
            throw new InvalidDataException($"Unconsumed bytes in PAL4 scene data at {BaseStream.Position}");
        }
    }

    public void SkipScalarName()
    {
        uint tag = ReadUInt32();
        if (tag > 1)
        {
            throw new InvalidDataException($"Expected PAL4 GOB scalar marker, found {tag}");
        }

        ReadText();
    }

    public bool HasGobParameter()
    {
        if (Remaining == 0)
        {
            return false;
        }

        long start = BaseStream.Position;
        uint tag = ReadUInt32();
        if (tag != 0 || LooksLikeGobProperty())
        {
            BaseStream.Position = start;
            return true;
        }

        return false;
    }

    private bool LooksLikeGobProperty()
    {
        if (Remaining < 8)
        {
            return false;
        }

        long start = BaseStream.Position;
        uint length = ReadUInt32();
        const uint Pal4 = 0x344c4150; // PAL4
        bool matches = length >= 4 && length <= Remaining && ReadUInt32() == Pal4;
        BaseStream.Position = start;
        return matches;
    }

    public (string Name, object? Value) ReadProperty(int depth = 0)
    {
        if (depth >= 32)
        {
            throw new InvalidDataException("Too many nested PAL4 GOB properties");
        }

        uint tag = ReadUInt32();
        string name = ReadText();
        if (name == "PAL4_GameObject-machine-condition" || name.StartsWith("PAL4-GOMTask-[", StringComparison.Ordinal))
        {
            // An array puts a count in the tag field. Subsequent records start with an extra zero.
            if (tag == 0 || tag > Remaining / 4)
            {
                throw new InvalidDataException($"Invalid GOB array count for {name}");
            }

            var rows = new List<IReadOnlyDictionary<string, object?>>();
            for (int i = 0; i < tag; i++)
            {
                if (i != 0)
                {
                    ReadUInt32();
                    ReadText();
                }

                int properties = ReadCount(8);
                var row = new Dictionary<string, object?>(StringComparer.Ordinal);
                for (int j = 0; j < properties; j++)
                {
                    var property = ReadProperty(depth + 1);
                    row[property.Name] = property.Value;
                }
                rows.Add(row);
            }

            return (name, rows);
        }

        return (name, ReadPropertyValue(tag));
    }

    private object ReadPropertyValue(uint tag) => tag switch
    {
        0 or 1 => ReadInt32(),
        2 => ReadSingle(),
        3 => ReadText(),
        _ => throw new InvalidDataException($"Unknown PAL4 property tag {tag} at {BaseStream.Position}"),
    };

    public string? ReadNodeSection()
    {
        uint version1 = ReadUInt32();
        uint version2 = ReadUInt32();
        return version1 == 0 || (version1 < 2 && version2 < 2) ? ReadNode(0) : null;
    }

    private string? ReadNode(int depth)
    {
        if (depth >= 32)
        {
            throw new InvalidDataException("Too many nested PAL4 NPC nodes");
        }

        ReadText();
        string? idle = null;
        int properties = ReadCount(8);
        for (int i = 0; i < properties; i++)
        {
            uint tag = ReadUInt32();
            string name = ReadText();
            object value = ReadPropertyValue(tag);
            if (name == "NPCINFO_BufferCache_Attr_defaultAct" && value is string animation && animation.Length != 0)
            {
                idle = animation;
            }
        }

        int children = ReadCount(12);
        for (int i = 0; i < children; i++)
        {
            string? childIdle = ReadNode(depth + 1);
            idle ??= childIdle;
        }

        return idle;
    }
}
