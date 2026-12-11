using UnrealSharp.Core;
using UnrealSharp.CoreUObject;
using UnrealSharp.Engine;
using Pal5.Core.Formats;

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
            "sky" => "M_Pal5Sky",
            "masked" => lit ? "M_Pal5MaskedLit" : "M_Pal5Masked",
            "translucent" => "M_Pal5Trans",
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
                "masked" => "M_Pal4Surface_Masked",
                "translucent" => "M_Pal4Surface_Trans",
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
        if (waves != null)
        {
            material.SetTextureParameterValue(new FName("Waves"), waves);
            material.SetScalarParameterValue(new FName("WaveWeight"), 1f);
        }
        material.SetScalarParameterValue(new FName("WaveScroll"), plane.WaveScroll);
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
        IReadOnlyList<UTexture2D?> layers, UTexture2D weightMap, float? ambientOverride = null)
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
        material.SetScalarParameterValue(AmbientParameter, ambientOverride ?? Ambient);
        return material;
    }

    /// <summary>
    /// Retail grass shading: unlit <c>grass * max(lightMap.r, 0.2) * ambColor</c>
    /// (grass.psh). The light map is sampled with the grass mesh's second UV
    /// (world/320), matching the original's terrain lookup per tuft.
    /// </summary>
    public static UMaterialInstanceDynamic? CreateGrass(
        UTexture2D diffuse, UTexture2D? lightMap, FLinearColor ambientColor)
    {
        UMaterialInterface? parent = UObject.StaticLoadObject<UMaterialInterface>(
            "/Game/PAL5/Materials/M_Pal5Grass.M_Pal5Grass");
        if (parent == null) return null;
        UMaterialInstanceDynamic material = MaterialLibrary.CreateDynamicMaterialInstance(parent)
            ?? throw new InvalidOperationException("Cannot create PAL5 grass material.");
        material.SetTextureParameterValue(Diffuse, diffuse);
        if (lightMap != null) material.SetTextureParameterValue(new FName("LightMap"), lightMap);
        material.SetVectorParameterValue(new FName("AmbientColor"), ambientColor);
        return material;
    }
}
