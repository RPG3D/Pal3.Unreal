namespace ManagedSharpDemo;

using System.Diagnostics;
using Pal.SceneRuntime;
using UnrealSharp;
using UnrealSharp.CoreUObject;
using UnrealSharp.Engine;
using UnrealSharp.RuntimeAssets;

internal sealed partial class Pal5SceneView
{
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
