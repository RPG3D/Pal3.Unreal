using System;
using System.Globalization;
using System.Numerics;
using Pal3.Core;
using Pal3.Core.Contract.Constants;
using Pal3.Core.Contract.Enums;
using Pal3.Core.DataReader.Lgt;
using Pal3.Core.DataReader.Scn;
using Pal3.Core.Primitives;
using Pal3.Runtime.Navigation;

namespace Pal3.Runtime;

/// <summary>
/// Match the PAL3 material collection used by Unreal: 0 Sprite, 1 Baked
/// lightmap, 2 Actor (MV3/MSH), 3 static Geometry (POL), 4 animated Prop (CVD).
/// </summary>
public enum Pal3LightingMode
{
    Sprite = 0,
    Baked = 1,
    Actor = 2,
    Geometry = 3,
    Prop = 4,
}

public static class Pal3LightingRules
{
    public const int VertexLightCapacity = 16;

    // Original TOON material multiplies the baked shadow texture by 1.5 * 1.333.
    public const float LightmapScale = 2f;

    public static bool IsNightScene(ScnSceneInfo scene, Pal3Profile profile)
    {
        if (scene.LightMap == 1) return true;
        if (!profile.IsPal3A) return false;
        return scene.SceneName.EndsWith("y", StringComparison.OrdinalIgnoreCase) ||
               scene.CityName.Equals("q11", StringComparison.OrdinalIgnoreCase);
    }

    // OpenPAL3 keeps CVD material emission in three dungeons even at night.
    public static float GetPropEmission(ScnSceneInfo scene)
    {
        string city = (scene.CityName ?? "").ToLowerInvariant();
        return scene.LightMap == 1 && city is not ("m19" or "m20" or "m25")
            ? 0f
            : 0.7f;
    }
}

/// <summary>One LGT node translated to canonical SceneUnits coordinates (Y-up metres).</summary>
public readonly struct Pal3LightSource
{
    public Vector3 Position { get; init; }
    public Vector3 Color { get; init; }
    public float Inner { get; init; }
    public float Outer { get; init; }
    public bool UseDiffuse { get; init; }
    public bool UseAmbient { get; init; }
    public Vector3 PropPosition { get; init; }
    public float DecayConstant { get; init; }
    public float LinearDecay { get; init; }
    public float QuadraticDecay { get; init; }
}

/// <summary>
/// Scene lighting uploaded once per scene and shared by all PAL3 materials.
/// The CPU evaluation mirrors the Unreal vertex-lighting material collection
/// (MPC_Pal3Lighting) so Godot/Unity shaders can consume the same data directly.
/// </summary>
public sealed class Pal3SceneLightingData
{
    public static readonly Pal3SceneLightingData Neutral =
        new(Array.Empty<Pal3LightSource>(), 0f, false);

    public Pal3LightSource[] Lights { get; }
    public float PropEmission { get; }
    public bool HasLightData { get; }
    public int Count => Math.Min(Lights.Length, Pal3LightingRules.VertexLightCapacity);

    public Pal3SceneLightingData(Pal3LightSource[] lights, float propEmission, bool hasLightData)
    {
        Lights = lights ?? Array.Empty<Pal3LightSource>();
        PropEmission = propEmission;
        HasLightData = hasLightData;
    }

    public static Pal3SceneLightingData Create(LgtFile? lgt, ScnSceneInfo scene) =>
        lgt == null
            ? new Pal3SceneLightingData(Array.Empty<Pal3LightSource>(), Pal3LightingRules.GetPropEmission(scene), false)
            : Create(lgt.LightNodes, scene);

    public static Pal3SceneLightingData Create(ReadOnlySpan<LightNode> nodes, ScnSceneInfo scene)
    {
        int count = Math.Min(nodes.Length, Pal3LightingRules.VertexLightCapacity);
        var lights = new Pal3LightSource[count];
        for (int i = 0; i < count; i++)
        {
            ref readonly LightNode node = ref nodes[i];
            var m = node.GameBoxWorldMatrix;
            Vector3 position = SceneUnits.FromGameBox(m.Tx, m.Ty, m.Tz);
            // GameBox stores effectively infinite ranges as sqrt(FLT_MAX).
            float outer = node.FarEnd is > 0f and < 1e18f
                ? SceneUnits.FromGameBoxDistance(node.FarEnd)
                : 0f;
            float inner = outer > 0f
                ? Math.Clamp(SceneUnits.FromGameBoxDistance(node.FarStart), 0f, outer)
                : 0f;
            Vector3 origin = node.LightType == GameBoxLightType.Directional
                ? SceneUnits.FromGameBox(m.Yx * 100000f, m.Yy * 100000f, m.Yz * 100000f)
                : position;
            float radius = node.DecayRadius > 0f
                ? node.DecayRadius / SceneUnits.UnitsPerMetre
                : 0f;
            float inverseRadius = radius > 0f ? 1f / radius : 0f;
            float linear = node.LightDecayType == GameBoxLightDecayType.Distance ? inverseRadius : 0f;
            float quadratic = node.LightDecayType == GameBoxLightDecayType.Square
                ? inverseRadius * inverseRadius
                : 0f;
            float constant = linear + quadratic > 0f ? 0.01f : 1f;
            lights[i] = new Pal3LightSource
            {
                Position = position,
                Color = new Vector3(node.LightColor.R, node.LightColor.G, node.LightColor.B),
                Inner = inner,
                Outer = outer,
                UseDiffuse = node.UseDiffuse,
                UseAmbient = node.UseAmbient,
                PropPosition = origin,
                DecayConstant = constant,
                LinearDecay = linear,
                QuadraticDecay = quadratic,
            };
        }
        return new Pal3SceneLightingData(lights, Pal3LightingRules.GetPropEmission(scene), true);
    }

