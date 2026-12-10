namespace Pal4.Core.Game;

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Pal4.Core.Formats;

/// <summary>Current world pose of a supported floating GOB.</summary>
public readonly record struct Pal4FloatingPlatformPose(Vector3 Position, Vector3 Rotation);

/// <summary>
/// Original FLOAT collision surfaces and bounded automatic return programs
/// containing a start task, one or more linear/combined legs, and rollback.
/// Other machine programs are deliberately not partially run.
/// </summary>
internal sealed class Pal4FloatingPlatforms
{
    private readonly Dictionary<string, Platform> _platforms = new(StringComparer.OrdinalIgnoreCase);
    private readonly Func<GobPlacement, bool> _visible;
    private readonly Action<string> _boardScript;
    private Platform? _rider;

    public Pal4FloatingPlatforms(Pal4ScenePopulation population, string dataRoot, Func<GobPlacement, bool> visible,
        Func<string, bool> hasScript, Action<string> boardScript)
    {
        _visible = visible;
        _boardScript = boardScript;
        using var assets = new Pal4ObjectAssets(dataRoot);
        var meshes = new Dictionary<string, Mesh?>(StringComparer.OrdinalIgnoreCase);
        foreach (GobPlacement obj in population.Objects)
        {
            if (obj.Kind != GobKind.Floating || !obj.HasMesh || obj.Scale <= 0 || !float.IsFinite(obj.Scale)) continue;
            Program? motion = Program.TryRead(obj);
            string? boardFunction = ReadBoardScript(obj);
            if (boardFunction != null && !hasScript(boardFunction)) boardFunction = null;
            bool hasTasks = obj.Parameters?.Keys.Any(k => k.StartsWith("PAL4-GOMTask-[", StringComparison.Ordinal)) == true;
            // A taskful unsupported object must not acquire misleading static collision.
            if (motion == null && boardFunction == null && hasTasks) continue;
            string key = obj.Folder + "/" + obj.Model;
            if (!meshes.TryGetValue(key, out Mesh? mesh))
            {
                try { mesh = Mesh.Create(assets.ReadModel(obj)); }
                catch (Exception error) when (error is IOException or InvalidDataException or ArgumentException)
                { mesh = null; }
                meshes.Add(key, mesh);
            }
            if (mesh != null) _platforms.TryAdd(obj.Name, new Platform(obj, mesh, motion, boardFunction));
        }
    }

    private static string? ReadBoardScript(GobPlacement obj)
    {
        static int Int(IReadOnlyDictionary<string, object?>? d, string k, int fallback) =>
            d != null && d.TryGetValue(k, out var v) && v is int n ? n : fallback;
        static float Number(IReadOnlyDictionary<string, object?> d, string k, float fallback) =>
            d.TryGetValue(k, out var v) ? v switch { float f => f, int i => i, _ => fallback } : fallback;
        var p = obj.Parameters;
        if (p == null || Int(p, "PAL4_GAMEOBJECT_float_auto_touch", 0) != 0 ||
            Int(p, "PAL4_GAMEOBJECT_float_touch_type", 1) != 0 ||
            Int(obj.Properties, "PAL4-GameObject-object-clip", 0) != 0 ||
            Int(obj.Properties, "PAL4-GameObject-object-store", 0) != 0 ||
            Int(obj.Properties, "PAL4-GameObject-object-auto-disappear", 0) != 0 ||
            Int(obj.Properties, "PAL4-GameObject-object-research-num", -1) != -1 ||
            Int(obj.Properties, "PAL4-GameObject-object-validfor", -1) != -1 ||
            p.Keys.Count(k => k.StartsWith("PAL4-GOMTask-[", StringComparison.Ordinal)) != 1 ||
            (p.TryGetValue("PAL4_GameObject-machine-condition", out object? conditions) &&
             conditions is IEnumerable<IReadOnlyDictionary<string, object?>> rows &&
             rows.Any(row => Int(row, "PAL4_GameObject-machine-propid", -1) >= 0))) return null;
        object? raw = p.First(pair => pair.Key.StartsWith("PAL4-GOMTask-[", StringComparison.Ordinal)).Value;
        if (raw is not IEnumerable<IReadOnlyDictionary<string, object?>> source) return null;
        var tasks = source.ToArray();
        if (tasks.Length != 1 || Int(tasks[0], "PAL4_GOMTask_type", -1) != 2 ||
            Int(tasks[0], "PAL4_GOMTask_wait_mode", -1) is not (1 or 2) ||
            Int(tasks[0], "PAL4_GOMTask_script_wait", -1) is not (0 or 1) ||
            Number(tasks[0], "PAL4_GOMTask_expt_time", -1) != 0 ||
            Number(tasks[0], "PAL4_GOMTask_wait_time", -1) != 0 ||
            !tasks[0].TryGetValue("PAL4_GOMTask_script_func", out object? value)) return null;
        return value is string function && !string.IsNullOrWhiteSpace(function) ? function : null;
    }

