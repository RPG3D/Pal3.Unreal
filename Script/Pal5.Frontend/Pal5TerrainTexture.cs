namespace ManagedSharpDemo;

using UnrealSharp.RuntimeTexture;
using UnrealSharp.Engine;
using Pal5.Core.Formats;
using Pal5.Core.Game;

/// <summary>
/// CPU-composites one terrain patch's up-to-four overlay textures using the
/// block's 64x64 <c>.alp</c> weight raster. The GPU normally blends the layers.
/// </summary>
internal static class Pal5TerrainTexture
{
    private const int Size = 128;
    public const int WeightSize = 64;
    // .alp packed bytes mapped to palette slots: slot0<-b2, slot1<-b1, slot2<-b0, slot3<-b3.
    private static readonly int[] SlotToByte = [2, 1, 0, 3];
    private static readonly byte[] SrgbWeights = Enumerable.Range(0, 256).Select(i => SrgbEncode((byte)i)).ToArray();

    /// <summary>
    /// Per-patch runtime splat data: the four layer texture ids and a 64x64
    /// RGBA weight map. RGB bytes are sRGB-encoded so the engine's sRGB
    /// sampler decodes them back to the authored linear weight; alpha stays
    /// linear.
    /// </summary>
    public sealed class Splat
    {
        public int[] Layers { get; init; } = [-1, -1, -1, -1];
        public byte[] Weights { get; init; } = Array.Empty<byte>();
    }

    public static Splat? BuildSplat(Pal5MapBlock block, Pal5TerrainPatch patch)
    {
        int[] layers = patch.TextureTable.Any(id => id >= 0) ? patch.TextureTable : block.Terrain.TextureIds;
        int fallbackSlot = Array.FindIndex(layers, id => id >= 0);
        if (fallbackSlot < 0) return null;

        Pal5AlpPatch? alpha = block.Alpha?.Patch(patch.BlockColumn, patch.BlockRow);
        var weights = new byte[WeightSize * WeightSize * 4];
        Span<byte> channels = stackalloc byte[4];
        for (int y = 0; y < WeightSize; y++)
        {
            for (int x = 0; x < WeightSize; x++)
            {
                channels.Clear();
                if (alpha is { Planes.Length: >= 4 })
                {
                    int index = (y * 64 / WeightSize) * 64 + x * 64 / WeightSize;
                    for (int slot = 0; slot < 4; slot++)
                    {
                        if (layers[slot] >= 0) channels[slot] = alpha.Planes[SlotToByte[slot]][index];
                    }
                }
                if ((channels[0] | channels[1] | channels[2] | channels[3]) == 0)
                    channels[fallbackSlot] = 255;

                int offset = (y * WeightSize + x) * 4;
                weights[offset] = SrgbWeights[channels[0]];
                weights[offset + 1] = SrgbWeights[channels[1]];
                weights[offset + 2] = SrgbWeights[channels[2]];
                weights[offset + 3] = channels[3];
            }
        }

        return new Splat { Layers = layers, Weights = weights };
    }

    /// <summary>Encodes a linear 0..255 weight for an sRGB sampler.</summary>
    private static byte SrgbEncode(byte value)
    {
        float linear = value / 255f;
        float encoded = linear <= 0.0031308f
            ? linear * 12.92f
            : 1.055f * MathF.Pow(linear, 1f / 2.4f) - 0.055f;
        return (byte)Math.Clamp(MathF.Round(encoded * 255f), 0f, 255f);
    }

    // The diagnostic CPU path also keeps source pixels native. Only the
    // authored .alp and optional .ctr mask data crosses the binding.
    public static UTexture2D Bake(Pal5GameData data, Pal5MapBlock block, Pal5TerrainPatch patch,
        ref URuntimeTextureMixer? cached)
    {
        var mixer = cached ??= URuntimeTextureMixer.CreateMixer(Size)
            ?? throw new InvalidOperationException("Cannot create terrain mixer");
        var layers = patch.TextureTable.Any(id => id >= 0) ? patch.TextureTable : block.Terrain.TextureIds;
        var alpha = block.Alpha?.Patch(patch.BlockColumn, patch.BlockRow);
        for (int i = 0; i < 4; ++i)
        {
            if (data.TerrainTexturePath(layers[i]) is not string path) continue;
            byte[] weights = alpha is { Planes.Length: >= 4 } ? alpha.Planes[SlotToByte[i]] : [];
            mixer.AddLayer(data.Vfs.Resolve(path), weights, weights.Length == 0 ? 0 : WeightSize,
                block.Terrain.LayerRepeat, true, false);
        }

        if (block.Ctr != null && Environment.GetEnvironmentVariable("PAL5_CTR_OVERLAY") == "1")
        {
            // Each 20-unit grid cell covers an 8x8 area in this diagnostic tile.
            var grid = block.Ctr.BuildGrid();
            var masks = new Dictionary<int, byte[]>();
            int left = (int)((patch.MinX - block.Terrain.Patches[0].MinX) / 20f);
            int top = (int)((patch.MinZ - block.Terrain.Patches[0].MinZ) / 20f);
            for (int y = 0; y < 16; y++)
            for (int x = 0; x < 16; x++)
            {
                if ((uint)(x + left) >= 256 || (uint)(y + top) >= 256) continue;
                int cell = (y + top) * 256 + x + left;
                if (cell >= grid.Density.Length || grid.Density[cell] == 0 || grid.Texture[cell] < 0) continue;
                int id = grid.Texture[cell];
                if (!masks.TryGetValue(id, out var mask)) masks[id] = mask = new byte[256];
                mask[y * 16 + x] = grid.Density[cell] switch { 1 => 158, 2 => 71, _ => 20 };
            }
            foreach (var (id, mask) in masks)
                if (data.TerrainTexturePath(id) is string path)
                    mixer.AddLayer(data.Vfs.Resolve(path), mask, 16, 1, false, true);
        }

        return mixer.FinishTile() ?? throw new InvalidDataException("Cannot upload terrain texture");
    }
}