    /// <summary>
    /// Geometry/Actor vertex lighting mirroring make_pal3_materials.py:
    /// nearest two lights, clamped attenuation, ambient floor 0.10 / 0.55.
    /// </summary>
    public Vector3 EvaluateVertexLighting(Pal3LightingMode mode, Vector3 worldPos, Vector3 normal)
    {
        if (mode is Pal3LightingMode.Sprite or Pal3LightingMode.Baked || !HasLightData)
            return Vector3.One;
        int count = Count;
        float best0 = 1e30f, best1 = 1e30f;
        int id0 = -1, id1 = -1;
        for (int i = 0; i < count; i++)
        {
            Vector3 d = Lights[i].Position - worldPos;
            float d2 = d.LengthSquared();
            if (d2 < best0)
            {
                best1 = best0;
                id1 = id0;
                best0 = d2;
                id0 = i;
            }
            else if (d2 < best1)
            {
                best1 = d2;
                id1 = i;
            }
        }
        float ambient = mode == Pal3LightingMode.Actor ? 0.55f : 0.10f;
        Vector3 lightSum = new(ambient, ambient, ambient);
        Accumulate(id0, best0, worldPos, normal, ref lightSum);
        Accumulate(id1, best1, worldPos, normal, ref lightSum);
        return new Vector3(Math.Clamp(lightSum.X, 0f, 1f), Math.Clamp(lightSum.Y, 0f, 1f),
            Math.Clamp(lightSum.Z, 0f, 1f));
    }

    private void Accumulate(int index, float d2, Vector3 worldPos, Vector3 normal,
        ref Vector3 lightSum)
    {
        if (index < 0) return;
        Pal3LightSource source = Lights[index];
        float dist = MathF.Sqrt(MathF.Max(d2, 1e-8f));
        Vector3 l = (source.Position - worldPos) / dist;
        float edge = MathF.Max(source.Inner, source.Outer * 0.85f);
        float att = source.Outer > 0f
            ? 1f - SmoothStep(edge, MathF.Max(edge + 0.001f, source.Outer), dist)
            : 1f;
        float ndl = Math.Clamp(Vector3.Dot(normal, l), 0f, 1f);
        lightSum += source.Color * (ndl * att);
    }

    private static float SmoothStep(float edge0, float edge1, float x)
    {
        float t = Math.Clamp((x - edge0) / (edge1 - edge0), 0f, 1f);
        return t * t * (3f - 2f * t);
    }

    /// <summary>
    /// CVD prop lighting mirroring make_pal3_materials.py Mode &gt; 3.5.
    /// Selection uses attenuated intensity at the object centre; the two
    /// strongest lights then shade the surface with GameBox material colours.
    /// </summary>
    public Vector3 EvaluatePropLighting(Vector3 worldPos, Vector3 normal, Vector3 objectCenter,
        Vector3 propDiffuse, Vector3 propAmbient, Vector3 propEmission)
    {
        int count = Count;
        float score0 = 0f, score1 = 0f;
        int chosen0 = -1, chosen1 = -1;
        for (int p = 0; p < count; p++)
        {
            Pal3LightSource light = Lights[p];
            float d = Vector3.Distance(objectCenter, light.PropPosition);
            float f = light.DecayConstant + d * (light.LinearDecay + d * light.QuadraticDecay);
            float score = (light.Color.X + light.Color.Y + light.Color.Z) *
                          (light.UseDiffuse ? 1f : 0f) / MathF.Max(f, 1f);
            if (score > score0)
            {
                score1 = score0;
                chosen1 = chosen0;
                score0 = score;
                chosen0 = p;
            }
            else if (score > score1)
            {
                score1 = score;
                chosen1 = p;
            }
        }

        Vector3 @base = 0.1f * propAmbient + PropEmission * propEmission;
        Vector3 result = Vector3.Zero;
        for (int j = 0; j < 2; j++)
        {
            int p = j == 0 ? chosen0 : chosen1;
            if (p < 0) continue;
            Pal3LightSource light = Lights[p];
            Vector3 delta = light.PropPosition - worldPos;
            float d = MathF.Max(delta.Length(), 0.0001f);
            float f = light.DecayConstant + d * (light.LinearDecay + d * light.QuadraticDecay);
            float diffuse = Math.Clamp(Vector3.Dot(normal, delta / d), 0f, 1f) *
                            (light.UseDiffuse ? 1f : 0f) / MathF.Max(f, 0.01f);
            result += @base + light.Color *
                ((light.UseAmbient ? 1f : 0f) * propAmbient + diffuse * propDiffuse);
        }
        Vector3 value = chosen0 < 0 ? @base : result;
        return new Vector3(Math.Clamp(value.X, 0f, 1f), Math.Clamp(value.Y, 0f, 1f),
            Math.Clamp(value.Z, 0f, 1f));
    }
}

