using System.Numerics;

namespace Pal.Rendering;

/// <summary>Where the game expects distance fog. An adapter without a scene
/// fog pass may implement the same range in its surface shaders.</summary>
public enum FogTarget { None, Surface, Scene }

public readonly record struct SceneFog
{
    public FogTarget Target { get; }
    public Vector3 Color { get; }
    public float Start { get; }
    public float End { get; }
    public float Density { get; }
    public bool Enabled => Target != FogTarget.None;
    public float InverseSpan => Enabled ? 1f / (End - Start) : 0;
    public Vector3 LinearColor => new(MathF.Pow(Color.X, 2.2f), MathF.Pow(Color.Y, 2.2f), MathF.Pow(Color.Z, 2.2f));

    private SceneFog(FogTarget target, Vector3 color, float start, float end, float density) =>
        (Target, Color, Start, End, Density) = (target, Vector3.Clamp(color, Vector3.Zero, Vector3.One), start, end, density);

    public static SceneFog Create(FogTarget target, Vector3 color, float start, float end, float density = 0)
    {
        if (target == FogTarget.None || !(start >= 0 && end > start) || !float.IsFinite(end) ||
            !float.IsFinite(color.LengthSquared()) || !float.IsFinite(density)) return default;
        return new SceneFog(target, color, start, end, Math.Max(0, density));
    }

    public float Coverage(float depth)
    {
        if (!Enabled || depth <= Start) return 0;
        return Density > 0 ? 1 - MathF.Exp(-(depth - Start) * Density)
            : Math.Clamp((depth - Start) * InverseSpan, 0, 1);
    }
}

/// <summary>Canonical Y-up scene inputs. Light and shadow projection may use
/// different directions. No engine objects or resource lifetimes live here.</summary>
public sealed record SceneEnvironment(
    Vector3 DirectRay, Vector3 ShadowRay, Vector3 ShadowRight, Vector3 ShadowUp,
    Vector3 SunColor, float DirectStrength, Vector3 Ambient, Vector3 Fill,
    SceneFog Fog, string Sky, float SkyHeight)
{
    public Vector3 SunLight => SunColor * DirectStrength;
    public Vector3 SkyOffset(Vector3 min, Vector3 max) => Vector3.UnitY * SkyHeight - (min + max) * .5f;
}
