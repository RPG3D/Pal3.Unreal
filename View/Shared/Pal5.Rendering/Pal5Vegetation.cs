using System.Numerics;
using Pal.Rendering;
using Pal5.Core.Formats;
using Pal5.Core.Game;

namespace Pal5.Rendering;

public enum GrassStage { Atlas, Patch, Batch }
public readonly record struct GrassBuildStep(GrassStage Stage, int TextureId, VegetationMesh? Mesh = null);

/// <summary>Scene-local PAL5/Prequel placement. Native texture handles stay
/// in the caller. Enumerators own only the atlas slices and current block.</summary>
public static class Pal5Vegetation
{
    public const int MaxTufts = 2048;
    public const byte MinAlpha = 66;
    public const int Padding = 2;

    private static uint Hash(uint a, uint b, uint c)
    {
        unchecked
        {
            uint h = a * 73856093u ^ b * 19349663u ^ c * 83492791u;
            h ^= h >> 13;
            h *= 1274126177u;
            return h ^ (h >> 16);
        }
    }

    private static float Fraction(uint value) => (value & 0x00ff_ffffu) / 16777216f;

    public static int AddCanopy(Dictionary<string, VegetationMesh> batches, Pal5Node node,
        IReadOnlyList<Pal5TreeCard> cards, Matrix4x4 rotation, Pal5Environment environment, Pal5FollowCamera? camera)
    {
        if (cards.Count == 0) return 0;
        var light = environment.Frame;
        Vector3 min = new(float.PositiveInfinity), max = new(float.NegativeInfinity);
        Span<Vector3> centers = cards.Count <= 128 ? stackalloc Vector3[cards.Count] : new Vector3[cards.Count];
        for (int i = 0; i < cards.Count; ++i)
        {
            var center = centers[i] = cards[i].WorldCenter(node, rotation);
            min = Vector3.Min(min, center);
            max = Vector3.Max(max, center);
        }
        var crown = (min + max) * .5f - Vector3.UnitY * 20;
        float phase = Fraction(Hash(node.Id, node.AssetId, 17));
        for (int i = 0; i < cards.Count; ++i)
        {
            var card = cards[i];
            var art = card.Art;
            if (!batches.TryGetValue(art.Atlas, out var batch))
                batches.Add(art.Atlas, batch = new VegetationMesh(true));
            float half = card.HalfSize(node);
            var center = centers[i];
            camera?.AddCanopy(center, half);
            var delta = center - crown;
            var outward = delta + Vector3.UnitY * 20;
            uint seed = Hash(unchecked((uint)(int)center.X), unchecked((uint)(int)center.Z), node.Id);
            float weight = .5f + (seed % 50) * .01f;
            float frequency = .5f + (seed / 50 % 100) * .01f;
            float facing = outward.LengthSquared() > 1e-6f
                ? MathF.Max(0, -Vector3.Dot(Vector3.Normalize(outward), light.DirectRay)) : 0;
            var tint = (environment.SourceAmbient + new Vector3(.6f * light.DirectStrength * facing)) * .5f;
            batch.AddCard(center, light.ShadowRight, light.ShadowUp, half,
                new Vector4(art.U0, art.V0, art.U1, art.V1), new Vector4(tint, phase),
                new Vector4(weight * half / 100f, frequency, delta.X, delta.Y));
        }
        return cards.Count;
    }

    private readonly record struct Slice(float Left, float Right, float Bottom, float Top, Vector4 Uv,
        float BottomWind, float TopWind)
    {
        internal static Slice Crop(Pal5GrassFrame frame, ReadOnlySpan<float> bounds)
        {
            float u1 = frame.U1, u2 = frame.U2, v1 = frame.V1, v2 = frame.V2;
            float x = bounds[0], y = bounds[1], z = bounds[2], w = bounds[3];
            float bottom = 0, top = 1, left = -frame.HalfWidth, right = frame.HalfWidth;
            // The original atlas is addressed right to left. Crop in both
            // world space and UV space, preserving sway at the original tips.
            if (x >= u1 && z <= u2 && x < z && y >= v1 && w <= v2 && y < w)
            {
                left = frame.HalfWidth * (2 * (u2 - z) / (u2 - u1) - 1);
                right = frame.HalfWidth * (2 * (u2 - x) / (u2 - u1) - 1);
                bottom = (v2 - w) / (v2 - v1);
                top = (v2 - y) / (v2 - v1);
                (u1, v1, u2, v2) = (x, y, z, w);
            }
            float Wind(float t) => (frame.V2 < .2f ? 1 - t : 0) + (frame.V1 < .2f ? t : 0);
            return new(left, right, bottom, top, new Vector4(u2, v1, u1, v2), Wind(bottom), Wind(top));
        }
    }

    public static bool HasGrass(Pal5TerrainPatch patch) => patch.Grass.Length != 0 && !Pal5TerrainMesh.BelowWorld(patch);