    public bool TryGetPose(string name, out Pal4FloatingPlatformPose pose)
    {
        if (_platforms.TryGetValue(name, out Platform? platform) && platform.Motion != null)
        { pose = platform.Pose; return true; }
        pose = default;
        return false;
    }

    public bool HasRider => _rider != null;

    public bool IsNearSurface(Vector3 position, float margin)
    {
        foreach (Platform platform in _platforms.Values)
        {
            if (!_visible(platform.Definition)) continue;
            float radius = platform.Mesh.Radius * platform.Definition.Scale + margin;
            float dx = position.X - platform.Position.X, dz = position.Z - platform.Position.Z;
            if (dx * dx + dz * dz <= radius * radius && MathF.Abs(position.Y - platform.Position.Y) <= radius)
                return true;
        }
        return false;
    }

    public void ClearRider() => _rider = null;

    public Pal4FloatingSnapshot Capture(Vector3 player, bool airborne)
    {
        var states = new List<Pal4PlatformMotionSnapshot>();
        foreach (Platform platform in _platforms.Values)
            if (platform.Motion != null) states.Add(platform.Capture());
        string? rider = !airborne && _rider != null && _visible(_rider.Definition) &&
            _rider.TrySample(player, 5f, 10f, out _) ? _rider.Definition.Name : null;
        if (!airborne && rider == null && TrySample(player, 5f, 10f, out _, out string? contact)) rider = contact;
        return new Pal4FloatingSnapshot(states, rider);
    }

    public bool Restore(Pal4FloatingSnapshot saved)
    {
        // Validate the entire snapshot before changing any live platform.
        foreach (Pal4PlatformMotionSnapshot state in saved.Platforms)
            if (!_platforms.TryGetValue(state.Name, out Platform? platform) || !platform.CanRestore(state)) return false;
        if (saved.Rider != null && !_platforms.ContainsKey(saved.Rider)) return false;
        foreach (Pal4PlatformMotionSnapshot state in saved.Platforms) _platforms[state.Name].Restore(state);
        _rider = saved.Rider == null ? null : _platforms[saved.Rider];
        return true;
    }

    public bool TryLocalPoint(string name, Vector3 world, out Vector3 local)
    {
        if (_platforms.TryGetValue(name, out Platform? platform) &&
            _visible(platform.Definition) && Matrix4x4.Invert(platform.Transform, out Matrix4x4 inverse))
        { local = Vector3.Transform(world, inverse); return true; }
        local = default;
        return false;
    }

    public bool TryWorldPoint(string name, Vector3 local, out Vector3 world)
    {
        if (_platforms.TryGetValue(name, out Platform? platform) && _visible(platform.Definition))
        { world = Vector3.Transform(local, platform.Transform); return true; }
        world = default;
        return false;
    }

    /// <summary>Finds actual platform geometry ahead without sampling every mesh along the entire path.</summary>
    public bool TryFindJumpLanding(Vector3 from, Vector2 forward, float maxDistance,
        out Vector3 landing, out string? name)
    {
        landing = default;
        name = null;
        if (forward.LengthSquared() < 1e-6f) return false;
        forward = Vector2.Normalize(forward);
        Vector2 side = new(forward.Y, -forward.X);
        float best = float.PositiveInfinity;
        ReadOnlySpan<float> offsets = stackalloc float[] { 0f, -30f, 30f, -60f, 60f };
        foreach (Platform platform in _platforms.Values)
        {
            if (ReferenceEquals(platform, _rider) || !_visible(platform.Definition)) continue;
            Vector2 difference = new(platform.Position.X - from.X, platform.Position.Z - from.Z);
            float along = Vector2.Dot(difference, forward);
            float lateral = Vector2.Dot(difference, side);
            float radius = platform.Mesh.Radius * platform.Definition.Scale;
            if (along < 25 || along > maxDistance + radius || MathF.Abs(lateral) > radius + 45 || along >= best) continue;
            float distance = Math.Clamp(along, 30f, maxDistance);
            foreach (float offset in offsets)
            {
                Vector2 horizontal = new Vector2(from.X, from.Z) + forward * distance + side * offset;
                Vector3 sample = new(horizontal.X, from.Y, horizontal.Y);
                if (!platform.TrySample(sample, 180f, 180f, out float floor)) continue;
                best = along;
                landing = new Vector3(sample.X, floor, sample.Z);
                name = platform.Definition.Name;
                break;
            }
        }
        return name != null;
    }

