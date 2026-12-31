using System.Numerics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Pal.Rendering;

namespace Pal.Rendering.NullRhi;

public sealed record EnvironmentSample(CameraPoint DirectRay, CameraPoint ShadowRay, CameraPoint ShadowRight,
    CameraPoint ShadowUp, CameraPoint SunColor, float DirectStrength, CameraPoint Ambient, CameraPoint Fill,
    string FogTarget, CameraPoint FogColor, float FogStart, float FogEnd, float FogDensity, string Sky, float SkyHeight)
{
    internal static EnvironmentSample From(SceneEnvironment value) => new(new(value.DirectRay),
        new(value.ShadowRay), new(value.ShadowRight), new(value.ShadowUp), new(value.SunColor),
        value.DirectStrength, new(value.Ambient), new(value.Fill), value.Fog.Target.ToString(),
        new(value.Fog.Color), value.Fog.Start, value.Fog.End, value.Fog.Density, value.Sky, value.SkyHeight);
}

public sealed record FrameReport(
    int PlannedDraws, int Draws, int Meshes, int Surfaces, long Vertices, long Triangles,
    int CompletedLayers, int Steps, int Ticks, bool Cancelled, int Textures, long TextureBytes,
    string[] MissingTextures, float[]? Bounds, string Fingerprint, int LiveAfterUnload)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public PlaybackReport? Playback { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public EnvironmentSample? Environment { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public int VegetationDraws { get; init; }

    public bool Matches(FrameReport other) =>
        (Playback == null ? other.Playback == null : other.Playback != null && Playback.Matches(other.Playback)) &&
        MissingTextures.SequenceEqual(other.MissingTextures) &&
        (Bounds == null ? other.Bounds == null : other.Bounds != null && Bounds.SequenceEqual(other.Bounds)) &&
        this == (other with { Playback = Playback, Ticks = Ticks, MissingTextures = MissingTextures, Bounds = Bounds });
}

/// <summary>CPU-only backend. Consumes the same upload cursor as a host.
/// A run owns its resources and releases them even on cancellation or read failure.</summary>
public sealed class NullRhi : IRenderBackend, IRgbaTextureBackend<int>, IDisposable
{
    private int _vegetation;
    private readonly IncrementalHash _hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    private readonly Dictionary<RenderMesh, int> _meshes = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<RenderSurface> _surfaces = new();
    private readonly HashSet<int> _resident = new();
    private readonly TextureCache<int> _textures;
    private readonly SortedSet<string> _missing = new(StringComparer.OrdinalIgnoreCase);
    private readonly Func<string, RgbaTexture?>? _read;
    private readonly BinaryWriter _writer;
    private Vector3 _min = new(float.PositiveInfinity), _max = new(float.NegativeInfinity);
    private int _draws, _layers, _uploads;
    private long _vertices, _triangles, _bytes;

    // BinaryWriter provides a length prefix for strings and writes immediately.
    // Hash mesh spans directly without copying a scene into a MemoryStream.
    private sealed class HashStream(IncrementalHash hash) : Stream
    {
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override void Write(byte[] buffer, int offset, int count) => hash.AppendData(buffer, offset, count);
        public override void Write(ReadOnlySpan<byte> buffer) => hash.AppendData(buffer);
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }

    private NullRhi(Func<string, RgbaTexture?>? read)
    {
        _read = read;
        _textures = new(id => id > 0, id =>
        {
            if (!_resident.Remove(id)) throw new InvalidOperationException("Unbalanced texture release");
        });
        _writer = new BinaryWriter(new HashStream(_hash), Encoding.UTF8);
        _writer.Write("DotNetPal.NullRhi.v1");
        _writer.Write(read != null);
    }

    public static FrameReport Execute(RenderScene scene, int budget = 64, int? cancelAfter = null,
        Func<string, RgbaTexture?>? readTexture = null, int frames = 0, int fps = 60,
        Action<RenderInstances, int, float>? advance = null,
        Func<int, float, CameraFrame>? camera = null, float aspect = CameraFrame.Wide,
        SceneEnvironment? environment = null)
    {
        if (frames < 0) throw new ArgumentOutOfRangeException(nameof(frames));
        if (fps <= 0) throw new ArgumentOutOfRangeException(nameof(fps));
        if (budget <= 0) throw new ArgumentOutOfRangeException(nameof(budget));
        if (cancelAfter < 0) throw new ArgumentOutOfRangeException(nameof(cancelAfter));
        using var backend = new NullRhi(readTexture);
        var lighting = environment == null ? null : EnvironmentSample.From(environment);
        if (lighting != null) backend._writer.Write(System.Text.Json.JsonSerializer.Serialize(lighting));
        using var cursor = scene.BeginUpload(backend);
        int ticks = 0;
        int limit = Math.Min(cursor.Total, cancelAfter ?? int.MaxValue);
        while (cursor.Done < limit)
        {
            ticks++;
            int count = Math.Min(budget, limit - cursor.Done);
            for (int i = 0; i < count; i++)
                if (!cursor.Step()) throw new InvalidOperationException("Upload stopped before its advertised end");
        }
        cursor.Dispose();
        if (cursor.Step()) throw new InvalidOperationException("Disposed cursor accepted work");
        if (cursor.Complete && (backend._draws != scene.DrawCount || backend._layers != scene.Batches.Count ||
            backend._vertices != scene.VertexCount || backend._triangles != scene.TriangleCount))
            throw new InvalidDataException("Submitted geometry does not match the scene plan");

        backend._writer.Flush();
        string fingerprint = Convert.ToHexString(backend._hash.GetHashAndReset());
        Vector3 min = backend._min, max = backend._max;
        int meshes = backend._meshes.Count, surfaces = backend._surfaces.Count;
        var playback = frames > 0 && cursor.Complete
            ? InstanceRecorder.Play(scene, frames, fps, advance, camera, aspect) : null;
        backend.Unload();
        return new FrameReport(scene.DrawCount, backend._draws, meshes, surfaces, backend._vertices, backend._triangles,
            backend._layers, cursor.Done, ticks, !cursor.Complete, backend._uploads, backend._bytes,
            backend._missing.ToArray(), backend._draws == 0 ? null : [min.X, min.Y, min.Z, max.X, max.Y, max.Z],
            fingerprint, backend._resident.Count) { Playback = playback, Environment = lighting, VegetationDraws = backend._vegetation };
    }

    void IRenderBackend.Submit(in StaticDraw draw)
    {
        if (draw.Id != _draws++) throw new InvalidDataException("Unexpected draw order");
        if (draw.Layer == RenderLayer.Vegetation) ++_vegetation;
        var mesh = draw.Mesh;
        var surface = draw.Surface;
        _surfaces.Add(surface);
        _vertices += mesh.Vertices.Length;
        _triangles += mesh.Indices.Length / 3;
        _min = Vector3.Min(_min, mesh.Min);
        _max = Vector3.Max(_max, mesh.Max);

        _writer.Write(draw.Id);
        _writer.Write((int)draw.Layer);
        if (!_meshes.TryGetValue(mesh, out int id))
        {
            id = _meshes.Count;
            _meshes.Add(mesh, id);
            _writer.Write(true);
            _writer.Write(mesh.HasSecondaryUv);
            _writer.Write(mesh.Vertices.Length);
            _writer.Write(mesh.Indices.Length);
            _writer.Write(mesh.Colors.Length);
            _hash.AppendData(MemoryMarshal.AsBytes(mesh.Vertices));
            _hash.AppendData(MemoryMarshal.AsBytes(mesh.Indices));
            _hash.AppendData(MemoryMarshal.AsBytes(mesh.Colors));
            if (!mesh.Custom0.IsEmpty)
            {
                _writer.Write("custom0");
                _hash.AppendData(MemoryMarshal.AsBytes(mesh.Custom0));
            }
        }
        else _writer.Write(false);
        _writer.Write(id);
        _writer.Write(surface.Diffuse);
        _writer.Write(surface.Lightmap);
        _writer.Write(surface.Technique);
        _writer.Write(surface.Sky);
        _writer.Write(surface.Brightness);
        _writer.Write(surface.Tint.X);
        _writer.Write(surface.Tint.Y);
        _writer.Write(surface.Tint.Z);
        _writer.Write(surface.Flow.HasValue);
        if (surface.Flow is { } flow) { _writer.Write(flow.X); _writer.Write(flow.Y); }
        if (surface.UvAnimation is { } track)
        {
            // A frozen mesh can still change appearance. Probe canonical UVs independently of host time.
            _writer.Write("UV0");
            _writer.Write(track.Duration);
            for (int i = 0; i < 8; i++)
            {
                var key = track.Sample(i * (double)track.Duration / 8);
                _writer.Write(key.ScaleX);
                _writer.Write(key.ScaleY);
                _writer.Write(key.OffsetX);
                _writer.Write(key.OffsetY);
            }
        }
        if (surface.Blend is { } layers)
        {
            _writer.Write("RGBA");
            foreach (string path in new[] { layers.Mask, layers.Red, layers.Green, layers.Blue, layers.Alpha })
            {
                _writer.Write(path);
                Bind(path);
            }
        }
        Bind(surface.Diffuse);
        if (!surface.Sky) Bind(surface.Lightmap);
    }

    private void Bind(string path)
    {
        if (_read == null || path.Length == 0) return;
        var key = new TextureKey(path);
        if (_textures.TryGet(key, out _)) return;
        var request = _textures.Begin(key);
        var image = _read(path);
        _writer.Write(image != null);
        if (image == null) _missing.Add(path);
        request.Publish(image == null ? 0 : Upload(image));
    }

    public int Upload(RgbaTexture image)
    {
        _writer.Write(image.Width);
        _writer.Write(image.Height);
        _writer.Write(image.Mipmaps);
        _writer.Write(image.Linear);
        var rows = image.RowsFor(TextureOrigin.TopLeft);
        _bytes += rows.Count;
        _hash.AppendData(rows.AsSpan());
        _resident.Add(++_uploads);
        return _uploads;
    }

    void IRenderBackend.EndLayer()
    {
        _layers++;
        _writer.Write(-1);
    }

    private void Unload()
    {
        _surfaces.Clear();
        _meshes.Clear();
        _textures.Clear();
        if (_resident.Count != 0) throw new InvalidOperationException("Texture handles remain after unload");
    }

    public void Dispose()
    {
        _textures.Dispose();
        _writer.Dispose();
        _hash.Dispose();
    }
}
