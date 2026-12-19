namespace Pal5.Core.Game;

using System;
using System.Numerics;

/// <summary>Playable corridor along an authored ground path. Distances are
/// in map units. The corridor guides movement, while the scene resolves walls.</summary>
public sealed class Pal5Trail
{
    private readonly Vector2[] _points;
    private readonly float[] _distance;
    private float _along;
    private float _side;
    public Vector2 Forward { get; private set; }

    public Pal5Trail(Pal5Scene scene, Vector3[] path, Vector3 spawn)
    {
        _points = SampleRoad(scene, path);
        _distance = new float[_points.Length];
        for (int i = 1; i < _points.Length; i++)
            _distance[i] = _distance[i - 1] + Vector2.Distance(_points[i - 1], _points[i]);
        Relocate(spawn);
    }

    // A battle can end far from the point where exploration stopped.
    internal void Relocate(Vector3 spawn)
    {
        Vector2 start = new(spawn.X, spawn.Z);
        float best = float.MaxValue;
        _along = 0;
        for (int i = 1; i < _points.Length; i++)
        {
            Vector2 delta = _points[i] - _points[i - 1];
            float length = delta.Length();
            if (length < 0.001f) continue;
            Vector2 tangent = delta / length;
            float offset = Math.Clamp(Vector2.Dot(start - _points[i - 1], tangent), 0, length);
            float error = Vector2.DistanceSquared(start, _points[i - 1] + tangent * offset);
            if (error >= best) continue;
            best = error;
            _along = _distance[i - 1] + offset;
        }
        Forward = Direction();
        // Project along the local segment so the first step starts exactly
        // at the scripted spawn, even where the smoothed heading differs.
        Vector2 local = At(_along + 1) - At(_along - 1);
        Vector2 tangentAtSpawn = local.LengthSquared() > 0.001f ? Vector2.Normalize(local) : Forward;
        _side = Vector2.Dot(start - At(_along), new Vector2(-tangentAtSpawn.Y, tangentAtSpawn.X));
    }

    // PathFile points guide the camera and can lie inside cliffs. Round the
    // bends with a clamped cubic B-spline, easing buried controls inward.
    // This approximation is specific to the opening trail, not a navmesh.
    private static Vector2[] SampleRoad(Pal5Scene scene, Vector3[] path)
    {
        Vector2[] points = Array.ConvertAll(path, p => new Vector2(p.X, p.Z));
        for (int i = 1; i < path.Length - 1; i++)
        {
            if (scene.HeightAt(path[i].X, path[i].Z) > path[i].Y)
                points[i] = Vector2.Lerp(points[i], (points[i - 1] + points[i + 1]) / 2, 0.25f);
        }
        Vector2 Point(int i) => points[Math.Clamp(i, 0, points.Length - 1)];
        const int samples = 16;
        var road = new Vector2[(points.Length + 1) * samples + 1];
        int index = 0;
        for (int i = -1; i < points.Length; i++)
        for (int j = 0; j < samples; j++)
        {
            float t = (float)j / samples, u = 1 - t;
            road[index++] = (Point(i - 1) * (u*u*u) + Point(i) * (4 - 6*t*t + 3*t*t*t)
                + Point(i + 1) * (4 - 6*u*u + 3*u*u*u) + Point(i + 2) * (t*t*t)) / 6;
        }
        road[^1] = points[^1];
        return road;
    }

    private Vector2 Right => new(-Forward.Y, Forward.X);

    private Vector2 At(float d)
    {
        if (d <= 0) return _points[0];
        for (int i = 1; i < _points.Length; i++)
            if (_distance[i] >= d)
                return Vector2.Lerp(_points[i - 1], _points[i],
                    (d - _distance[i - 1]) / (_distance[i] - _distance[i - 1]));
        return _points[^1];
    }

    private Vector2 Direction()
    {
        Vector2 delta = At(_along + 145) - At(_along - 145);
        return delta.LengthSquared() > 0.001f ? Vector2.Normalize(delta) : Vector2.UnitY;
    }

    internal Vector3 Step(Pal5Scene scene, Vector3 from, Vector2 step)
    {
        float previous = _along;
        _along = Math.Clamp(_along + step.Y, 0, _distance[^1]);
        Forward = Direction();
        float side = Math.Clamp(_side + step.X, -55, 55);
        var target = At(_along) + Right * side;
        var start = new Vector2(from.X, from.Z);
        // An escape can also end outside the corridor. Rejoin it at walking
        // speed, even when the projected lateral offset exceeds its width.
        var delta = target - start;
        if (delta.LengthSquared() > step.LengthSquared())
            delta = Vector2.Normalize(delta) * step.Length();
        var moved = scene.MoveAndSlide(from, delta);
        var actual = new Vector2(moved.X, moved.Z);
        if (Vector2.DistanceSquared(target, actual) > 0.0001f)
        {
            // A blocked player cannot advance the camera rail through the wall.
            float fraction = Math.Clamp(Vector2.Dot(actual - start, target - start) /
                Vector2.DistanceSquared(start, target), 0, 1);
            _along = previous + (_along - previous) * fraction;
            Forward = Direction();
            side = Math.Clamp(Vector2.Dot(actual - At(_along), Right), -55, 55);
        }
        _side = side;
        return moved;
    }
}
