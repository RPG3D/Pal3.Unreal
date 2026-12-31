namespace Pal5.Core.Game;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Pal.SceneRuntime;

/// <summary>PAL-space follow camera occlusion. Per loaded scene, never applied to Lua cameras.</summary>
public sealed class Pal5FollowCamera
{
    public static float DefaultHorizontalFov { get; } = 2f * MathF.Atan(1f / 1.5f) * 180f / MathF.PI;

    public static (Vector3 Eye, Vector3 Look) Desired(Pal5Scene scene, Vector3 position, Vector2 forward)
    {
        var focus = position + Vector3.UnitY * 45f;
        var eye = focus + new Vector3(-forward.X * 235, 115, -forward.Y * 235);
        eye.Y = Math.Max(eye.Y, scene.HeightAt(eye.X, eye.Z) + 55);
        return (eye, focus + new Vector3(forward.X * 45, 0, forward.Y * 45));
    }

    // CTR deliberately excludes canopy cards. Index their unbent centers
    // during scene upload; the view-facing quads rotate with the camera.
    private readonly List<Vector4> _canopy = new();
    private StaticBvh? _canopyIndex;
    // Willow branches and trunks are ordinary mesh sections. Keep one
    // local-space query mesh per asset and transform rays, not triangles.
    public sealed record Plant(TriangleMesh Mesh, Bounds3 Bounds);
    private readonly record struct Placement(Plant Plant, Matrix4x4 Inverse, Bounds3 World);
    private readonly List<Placement> _plants = new();
    private StaticBvh? _plantIndex;

    private readonly Dictionary<uint, Plant?> _models = new();
    public int PlantCount => _plants.Count;
    public int CanopyCount => _canopy.Count;

    public void AddCanopy(Vector3 center, float halfSize)
    {
        if (float.IsFinite(halfSize) && halfSize > 0 && float.IsFinite(center.LengthSquared()))
            _canopy.Add(new(center, halfSize));
    }

    public void AddPlant(uint assetId, IReadOnlyList<Pal5StaticSection> sections, Matrix4x4 transform)
    {
        if (!_models.TryGetValue(assetId, out var plant))
            _models[assetId] = plant = BuildPlant(sections);
        if (plant != null) AddPlant(plant, transform);
    }

    private static Plant? BuildPlant(IReadOnlyList<Pal5StaticSection> sections)
    {
        var faces = new List<Triangle3>();
        var bounds = new Bounds3(new(float.PositiveInfinity), new(float.NegativeInfinity));
        foreach (var section in sections)
        {
            if (section.BeamFrame.HasValue || section.Flow.HasValue) continue;
            var p = section.Positions;
            var indices = section.Triangles;
            for (int i = 0; i + 2 < indices.Length; i += 3)
            {
                int a = indices[i], b = indices[i + 1], c = indices[i + 2];
                if ((uint)a >= (uint)p.Length || (uint)b >= (uint)p.Length || (uint)c >= (uint)p.Length) continue;
                faces.Add(new Triangle3(p[a], p[b], p[c]));
                bounds = bounds.Include(p[a]).Include(p[b]).Include(p[c]);
            }
        }
        return faces.Count == 0 ? null : new Plant(new TriangleMesh(faces), bounds);
    }

    public void AddPlant(Plant plant, Matrix4x4 transform)
    {
        if (!Matrix4x4.Invert(transform, out var inverse)) return;
        var box = plant.Bounds;
        Vector3 center = Vector3.Transform((box.Max + box.Min) * 0.5f, transform);
        Vector3 size = (box.Max - box.Min) * 0.5f;
        Vector3 extent = Vector3.Abs(Vector3.TransformNormal(Vector3.UnitX, transform)) * size.X +
            Vector3.Abs(Vector3.TransformNormal(Vector3.UnitY, transform)) * size.Y +
            Vector3.Abs(Vector3.TransformNormal(Vector3.UnitZ, transform)) * size.Z;
        _plants.Add(new(plant, inverse, new(center - extent, center + extent)));
    }

    private float _cameraArm = 1;
    private float _returnDelay;
    private Vector3 _previousTarget;
    private Vector3 _previousEye, _previousLook;
    private float _clearArm = 1;

    // Both boom directions are eased like PAL4's free-follow camera: the
    // retraction stays faster so a wall is not visible for long, the
    // extension is slower to avoid pumping when an occluder flickers, and a
    // short hold after an occlusion keeps nearby trunks from pulsing.
    private const float ArmRetractRate = 4.5f;
    private const float ArmExtendRate = 1.6f;
    private const float ArmOcclusionDrop = 0.04f;
    private const float ArmOcclusionHold = 0.4f;

    public void BuildIndex()
    {
        ResetCameraArm();
        if (_plants.Count != 0) _plantIndex = new StaticBvh(_plants.Select(p => p.World).ToArray());
        if (_canopy.Count == 0) return;
        var bounds = new Bounds3[_canopy.Count];
        for (int i = 0; i < bounds.Length; i++)
        {
            Vector4 card = _canopy[i];
            Vector3 p = new(card.X, card.Y, card.Z);
            var extents = new Vector3(card.W * 1.42f);
            bounds[i] = new(p - extents, p + extents);
        }
        _canopyIndex = new StaticBvh(bounds);
    }

