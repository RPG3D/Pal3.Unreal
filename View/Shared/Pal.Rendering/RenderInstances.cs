using System.Numerics;

namespace Pal.Rendering;

[Flags]
public enum InstanceChangeKind { None = 0, Create = 1, Transform = 2, Visibility = 4, Destroy = 8, Geometry = 16 }

/// <summary>A handle is valid only for the scene that issued it. A new scene
/// can reuse the same local number without accepting the old handle.</summary>
public readonly record struct InstanceHandle
{
    internal object Scene { get; }
    public int Id { get; }
    internal InstanceHandle(object scene, int id) => (Scene, Id) = (scene, id);
}

/// <summary>Binding is an index into the host's prepared resources. Create
/// carries all initial values. A transform uses System.Numerics row vectors.</summary>
public readonly record struct InstanceChange(InstanceHandle Handle, int Binding, InstanceChangeKind Kind,
    Matrix4x4 Transform, bool Visible)
{
    public DynamicMesh? Geometry { get; init; }
    public MeshChannels Channels { get; init; }
    public bool WritesTransform => (Kind & (InstanceChangeKind.Create | InstanceChangeKind.Transform)) != 0;
    public bool WritesVisibility => (Kind & (InstanceChangeKind.Create | InstanceChangeKind.Visibility)) != 0;
}

public interface IInstanceBackend
{
    // Consume synchronously on the owner thread. The span is reused after return.
    void Apply(ReadOnlySpan<InstanceChange> changes);
}

/// <summary>One instance table per scene. Writes coalesce in first-touch order.
/// Static frames never scan the table or enter the backend.</summary>
public sealed class RenderInstances(IInstanceBackend backend) : IDisposable
{
    private sealed class Entry(InstanceHandle handle, int binding, Matrix4x4 transform, bool visible)
    {
        public readonly InstanceHandle Handle = handle;
        public readonly int Binding = binding;
        public Matrix4x4 Transform = transform;
        public Matrix4x4 SentTransform;
        public DynamicMesh? Geometry;
        public MeshChannels Channels;
        public bool Visible = visible, SentVisible, Published, Removed, Queued;
    }

    private readonly IInstanceBackend _backend = backend ?? throw new ArgumentNullException(nameof(backend));
    private readonly Dictionary<int, Entry> _live = new();
    private readonly List<Entry> _pending = new();
    private InstanceChange[] _buffer = [];
    private object _scene = new();
    private int _next;
    private bool _applying, _disposed;

    public int Count => _live.Count;

    public InstanceHandle Create(int binding, Matrix4x4 transform, bool visible = true)
    {
        CheckWritable();
        if (binding < 0) throw new ArgumentOutOfRangeException(nameof(binding));
        Validate(transform);
        var handle = new InstanceHandle(_scene, checked(++_next));
        var entry = new Entry(handle, binding, transform, visible);
        _live.Add(handle.Id, entry);
        Enqueue(entry);
        return handle;
    }

    public bool SetTransform(InstanceHandle handle, Matrix4x4 transform)
    {
        CheckWritable();
        if (handle.Scene != _scene || !_live.TryGetValue(handle.Id, out var entry)) return false;
        if (entry.Transform == transform) return true;
        Validate(transform);
        entry.Transform = transform;
        Enqueue(entry);
        return true;
    }

    public bool SetVisible(InstanceHandle handle, bool visible)
    {
        CheckWritable();
        if (handle.Scene != _scene || !_live.TryGetValue(handle.Id, out var entry)) return false;
        if (entry.Visible == visible) return true;
        entry.Visible = visible;
        Enqueue(entry);
        return true;
    }

    /// <summary>Stage the final contents of changed vertex streams for this tick.
    /// All writes for one instance in a batch must use the same source.</summary>
    public bool SetGeometry(InstanceHandle handle, DynamicMesh mesh, MeshChannels channels)
    {
        CheckWritable();
        if (handle.Scene != _scene || !_live.TryGetValue(handle.Id, out var entry)) return false;
        if (channels == MeshChannels.None) return true;
        if (mesh == null) throw new ArgumentNullException(nameof(mesh));
        if ((channels & ~MeshChannels.All) != 0) throw new ArgumentOutOfRangeException(nameof(channels));
        if (entry.Geometry != null && entry.Geometry != mesh)
            throw new InvalidOperationException("A pending mesh update cannot change its source");
        entry.Geometry = mesh;
        entry.Channels |= channels;
        Enqueue(entry);
        return true;
    }

    public bool Destroy(InstanceHandle handle)
    {
        CheckWritable();
        if (handle.Scene != _scene || !_live.Remove(handle.Id, out var entry)) return false;
        entry.Removed = true;
        Enqueue(entry);
        return true;
    }

