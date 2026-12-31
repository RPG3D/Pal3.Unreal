using System.Numerics;

namespace Pal.Rendering;

/// <summary>One camera in canonical Y-up rendering space. Angles are in
/// degrees. Positive roll rotates up about the viewing direction.</summary>
public readonly record struct CameraFrame
{
    public Vector3 Eye { get; }
    public Vector3 Target { get; }
    public Vector3 Forward { get; }
    public Vector3 Right { get; }
    public Vector3 Up { get; }
    public float Roll { get; }
    public float VerticalFov { get; }

    public CameraFrame(Vector3 eye, Vector3 target, float verticalFov, float roll = 0, Vector3 fallback = default)
    {
        CheckAngle(verticalFov);
        if (!float.IsFinite(eye.LengthSquared()) || !float.IsFinite(target.LengthSquared()) ||
            !float.IsFinite(roll)) throw new ArgumentException("Expected finite camera coordinates");
        var direction = target - eye;
        if (direction.LengthSquared() < 1e-9f) direction = fallback;
        if (!float.IsFinite(direction.LengthSquared())) throw new ArgumentException("Invalid camera direction");
        Forward = direction.LengthSquared() < 1e-9f ? Vector3.UnitZ : Vector3.Normalize(direction);
        var right = Vector3.Cross(Forward, Vector3.UnitY);
        if (right.LengthSquared() < 1e-8f) right = Vector3.Cross(Forward, Vector3.UnitZ);
        right = Vector3.Normalize(right);
        Roll = roll % 360f;
        if (Roll != 0) right = Vector3.Transform(right,
            Quaternion.CreateFromAxisAngle(Forward, Roll * (MathF.PI / 180f)));
        Right = Vector3.Normalize(right);
        Up = Vector3.Normalize(Vector3.Cross(Right, Forward));
        Eye = eye;
        Target = target;
        VerticalFov = verticalFov;
    }

    public const float Wide = 16f / 9f;
    public static float Aspect(double width, double height)
    {
        float ratio = (float)(width / height);
        return width > 0 && height > 0 && ratio > 0 && float.IsFinite(ratio) ? ratio : Wide;
    }

    public static float ToVertical(float horizontal, float aspect)
    {
        CheckAngle(horizontal);
        CheckAspect(aspect);
        return (float)(Math.Atan(Math.Tan(horizontal * Math.PI / 360) / aspect) * 360 / Math.PI);
    }

    public float HorizontalFov(float aspect) => ToHorizontal(VerticalFov, aspect);

    public static float ToHorizontal(float vertical, float aspect)
    {
        CheckAngle(vertical);
        CheckAspect(aspect);
        return (float)(Math.Atan(Math.Tan(vertical * Math.PI / 360) * aspect) * 360 / Math.PI);
    }

    /// <summary>Normalized viewport coordinates, top left at (0,0). Points
    /// outside the viewport keep their coordinates; points behind are rejected.</summary>
    public bool TryProject(Vector3 world, float aspect, out Vector2 viewport)
    {
        CheckAspect(aspect);
        var delta = world - Eye;
        float depth = Vector3.Dot(delta, Forward);
        viewport = default;
        if (depth <= 1e-6f || !float.IsFinite(delta.LengthSquared())) return false;
        float span = 2 * depth * MathF.Tan(VerticalFov * MathF.PI / 360);
        viewport = new Vector2(.5f + Vector3.Dot(delta, Right) / (span * aspect),
            .5f - Vector3.Dot(delta, Up) / span);
        return true;
    }

    private static void CheckAngle(float angle)
    {
        if (!(angle > 0 && angle < 180)) throw new ArgumentOutOfRangeException(nameof(angle));
    }

    private static void CheckAspect(float aspect)
    {
        if (!(aspect > 0) || !float.IsFinite(aspect)) throw new ArgumentOutOfRangeException(nameof(aspect));
    }
}
