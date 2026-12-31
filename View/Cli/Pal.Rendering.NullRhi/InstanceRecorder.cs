using System.Numerics;
using System.Text.Json.Serialization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Pal.Rendering;

namespace Pal.Rendering.NullRhi;

public readonly record struct CameraPoint(float X, float Y, float Z)
{
    internal CameraPoint(Vector3 v) : this(v.X, v.Y, v.Z) { }
}

public sealed record CameraSample(CameraPoint Eye, CameraPoint Target, CameraPoint Forward, CameraPoint Up,
    float Roll, float VerticalFov, float HorizontalFov, float Aspect);

public sealed record FrameDelta(int Frame, int Created, int Transforms, int Visibility, int Destroyed,
    int Live, int Visible, string Fingerprint)
{
    public int Positions { get; init; }
    public int Normals { get; init; }
    public int Uvs { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public CameraSample? Camera { get; init; }
}

public sealed record PlaybackReport(int Fps, int IdleFrames, int Unloaded, int LiveAfterUnload, FrameDelta[] Frames)
{
    public bool Matches(PlaybackReport other) => Fps == other.Fps && IdleFrames == other.IdleFrames &&
        Unloaded == other.Unloaded && LiveAfterUnload == other.LiveAfterUnload && Frames.SequenceEqual(other.Frames);
}

/// <summary>Replay instance changes and optional camera poses after resource submission. The first
/// frame samples time zero. Driver-owned names and the scene token are not hashed.</summary>
internal sealed class InstanceRecorder(int[] vertexCounts) : IInstanceBackend, IDisposable
{
    private readonly Dictionary<InstanceHandle, (int Binding, bool Visible)> _live = new();
    private readonly IncrementalHash _hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    private int _created, _transforms, _visibility, _destroyed, _visible;

    private int _positions, _normals, _uvs;

    public static PlaybackReport Play(RenderScene scene, int frames, int fps,
        Action<RenderInstances, int, float>? advance, Func<int, float, CameraFrame>? camera, float aspect)
    {
        var vertexCounts = new int[scene.DrawCount];
        foreach (var batch in scene.Batches)
        foreach (var draw in batch.Draws)
            vertexCounts[draw.Id] = draw.Mesh.Vertices.Length;
        using var recorder = new InstanceRecorder(vertexCounts);
        using var table = new RenderInstances(recorder);
        var results = new FrameDelta[frames];
        int idle = 0;
        for (int i = 0; i < frames; ++i)
        {
            float dt = i == 0 ? 0 : 1f / fps;
            if (advance != null) advance(table, i, dt);
            else if (i == 0)
                for (int draw = 0; draw < scene.DrawCount; draw++) table.Create(draw, Matrix4x4.Identity);
            table.Flush();
            if (recorder._live.Count != table.Count) throw new InvalidDataException("Instance count mismatch");
            if (recorder._created + recorder._transforms + recorder._visibility + recorder._destroyed +
                recorder._positions + recorder._normals + recorder._uvs == 0) idle++;
            results[i] = recorder.EndFrame(i, camera?.Invoke(i, dt), aspect);
        }
        int before = table.Count;
        table.Clear();
        if (recorder._destroyed != before || recorder._live.Count != 0 || recorder._visible != 0)
            throw new InvalidDataException("Instance handles remain after unload");
        return new PlaybackReport(fps, idle, before, recorder._live.Count, results);
    }

    private FrameDelta EndFrame(int frame, CameraFrame? camera, float aspect)
    {
        CameraSample? sample = null;
        if (camera is { } c)
        {
            sample = new(new(c.Eye), new(c.Target), new(c.Forward), new(c.Up),
                c.Roll, c.VerticalFov, c.HorizontalFov(aspect), aspect);
            ReadOnlySpan<float> pose = stackalloc float[] {
                c.Eye.X, c.Eye.Y, c.Eye.Z, c.Target.X, c.Target.Y, c.Target.Z,
                c.Forward.X, c.Forward.Y, c.Forward.Z, c.Up.X, c.Up.Y, c.Up.Z,
                c.Roll, c.VerticalFov, sample.HorizontalFov, aspect };
            _hash.AppendData(MemoryMarshal.AsBytes(pose));
        }
        var result = new FrameDelta(frame, _created, _transforms, _visibility, _destroyed, _live.Count,
            _visible, Convert.ToHexString(_hash.GetHashAndReset()))
        {
            Positions = _positions, Normals = _normals, Uvs = _uvs, Camera = sample
        };
        _positions = _normals = _uvs = 0;
        _created = _transforms = _visibility = _destroyed = 0;
        return result;
    }

    public void Apply(ReadOnlySpan<InstanceChange> changes)
    {
        Span<int> header = stackalloc int[4];
        foreach (ref readonly var change in changes)
        {
            if ((uint)change.Binding >= (uint)vertexCounts.Length) throw new InvalidDataException("Missing draw binding");
            if (change.Kind == InstanceChangeKind.Create)
            {
                _live.Add(change.Handle, (change.Binding, change.Visible));
                if (change.Visible) _visible++;
                _created++;
            }
            else
            {
                if (!_live.TryGetValue(change.Handle, out var old) || old.Binding != change.Binding)
                    throw new InvalidDataException("Invalid instance handle or changed binding");
                if (change.Kind == InstanceChangeKind.Destroy)
                {
                    _live.Remove(change.Handle);
                    if (old.Visible) _visible--;
                    _destroyed++;
                }
                else
                {
                    if (change.WritesTransform) _transforms++;
                    if (change.WritesVisibility)
                    {
                        if (old.Visible == change.Visible) throw new InvalidDataException("Redundant visibility update");
                        _live[change.Handle] = (change.Binding, change.Visible);
                        _visible += change.Visible ? 1 : -1;
                        _visibility++;
                    }
                }
            }

            header[0] = change.Handle.Id;
            header[1] = change.Binding;
            header[2] = (int)change.Kind | ((int)change.Channels << 8);
            header[3] = change.WritesVisibility && change.Visible ? 1 : 0;
            _hash.AppendData(MemoryMarshal.AsBytes(header));
            if (change.Geometry is { } mesh)
            {
                if (mesh.Positions.Length != vertexCounts[change.Binding])
                    throw new InvalidDataException("Dynamic mesh vertex count changed");
                if ((change.Channels & MeshChannels.Position) != 0)
                {
                    _positions++;
                    _hash.AppendData(MemoryMarshal.AsBytes(mesh.Positions.AsSpan()));
                }
                if ((change.Channels & MeshChannels.Normal) != 0)
                {
                    _normals++;
                    _hash.AppendData(MemoryMarshal.AsBytes(mesh.Normals.AsSpan()));
                }
                if ((change.Channels & MeshChannels.Uv) != 0)
                {
                    _uvs++;
                    _hash.AppendData(MemoryMarshal.AsBytes(mesh.Uv.AsSpan()));
                }
            }
            if (change.WritesTransform)
            {
                var transform = change.Transform;
                _hash.AppendData(MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref transform, 1)));
            }
        }
    }

    public void Dispose() => _hash.Dispose();
}