    public bool TrySample(Vector3 position, float above, float below, out float floor, out string? name)
    {
        floor = float.NegativeInfinity;
        name = null;
        foreach (Platform platform in _platforms.Values)
        {
            if (!_visible(platform.Definition) || !platform.TrySample(position, above, below, out float hit)) continue;
            if (hit <= floor) continue;
            floor = hit;
            name = platform.Definition.Name;
        }
        return name != null;
    }

    public void SetRider(string? name)
    {
        Platform? next = name != null && _platforms.TryGetValue(name, out Platform? found) && _visible(found.Definition) ? found : null;
        if (ReferenceEquals(next, _rider)) return;
        _rider = next;
        _rider?.Activate();
        if (_rider?.BoardScript is { } function) _boardScript(function);
    }

    /// <summary>Advances platforms and carries only a character in real mesh contact.</summary>
    public void Tick(float delta, ref Vector3 playerPosition, bool airborne)
    {
        if (!float.IsFinite(delta) || delta <= 0) return;
        if (airborne) _rider = null;
        else if (_rider != null && (!_visible(_rider.Definition) ||
            !_rider.TrySample(playerPosition, 8f, 15f, out _))) _rider = null;
        if (!airborne && _rider == null && TrySample(playerPosition, 5f, 10f, out _, out string? name))
            SetRider(name);

        foreach (Platform platform in _platforms.Values)
        {
            if (!_visible(platform.Definition)) continue;
            // A returned non-repeating platform can strand the player at its
            // far dock. Re-run its authored round trip while the player waits
            // near that dock; nobody has to ride an empty platform to recall it.
            if (_rider == null && platform.ShouldRecall(playerPosition)) platform.Activate();
            if (ReferenceEquals(platform, _rider))
            {
                Matrix4x4 before = platform.Transform;
                platform.Tick(delta);
                if (Matrix4x4.Invert(before, out Matrix4x4 inverse))
                    playerPosition = Vector3.Transform(Vector3.Transform(playerPosition, inverse), platform.Transform);
            }
            else platform.Tick(delta);
        }
    }

    private sealed class Platform
    {
        public GobPlacement Definition { get; }
        public Mesh Mesh { get; }
        public Program? Motion { get; }
        public string? BoardScript { get; }
        public Vector3 Position;
        public Vector3 Rotation;
        private float _clock;
        private Phase _phase;
        private int _leg;
        public Matrix4x4 Transform => Matrix4x4.CreateScale(Definition.Scale) *
            Matrix4x4.CreateRotationX(Rotation.X * MathF.PI / 180f) *
            Matrix4x4.CreateRotationY(Rotation.Y * MathF.PI / 180f) *
            Matrix4x4.CreateRotationZ(Rotation.Z * MathF.PI / 180f) * Matrix4x4.CreateTranslation(Position);
        public Pal4FloatingPlatformPose Pose => new(Position, Rotation);

        public Platform(GobPlacement definition, Mesh mesh, Program? motion, string? boardScript)
        {
            Definition = definition; Mesh = mesh; Motion = motion; BoardScript = boardScript;
            Position = definition.Position; Rotation = definition.Rotation;
            _phase = motion == null ? Phase.Idle : Phase.WaitOutbound;
        }

        public void Activate()
        {
            if (Motion != null && _phase == Phase.Idle) { _phase = Phase.WaitOutbound; _clock = 0; }
        }

        public Pal4PlatformMotionSnapshot Capture() =>
            new(Definition.Name, (int)_phase, _leg, _clock, Position, Rotation);

