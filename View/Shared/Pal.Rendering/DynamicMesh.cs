using System.Numerics;

namespace Pal.Rendering;

[Flags]
public enum MeshChannels { None = 0, Position = 1, Normal = 2, Uv = 4, All = Position | Normal | Uv }

/// <summary>Fixed topology with reusable CPU streams. The producer owns the
/// arrays. An update borrows them until the instance table has flushed.</summary>
public sealed class DynamicMesh
{
    public Vector3[] Positions { get; }
    public Vector3[] Normals { get; }
    public Vector2[] Uv { get; }
    private readonly int[] _indices;

    public DynamicMesh(int vertexCount, int[] indices)
    {
        if (vertexCount <= 0 || indices.Length == 0 || indices.Length % 3 != 0)
            throw new InvalidDataException("Expected indexed triangles");
        foreach (int index in indices)
            if ((uint)index >= (uint)vertexCount)
                throw new InvalidDataException($"Vertex {index} is outside the mesh");
        Positions = new Vector3[vertexCount];
        Normals = new Vector3[vertexCount];
        Uv = new Vector2[vertexCount];
        _indices = (int[])indices.Clone();
    }

    public Source View => new(this);

    public readonly struct Source : IMeshSource
    {
        private readonly DynamicMesh _mesh;
        internal Source(DynamicMesh mesh) => _mesh = mesh;
        public int VertexCount => _mesh.Positions.Length;
        public bool HasSecondaryUv => false;
        public bool HasColors => false;
        public Vector4 Color(int index) => Vector4.One;
        public RenderVertex Vertex(int index, Vector2 inset, bool flipV)
        {
            var uv = _mesh.Uv[index];
            if (flipV) uv.Y = 1 - uv.Y;
            return new RenderVertex(_mesh.Positions[index], _mesh.Normals[index], uv, default);
        }
        public int[] CopyIndices(bool reverse)
        {
            var result = (int[])_mesh._indices.Clone();
            if (reverse) RenderMesh.ReverseWinding(result);
            return result;
        }
    }
}
