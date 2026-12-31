using System.Numerics;
using Pal.Rendering;
using Pal5.Core.Formats;
using Pal5.Core.Game;

namespace Pal5.Rendering;

/// <summary>Rigid, single-bone X-axis rotation detected by Pal5ActorModel.
/// Preserve the original static placement when the node is tilted or scaled off-axis.</summary>
public readonly struct Pal5RotorPlacement
{
    private readonly Matrix4x4 _local;
    private readonly float _yaw, _speed, _playback;
    private readonly (float Time, float Radians)[] _keys;
    public Vector3 Pivot { get; }
    public bool Spins { get; }

    public Pal5RotorPlacement(Pal5Node node, RotorModel rotor, Matrix4x4 nodeMatrix)
    {
        Pivot = Vector3.Transform(rotor.Pivot, nodeMatrix);
        Spins = node.RotationDegrees.X == 0 && node.RotationDegrees.Z == 0 &&
            MathF.Abs(node.Scale.Y - node.Scale.Z) < .0001f;
        _yaw = node.RotationDegrees.Y * (MathF.PI / 180f);
        _speed = rotor.DegreesPerSecond;
        _keys = rotor.Keys;
        _playback = rotor.PlaybackSpeed;
        nodeMatrix.Translation = Vector3.Zero;
        _local = Matrix4x4.CreateTranslation(-rotor.Pivot) *
            (Spins ? Matrix4x4.CreateScale(node.Scale) : nodeMatrix);
    }

    public Matrix4x4 Sample(double seconds)
    {
        if (!Spins) return Matrix4x4.CreateTranslation(Pivot);
        float turn = Angle(seconds);
        return Matrix4x4.CreateRotationX(turn) * Matrix4x4.CreateRotationY(_yaw) *
            Matrix4x4.CreateTranslation(Pivot);
    }

    private float Angle(double seconds)
    {
        if (_keys.Length < 2) return (float)(-seconds * _speed % 360d) * (MathF.PI / 180f);
        // The ANM encodes one half-turn. Accumulate that angle for the second
        // half of each revolution instead of snapping to the starting pose.
        var end = _keys[^1];
        double phase = seconds * _playback % (2d * end.Time);
        if (phase < 0) phase += 2d * end.Time;
        bool second = phase >= end.Time;
        float time = (float)(second ? phase - end.Time : phase);
        int lo = 0, hi = _keys.Length - 1;
        while (hi - lo > 1)
        {
            int mid = (lo + hi) / 2;
            if (_keys[mid].Time <= time) lo = mid; else hi = mid;
        }
        var a = _keys[lo];
        var b = _keys[hi];
        float t = (time - a.Time) / (b.Time - a.Time);
        return (second ? end.Radians : 0) + a.Radians + (b.Radians - a.Radians) * t;
    }

    public Pal5MeshView Geometry(Pal5ActorSection part) => new(new Pal5StaticSection
    {
        Positions = part.Positions,
        Normals = part.Normals,
        Uv = part.Uv,
        Triangles = part.Triangles,
        Material = part.Material
    }, _local, false);
}

/// <summary>Keep binding ownership in the host and the motion policy here.</summary>
public sealed class Pal5Rotors<T>(Action<T, InstanceChange> apply)
{
    private readonly InstanceBindings<T> _bindings = new(apply);
    private readonly List<(Pal5RotorPlacement Motion, InstanceHandle Handle)> _moving = new();
    public int Count => _moving.Count;

    public void Attach(T target, Pal5RotorPlacement motion)
    {
        var handle = _bindings.Instances.Create(_bindings.Bind(target), motion.Sample(0));
        if (motion.Spins) _moving.Add((motion, handle));
        _bindings.Instances.Flush();
    }

    public void Update(double seconds)
    {
        foreach (var (motion, handle) in _moving)
            _bindings.Instances.SetTransform(handle, motion.Sample(seconds));
        _bindings.Instances.Flush();
    }

    public void Clear()
    {
        _moving.Clear();
        _bindings.Clear();
    }
}
