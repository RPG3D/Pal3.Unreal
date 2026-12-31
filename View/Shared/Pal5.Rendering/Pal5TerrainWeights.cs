using Pal5.Core.Formats;
using Pal5.Core.Game;

namespace Pal5.Rendering;

/// <summary>CPU key for one scene upload. Equality compares the actual mask,
/// so different masks cannot alias even when their hashes collide.</summary>
public sealed class Pal5TerrainWeights : IEquatable<Pal5TerrainWeights>
{
    public const int Size = 64;
    private const int Pixels = Size * Size;
    private static readonly byte[] Encoded = Enumerable.Range(0, 256).Select(Encode).ToArray();
    private readonly int _hash;
    /// <summary>Borrow the top-down RGBA data for upload only. Do not modify it.</summary>
    public byte[] Bytes { get; }

    private Pal5TerrainWeights(byte[] bytes)
    {
        Bytes = bytes;
        uint hash = 2166136261;
        foreach (byte b in bytes) hash = unchecked((hash ^ b) * 16777619);
        _hash = unchecked((int)hash);
    }

    public override int GetHashCode() => _hash;
    public bool Equals(Pal5TerrainWeights? other) => other != null && _hash == other._hash &&
        Bytes.AsSpan().SequenceEqual(other.Bytes);
    public override bool Equals(object? obj) => Equals(obj as Pal5TerrainWeights);

    public static int[] Layers(Pal5MapBlock block, Pal5TerrainPatch patch) =>
        Array.FindIndex(patch.TextureTable, static id => id >= 0) >= 0 ? patch.TextureTable : block.Terrain.TextureIds;

    public static int Plane(int slot) => slot switch
    {
        0 => 2, 1 => 1, 2 => 0, 3 => 3, _ => throw new ArgumentOutOfRangeException(nameof(slot))
    };

    public static Pal5TerrainWeights Build(Pal5MapBlock block, Pal5TerrainPatch patch, int[] layers) =>
        Build(layers, block.Alpha?.Patch(patch.BlockColumn, patch.BlockRow));

    public static Pal5TerrainWeights Build(int[] layers, Pal5AlpPatch? alpha)
    {
        if (layers.Length != 4) throw new ArgumentException("Expected four layer slots", nameof(layers));
        // With no valid layer the texture backend binds white. UE can also choose its baked fallback.
        int fallback = Math.Max(0, Array.FindIndex(layers, static id => id >= 0));
        var weights = new byte[Pixels * 4];
        if (alpha is { Planes.Length: >= 4 })
        {
            for (int slot = 0; slot < 4; ++slot)
            {
                if (layers[slot] < 0) continue;
                var plane = alpha.Planes[Plane(slot)];
                if (plane.Length < Pixels) throw new InvalidDataException("Truncated ALP plane");
                for (int i = 0; i < Pixels; ++i)
                    weights[i * 4 + slot] = slot == 3 ? plane[i] : Encoded[plane[i]];
            }
        }
        for (int i = 0; i < weights.Length; i += 4)
            if ((weights[i] | weights[i+1] | weights[i+2] | weights[i+3]) == 0) weights[i + fallback] = 255;
        return new Pal5TerrainWeights(weights);
    }

    // The sampler decodes RGB to the authored linear weights. Alpha stays linear.
    private static byte Encode(int value)
    {
        float linear = value / 255f;
        float srgb = linear <= .0031308f ? linear * 12.92f : 1.055f * MathF.Pow(linear, 1f / 2.4f) - .055f;
        return (byte)Math.Clamp(MathF.Round(srgb * 255f), 0f, 255f);
    }
}