        public bool CanRestore(Pal4PlatformMotionSnapshot state) => Motion is { } motion &&
            state.Phase is >= (int)Phase.Idle and <= (int)Phase.Return &&
            state.Leg >= 0 && state.Leg < motion.Legs.Length &&
            float.IsFinite(state.Clock) && state.Clock >= 0 && state.Clock <= 3600 &&
            float.IsFinite(state.Position.X) && float.IsFinite(state.Position.Y) && float.IsFinite(state.Position.Z) &&
            float.IsFinite(state.Rotation.X) && float.IsFinite(state.Rotation.Y) && float.IsFinite(state.Rotation.Z);

        public void Restore(Pal4PlatformMotionSnapshot state)
        {
            _phase = (Phase)state.Phase;
            _leg = state.Leg;
            _clock = state.Clock;
            Position = state.Position;
            Rotation = state.Rotation;
        }

        public bool ShouldRecall(Vector3 player)
        {
            if (_phase != Phase.Idle || Motion is not { Legs.Length: > 0 } motion) return false;
            Vector3 destination = motion.Legs[^1].Target;
            // Distance is measured from the mesh's edge, not its pivot. Large
            // dock platforms can put a waiting player just outside a fixed
            // center-radius even when they are standing beside the platform.
            float recallRadius = MathF.Max(200f, Mesh.HorizontalRadius * Definition.Scale + 160f);
            const float heightTolerance = 90f;
            Vector2 toDestination = new(player.X - destination.X, player.Z - destination.Z);
            Vector2 toHome = new(player.X - motion.Start.X, player.Z - motion.Start.Z);
            return MathF.Abs(player.Y - destination.Y) <= heightTolerance &&
                   toDestination.LengthSquared() <= recallRadius * recallRadius &&
                   toHome.LengthSquared() > recallRadius * recallRadius;
        }

        public void Tick(float delta)
        {
            if (Motion is not { } motion || _phase == Phase.Idle) return;
            _clock += delta;
            switch (_phase)
            {
                case Phase.WaitOutbound:
                    if (_clock >= motion.StartWait)
                    {
                        Position = motion.Start; Rotation = motion.StartRotation;
                        BeginLeg(motion, 0, returning: false);
                    }
                    break;
                case Phase.Outbound:
                    Apply(motion, motion.Legs[_leg], Math.Clamp(_clock / motion.Legs[_leg].Duration, 0, 1));
                    if (_clock >= motion.Legs[_leg].Duration)
                    {
                        if (_leg + 1 < motion.Legs.Length) BeginLeg(motion, _leg + 1, returning: false);
                        else { _clock = 0; _phase = Phase.WaitReturn; }
                    }
                    break;
                case Phase.WaitReturn:
                    if (_clock >= motion.ReturnWait) BeginLeg(motion, motion.Legs.Length - 1, returning: true);
                    break;
                case Phase.Return:
                    Apply(motion, motion.Legs[_leg], 1 - Math.Clamp(_clock / motion.Legs[_leg].Duration, 0, 1));
                    if (_clock >= motion.Legs[_leg].Duration)
                    {
                        if (_leg > 0) BeginLeg(motion, _leg - 1, returning: true);
                        else { _clock = 0; _phase = Phase.Idle; }
                    }
                    break;
                case Phase.WaitLegOutbound:
                    if (_clock >= motion.Legs[_leg].Wait) { _clock = 0; _phase = Phase.Outbound; }
                    break;
                case Phase.WaitLegReturn:
                    if (_clock >= motion.Legs[_leg].Wait) { _clock = 0; _phase = Phase.Return; }
                    break;
            }
        }

        private void BeginLeg(Program program, int index, bool returning)
        {
            _leg = index;
            _clock = 0;
            _phase = program.Legs[index].Wait > 0
                ? returning ? Phase.WaitLegReturn : Phase.WaitLegOutbound
                : returning ? Phase.Return : Phase.Outbound;
        }

        private void Apply(Program program, Leg leg, float t)
        {
            Position = Vector3.Lerp(leg.Start, leg.Target, t);
            float yawDelta = MathF.IEEERemainder(leg.TargetYaw - leg.StartYaw, 360f);
            Rotation = new Vector3(program.StartRotation.X, leg.StartYaw + yawDelta * t, program.StartRotation.Z);
        }

