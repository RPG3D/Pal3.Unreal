using UnrealSharp.Core;
using UnrealSharp.CoreUObject;
using UnrealSharp.Engine;
using Pal5.Core.Formats;
using Pal5.Core.Game;
using System.Numerics;

namespace ManagedSharpDemo;

internal static class Pal5SurfaceMaterial
{
    private static readonly FName Diffuse = new("Diffuse");
    private static readonly FName AmbientParameter = new("Ambient");

    /// <summary>Per-map ambient term applied to newly created lit materials.</summary>
    public static float Ambient { get; set; } = 0.45f;

    public static UMaterialInstanceDynamic Create(string variant, UTexture2D? diffuse,
        UTexture2D? normal = null, float? ambientOverride = null)
    {
        // Lit + constant ambient was A/B'd on map7 (outdoor) and map52 (cave)
        // against the unlit baseline; enable by default, PAL5_LIT=0 opts out.
        bool lit = Environment.GetEnvironmentVariable("PAL5_LIT") != "0";
        string name = variant switch
        {
            "actor" => "M_Pal5Actor",
            "actorEdge" => "M_Pal5ActorEdge",
            "sky" => "M_Pal5Sky",
            "beam" => "M_Pal5Beam",
            "titleFlow" => "M_Pal5TitleFlow",
            "titleScan" => "M_Pal5TitleScan",
            "falls" => "M_Pal5Falls",
            "spray" => "M_Pal5Spray",
            "tree" => "M_Pal5Tree",
            "masked" => lit
                ? (normal != null ? "M_Pal5MaskedLitNormal" : "M_Pal5MaskedLit")
                : "M_Pal5Masked",
            "translucent" => "M_Pal5Trans",
            "effect" => "M_Pal5Effect",
            "effectAlpha" => "M_Pal5EffectAlpha",
            _ => lit
                ? (normal != null ? "M_Pal5SurfaceLitNormal" : "M_Pal5SurfaceLit")
                : "M_Pal5Surface",
        };
        bool forcePal4 = Environment.GetEnvironmentVariable("PAL5_PAL4_MATERIALS") == "1";
        UMaterialInterface? parent = forcePal4
            ? null
            : UObject.StaticLoadObject<UMaterialInterface>($"/Game/PAL5/Materials/{name}.{name}");
        if (parent == null)
        {
            // Until the PAL5 material assets are generated, fall back to the
            // PAL4 RenderWare surface family so geometry remains visible.
            string fallback = variant switch
            {
                "sky" => "M_Pal4Surface_Sky",
                "masked" or "tree" => "M_Pal4Surface_Masked",
                "translucent" or "titleFlow" or "titleScan" or "falls" or "spray" or "beam" => "M_Pal4Surface_Trans",
                "effect" => "M_Pal4Effect",
                "effectAlpha" => "M_Pal4Effect_Alpha",
                _ => "M_Pal4Surface",
            };
            parent = UObject.StaticLoadObject<UMaterialInterface>($"/Game/PAL4/Materials/{fallback}.{fallback}");
        }

        if (parent == null)
        {
            throw new InvalidOperationException($"Cannot load PAL5 material '{name}'.");
        }

        UMaterialInstanceDynamic material = MaterialLibrary.CreateDynamicMaterialInstance(parent)
            ?? throw new InvalidOperationException($"Cannot create PAL5 material '{name}'.");
        if (diffuse != null) material.SetTextureParameterValue(Diffuse, diffuse);
        if (normal != null) material.SetTextureParameterValue(new FName("NormalMap"), normal);
        if (name.Contains("Lit", StringComparison.Ordinal))
            material.SetScalarParameterValue(AmbientParameter, ambientOverride ?? Ambient);
        return material;
    }

    public static UMaterialInstanceDynamic? CreateWaterPlane(Pal5WaterPlane plane, UTexture2D? waves)
    {
        const string path = "/Game/PAL5/Materials/M_Pal5Water.M_Pal5Water";
        UMaterialInterface? parent = UObject.StaticLoadObject<UMaterialInterface>(path);
        if (parent == null) return null;
        UMaterialInstanceDynamic? material = MaterialLibrary.CreateDynamicMaterialInstance(parent);
        if (material == null) return null;
        if (waves != null) material.SetTextureParameterValue(new FName("Waves"), waves);
        material.SetVectorParameterValue(new FName("WaveParams"),
            new FLinearColor(plane.WaveScroll, plane.Crest, waves == null ? 0f : 1f, 1f));
        material.SetVectorParameterValue(new FName("WaveColor"),
            new FLinearColor(plane.WaveColor.X, plane.WaveColor.Y, plane.WaveColor.Z, 1f));
        material.SetScalarParameterValue(new FName("TransScale"), MathF.Max(plane.TransScale, 0f));
        material.SetVectorParameterValue(new FName("WaterTint"),
            new FLinearColor(plane.Color.X, plane.Color.Y, plane.Color.Z, 1f));
        return material;
    }

