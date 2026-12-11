namespace ManagedSharpDemo;

using Pal4.Core.Formats;
using Pal5.Core.Formats;
using Pal5.Core.Game;

/// <summary>
/// CPU-composites one terrain patch's up-to-four overlay textures using the
/// block's 64x64 <c>.alp</c> weight raster. The GPU normally blends the layers.
/// The CPU composite also supplies the current grass light-atlas approximation.
/// </summary>
internal static class Pal5TerrainTexture
{
    private const int Size = 128;
    public const int WeightSize = 64;
    private static bool _grassLogged;
    // .alp packed bytes mapped to palette slots: slot0<-b2, slot1<-b1, slot2<-b0, slot3<-b3.
    private static readonly int[] SlotToByte = [2, 1, 0, 3];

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
                weights[offset] = SrgbEncode(channels[0]);
                weights[offset + 1] = SrgbEncode(channels[1]);
                weights[offset + 2] = SrgbEncode(channels[2]);
                weights[offset + 3] = channels[3];
            }
        }

        return new Splat { Layers = layers, Weights = weights };
    }

    /// <summary>
    /// Builds the per-block grass light atlas used by the retail UV1 lookup.
    /// grass generator 0x6d4510 computes u = (local/320)*16/18 + 1/18, i.e. a
    /// 16x16 cell grid with a one-texel border per 320u patch, sampled at
    /// 20-unit cell resolution. The atlas packs 16x16 patches into
    /// 288x288 (18 texels per patch); each cell holds the terrain splat colour
    /// boosted by 0.12 + 2.2*v (the retail light map is brighter than albedo).
    /// </summary>
    public const int LightAtlasSize = 288;

    public static byte[] CreateLightAtlas()
    {
        int size = LightAtlasSize;
        var map = new byte[size * size * 4];
        for (int i = 0; i < map.Length; i += 4)
        {
            map[i] = map[i + 1] = map[i + 2] = 180;
            map[i + 3] = 255;
        }

        return map;
    }

    public static void BakeGrassLightPatch(Pal5GameData data, Pal5MapBlock block, Pal5TerrainPatch patch,
        Dictionary<int, DdsImage?> cache, byte[] map)
    {
        const int PatchTexels = 18;
        const int size = LightAtlasSize;
        int px = patch.BlockColumn;
        int pz = patch.BlockRow;
        byte[] rgba;
        try { rgba = Bake(data, block, patch, cache); }
        catch (InvalidDataException) { return; }
        const int cell = 8; // 128px bake / 16 cells
        for (int cz = 0; cz < 16; cz++)
        {
            for (int cx = 0; cx < 16; cx++)
            {
                long r = 0, g = 0, b = 0;
                for (int sy = 0; sy < cell; sy++)
                {
                    for (int sx = 0; sx < cell; sx++)
                    {
                        int o = ((cz * cell + sy) * 128 + (cx * cell + sx)) * 4;
                        r += rgba[o]; g += rgba[o + 1]; b += rgba[o + 2];
                    }
                }

                float rr = 30f + 2.2f * (r / (float)(cell * cell));
                float gg = 30f + 2.2f * (g / (float)(cell * cell));
                float bb = 30f + 2.2f * (b / (float)(cell * cell));
                int ax = px * PatchTexels + cx + 1;
                int az = pz * PatchTexels + cz + 1;
                int o2 = (az * size + ax) * 4;
                map[o2] = (byte)Math.Clamp(rr, 0f, 255f);
                map[o2 + 1] = (byte)Math.Clamp(gg, 0f, 255f);
                map[o2 + 2] = (byte)Math.Clamp(bb, 0f, 255f);
                map[o2 + 3] = 255;
            }
        }

        // One-texel border: the retail UV1 covers 1/18..17/18, clamping
        // the patch edge into the duplicate border texels.
        for (int i = 0; i < 16; i++)
        {
            int sx = px * PatchTexels + i + 1;
            int sz = pz * PatchTexels + i + 1;
            CopyTexel(map, size, px * PatchTexels, sz, px * PatchTexels + 1, sz);
            CopyTexel(map, size, px * PatchTexels + 17, sz, px * PatchTexels + 16, sz);
            CopyTexel(map, size, sx, pz * PatchTexels, sx, pz * PatchTexels + 1);
            CopyTexel(map, size, sx, pz * PatchTexels + 17, sx, pz * PatchTexels + 16);
        }

        CopyTexel(map, size, px * PatchTexels, pz * PatchTexels,
            px * PatchTexels + 1, pz * PatchTexels + 1);
        CopyTexel(map, size, px * PatchTexels + 17, pz * PatchTexels,
            px * PatchTexels + 16, pz * PatchTexels + 1);
        CopyTexel(map, size, px * PatchTexels, pz * PatchTexels + 17,
            px * PatchTexels + 1, pz * PatchTexels + 16);
        CopyTexel(map, size, px * PatchTexels + 17, pz * PatchTexels + 17,
            px * PatchTexels + 16, pz * PatchTexels + 16);
    }

    private static void CopyTexel(byte[] map, int size, int dstX, int dstZ, int srcX, int srcZ)
    {
        int dst = (dstZ * size + dstX) * 4;
        int src = (srcZ * size + srcX) * 4;
        map[dst] = map[src];
        map[dst + 1] = map[src + 1];
        map[dst + 2] = map[src + 2];
        map[dst + 3] = 255;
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

    public static byte[] Bake(Pal5GameData data, Pal5MapBlock block, Pal5TerrainPatch patch,
        Dictionary<int, DdsImage?> cache)
    {
        int[] layers = patch.TextureTable.Any(id => id >= 0) ? patch.TextureTable : block.Terrain.TextureIds;
        var images = new DdsImage?[4];
        for (int i = 0; i < 4; i++)
        {
            images[i] = layers[i] >= 0 ? LoadLayer(data, layers[i], cache) : null;
        }

        DdsImage? fallback = images.FirstOrDefault(i => i != null);
        if (fallback == null)
        {
            return Enumerable.Repeat((byte)0x80, Size * Size * 4).ToArray();
        }

        Pal5AlpPatch? alpha = block.Alpha?.Patch(patch.BlockColumn, patch.BlockRow);

        var pixels = new byte[Size * Size * 4];
        Span<float> weights = stackalloc float[4];
        for (int y = 0; y < Size; y++)
        {
            for (int x = 0; x < Size; x++)
            {
                weights.Clear();
                if (alpha is { Planes.Length: >= 4 })
                {
                    int wx = x * 64 / Size;
                    int wy = y * 64 / Size;
                    int index = wy * 64 + wx;
                    for (int slot = 0; slot < 4; slot++)
                    {
                        if (layers[slot] >= 0) weights[slot] = alpha.Planes[SlotToByte[slot]][index] / 255f;
                    }
                }

                float total = weights[0] + weights[1] + weights[2] + weights[3];
                int offset = (y * Size + x) * 4;
                float u = y * block.Terrain.LayerRepeat / Size;
                float v = x * block.Terrain.LayerRepeat / Size;
                if (total < 1e-5f)
                {
                    Sample(fallback, u, v, pixels, offset);

                    continue;
                }

                float r = 0, g = 0, b = 0;
                for (int slot = 0; slot < 4; slot++)
                {
                    if (weights[slot] <= 0f || images[slot] is not DdsImage image) continue;
                    Sample(image, u, v, out float sr, out float sg, out float sb);
                    r += sr * weights[slot];
                    g += sg * weights[slot];
                    b += sb * weights[slot];
                }

                pixels[offset] = (byte)Math.Clamp(r / total, 0f, 255f);
                pixels[offset + 1] = (byte)Math.Clamp(g / total, 0f, 255f);
                pixels[offset + 2] = (byte)Math.Clamp(b / total, 0f, 255f);
                pixels[offset + 3] = 255;
            }
        }

        ApplyGrass(data, block, patch, pixels, cache);
        return pixels;
    }

    private static void ApplyGrass(Pal5GameData data, Pal5MapBlock block, Pal5TerrainPatch patch,
        byte[] pixels, Dictionary<int, DdsImage?> cache)
    {
        // .ctr Tex0 selects grass-card sheets (Texture/grass/grassPack*), not
        // terrain textures. The old cao### blend painted noise onto the ground;
        // keep it only as an explicit debug overlay.
        if (block.Ctr == null ||
            Environment.GetEnvironmentVariable("PAL5_CTR_OVERLAY") != "1") return;
        Pal5CtrFile.Grid grid = block.Ctr.BuildGrid();
        if (grid.Density.Length == 0) return;
        float originX = block.Terrain.Patches[0].MinX;
        float originZ = block.Terrain.Patches[0].MinZ;
        int applied = 0;
        for (int y = 0; y < Size; y++)
        {
            float worldZ = patch.MinZ + y / (float)Size * 320f;
            int cellZ = (int)((worldZ - originZ) / 20f);
            if ((uint)cellZ >= 256) continue;
            for (int x = 0; x < Size; x++)
            {
                float worldX = patch.MinX + x / (float)Size * 320f;
                int cellX = (int)((worldX - originX) / 20f);
                if ((uint)cellX >= 256) continue;
                int cell = cellZ * 256 + cellX;
                byte density = grid.Density[cell];
                if (density == 0) continue;
                int texId = grid.Texture[cell];
                if (texId < 0) continue;
                DdsImage? grass = LoadLayer(data, texId, cache);
                if (grass == null) continue;

                // .ctr density is the terrain grass blend: 1 = grassy verge,
                // 2 = transition, 5/7 = bare path. The old density/7 curve
                // painted the path green; weight the low values instead.
                float alpha = density switch { 1 => 0.62f, 2 => 0.28f, _ => 0.08f };
                Sample(grass, (worldX - originX) / 320f, (worldZ - originZ) / 320f,
                    out float gr, out float gg, out float gb);
                int offset = (y * Size + x) * 4;
                pixels[offset] = (byte)Math.Clamp(pixels[offset] * (1f - alpha) + gr * alpha, 0f, 255f);
                pixels[offset + 1] = (byte)Math.Clamp(pixels[offset + 1] * (1f - alpha) + gg * alpha, 0f, 255f);
                pixels[offset + 2] = (byte)Math.Clamp(pixels[offset + 2] * (1f - alpha) + gb * alpha, 0f, 255f);
                applied++;
            }
        }

        if (applied > 0 && !_grassLogged)
        {
            _grassLogged = true;
            Console.WriteLine($"[PAL5] ctr grass patch {patch.MinX:0},{patch.MinZ:0} texels={applied}");
        }
    }

    public static DdsImage? LoadLayer(Pal5GameData data, int textureId, Dictionary<int, DdsImage?> cache)
    {
        if (cache.TryGetValue(textureId, out DdsImage? cached)) return cached;
        DdsImage? image = null;
        byte[]? bytes = data.LoadTerrainTexture(textureId);
        if (bytes != null)
        {
            try
            {
                image = DdsReader.Read(bytes);
            }
            catch (InvalidDataException)
            {
                image = null;
            }
        }

        cache[textureId] = image;
        return image;
    }

    private static void Sample(DdsImage image, float u, float v, byte[] pixels, int offset)
    {
        Sample(image, u, v, out float r, out float g, out float b);
        pixels[offset] = (byte)Math.Clamp(r, 0f, 255f);
        pixels[offset + 1] = (byte)Math.Clamp(g, 0f, 255f);
        pixels[offset + 2] = (byte)Math.Clamp(b, 0f, 255f);
        pixels[offset + 3] = 255;
    }

    private static void Sample(DdsImage image, float u, float v, out float r, out float g, out float b)
    {
        float fx = (u - MathF.Floor(u)) * image.Width - 0.5f;
        float fy = (v - MathF.Floor(v)) * image.Height - 0.5f;
        int x0 = (int)MathF.Floor(fx);
        int y0 = (int)MathF.Floor(fy);
        float tx = fx - x0;
        float ty = fy - y0;
        r = g = b = 0f;
        for (int j = 0; j < 2; j++)
        {
            int y = ((y0 + j) % image.Height + image.Height) % image.Height;
            float wy = j == 0 ? 1f - ty : ty;
            for (int i = 0; i < 2; i++)
            {
                int x = ((x0 + i) % image.Width + image.Width) % image.Width;
                float w = (i == 0 ? 1f - tx : tx) * wy;
                int offset = (y * image.Width + x) * 4;
                r += image.Pixels[offset] * w;
                g += image.Pixels[offset + 1] * w;
                b += image.Pixels[offset + 2] * w;
            }
        }
    }
}