        public bool TrySample(Vector3 world, float above, float below, out float floor)
        {
            floor = 0;
            float radius = Mesh.Radius * Definition.Scale;
            if (MathF.Abs(world.X - Position.X) > radius || MathF.Abs(world.Z - Position.Z) > radius ||
                world.Y + above < Position.Y - radius || world.Y - below > Position.Y + radius) return false;
            Matrix4x4 transform = Transform;
            if (!Matrix4x4.Invert(transform, out Matrix4x4 inverse)) return false;
            Vector3 from = Vector3.Transform(world + Vector3.UnitY * above, inverse);
            Vector3 to = Vector3.Transform(world - Vector3.UnitY * below, inverse);
            Vector3 ray = to - from;
            float best = float.PositiveInfinity;
            foreach (Triangle triangle in Mesh.Triangles)
            {
                Vector3 normal = Vector3.TransformNormal(triangle.Normal, transform);
                if (MathF.Abs(normal.Y) < normal.Length() * .35f) continue;
                if (triangle.Intersect(from, ray, out float hit) && hit < best) best = hit;
            }
            if (float.IsPositiveInfinity(best)) return false;
            floor = world.Y + above - (above + below) * best;
            return true;
        }
    }

    private enum Phase { Idle, WaitOutbound, WaitLegOutbound, Outbound, WaitReturn, WaitLegReturn, Return }
    private sealed record Leg(Vector3 Start, Vector3 Target, float StartYaw, float TargetYaw, float Duration, float Wait);
    private sealed record Program(Vector3 Start, Vector3 StartRotation, Leg[] Legs, float StartWait, float ReturnWait)
    {
        public static Program? TryRead(GobPlacement obj)
        {
            var p = obj.Parameters;
            if (p == null || Int(p, "PAL4_GAMEOBJECT_float_auto_touch", 0) != 1 ||
                Int(p, "PAL4_GAMEOBJECT_float_touch_type", 1) != 1 ||
                Int(p, "PAL4_GameObject-machine-repeat", 0) != 0 ||
                Int(obj.Properties, "PAL4-GameObject-object-store", 0) != 0 ||
                Int(obj.Properties, "PAL4-GameObject-object-validfor", -1) != -1 ||
                p.Keys.Count(k => k.StartsWith("PAL4-GOMTask-[", StringComparison.Ordinal)) != 1) return null;
            object? raw = p.First(pair => pair.Key.StartsWith("PAL4-GOMTask-[", StringComparison.Ordinal)).Value;
            if (raw is not IEnumerable<IReadOnlyDictionary<string, object?>> source) return null;
            if (p.TryGetValue("PAL4_GameObject-machine-condition", out object? conditions) &&
                conditions is IEnumerable<IReadOnlyDictionary<string, object?>> rows &&
                rows.Any(row => Int(row, "PAL4_GameObject-machine-propid", -1) >= 0)) return null;
            var tasks = source.ToArray();
            if (tasks.Length is < 3 or > 32 || Int(tasks[0], "PAL4_GOMTask_type", -1) != 16 ||
                Int(tasks[^1], "PAL4_GOMTask_type", -1) != 6 ||
                tasks.Any(t => Int(t, "PAL4_GOMTask_wait_mode", 1) != 1)) return null;
            float startWait = Number(tasks[0], "PAL4_GOMTask_wait_time", -1);
            float returnWait = Number(tasks[^1], "PAL4_GOMTask_wait_time", -1);
            Vector3 start = Vector(tasks[0], "PAL4_GOMTask_start_pos");
            Vector3 rot = Vector(tasks[0], "PAL4_GOMTask_start_rot", 0);
            if (!Finite(start) || !Finite(rot) || !float.IsFinite(startWait) || startWait < 0 ||
                !float.IsFinite(returnWait) || returnWait < 0 ||
                MathF.Abs(MathF.IEEERemainder(rot.X, 360)) > .01f ||
                MathF.Abs(MathF.IEEERemainder(rot.Z, 360)) > .01f) return null;
            var legs = new List<Leg>(tasks.Length - 2);
            Vector3 position = start;
            float previousYaw = rot.Y;
            foreach (var task in tasks.Skip(1).SkipLast(1))
            {
                int type = Int(task, "PAL4_GOMTask_type", -1);
                if (type is not (0 or 10)) return null;
                string prefix = type == 0 ? "PAL4_GOMTask_move_" : "PAL4_GOMTask_movment_";
                if (Text(task, prefix + "effect_name").Length != 0 || Text(task, prefix + "sound_name").Length != 0) return null;
                float duration = Number(task, "PAL4_GOMTask_expt_time", -1);
                float wait = Number(task, "PAL4_GOMTask_wait_time", -1);
                Vector3 target = Vector(task, type == 0 ? prefix + "target_" : prefix + "tPos");
                float yaw = type == 10 ? Number(task, prefix + "tRotY", float.NaN) : previousYaw;
                float pitch = Number(task, "PAL4_GOMTask_movment_tRotX", rot.X);
                float roll = Number(task, "PAL4_GOMTask_movment_tRotZ", rot.Z);
                if (!Finite(target) || !float.IsFinite(yaw) || !float.IsFinite(duration) || duration <= 0 ||
                    !float.IsFinite(wait) || wait < 0 ||
                    MathF.Abs(MathF.IEEERemainder(pitch - rot.X, 360)) > .01f ||
                    MathF.Abs(MathF.IEEERemainder(roll - rot.Z, 360)) > .01f) return null;
                legs.Add(new Leg(position, target, previousYaw, yaw, duration, wait));
                position = target;
                previousYaw = yaw;
            }
            return new Program(start, rot, legs.ToArray(), startWait, returnWait);
        }
        private static bool Finite(Vector3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);
        private static int Int(IReadOnlyDictionary<string, object?>? d, string k, int fallback) =>
            d != null && d.TryGetValue(k, out var v) && v is int n ? n : fallback;
        private static float Number(IReadOnlyDictionary<string, object?> d, string k, float fallback) =>
            d.TryGetValue(k, out var v) ? v switch { float f => f, int i => i, _ => fallback } : fallback;
        private static string Text(IReadOnlyDictionary<string, object?> d, string k) =>
            d.TryGetValue(k, out var v) && v is string s ? s : string.Empty;
        private static Vector3 Vector(IReadOnlyDictionary<string, object?> d, string prefix, float fallback = float.NaN) =>
            new(Number(d, prefix + "X", fallback), Number(d, prefix + "Y", fallback), Number(d, prefix + "Z", fallback));
    }