    public static IEnumerable<GrassBuildStep> Grass(Pal5GameData data, Pal5Scene scene,
        Func<int, string, float[], float[]?> loadAtlas, Action<string>? warn = null)
    {
        var random = Pal5GrassRandom.Load(data.Vfs);
        if (random == null) warn?.Invoke("Grass randommap missing; using deterministic placement");
        var atlases = new Dictionary<int, Slice[]?>();
        foreach (var block in scene.Blocks)
        {
            var sections = new Dictionary<int, List<VegetationMesh>>();
            foreach (var patch in block.Terrain.Patches)
            {
                if (!HasGrass(patch)) continue;
                int id = patch.GrassTextureId;
                if (data.Config.GrassTextures.TryGetValue(id, out var art))
                {
                    if (!atlases.TryGetValue(id, out var slices))
                    {
                        var path = data.GrassTexturePath(art);
                        slices = string.IsNullOrEmpty(path) ? null : LoadSlices(art, regions => loadAtlas(id, path, regions));
                        atlases.Add(id, slices);
                        yield return new GrassBuildStep(GrassStage.Atlas, id);
                    }
                    if (slices != null)
                    {
                        if (!sections.TryGetValue(id, out var batches)) sections.Add(id, batches = new());
                        AppendPatch(batches, scene.MapId, patch, art, slices, random);
                    }
                }
                yield return new GrassBuildStep(GrassStage.Patch, id);
            }
            foreach (var pair in sections)
                foreach (var mesh in pair.Value)
                    yield return new GrassBuildStep(GrassStage.Batch, pair.Key, mesh);
        }
    }

    // A managed texture set already exposes the same atlas contract in Godot and Unity.
    public static IEnumerable<(GrassBuildStep Step, T? Texture)> GrassWithTextures<T>(
        Pal5GameData data, Pal5Scene scene, Pal5TextureSet<T> textures) where T : class
    {
        var atlases = new Dictionary<int, T>();
        float[]? Load(int id, string path, float[] regions)
        {
            var (texture, bounds) = textures.GetAtlas(path, regions, MinAlpha, Padding);
            if (texture == null) return null;
            atlases.Add(id, texture);
            return bounds;
        }
        foreach (var step in Grass(data, scene, Load))
            yield return (step, step.Stage == GrassStage.Batch ? atlases[step.TextureId] : null);
    }

    private static Slice[]? LoadSlices(Pal5GrassTexture art, Func<float[], float[]?> resolve)
    {
        var regions = new float[art.Frames.Count * 4];
        for (int i = 0; i < art.Frames.Count; ++i)
        {
            var f = art.Frames[i];
            regions[i*4] = f.U1;
            regions[i*4+1] = f.V1;
            regions[i*4+2] = f.U2;
            regions[i*4+3] = f.V2;
        }
        var bounds = resolve(regions);
        if (bounds == null) return null;
        if (bounds.Length != regions.Length) throw new InvalidDataException("Invalid grass atlas bounds");
        var result = new Slice[art.Frames.Count];
        for (int i = 0; i < result.Length; ++i) result[i] = Slice.Crop(art.Frames[i], bounds.AsSpan(i*4, 4));
        return result;
    }

    private static void AppendPatch(List<VegetationMesh> batches, int mapId, Pal5TerrainPatch patch,
        Pal5GrassTexture art, Slice[] slices, Pal5GrassRandom? random)
    {
        uint seed = Hash(unchecked((uint)(int)patch.MinX), unchecked((uint)(int)patch.MinZ), (uint)mapId);
        for (int i = 0; i < patch.Grass.Length; ++i)
        {
            var placement = patch.Grass[i];
            int vertex = placement.Vertex;
            if ((uint)placement.Frame >= (uint)slices.Length || (uint)vertex >= (uint)patch.Heights.Length) continue;
            var frame = art.Frames[placement.Frame];
            if (frame.HalfWidth <= 0 || frame.Height <= 0) continue;
            if (random == null || !random.TryGet(vertex, out float jitterX, out float jitterZ,
                out float heightRandom, out float yawRandom))
            {
                uint salt = Hash(seed, (uint)vertex, (uint)i);
                jitterX = Fraction(Hash(salt, 41, 7));
                jitterZ = Fraction(Hash(salt, 53, 11));
                heightRandom = Fraction(Hash(salt, 5, 9));
                yawRandom = Fraction(Hash(salt, 7, 3));
            }
            const float cell = Pal5TerrainFile.CellWorldSize;
            float x = patch.MinX + vertex % Pal5TerrainFile.PatchEdge * cell + (jitterX - .5f) * (cell * .5f);
            float z = patch.MinZ + vertex / Pal5TerrainFile.PatchEdge * cell + (jitterZ - .5f) * (cell * .5f);
            var root = new Vector3(x, patch.Heights[vertex] - 4, z);
            float height = frame.Height + 10 * heightRandom;
            float wind = Math.Clamp(yawRandom, .5f, 1);
            float yaw = yawRandom * (2 * MathF.PI);
            var slice = slices[placement.Frame];
            if (batches.Count == 0 || batches[^1].Count >= MaxTufts * 3) batches.Add(new VegetationMesh(false));
            for (int plane = 0; plane < 3; ++plane)
            {
                float angle = yaw + plane * MathF.PI / 3;
                var side = new Vector3(MathF.Cos(angle), 0, MathF.Sin(angle));
                batches[^1].AddBlade(root + side * slice.Left, root + side * slice.Right,
                    height * slice.Bottom, height * slice.Top, slice.Uv, wind * slice.BottomWind, wind * slice.TopWind);
            }
        }
    }
}
