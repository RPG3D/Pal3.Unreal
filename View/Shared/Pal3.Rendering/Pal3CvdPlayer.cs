using System.Numerics;
using Pal.Rendering;
using Pal3.Core.DataReader.Cvd;
using Pal3.Core.Primitives;
using Pal3.Runtime.Navigation;

namespace Pal3.Rendering;

/// <summary>One CVD atomic. The topology and material stay fixed while a clip
/// can animate its UVs, vertex positions and local transform independently.</summary>
public sealed class Pal3CvdSection
{
    private readonly CvdVertex[][] _frames;
    private readonly MeshChannels _moving;
    private InstanceHandle _handle;
    public string Name { get; }
    public string Texture { get; }
    public GameBoxMaterial Material { get; }
    public GameBoxBlendFlag Blend { get; }
    public DynamicMesh Mesh { get; }

    internal Pal3CvdSection(CvdMeshSection source, string name)
    {
        Name = name;
        Material = source.Material;
        Texture = Material.TextureFileNames[0];
        Blend = source.BlendFlag;
        _frames = source.FrameVertices;
        var indices = (int[])source.GameBoxTriangles.Clone();
        RenderMesh.ReverseWinding(indices);
        var first = _frames[0];
        Mesh = new DynamicMesh(first.Length, indices);
        // Many scene effects have dozens of identical position frames and only scroll UVs.
        for (int f = 1; f < _frames.Length; f++)
        {
            var other = _frames[f];
            if (other.Length != first.Length) throw new InvalidDataException("CVD vertex count changed");
            for (int i = 0; i < first.Length && _moving != MeshChannels.All; i++)
            {
                if (!Equal(first[i].GameBoxPosition, other[i].GameBoxPosition)) _moving |= MeshChannels.Position;
                if (!Equal(first[i].GameBoxNormal, other[i].GameBoxNormal)) _moving |= MeshChannels.Normal;
                if (first[i].Uv.X != other[i].Uv.X || first[i].Uv.Y != other[i].Uv.Y) _moving |= MeshChannels.Uv;
            }
        }
    }

    // GameBoxVector3 equality uses a tolerance, which can hide small key deltas.
    private static bool Equal(GameBoxVector3 a, GameBoxVector3 b) => a.X == b.X && a.Y == b.Y && a.Z == b.Z;

    internal void Bind(RenderInstances table, int binding) => _handle = table.Create(binding, Matrix4x4.Identity);

    private static Vector3 Position(GameBoxVector3 raw, float unit = SceneUnits.UnitsPerMetre)
    {
        var p = SceneUnits.FromCvd(raw, unit);
        return new Vector3(-p.X, p.Y, p.Z);
    }

    internal void Sample(RenderInstances? table, Matrix4x4 world, bool moved, int from, int to, float weight)
    {
        var channels = table == null ? MeshChannels.All : _moving;
        if (moved) channels |= MeshChannels.Position | MeshChannels.Normal;
        if (channels == MeshChannels.None) return;
        var a = _frames[from];
        var b = _frames[to];
        var changed = MeshChannels.None;
        for (int i = 0; i < a.Length; i++)
        {
            if ((channels & MeshChannels.Position) != 0)
            {
                var p = Position(a[i].GameBoxPosition);
                if (from != to && (_moving & MeshChannels.Position) != 0 &&
                    !Equal(a[i].GameBoxPosition, b[i].GameBoxPosition))
                    p = Vector3.Lerp(p, Position(b[i].GameBoxPosition), weight);
                p = Vector3.Transform(p, world);
                if (Mesh.Positions[i] != p) changed |= MeshChannels.Position;
                Mesh.Positions[i] = p;
            }
            if ((channels & MeshChannels.Normal) != 0)
            {
                // The original playback selects the normal at the lower key.
                var n = Vector3.TransformNormal(Position(a[i].GameBoxNormal, 1f), world);
                n = n.LengthSquared() > 1e-12f ? Vector3.Normalize(n) : Vector3.UnitY;
                if (Mesh.Normals[i] != n) changed |= MeshChannels.Normal;
                Mesh.Normals[i] = n;
            }
            if ((channels & MeshChannels.Uv) != 0)
            {
                var uv = new Vector2(a[i].Uv.X, a[i].Uv.Y);
                if (from != to && (uv.X != b[i].Uv.X || uv.Y != b[i].Uv.Y))
                    uv = Vector2.Lerp(uv, new Vector2(b[i].Uv.X, b[i].Uv.Y), weight);
                // Some props contain NaN UVs. Keep the healthy component intact.
                if (!float.IsFinite(uv.X)) uv.X = 0;
                if (!float.IsFinite(uv.Y)) uv.Y = 0;
                if (Mesh.Uv[i] != uv) changed |= MeshChannels.Uv;
                Mesh.Uv[i] = uv;
            }
        }
        if (changed != MeshChannels.None) table?.SetGeometry(_handle, Mesh, changed);
    }
}

