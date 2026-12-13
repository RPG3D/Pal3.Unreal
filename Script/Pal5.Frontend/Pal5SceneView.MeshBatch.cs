namespace ManagedSharpDemo;

using System.Diagnostics;
using Pal.SceneRuntime;
using UnrealSharp;
using UnrealSharp.CoreUObject;
using UnrealSharp.Engine;
using UnrealSharp.RuntimeAssets;

internal sealed partial class Pal5SceneView
{
    // One material slot per section. Channels may differ between sections,
    // but UE requires each populated channel to span the entire vertex buffer.
    private sealed class MeshBatch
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
            if (indices.Count % 3 != 0) throw new InvalidDataException("Incomplete triangle");
            int start = _indices.Count, offset = Vertices;
            for (int i = 0; i < indices.Count; i += 3)
            {
                int a = indices[i], b = indices[i + 1], c = indices[i + 2];
                if (a == b || a == c || b == c) continue;
                if ((uint)a >= vertices.Count || (uint)b >= vertices.Count || (uint)c >= vertices.Count)
                    throw new InvalidDataException("Triangle outside section");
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
                    if (colors.Count != vertices.Count) throw new InvalidDataException("Invalid color count");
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
                    if (values.Count != vertices.Count) throw new InvalidDataException("Invalid attribute count");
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

    private UStaticMeshComponent Commit(MeshBatch batch, bool shadow, AActor? owner = null, FTransform? placement = null)
    {
        using var measure = Pal5LoadProfile.Measure("Pal5.Load.StaticMesh");
        long start = Stopwatch.GetTimestamp();
        var component = URuntimeStaticMeshLibrary.AttachStaticMesh(owner ?? _owner, batch.Build(),
            new[] { placement ?? new FTransform() }, shadow)
            ?? throw new InvalidOperationException("Cannot attach scene mesh");
        _staticComponents.Add(component);
        _staticMeshes++;
        _stats.Submitted(start, batch.Vertices, batch.Indices);
        return component;
    }

    private readonly Dictionary<(Layer, CellCoord), MeshBatch> _tiles = new();
    private readonly Queue<(Layer Layer, MeshBatch Batch)> _pendingTiles = new();
    private readonly Dictionary<UMaterialInterface, TStrongObjectPtr<UMaterialInterface>> _pendingMaterials = new();
    private int _tileCount;

    private MeshBatch GetTile(Layer layer, float x, float z, UMaterialInterface material)
    {
        // Sections are accumulated over multiple frames before the mesh takes
        // ownership of its slots. Release the temporary references on cancel too.
        if (!_pendingMaterials.ContainsKey(material)) _pendingMaterials.Add(material, new(material));
        var key = (layer, CellCoord.At(x, z, TileSize));
        if (_tiles.TryGetValue(key, out var tile) && tile.Vertices < 64000 && tile.Sections < 128) return tile;
        _tiles[key] = tile = new MeshBatch();
        _pendingTiles.Enqueue((layer, tile));
        _tileCount++;
        return tile;
    }

    private void ReleasePendingMaterials()
    {
        foreach (var reference in _pendingMaterials.Values) reference.Dispose();
        _pendingMaterials.Clear();
    }

    private bool ShowTiles()
    {
        _tiles.Clear();
        int vertices = 0, sections = 0;
        while (_pendingTiles.TryDequeue(out var tile))
        {
            var batch = tile.Batch;
            if (batch.Sections == 0) continue;
            bool shadow = tile.Layer is Layer.Object or Layer.Overlay;
            var mesh = Commit(batch, shadow);
            if (shadow) _objectMeshes.Add(mesh);
            if (tile.Layer == Layer.Terrain) _terrainMeshes.Add(mesh);
            vertices += batch.Vertices;
            sections += batch.Sections;
            if (vertices >= 64000 || sections >= 128) break;
        }
        if (_pendingTiles.Count != 0) return false;
        ReleasePendingMaterials();
        return true;
    }
}
