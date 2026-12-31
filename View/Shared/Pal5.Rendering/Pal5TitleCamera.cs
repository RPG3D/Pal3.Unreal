using System.Globalization;
using System.Numerics;
using System.Text.Json;
using Pal.Rendering;

namespace Pal5.Rendering;

public readonly struct Pal5TitleCamera
{
    public CameraFrame Frame { get; }
    public float Near { get; }
    public float HorizontalFov { get; }

    private Pal5TitleCamera(CameraFrame frame, float near, float horizontalFov) =>
        (Frame, Near, HorizontalFov) = (frame, near, horizontalFov);

    public static Pal5TitleCamera Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        static Vector3 Read(JsonElement e) => new(e[0].GetSingle(), e[1].GetSingle(), e[2].GetSingle());
        var eye = Read(root.GetProperty("eye"));
        var forward = Read(root.GetProperty("forward"));
        if (!(forward.LengthSquared() > 1e-8f)) throw new InvalidDataException("Empty camera direction");
        var target = eye + Vector3.Normalize(forward) * 1000;
        float fov = root.GetProperty("fovX").GetSingle();
        float near = root.TryGetProperty("nearPlaneDistance", out var n) ? n.GetSingle() : 1f;
        if (!float.IsFinite(near) || near <= 0) throw new InvalidDataException("Invalid near clip distance");
        var frame = Pal5CameraRig.Authored(eye, target, fov);
        if (root.TryGetProperty("right", out var right))
        {
            var axis = Read(right);
            float roll = MathF.Atan2(-Vector3.Dot(axis, frame.Up), Vector3.Dot(axis, frame.Right)) * (180 / MathF.PI);
            frame = Pal5CameraRig.Authored(eye, target, fov, roll);
        }
        return new Pal5TitleCamera(frame, near, fov);
    }

    public static bool TryOverride(string? text, out Vector3 eye, out Vector3 target)
    {
        eye = target = default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var parts = text.Split(',');
        if (parts.Length != 6) return false;
        Span<float> v = stackalloc float[6];
        for (int i = 0; i < v.Length; i++)
            if (!float.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out v[i]) ||
                !float.IsFinite(v[i])) return false;
        eye = new Vector3(v[0], v[1], v[2]);
        target = new Vector3(v[3], v[4], v[5]);
        return Vector3.DistanceSquared(eye, target) > 1e-8f;
    }
}