/// <summary>Shared sampling for both PAL3 editions. Each player has its own
/// mutable output streams. Original files and decoded keyframes remain read-only.</summary>
public sealed class Pal3CvdPlayer
{
    public const float SceneSpeed = .2f;
    private sealed class Node(CvdGeometryNode source, Node? parent)
    {
        public readonly CvdGeometryNode Source = source;
        public readonly Node? Parent = parent;
        public readonly List<Pal3CvdSection> Parts = new();
        public Matrix4x4 World;
    }

    private readonly List<Node> _nodes = new();
    private readonly List<Pal3CvdSection> _sections = new();
    public IReadOnlyList<Pal3CvdSection> Sections => _sections;
    public float Duration { get; }
    public float Time { get; private set; }
    public bool Playing => _rate != 0;
    private float _rate;
    private bool _loop;

    public Pal3CvdPlayer(CvdFile file, float initialTime = 0)
    {
        Duration = file.AnimationDuration;
        if (!float.IsFinite(initialTime)) throw new ArgumentOutOfRangeException(nameof(initialTime));
        if (!float.IsFinite(Duration) || Duration < 0) throw new InvalidDataException("Invalid CVD duration");
        for (int i = 0; i < file.RootNodes.Length; ++i)
            Add(file.RootNodes[i], null, i.ToString());
        Sample(null, Math.Clamp(initialTime, 0, Duration));
    }

    private void Add(CvdGeometryNode source, Node? parent, string path)
    {
        if (source.IsGeometryNode)
        {
            var node = new Node(source, parent);
            _nodes.Add(node);
            parent = node;
            for (int i = 0; i < source.Mesh.MeshSections.Length; i++)
            {
                var part = source.Mesh.MeshSections[i];
                if (part.FrameVertices.Length == 0 || part.FrameVertices[0].Length == 0 ||
                    part.GameBoxTriangles.Length == 0 || part.Material.TextureFileNames.Length == 0 ||
                    string.IsNullOrEmpty(part.Material.TextureFileNames[0])) continue;
                if (part.FrameVertices.Length != source.Mesh.AnimationTimeKeys.Length)
                    throw new InvalidDataException($"CVD frame count mismatch at {path}/{i}");
                var section = new Pal3CvdSection(part, $"{path}_{i}");
                node.Parts.Add(section);
                _sections.Add(section);
            }
        }
        for (int i = 0; i < source.Children.Length; i++)
            Add(source.Children[i], parent, $"{path}-{i}");
    }

    public void Bind(RenderInstances instances, int firstBinding = 0)
    {
        for (int i = 0; i < _sections.Count; i++) _sections[i].Bind(instances, firstBinding + i);
    }

    public void Play(RenderInstances instances, bool reverse = false, bool loop = false, float speed = 1)
    {
        if (!float.IsFinite(speed) || speed <= 0) throw new ArgumentOutOfRangeException(nameof(speed));
        _loop = loop;
        _rate = Duration == 0 ? 0 : reverse ? -speed : speed;
        Seek(instances, reverse ? Duration : 0);
    }

    public void Tick(RenderInstances instances, float deltaSeconds)
    {
        if (!float.IsFinite(deltaSeconds) || deltaSeconds < 0) throw new ArgumentOutOfRangeException(nameof(deltaSeconds));
        if (_rate == 0 || deltaSeconds == 0) return;
        float next = Time + _rate * deltaSeconds;
        if (_loop)
        {
            next %= Duration;
            if (next < 0) next += Duration;
        }
        else if (next >= Duration || next <= 0) _rate = 0;
        Seek(instances, next);
    }

    public void Seek(RenderInstances instances, float time)
    {
        if (!float.IsFinite(time)) throw new ArgumentOutOfRangeException(nameof(time));
        time = Math.Clamp(time, 0, Duration);
        if (time != Time) Sample(instances, time);
    }

    private void Sample(RenderInstances? instances, float time)
    {
        Time = time;
        foreach (var node in _nodes)
        {
            var source = node.Source;
            var world = Local(source, time);
            if (node.Parent != null) world *= node.Parent.World;
            bool moved = node.World != world;
            node.World = world;
            if (node.Parts.Count == 0) continue;
            var (a, b, weight) = Interval(source.Mesh.AnimationTimeKeys, time, static v => v);
            foreach (var section in node.Parts) section.Sample(instances, world, moved, a, b, weight);
        }
    }

