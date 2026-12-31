using System.Numerics;
using Pal.Rendering;
using Pal5.Core.Formats;

namespace Pal5.Rendering;

/// <summary>Borrow one MP patch until upload. No per-patch CPU mesh cache.
/// The first UV addresses the tile or baked surface, the second addresses the ALP mask.</summary>
public readonly struct Pal5TerrainMesh : IMeshSource
{
    private const int Edge = Pal5TerrainFile.PatchEdge;
    private const int Cells = Edge - 1;
    private const float Step = Pal5TerrainFile.CellWorldSize;
    private const float Inset = .5f / 512f;
    private static readonly int[] Triangles = BuildIndices();
    private static readonly int[] Reversed = Reverse();
    public static IList<int> Indices { get; } = Array.AsReadOnly(Triangles);
    private readonly Pal5TerrainPatch _patch;
    private readonly float _repeat;
    private readonly bool _baked, _smooth;
    public int VertexCount => Pal5TerrainFile.PatchVertices;
    public bool HasSecondaryUv => true;
    public bool HasColors { get; }

    public Pal5TerrainMesh(Pal5TerrainPatch patch, float repeat, bool baked = false,
        bool smooth = false, bool colors = true)
    {
        _patch = patch;
        _repeat = repeat;
        _baked = baked;
        _smooth = smooth;
        HasColors = colors;
    }

    public static bool Empty(Pal5TerrainPatch patch) =>
        patch.MinX == 0 && patch.MinZ == 0 && patch.Heights.All(static h => h == 0);

    // Unused patches below the floating peaks are filled with a negative sentinel.
    public static bool BelowWorld(Pal5TerrainPatch patch) => patch.Heights.All(static h => h <= -4000f);
    public static bool Visible(Pal5TerrainPatch patch) => !Empty(patch) && !BelowWorld(patch);

    public RenderVertex Vertex(int index, Vector2 inset, bool flipV)
    {
        int col = index % Edge, row = index / Edge;
        var position = new Vector3(_patch.MinX + col * Step, _patch.Heights[index], _patch.MinZ + row * Step);
        float u = col / (float)Cells, v = row / (float)Cells;
        var uv = _baked ? new Vector2(u, v) : new Vector2(v * _repeat, u * _repeat);
        // The mask is generated in native row order. Only the diffuse UV uses the texture-origin flip.
        if (flipV) uv.Y = 1 - uv.Y;
        var mask = Vector2.Clamp(new Vector2(u, v), new Vector2(Inset), new Vector2(1 - Inset));
        return new RenderVertex(position, Normal(index), uv, mask);
    }

    public Vector3 Normal(int index)
    {
        if (!_smooth) return _patch.Normals[index];
        int col = index % Edge, row = index / Edge;
        int l = Math.Max(0, col - 1), r = Math.Min(Cells, col + 1);
        int t = Math.Max(0, row - 1), b = Math.Min(Cells, row + 1);
        var heights = _patch.Heights;
        float dx = (heights[row * Edge + r] - heights[row * Edge + l]) / ((r - l) * Step);
        float dz = (heights[b * Edge + col] - heights[t * Edge + col]) / ((b - t) * Step);
        var normal = new Vector3(-dx, 1f, -dz);
        return normal.LengthSquared() > 1e-8f ? Vector3.Normalize(normal) : Vector3.UnitY;
    }

    public Vector4 Color(int index)
    {
        uint rgb = _patch.BakedColors[index];
        return new Vector4(((rgb >> 16) & 255) / 255f, ((rgb >> 8) & 255) / 255f, (rgb & 255) / 255f, 1);
    }

    public int[] CopyIndices(bool reverse) => (int[])(reverse ? Reversed : Triangles).Clone();

    private static int[] Reverse()
    {
        var copy = (int[])Triangles.Clone();
        RenderMesh.ReverseWinding(copy);
        return copy;
    }

    private static int[] BuildIndices()
    {
        var indices = new int[Cells * Cells * 6];
        int cursor = 0;
        for (int row = 0; row < Cells; ++row)
        for (int col = 0; col < Cells; ++col)
        {
            int tl = row * Edge + col, bl = tl + Edge;
            indices[cursor++] = tl;     indices[cursor++] = bl; indices[cursor++] = tl + 1;
            indices[cursor++] = tl + 1; indices[cursor++] = bl; indices[cursor++] = bl + 1;
        }
        return indices;
    }
}