    private sealed class Mesh
    {
        public readonly Triangle[] Triangles;
        public readonly float Radius;
        public readonly float HorizontalRadius;
        private Mesh(Triangle[] triangles, float radius, float horizontalRadius)
        { Triangles = triangles; Radius = radius; HorizontalRadius = horizontalRadius; }
        public static Mesh? Create(IReadOnlyList<BspDrawSection>? sections)
        {
            if (sections == null) return null;
            var triangles = new List<Triangle>();
            float radius = 0;
            float horizontalRadius = 0;
            foreach (BspDrawSection section in sections)
            {
                for (int i = 0; i + 2 < section.Indices.Count; i += 3)
                {
                    Vector3 V(int index) { var p = section.Vertices[index].Position; return new Vector3(p.X, p.Y, p.Z); }
                    Vector3 a = V(section.Indices[i]), b = V(section.Indices[i + 1]), c = V(section.Indices[i + 2]);
                    radius = MathF.Max(radius, MathF.Max(a.Length(), MathF.Max(b.Length(), c.Length())));
                    static float HorizontalLength(Vector3 v) => MathF.Sqrt(v.X * v.X + v.Z * v.Z);
                    horizontalRadius = MathF.Max(horizontalRadius,
                        MathF.Max(HorizontalLength(a), MathF.Max(HorizontalLength(b), HorizontalLength(c))));
                    triangles.Add(new Triangle(a, b, c));
                }
            }
            return triangles.Count == 0 ? null : new Mesh(triangles.ToArray(), radius + 1f, horizontalRadius + 1f);
        }
    }
    private readonly struct Triangle(Vector3 a, Vector3 b, Vector3 c)
    {
        private readonly Vector3 _a = a, _edge1 = b - a, _edge2 = c - a;
        public Vector3 Normal => Vector3.Cross(_edge1, _edge2);
        public bool Intersect(Vector3 start, Vector3 ray, out float t)
        {
            t = 0;
            Vector3 p = Vector3.Cross(ray, _edge2);
            float determinant = Vector3.Dot(_edge1, p);
            if (MathF.Abs(determinant) < 1e-7f) return false;
            float inverse = 1f / determinant;
            Vector3 s = start - _a;
            float u = Vector3.Dot(s, p) * inverse;
            if (u < 0 || u > 1) return false;
            Vector3 q = Vector3.Cross(s, _edge1);
            float v = Vector3.Dot(ray, q) * inverse;
            if (v < 0 || u + v > 1) return false;
            t = Vector3.Dot(_edge2, q) * inverse;
            return t >= 0 && t <= 1;
        }
    }
}
