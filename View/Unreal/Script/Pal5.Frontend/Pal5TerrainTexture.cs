namespace ManagedPalUnreal;

using UnrealSharp.RuntimeAssets;
using UnrealSharp.Engine;
using Pal5.Core.Formats;
using Pal5.Core.Game;
using Pal5.Rendering;

/// <summary>
/// CPU-composites one terrain patch's up-to-four overlay textures using the
/// block's 64x64 <c>.alp</c> weight raster. The GPU normally blends the layers.
/// </summary>
internal static class Pal5TerrainTexture
{
    private const int Size = 128;
    // Native mixer fallback for projects without a terrain splat material.
    public static UTexture2D Bake(Pal5GameData data, Pal5MapBlock block, Pal5TerrainPatch patch,
        ref URuntimeTextureMixer? cached)
    {
        var mixer = cached ??= URuntimeTextureMixer.CreateMixer(Size)
            ?? throw new InvalidOperationException("Cannot create terrain mixer");
        var layers = Pal5TerrainWeights.Layers(block, patch);
        var alpha = block.Alpha?.Patch(patch.BlockColumn, patch.BlockRow);
        for (int i = 0; i < 4; ++i)
        {
            if (data.TerrainTexturePath(layers[i]) is not string path) continue;
            byte[] weights = alpha is { Planes.Length: >= 4 } ? alpha.Planes[Pal5TerrainWeights.Plane(i)] : [];
            mixer.AddLayer(data.Vfs.Resolve(path), weights, weights.Length == 0 ? 0 : Pal5TerrainWeights.Size,
                block.Terrain.LayerRepeat, true, false);
        }

        if (Environment.GetEnvironmentVariable("PAL5_CTR_OVERLAY") == "1" && block.Ctr is { } ctr)
        {
            // A CTR surface code identifies a material, not a texture.
            // Show the first matching layer from this patch's actual palette.
            var grid = ctr.SurfaceGrid();
            var masks = new Dictionary<int, byte[]>();
            for (int y = 0; y < 16; y++)
            for (int x = 0; x < 16; x++)
            {
                byte code = grid[(patch.BlockRow * 16 + y) * 256 + patch.BlockColumn * 16 + x];
                if (code == 0) continue;
                foreach (int id in layers)
                {
                    if (id < 0 || data.Config.TerrainMaterial(id) != code) continue;
                    if (!masks.TryGetValue(id, out var mask)) masks[id] = mask = new byte[256];
                    mask[y * 16 + x] = 158;
                    break;
                }
            }
            foreach (var (id, mask) in masks)
                if (data.TerrainTexturePath(id) is string path)
                    mixer.AddLayer(data.Vfs.Resolve(path), mask, 16, 1, false, true);
        }

        return mixer.FinishTile() ?? throw new InvalidDataException("Cannot upload terrain texture");
    }
}
