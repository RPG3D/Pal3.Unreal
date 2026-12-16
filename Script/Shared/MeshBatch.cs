namespace ManagedSharpDemo;

using UnrealSharp.CoreUObject;
using UnrealSharp.Engine;
using UnrealSharp.RuntimeAssets;

// One material slot per section. Channels may differ between sections,
// but UE requires each populated channel to span the entire vertex buffer.
internal sealed class MeshBatch
{
    private readonly List<FVector> _positions = new(), _normals = new();
    private readonly List<FVector4> _tangents = new();
    private readonly List<FVector2D> _uv = new(), _uv1 = new(), _uv2 = new(), _uv3 = new();
    private readonly List<FColor> _colors = new();
    private readonly List<int> _indices = new(), _counts = new();
    private readonly List<UMaterialInterface> _slots = new();

    public int Vertices => _positions.Count;
    public int Sections => _slots.Count;
    public int Indices => _indices.Count;

    public void Add(UMaterialInterface material, IList<FVector> vertices, IList<int> indices,
        IList<FVector2D> uv, IList<FVector>? normals = null, IList<FVector4>? tangents = null,
        IList<FVector2D>? uv1 = null, IList<FVector2D>? uv2 = null, IList<FVector2D>? uv3 = null,
        IList<FLinearColor>? colors = null)
    {
        // A staged uploader may catch a bad section and continue with this batch.
        // Reject malformed input before appending any indices or slot metadata.
        if (indices.Count % 3 != 0) throw new InvalidDataException("Incomplete triangle");
        void Validate(int count)
        {
            if (count > 0 && count != vertices.Count) throw new InvalidDataException("Invalid vertex attribute count");
        }
        Validate(normals?.Count ?? 0);
        Validate(tangents?.Count ?? 0);
        Validate(uv.Count);
        Validate(uv1?.Count ?? 0);
        Validate(uv2?.Count ?? 0);
        Validate(uv3?.Count ?? 0);
        Validate(colors?.Count ?? 0);
        int start = _indices.Count, offset = Vertices;
        for (int i = 0; i < indices.Count; i += 3)
        {
            int a = indices[i], b = indices[i + 1], c = indices[i + 2];
            if (a == b || a == c || b == c) continue;
            if ((uint)a >= vertices.Count || (uint)b >= vertices.Count || (uint)c >= vertices.Count)
            {
                _indices.RemoveRange(start, _indices.Count - start);
                throw new InvalidDataException("Triangle outside section");
            }
            _indices.Add(offset + a);
            _indices.Add(offset + b);
            _indices.Add(offset + c);
        }
        if (_indices.Count == start) return;
        _slots.Add(material);
        _counts.Add(_indices.Count - start);
        _positions.AddRange(vertices);
        Append(_normals, normals, new FVector(0, 0, 1), true);
        Append(_tangents, tangents, new FVector4(1, 0, 0, 1), true);
        Append(_uv, uv);
        Append(_uv1, uv1);
        Append(_uv2, uv2);
        Append(_uv3, uv3);
        if (colors is { Count: > 0 } || _colors.Count > 0)
        {
            var white = new FColor { R = 255, G = 255, B = 255, A = 255 };
            while (_colors.Count < offset) _colors.Add(white);
            if (colors is { Count: > 0 })
            {
                foreach (var c in colors)
                    _colors.Add(new FColor { R = Byte(c.R), G = Byte(c.G), B = Byte(c.B), A = Byte(c.A) });
            }
            else while (_colors.Count < Vertices) _colors.Add(white);
        }

        static byte Byte(float f) => (byte)(Math.Clamp(f, 0f, 1f) * 255.999f);
        void Append<T>(List<T> target, IList<T>? values, T empty = default, bool required = false) where T : struct
        {
            if (values is { Count: > 0 })
            {
                while (target.Count < offset) target.Add(empty);
                target.AddRange(values);
            }
            else if (required || target.Count > 0)
                while (target.Count < Vertices) target.Add(empty);
        }
    }

    public UStaticMesh Build() =>
        URuntimeStaticMeshLibrary.BuildStaticMesh(_positions, _indices, _normals, _tangents,
            _uv, _uv1, _uv2, _uv3, _colors, _counts, _slots)
        ?? throw new InvalidDataException($"Cannot build runtime mesh ({Vertices} vertices, {Sections} sections)");
}