    // Key times can coincide. At a repeated time use the last key at or before t.
    private static (int From, int To, float Weight) Interval<T>(T[] keys, float time, Func<T, float> at)
    {
        int last = keys.Length - 1;
        if (time < at(keys[0])) return (0, 0, 0);
        if (time >= at(keys[last])) return (last, last, 0);
        int a = 0, b = last;
        while (b - a > 1)
        {
            int mid = a + (b - a) / 2;
            if (at(keys[mid]) > time) b = mid; else a = mid;
        }
        return (a, b, (time - at(keys[a])) / (at(keys[b]) - at(keys[a])));
    }

    private static Quaternion Rotation(GameBoxQuaternion raw)
    {
        var q = SceneUnits.FromCvdQuaternion(raw);
        q = new Quaternion(q.X, -q.Y, -q.Z, q.W);
        return q.LengthSquared() > 1e-12f ? Quaternion.Normalize(q) : Quaternion.Identity;
    }

    // Repeated keys must compare bit-for-bit equal across samples, or static
    // channels get uploaded due to interpolation roundoff alone.
    private static Vector3 Lerp(Vector3 a, Vector3 b, float w) => a == b ? a : Vector3.Lerp(a, b, w);
    private static Quaternion Slerp(Quaternion a, Quaternion b, float w) => a == b ? a : Quaternion.Slerp(a, b, w);

    private static Matrix4x4 Local(CvdGeometryNode node, float time)
    {
        var position = Vector3.Zero;
        var rotation = Quaternion.Identity;
        var scale = Vector3.One;
        var axis = Quaternion.Identity;
        if (node.PositionKeyInfos is { Length: > 0 } p)
        {
            var (a, b, w) = Interval(p, time, static k => k.Time);
            position = Lerp(SceneUnits.FromCvd(p[a].GameBoxPosition), SceneUnits.FromCvd(p[b].GameBoxPosition), w);
            position.X = -position.X;
        }
        if (node.RotationKeyInfos is { Length: > 0 } r)
        {
            var (a, b, w) = Interval(r, time, static k => k.Time);
            rotation = Slerp(Rotation(r[a].GameBoxRotation), Rotation(r[b].GameBoxRotation), w);
        }
        if (node.ScaleKeyInfos is { Length: > 0 } s)
        {
            var (a, b, w) = Interval(s, time, static k => k.Time);
            scale = Lerp(SceneUnits.FromCvdScale(s[a].GameBoxScale), SceneUnits.FromCvdScale(s[b].GameBoxScale), w);
            axis = Slerp(Rotation(s[a].GameBoxRotation), Rotation(s[b].GameBoxRotation), w);
        }
        // Row-vector convention. Preserve rotated nonuniform scale (including shear).
        return Matrix4x4.CreateFromQuaternion(Quaternion.Conjugate(axis)) * Matrix4x4.CreateScale(scale) *
            Matrix4x4.CreateFromQuaternion(axis) * Matrix4x4.CreateFromQuaternion(rotation) *
            Matrix4x4.CreateScale(node.Scale) * Matrix4x4.CreateTranslation(position);
    }
}

/// <summary>Pair a player with host-owned meshes, preserving the same
/// binding order for direct sampling, scripted doors and looping scenery.</summary>
public sealed class Pal3CvdBindings<T> : IDisposable
{
    private readonly Pal3CvdPlayer _player;
    private readonly InstanceBindings<T> _targets;
    public float Duration => _player.Duration;
    public float Time => _player.Time;

    public Pal3CvdBindings(CvdFile file, Func<Pal3CvdSection, T> upload,
        Action<T, InstanceChange> apply, float initialTime = 0)
    {
        _player = new Pal3CvdPlayer(file, initialTime);
        _targets = new InstanceBindings<T>(apply);
        foreach (var section in _player.Sections) _targets.Bind(upload(section));
        _player.Bind(_targets.Instances);
        _targets.Instances.Flush();
    }

    public void Play(bool reverse = false, bool scenery = false)
    {
        _player.Play(_targets.Instances, reverse, scenery, scenery ? Pal3CvdPlayer.SceneSpeed : 1f);
        _targets.Instances.Flush();
    }

    public void Tick(float deltaSeconds)
    {
        if (!_player.Playing || deltaSeconds == 0) return;
        _player.Tick(_targets.Instances, deltaSeconds);
        _targets.Instances.Flush();
    }

    public void Seek(float seconds)
    {
        _player.Seek(_targets.Instances, seconds);
        _targets.Instances.Flush();
    }

    public void Dispose() => _targets.Dispose();
}
