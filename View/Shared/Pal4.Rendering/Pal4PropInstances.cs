using System.Numerics;
using Pal.Rendering;
using Pal4.Core.Formats;
using Pal4.Core.Game;

namespace Pal4.Rendering;

/// <summary>GOB placement and playback policy shared by the live clients and
/// offline replay. A static binding already has the authored rotation and scale
/// baked into its mesh. Animated sections retain their original local vertices.</summary>
public sealed class Pal4PropInstances
{
    private sealed class Prop(GobPlacement placement, Pal4AnimatedProp? animation, int first, int count)
    {
        public readonly GobPlacement Placement = placement;
        public readonly Pal4AnimatedProp? Animation = animation;
        public readonly Matrix4x4 Local = animation == null ? Matrix4x4.Identity : LocalMatrix(placement);
        public readonly InstanceHandle[] Handles = new InstanceHandle[count];
        public readonly int First = first;
        public bool Visible = placement.InitiallyVisible;
        public float Time;
        public Pal4FloatingPlatformPose? LastPose;
    }

    private readonly List<Prop> _all = new();
    private readonly List<Prop> _moving = new();
    private int? _revision;
    private bool _initialized;

    public static Matrix4x4 LocalMatrix(GobPlacement placement)
    {
        var rotation = placement.Rotation * (MathF.PI / 180f);
        return Matrix4x4.CreateScale(placement.Scale) *
            Matrix4x4.CreateRotationX(rotation.X) * Matrix4x4.CreateRotationY(rotation.Y) *
            Matrix4x4.CreateRotationZ(rotation.Z);
    }

    /// <summary>Bindings for one object are consecutive. An animated object
    /// supplies one binding per atomic, in the DFF's section order.</summary>
    public void Add(GobPlacement placement, int firstBinding, Pal4AnimatedProp? animation = null, int staticBindings = 1)
    {
        if (_initialized) throw new InvalidOperationException("Finish staging props before the first tick");
        int count = animation?.Sections.Count ?? staticBindings;
        if (firstBinding < 0 || count < 1 || firstBinding > int.MaxValue - (count - 1))
            throw new ArgumentOutOfRangeException(nameof(firstBinding));
        var prop = new Prop(placement, animation, firstBinding, count);
        _all.Add(prop);
        if (animation != null || placement.Kind == GobKind.Floating) _moving.Add(prop);
    }

    public void Tick(RenderInstances instances, Pal4GameSession? game, float deltaSeconds)
    {
        if (!float.IsFinite(deltaSeconds) || deltaSeconds < 0) throw new ArgumentOutOfRangeException(nameof(deltaSeconds));
        if (!_initialized || _revision != game?.VisibilityRevision)
        {
            _revision = game?.VisibilityRevision;
            foreach (var prop in _all)
            {
                var p = prop.Placement;
                bool visible = game != null && game.TryGetObjectVisible(p.Name, out bool value)
                    ? value : p.InitiallyVisible;
                if (!_initialized)
                {
                    for (int i = 0; i < prop.Handles.Length; i++)
                        prop.Handles[i] = instances.Create(prop.First + i, Transform(prop, i), visible);
                }
                else if (visible != prop.Visible)
                {
                    foreach (var handle in prop.Handles) instances.SetVisible(handle, visible);
                }
                prop.Visible = visible;
            }
            _initialized = true;
        }

        foreach (var prop in _moving)
        {
            if (!prop.Visible) continue;
            if (prop.Animation is { } animated)
            {
                if (deltaSeconds == 0) continue;
                prop.Time = (prop.Time + deltaSeconds) % animated.Duration;
                animated.Sample(prop.Time);
                for (int i = 0; i < prop.Handles.Length; i++)
                    instances.SetTransform(prop.Handles[i], Transform(prop, i));
            }
            else if (game != null && game.TryGetFloatingPlatformPose(prop.Placement.Name, out var pose) &&
                prop.LastPose != pose)
            {
                prop.LastPose = pose;
                float yaw = (pose.Rotation.Y - prop.Placement.Rotation.Y) * (MathF.PI / 180f);
                var transform = Matrix4x4.CreateRotationY(yaw) * Matrix4x4.CreateTranslation(pose.Position);
                foreach (var handle in prop.Handles) instances.SetTransform(handle, transform);
            }
        }
    }

    private static Matrix4x4 Transform(Prop prop, int index)
    {
        var offset = Matrix4x4.CreateTranslation(prop.Placement.Position);
        if (prop.Animation is not { } animated) return offset;
        return animated.FrameWorld(animated.Sections[index].Frame) * prop.Local * offset;
    }

    // A replay may reuse the prepared mesh buffers with a fresh instance table.
    internal void Rewind()
    {
        if (!_initialized) return;
        foreach (var prop in _moving)
        {
            prop.Time = 0;
            prop.LastPose = null;
            prop.Animation?.Sample(0);
        }
        _initialized = false;
        _revision = null;
    }

    public void Clear()
    {
        _all.Clear();
        _moving.Clear();
        _revision = null;
        _initialized = false;
    }
}