    private float ClearCameraArm(Vector3 target, Vector3 eye, Vector3 look, TriangleMesh collision)
    {
        Vector3 ray = eye - target;
        float distance = ray.Length();
        if (distance < 1) return 1;
        Vector3 axis = eye - look;
        Vector3 view = Vector3.Normalize(axis.LengthSquared() > 1e-8f ? axis : ray);
        Vector3 right = Vector3.Cross(view, Vector3.UnitY);
        right = right.LengthSquared() > 1e-8f ? Vector3.Normalize(right) : Vector3.UnitX;
        Vector3 up = Vector3.Cross(right, view);
        float clear = 1;
        // Only trace the visual camera; invisible map barriers never block it.
        if (collision.Trace(target, eye, out var hit, static f => (f.Surface & 0xffff) == 2))
            clear = Math.Min(clear, hit.Fraction - 12 / distance);

        var span = Bounds3.Between(target, eye);
        if (_plantIndex != null)
        {
            foreach (int index in _plantIndex.Query(span))
            {
                var placement = _plants[index];
                if (!placement.World.Overlaps(span)) continue;
                var from = Vector3.Transform(target, placement.Inverse);
                var to = Vector3.Transform(eye, placement.Inverse);
                if (placement.Plant.Mesh.Trace(from, to, out var branch))
                    clear = Math.Min(clear, branch.Fraction - 10 / distance);
            }
        }
        if (_canopyIndex != null)
        {
            var padding = new Vector3(16);
            float depth = Vector3.Dot(ray, view);
            if (MathF.Abs(depth) < 1e-5f) return Math.Clamp(clear, 0.24f, 1f);
            foreach (int index in _canopyIndex.Query(new(span.Min - padding, span.Max + padding)))
            {
                Vector4 card = _canopy[index];
                var delta = new Vector3(card.X, card.Y, card.Z) - target;
                float t = Vector3.Dot(delta, view) / depth;
                if (t <= 0 || t > 1 + 12 / distance) continue;
                Vector3 offset = delta - t * ray;
                // Cover the torso at the player's end and leave a margin for wind.
                if (Math.Abs(Vector3.Dot(right, offset)) > card.W + 8 ||
                    Math.Abs(Vector3.Dot(up, offset)) > card.W + 14) continue;
                clear = Math.Min(clear, t - 16 / distance);
            }
        }
        return Math.Clamp(clear, 0.24f, 1f);
    }

    // Test proposed cuts without changing the current camera's smoothing state.
    public float Clearance(Vector3 actor, Vector3 eye, Vector3 look, Pal5Scene scene) =>
        ClearCameraArm(actor + Vector3.UnitY * 24, eye, look, scene.CollisionMesh);

    public void ResolveCamera(Vector3 player, Pal5Scene scene, float dt, ref Vector3 eye, ref Vector3 look)
    {
        Vector3 target = player + Vector3.UnitY * 24;
        if (target != _previousTarget || eye != _previousEye || look != _previousLook)
        {
            _clearArm = ClearCameraArm(target, eye, look, scene.CollisionMesh);
            _previousTarget = target;
            _previousEye = eye;
            _previousLook = look;
        }

        if (_clearArm < _cameraArm - ArmOcclusionDrop)
        {
            // Only a real occlusion restarts the hold; the probe jitter while
            // walking must not keep the boom pinned at the short distance.
            _returnDelay = ArmOcclusionHold;
        }
        else
        {
            _returnDelay = Math.Max(0f, _returnDelay - Math.Clamp(dt, 0f, 0.1f));
        }

        // Retract immediately (but eased) toward the obstacle; extend only
        // after the hold, and never feed the shortened arm back into the probe.
        float goal = _clearArm < _cameraArm || _returnDelay <= 0f ? _clearArm : _cameraArm;
        if (goal != _cameraArm)
        {
            float rate = goal < _cameraArm ? ArmRetractRate : ArmExtendRate;
            float alpha = 1f - MathF.Exp(-rate * Math.Clamp(dt, 0f, 0.1f));
            _cameraArm += (goal - _cameraArm) * alpha;
            if (Math.Abs(_cameraArm - goal) < 0.002f) _cameraArm = goal;
        }
        _cameraArm = Math.Clamp(_cameraArm, 0.24f, 1f);
        // Keep the player's screen position and authored heading. Never
        // feed the shortened arm back into movement, Lua or save games.
        if (_cameraArm >= 1f) return;
        eye = Vector3.Lerp(target, eye, _cameraArm);
        look = Vector3.Lerp(target, look, _cameraArm);
    }

    public void Clear()
    {
        _models.Clear();
        _plants.Clear();
        _plantIndex = null;
        _canopy.Clear();
        _canopyIndex = null;
        ResetCameraArm();
    }

    public void ResetCameraArm()
    {
        _previousTarget = _previousEye = _previousLook = default;
        _cameraArm = _clearArm = 1;
        _returnDelay = 0;
    }

    public float CameraArm => _cameraArm;
    /// <summary>Collision-safe arm before easing, for camera diagnostics.</summary>
    public float ClearArm => _clearArm;
}
