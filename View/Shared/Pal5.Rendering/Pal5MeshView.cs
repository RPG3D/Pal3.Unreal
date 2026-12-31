using System.Numerics;
using Pal.Rendering;
using Pal5.Core.Formats;
using Pal5.Core.Game;

namespace Pal5.Rendering;

/// <summary>One static DFF section placed by a scene node. Transform the
/// source vertices directly into the upload buffer, including beam frames.</summary>
public readonly struct Pal5MeshView : IMeshSource
{
    private readonly Pal5StaticSection _source;
    private readonly Matrix4x4 _transform;
    private readonly bool _mirrored;
    public int VertexCount => _source.Positions.Length;
    public bool HasSecondaryUv => _source.ScanUv.Length == VertexCount;
    public bool HasColors { get; }

    public Pal5MeshView(Pal5StaticSection section, Matrix4x4 transform, bool colors)
    {
        _source = section;
        _transform = transform;
        _mirrored = transform.GetDeterminant() < 0;
        HasColors = colors;
    }

    // Only dedicated plant assets scale around the crown. A building may
    // embed tree cards without using their pivot for its walls and doors.
    public static (Matrix4x4 Transform, Matrix4x4 Rotation, bool Wood, bool Plant) PlaceNode(
        Pal5Node node, string modelPath, Vector3 root, IReadOnlyList<Pal5TreeCard> cards)
    {
        bool plant = modelPath.Contains("/zhiwu/", StringComparison.OrdinalIgnoreCase);
        bool wood = plant && cards.Count != 0;
        var rotation = cards.Count == 0 ? Matrix4x4.Identity : Pal5TreeCard.Rotation(node);
        var transform = wood ? cards[0].TreeTransform(node, rotation)
            : Pal5DffUtil.NodeMatrix(node.Position, node.Scale, node.RotationDegrees, root);
        return (transform, rotation, wood, plant);
    }

    public static Matrix4x4 Placement(Pal5Node node, Pal5StaticSection section, Matrix4x4 nodeTransform) =>
        section.BeamFrame is { } frame
            ? Matrix4x4.CreateScale(node.Scale) * frame * Pal5TreeCard.Rotation(node) *
              Matrix4x4.CreateTranslation(node.Position)
            : nodeTransform;

    public RenderVertex Vertex(int index, Vector2 inset, bool flipV)
    {
        var position = Vector3.Transform(_source.Positions[index], _transform);
        var normal = Vector3.TransformNormal(_source.Normals[index], _transform);
        if (normal.LengthSquared() > 1e-8f) normal = Vector3.Normalize(normal);
        var uv = index < _source.Uv.Length ? _source.Uv[index] : Vector2.Zero;
        var scan = HasSecondaryUv ? _source.ScanUv[index] : Vector2.Zero;
        if (flipV) { uv.Y = 1f - uv.Y; scan.Y = 1f - scan.Y; }
        return new RenderVertex(position, normal, uv, scan);
    }

    public Vector4 Color(int index) => new(
        index < _source.Tint.Length ? _source.Tint[index] : Vector3.One,
        index < _source.Alpha.Length ? _source.Alpha[index] / 255f : 1f);

    public int[] CopyIndices(bool reverse)
    {
        var indices = (int[])_source.Triangles.Clone();
        if (reverse != _mirrored) RenderMesh.ReverseWinding(indices);
        return indices;
    }

    public IList<int> Indices => _mirrored ? CopyIndices(false) : _source.Triangles;
}