/// <summary>Shared resolution of '+' scene-object effect tags.</summary>
public static class Pal3SceneEffectRules
{
    public static GraphicsEffectType GetEffectType(ScnObjectInfo info, Pal3Profile profile)
    {
        if (string.IsNullOrEmpty(info.Name) || !info.Name.StartsWith('+'))
            return GraphicsEffectType.None;
        if (!profile.IsPal3A)
        {
            if (info.Name == "+") return GraphicsEffectType.None;
            string hexName = "0" + info.Name[^1..];
            if (!int.TryParse(hexName, NumberStyles.HexNumber, CultureInfo.InvariantCulture,
                    out int effect)) return GraphicsEffectType.None;
            return (GraphicsEffectType)effect;
        }
        return (GraphicsEffectType)info.EffectModelType;
    }

    public static uint GetEffectParameter(ScnObjectInfo info, Pal3Profile profile)
    {
        if (profile.IsPal3A && info.Parameters != null && info.Parameters.Length > 5)
            return (uint)info.Parameters[5];
        return info.EffectModelType;
    }
}

/// <summary>
/// World fire dimensions in GameBox units. They match the native reference
/// profiles (Pal3.Unity NativeWorldFireProfile) and share the texture/model
/// table from EffectConstants across every view.
/// </summary>
public readonly record struct Pal3FireVisualProfile(
    FireEffectType Type,
    string TexturePathFormat,
    string ModelPath,
    EffectConstants.FireLayout Layout,
    float FlameWidthGB,
    float FlameHeightGB,
    float AnchorXGB,
    float AnchorYGB,
    float AnchorZGB,
    float FlareWidthGB,
    float FlareHeightGB,
    float FlareBottomGB)
{
    public const string FlareTextureName = "flare4.bmp";
    public bool HasFlare => FlareWidthGB > 0f;

    public Vector3 AnchorCanonical => SceneUnits.FromGameBox(AnchorXGB, AnchorYGB, AnchorZGB);

    public static bool TryCreate(Pal3Profile profile, uint effectParameter,
        out Pal3FireVisualProfile result)
    {
        result = default;
        if (effectParameter > int.MaxValue ||
            !Enum.IsDefined(typeof(FireEffectType), (int)effectParameter))
            return false;
        var type = (FireEffectType)effectParameter;
        if (!profile.Effects.FireEffectInfo.TryGetValue(type, out var info))
            return false;

        if (!profile.IsPal3A)
        {
            result = effectParameter switch
            {
                0 => Make(0, 0, 0, 100, 85, -32),
                1 => Make(0, 0, 0),
                2 => Make(0, 30, 0, 60, 50, -22),
                3 => Make(0, 0, 0),
                4 => Make(-3.4f, 10, -3.4f, 30, 25, -10),
                _ => default,
            };
            if (effectParameter > 4) return false;
        }
        else
        {
            result = effectParameter switch
            {
                0 => Make(0, 0, 0),
                1 => Make(0, 0, 0, 100, 85, -32),
                2 => Make(-3.4f, 10, -3.4f, 30, 25, -10),
                3 => Make(0, 30, 0, 60, 50, -22),
                4 => Make(0, 1, 0, 30, 25, -10),
                5 => Make(0, 1, 0, 60, 50, -22),
                _ => default,
            };
            if (effectParameter > 5) return false;
        }
        return true;

        Pal3FireVisualProfile Make(float ax, float ay, float az,
            float fw = 0, float fh = 0, float fb = 0)
        {
            float width, height;
            if (!profile.IsPal3A)
            {
                (width, height) = effectParameter switch
                {
                    0 => (40f, 50f),
                    1 => (12f, 14f),
                    2 => (12f, 20f),
                    3 => (70f, 80f),
                    _ => (8f, 8f),
                };
            }
            else
            {
                (width, height) = effectParameter switch
                {
                    0 => (70f, 80f),
                    1 => (40f, 70f),
                    2 => (8f, 8f),
                    3 => (12f, 20f),
                    4 => (8f, 8f),
                    _ => (12f, 20f),
                };
            }
            return new Pal3FireVisualProfile(type, info.TexturePathFormat, info.ModelPath,
                info.Layout, width, height, ax, ay, az, fw, fh, fb);
        }
    }
}