    public int Flush()
    {
        CheckWritable();
        if (_pending.Count == 0) return 0;
        if (_buffer.Length < _pending.Count)
            _buffer = new InstanceChange[Math.Max(_pending.Count, Math.Max(8, _buffer.Length * 2))];
        int count = 0;
        foreach (var entry in _pending)
        {
            var kind = InstanceChangeKind.None;
            if (entry.Removed)
            {
                if (entry.Published) kind = InstanceChangeKind.Destroy;
            }
            else if (!entry.Published) kind = InstanceChangeKind.Create;
            else
            {
                if (entry.Transform != entry.SentTransform) kind |= InstanceChangeKind.Transform;
                if (entry.Visible != entry.SentVisible) kind |= InstanceChangeKind.Visibility;
            }
            if (!entry.Removed && entry.Channels != MeshChannels.None)
            {
                if (kind != InstanceChangeKind.Create) kind |= InstanceChangeKind.Geometry;
                _buffer[count++] = new InstanceChange(entry.Handle, entry.Binding, kind, entry.Transform, entry.Visible)
                    { Geometry = entry.Geometry, Channels = entry.Channels };
            }
            else if (kind != InstanceChangeKind.None)
                _buffer[count++] = new InstanceChange(entry.Handle, entry.Binding, kind, entry.Transform, entry.Visible);
        }
        // A failed batch stays pending. A backend must either reject it before
        // mutation or tolerate a retry of the same final state.
        if (count > 0)
        {
            _applying = true;
            try { _backend.Apply(_buffer.AsSpan(0, count)); }
            finally
            {
                Array.Clear(_buffer, 0, count);
                _applying = false;
            }
        }
        foreach (var entry in _pending)
        {
            entry.Published = true;
            entry.Geometry = null;
            entry.Channels = MeshChannels.None;
            entry.SentTransform = entry.Transform;
            entry.SentVisible = entry.Visible;
            entry.Queued = false;
        }
        _pending.Clear();
        return count;
    }

    public void Clear()
    {
        CheckWritable();
        foreach (var entry in _live.Values)
        {
            entry.Removed = true;
            Enqueue(entry);
        }
        _live.Clear();
        Flush();
        _scene = new();
        _next = 0;
    }

    public void Dispose()
    {
        if (_disposed) return;
        Clear();
        _disposed = true;
        _buffer = [];
    }

    private void Enqueue(Entry entry)
    {
        if (entry.Queued) return;
        entry.Queued = true;
        _pending.Add(entry);
    }

    private void CheckWritable()
    {
        if (_disposed) throw new ObjectDisposedException(nameof(RenderInstances));
        if (_applying) throw new InvalidOperationException("Cannot mutate instances from Apply");
    }

    private static void Validate(in Matrix4x4 m)
    {
        if (!float.IsFinite(m.M11) || !float.IsFinite(m.M12) || !float.IsFinite(m.M13) ||
            !float.IsFinite(m.M21) || !float.IsFinite(m.M22) || !float.IsFinite(m.M23) ||
            !float.IsFinite(m.M31) || !float.IsFinite(m.M32) || !float.IsFinite(m.M33) ||
            !float.IsFinite(m.M41) || !float.IsFinite(m.M42) || !float.IsFinite(m.M43) ||
            m.M14 != 0 || m.M24 != 0 || m.M34 != 0 || m.M44 != 1)
            throw new ArgumentException("Expected a finite affine transform", nameof(m));
    }
}

/// <summary>Bind a table to already prepared native objects. The host creates
/// and owns those objects, including cleanup after partial loading.</summary>
public sealed class InstanceBindings<T> : IInstanceBackend, IDisposable
{
    private readonly List<T> _targets = new();
    private readonly Action<T, InstanceChange> _apply;
    public RenderInstances Instances { get; }
    public int Count => _targets.Count;

    public InstanceBindings(Action<T, InstanceChange> apply)
    {
        _apply = apply ?? throw new ArgumentNullException(nameof(apply));
        Instances = new RenderInstances(this);
    }

    public int Bind(T target)
    {
        int index = _targets.Count;
        _targets.Add(target);
        return index;
    }

    public void Clear()
    {
        Instances.Clear();
        _targets.Clear();
    }

    public void Dispose()
    {
        Instances.Dispose();
        _targets.Clear();
    }

    void IInstanceBackend.Apply(ReadOnlySpan<InstanceChange> changes)
    {
        foreach (ref readonly var change in changes)
            if (change.Kind != InstanceChangeKind.Destroy) _apply(_targets[change.Binding], change);
    }
}
