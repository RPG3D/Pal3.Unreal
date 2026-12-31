using System.Numerics;

namespace Pal.Rendering;

public enum RenderLayer { World, Sky, Background, Object, Vegetation }
public enum SurfaceMode { Opaque, Cutout, Translucent, Sky }

/// <summary>Optional ordered four-way blend. Mask channels select the
/// corresponding surface texture. Empty layer names use the backend default.</summary>
public sealed record RenderBlend(string Mask, string Red, string Green, string Blue, string Alpha);

/// <summary>Texture names are relative to a single scene source. The host owns
/// decoding, GPU objects and the shader for each surface mode.</summary>
public readonly record struct RenderSurface(string Diffuse, string Lightmap, Vector3 Tint, float Brightness, bool Sky)
{
    public string Technique { get; init; } = "";
    public UvTrack? UvAnimation { get; init; }
    public Vector2? Flow { get; init; }
    public RenderBlend? Blend { get; init; }

    public SurfaceMode Resolve(bool cutout, bool translucent) => Sky ? SurfaceMode.Sky :
        translucent ? SurfaceMode.Translucent : cutout ? SurfaceMode.Cutout : SurfaceMode.Opaque;

    public Vector2 LightmapInset(int width, int height) =>
        Sky || string.IsNullOrEmpty(Lightmap) || width <= 0 || height <= 0 ? Vector2.Zero : new(.5f / width, .5f / height);
}

/// <summary>A mesh can be reused by several draws. Ids only have meaning inside the owning scene.</summary>
public readonly record struct StaticDraw(RenderMesh Mesh, RenderSurface Surface)
{
    public int Id { get; internal init; }
    public RenderLayer Layer { get; internal init; }
}
public sealed record RenderBatch(RenderLayer Layer, string Source, IReadOnlyList<StaticDraw> Draws);

/// <summary>Execute on the engine thread. A layer boundary lets a backend flush
/// accumulated submeshes without dictating its native batching strategy.</summary>
public interface IRenderBackend
{
    void Submit(in StaticDraw draw);
    void EndLayer();
}

public sealed class RenderScene
{
    public IReadOnlyList<RenderBatch> Batches { get; }
    public int DrawCount { get; }
    public int VertexCount { get; }
    public int TriangleCount { get; }

    public RenderScene(IEnumerable<RenderBatch> batches)
    {
        var result = new List<RenderBatch>();
        foreach (var batch in batches)
        {
            if (batch.Draws.Count == 0) continue;
            var draws = new StaticDraw[batch.Draws.Count];
            for (int i = 0; i < draws.Length; ++i)
            {
                var draw = batch.Draws[i];
                if (draw.Mesh == null) throw new ArgumentException("Draw has no mesh", nameof(batches));
                draws[i] = draw with { Id = DrawCount, Layer = batch.Layer };
                DrawCount++;
                VertexCount = checked(VertexCount + draw.Mesh.Vertices.Length);
                TriangleCount = checked(TriangleCount + draw.Mesh.Indices.Length / 3);
            }
            result.Add(batch with { Draws = Array.AsReadOnly(draws) });
        }
        Batches = result.AsReadOnly();
    }

    // A host may supply an asset resolver scoped to this upload. The cursor
    // releases both callbacks on completion or cancellation.
    private sealed class Callbacks(Action<StaticDraw> submit, Action? endLayer) : IRenderBackend
    {
        public void Submit(in StaticDraw draw) => submit(draw);
        public void EndLayer() => endLayer?.Invoke();
    }

    public RenderUpload BeginUpload(Action<StaticDraw> submit, Action? endLayer = null) =>
        BeginUpload(new Callbacks(submit, endLayer), budgetLayerEnds: endLayer != null);

    public RenderUpload BeginUpload(IRenderBackend backend, bool budgetLayerEnds = false) =>
        new(this, backend, budgetLayerEnds);
}

/// <summary>Single-use upload cursor. Dispose cancels remaining work and drops all
/// source buffers. A partial native batch is discarded by the host's Clear path.</summary>
public sealed class RenderUpload : IDisposable
{
    private RenderScene? _scene;
    private IRenderBackend? _backend;
    private readonly bool _budgetLayerEnds;
    private int _batch, _index;
    public int Total { get; }
    public int Done { get; private set; }
    public bool Complete => Done == Total;

    internal RenderUpload(RenderScene scene, IRenderBackend backend, bool budgetLayerEnds)
    {
        if (backend == null) throw new ArgumentNullException(nameof(backend));
        _budgetLayerEnds = budgetLayerEnds;
        Total = checked(scene.DrawCount + (budgetLayerEnds ? scene.Batches.Count : 0));
        if (Total == 0) return;
        _scene = scene;
        _backend = backend;
    }

    public string NextLabel
    {
        get
        {
            if (_scene == null || Complete) return "";
            var batch = _scene.Batches[_batch];
            if (_index == batch.Draws.Count) return "场景网格";
            return batch.Layer switch
            {
                RenderLayer.Sky => "天空穹顶",
                RenderLayer.Background => "场景背景",
                _ => $"场景网格 {_index+1}/{batch.Draws.Count}"
            };
        }
    }

    public bool Step()
    {
        if (_scene == null || Complete) return false;
        var batch = _scene.Batches[_batch];
        var backend = _backend!;
        // Consume the work item even on error, as a host may log and skip it.
        Done++;
        try
        {
            if (_index == batch.Draws.Count)
            {
                _index = 0;
                ++_batch;
                backend.EndLayer();
            }
            else
            {
                var draw = batch.Draws[_index++];
                bool last = !_budgetLayerEnds && _index == batch.Draws.Count;
                if (last) { _index = 0; ++_batch; }
                // Even if a host skips a bad final draw, previous geometry
                // must not be merged with the next layer.
                try { backend.Submit(draw); }
                finally { if (last && _scene != null) backend.EndLayer(); }
            }
            return true;
        }
        finally
        {
            if (Complete) Dispose();
        }
    }

    public void Dispose()
    {
        _scene = null;
        _backend = null;
    }
}
