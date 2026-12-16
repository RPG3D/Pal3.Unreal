global using Pal3.Runtime.Navigation;
global using Vector2 = System.Numerics.Vector2;
global using Vector3 = System.Numerics.Vector3;
global using static Pal3.Presentation.SceneVectors;
global using SceneVectors = Pal3.Presentation.SceneVectors;

namespace Pal3.Presentation;

/// <summary>Scene movement and safe normalization in Y-up game space.</summary>
public static class SceneVectors
{
    public static Vector3 UnitOrZero(this Vector3 v) => v.Length() > 1e-5f ? Vector3.Normalize(v) : Vector3.Zero;
    public static Vector2 UnitOrZero(this Vector2 v) => v.Length() > 1e-6f ? Vector2.Normalize(v) : Vector2.Zero;

    public static float Angle(Vector3 a, Vector3 b)
        => MathF.Acos(Math.Clamp(Vector3.Dot(a.UnitOrZero(), b.UnitOrZero()), -1f, 1f)) * (180f / MathF.PI);
    public static float Angle(Vector2 a, Vector2 b)
        => MathF.Acos(Math.Clamp(Vector2.Dot(a.UnitOrZero(), b.UnitOrZero()), -1f, 1f)) * (180f / MathF.PI);

    public static Vector3 MoveTowards(Vector3 current, Vector3 target, float step)
    {
        var d = target - current;
        float length = d.Length();
        return length <= step || length == 0 ? target : current + d / length * step;
    }

    public static Vector2 MoveTowards(Vector2 current, Vector2 target, float step)
    {
        var d = target - current;
        float length = d.Length();
        return length <= step || length == 0 ? target : current + d / length * step;
    }

    private static float MoveTowards(float value, float target, float step)
        => MathF.Abs(target - value) <= step ? target : value + MathF.Sign(target - value) * step;
    private static Vector3 ClampMagnitude(Vector3 value, float max)
        => value.LengthSquared() > max * max ? value.UnitOrZero() * max : value;

    /// <summary>
    /// Rotates current towards target by at most maxRadiansDelta (radians), while
    /// also moving the magnitude towards the target magnitude by maxMagnitudeDelta.
    /// </summary>
    public static Vector3 RotateTowards(Vector3 current, Vector3 target, float maxRadiansDelta, float maxMagnitudeDelta)
    {
        float currentMag = current.Length();
        float targetMag = target.Length();
        Vector3 currentDir = currentMag > 1e-6f ? current / currentMag : Vector3.Zero;
        Vector3 targetDir = targetMag > 1e-6f ? target / targetMag : Vector3.Zero;

        float newMag = MoveTowards(currentMag, targetMag, maxMagnitudeDelta);

        if (currentDir.LengthSquared() < 1e-8f || targetDir.LengthSquared() < 1e-8f)
            return (targetMag > currentMag ? targetDir : currentDir) * newMag;

        Vector3 axis = Vector3.Cross(currentDir, targetDir);
        float axisMagnitude = axis.Length();
        float angle = MathF.Atan2(axisMagnitude, Vector3.Dot(currentDir, targetDir));
        if (angle <= maxRadiansDelta)
            return targetDir * newMag;

        if (axisMagnitude > 1e-6f)
        {
            axis /= axisMagnitude;
        }
        else
        {
            // Collinear directions do not define an axis. Prefer a flat turn for horizontal movement.
            Vector3 reference = MathF.Abs(currentDir.Y) < 0.99f ? Vector3.UnitY : Vector3.UnitX;
            axis = (reference - currentDir * Vector3.Dot(reference, currentDir)).UnitOrZero();
        }

        float step = MathF.Max(maxRadiansDelta, angle - MathF.PI);
        return (Quaternion.AngleAxis(step * (180f / MathF.PI), axis) * currentDir) * newMag;
    }

    /// <summary>
    /// Smoothly damps current towards target with critical damping (Unity
    /// SmoothDamp behavior). Uses default 0.02s fixed-timestep deltaTime.
    /// </summary>
    public static Vector3 SmoothDamp(Vector3 current, Vector3 target, ref Vector3 currentVelocity,
        float smoothTime, float maxSpeed = float.PositiveInfinity, float deltaTime = 0.02f)
    {
        float omega = 2f / MathF.Max(smoothTime, 0.0001f);
        float x = omega * deltaTime;
        float exp = 1f / (1f + x + 0.48f * x * x + 0.235f * x * x * x);
        Vector3 change = current - target;
        Vector3 originalTo = target;

        float maxChange = maxSpeed * smoothTime;
        change = ClampMagnitude(change, maxChange);
        target = current - change;

        Vector3 temp = (currentVelocity + omega * change) * deltaTime;
        currentVelocity = (currentVelocity - omega * temp) * exp;
        Vector3 output = target + (change + temp) * exp;

        if (Vector3.Dot(originalTo - current, output - originalTo) > 0f)
        {
            output = originalTo;
            currentVelocity = (output - originalTo) / deltaTime;
        }
        return output;
    }

}
