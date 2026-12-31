using System.Numerics;
using Pal.Rendering;
using Pal4.Core.Game;

namespace Pal4.Rendering;

/// <summary>Read a prepared static mesh or stream a transformed DFF section
/// into host buffers. Dynamic props need no extra canonical mesh allocation.</summary>
public readonly struct Pal4MeshView : IMeshSource
{
    private readonly RenderMesh? _mesh;
    private readonly BspDrawSection? _section;
    private readonly Matrix4x4? _local;
    private readonly bool _mirrored;

    public Pal4MeshView(RenderMesh mesh)
    {
        _mesh = mesh;
        _section = null;
        _local = null;
        _mirrored = false;
    }

    public Pal4MeshView(BspDrawSection section, Matrix4x4? local = null)
    {
        _mesh = null;
        _section = section;
        _local = local;
        _mirrored = local?.GetDeterminant() < 0;
    }

    public int VertexCount => _mesh?.Vertices.Length ?? _section!.Vertices.Count;

    public bool HasSecondaryUv => _mesh?.HasSecondaryUv ?? true;
    public bool HasColors => _mesh != null && !_mesh.Colors.IsEmpty;
    public Vector4 Color(int index) => HasColors ? _mesh!.Colors[index] : Vector4.One;

    internal static RenderVertex Read(BspDrawVertex v) => new(
        new Vector3(v.Position.X, v.Position.Y, v.Position.Z),
        new Vector3(v.Normal.X, v.Normal.Y, v.Normal.Z), v.Uv0, v.Uv1);

    public RenderVertex Vertex(int index, Vector2 inset, bool flipV)
    {
        if (_mesh != null) return _mesh.Vertices[index].ForUpload(inset, flipV);
        var v = Read(_section!.Vertices[index]);
        if (_local is { } transform)
            v = new RenderVertex(Vector3.Transform(v.Position,transform),
                Vector3.TransformNormal(v.Normal,transform), v.Uv, v.LightmapUv);
        return v.Sanitize().ForUpload(inset, flipV);
    }

    public int[] CopyIndices(bool reverse)
    {
        if (_mesh != null) return _mesh.CopyIndices(reverse);
        var result = _section!.Indices.ToArray();
        if (reverse != _mirrored) RenderMesh.ReverseWinding(result);
        return result;
    }

    public IList<int> Indices => _mesh != null ? _mesh.IndexList :
        _mirrored ? CopyIndices(false) : _section!.Indices;
}