    /// <summary>
    /// Terrain splat material: samples the four patch layer textures and the
    /// .alp weight map instead of a pre-baked 128px composite, restoring the
    /// original 512px terrain detail at the cost of four samples per pixel.
    /// </summary>
    public static UMaterialInstanceDynamic? CreateTerrainSplat(
        IReadOnlyList<UTexture2D?> layers, UTexture2D weightMap, Vector3 ambient, Vector3 fill,
        float directStrength, Vector3 sunColor)
    {
        UMaterialInterface? parent = UObject.StaticLoadObject<UMaterialInterface>(
            "/Game/PAL5/Materials/M_Pal5TerrainSplat.M_Pal5TerrainSplat");
        if (parent == null) return null;
        UMaterialInstanceDynamic material = MaterialLibrary.CreateDynamicMaterialInstance(parent)
            ?? throw new InvalidOperationException("Cannot create PAL5 terrain splat material.");
        for (int i = 0; i < 4; i++)
        {
            if (i >= layers.Count || layers[i] == null) continue;
            material.SetTextureParameterValue(new FName("Layer" + i), layers[i]!);
        }

        material.SetTextureParameterValue(new FName("WeightMap"), weightMap);
        material.SetVectorParameterValue(new FName("TerrainSun"),
            new FLinearColor(sunColor.X * directStrength, sunColor.Y * directStrength, sunColor.Z * directStrength, 1f));
        ApplySceneLight(material, ambient, fill);
        return material;
    }

    public static void ApplySkinLighting(UMaterialInstanceDynamic material, Pal5Scene map,
        uint color, Pal5DffSurface surface, bool normal)
    {
        Vector3 sun = (map.Env?.SunColor ?? Vector3.One) * Math.Clamp(map.Info?.DLit ?? 0.6f, 0f, 2f);
        Vector3 toSun = -(map.Env?.SunRay ?? -Vector3.UnitY);
        Vector3 projected = -(map.Env?.ShadowRay ?? -Vector3.UnitY);
        // Tagged parts use RW RGBA. Other skinned MatFX draws use ENV RGB
        // without multiplying by the terrain ambient (retail draw 137717695).
        Vector3 floor = surface.MaterialFloor
            ? new Vector3(color & 255, (color >> 8) & 255, (color >> 16) & 255) / 255f
            : map.Env?.Ambient ?? Vector3.One;
        material.SetVectorParameterValue(new FName("ActorFloor"), new FLinearColor(floor.X, floor.Y, floor.Z, 1));
        material.SetVectorParameterValue(new FName("SunRGB"), new FLinearColor(sun.X, sun.Y, sun.Z, 1));
        material.SetVectorParameterValue(new FName("ToSun"), new FLinearColor(toSun.Z, -toSun.X, toSun.Y, 0));
        material.SetVectorParameterValue(new FName("ToShadowLight"),
            new FLinearColor(projected.Z, -projected.X, projected.Y, 0));
        material.SetVectorParameterValue(new FName("ActorGloss"), new FLinearColor(
            normal ? surface.Specular : 0, surface.Exponent, normal ? 1 : 0, surface.AlphaSpecular ? 1 : 0));
        float alphaCut = surface.AlphaIsSpecularOnly ? -1f : surface.SoftEdge ? 250f / 255 : 200f / 255;
        material.SetScalarParameterValue(new FName("AlphaCut"), alphaCut);
        ApplyDistanceFog(material, map);
    }

    public static void ApplySceneLight(UMaterialInterface material, Vector3 ambient, Vector3 fill)
    {
        if (material is not UMaterialInstanceDynamic mid) return;
        // Approximate the retail display-space product in UE's linear lighting.
        mid.SetScalarParameterValue(AmbientParameter, 1f);
        mid.SetVectorParameterValue(new FName("SceneAmbient"),
            new FLinearColor(ambient.X * ambient.X, ambient.Y * ambient.Y, ambient.Z * ambient.Z, 1f));
        mid.SetVectorParameterValue(new FName("SceneFill"), new FLinearColor(fill.X, fill.Y, fill.Z, 1f));
    }

    public static void ApplyDistanceFog(UMaterialInterface material, Pal5Scene? scene)
    {
        if (material is not UMaterialInstanceDynamic mid || scene?.Info?.UseFog != 0 ||
            scene.Env is not { } env || scene.FogRange is not { } range ||
            Environment.GetEnvironmentVariable("PAL5_DISABLE_FOG") == "1") return;
        mid.SetVectorParameterValue(new FName("PropFog"),
            new FLinearColor(env.FogColor.X, env.FogColor.Y, env.FogColor.Z, 1));
        mid.SetVectorParameterValue(new FName("FogSpan"), new FLinearColor(range.Start, 1f / (range.End - range.Start), 0, 0));
    }

    public static UMaterialInstanceDynamic? CreateGrass(UTexture2D diffuse, float shade, float sunGain, bool edge)
    {
        string name = edge ? "M_Pal5GrassEdge" : "M_Pal5Grass";
        UMaterialInterface? parent = UObject.StaticLoadObject<UMaterialInterface>($"/Game/PAL5/Materials/{name}.{name}");
        if (parent == null) return null;
        UMaterialInstanceDynamic material = MaterialLibrary.CreateDynamicMaterialInstance(parent)
            ?? throw new InvalidOperationException("Cannot create PAL5 grass material.");
        material.SetTextureParameterValue(Diffuse, diffuse);
        material.SetScalarParameterValue(new FName("Shade"), shade);
        material.SetScalarParameterValue(new FName("SunGain"), sunGain);
        return material;
    }
}
