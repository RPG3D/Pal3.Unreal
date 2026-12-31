using System.Numerics;
using Pal.Rendering;
using Pal3.Core.DataReader.Pol;
using Pal3.Core.Primitives;
using Pal3.Runtime.Navigation;

namespace Pal3.Rendering;

/// <summary>One POL material slot. Vertex buffers belong to the enclosing POL.</summary>
public readonly struct Pal3PolSection : IMeshSource
{
    private readonly PolVertexInfo _vertices;
    private readonly GameBoxVector2[]? _mainUv, _shadowUv;
    private readonly int[] _indices;
    public int VertexCount => _vertices.GameBoxPositions.Length;
    public bool HasSecondaryUv { get; }
    public bool HasColors { get; }
    public string Diffuse { get; }
    public string Lightmap { get; }
    public GameBoxBlendFlag Blend { get; }
    public int MeshIndex { get; }
    public int SectionIndex { get; }
    public string Name => $"Sec_{MeshIndex}_{SectionIndex}_{Diffuse}";
    public bool Valid { get; }

    public Pal3PolSection(in PolMesh mesh, int meshIndex, int sectionIndex, Func<string, bool> hasLightmap)
    {
        MeshIndex = meshIndex;
        SectionIndex = sectionIndex;
        _vertices = mesh.VertexInfo;
        var section = mesh.Textures[sectionIndex];
        var names = section.Material.TextureFileNames;
        int main = names.Length >= 2 ? 1 : 0;
        Diffuse = names.Length > 0 ? names[main] : "";
        Lightmap = main != 0 && !string.IsNullOrEmpty(names[0]) && hasLightmap(names[0]) ? names[0] : "";
        HasSecondaryUv = Lightmap.Length > 0;
        Blend = section.BlendFlag;
        int count = _vertices.GameBoxPositions.Length;
        HasColors = (mesh.VertexFvfFlag & GameBoxVertexType.Diffuse) != 0 && _vertices.DiffuseColors?.Length == count;
        var uv = _vertices.Uvs;
        _mainUv = uv.Length == 0 ? null : uv[Math.Min(main, uv.Length - 1)];
        _shadowUv = HasSecondaryUv && uv.Length != 0 ? uv[0] : null;
        _indices = section.GameBoxTriangles;
        Valid = count > 0 && _indices.Length >= 3 && _indices.Length % 3 == 0;
        foreach (int i in _indices)
            if ((uint)i >= (uint)count) { Valid = false; break; }
    }

    public static IEnumerable<Pal3PolSection> Sections(PolFile file, Func<string, bool> hasLightmap)
    {
        for (int i = 0; i < file.Meshes.Length; i++)
        {
            var mesh = file.Meshes[i];
            if (mesh.VertexInfo.GameBoxPositions.Length == 0) continue;
            for (int j = 0; j < mesh.Textures.Length; j++)
                yield return new Pal3PolSection(mesh, i, j, hasLightmap);
        }
    }

    public static IEnumerable<string> TextureNames(PolFile file) =>
        file.Meshes.SelectMany(m => m.Textures).SelectMany(t => t.Material.TextureFileNames)
            .Where(n => !string.IsNullOrEmpty(n)).Distinct(StringComparer.OrdinalIgnoreCase);

    private Vector2 Uv(GameBoxVector2[]? uv, int i) =>
        uv?.Length == VertexCount ? new Vector2(uv[i].X, uv[i].Y) : default;

    // POL positions in SceneUnits already contain the horizontal reflection
    // used by the game. Undo it once to enter canonical rendering space.
    public RenderVertex Vertex(int index, Vector2 inset, bool flipV)
    {
        var p = SceneUnits.FromGameBox(_vertices.GameBoxPositions[index]);
        var n = _vertices.GameBoxNormals?.Length == VertexCount
            ? SceneUnits.FromGameBoxUnitNormal(_vertices.GameBoxNormals[index]) : Vector3.UnitY;
        p.X = -p.X;
        n.X = -n.X;
        Vector2 uv = Uv(_mainUv, index), shadow = Uv(_shadowUv, index);
        if (flipV) { uv.Y = 1 - uv.Y; shadow.Y = 1 - shadow.Y; }
        return new RenderVertex(p, n, uv, shadow);
    }

    public Vector4 Color(int index)
    {
        if (!HasColors) return Vector4.One;
        var c = _vertices.DiffuseColors[index];
        return new Vector4(c.R / 255f, c.G / 255f, c.B / 255f, c.A / 255f);
    }

    public int[] CopyIndices(bool reverse)
    {
        var indices = (int[])_indices.Clone();
        if (!reverse) RenderMesh.ReverseWinding(indices);
        return indices;
    }
}
