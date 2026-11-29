using Pal4.Core.Formats;
using UnrealSharp.Core;
using UnrealSharp.CoreUObject;
using UnrealSharp.Engine;

namespace ManagedSharpDemo;

internal static class Pal4SurfaceMaterial
{
    private static readonly FName Diffuse = new("Diffuse");
    private static readonly FName Lightmap = new("Lightmap");
    private static readonly FName LightmapEnabled = new("LightmapEnabled");
    private static readonly FName LightmapIntensity = new("LightmapIntensity");
    private static readonly FName LightmapTint = new("LightmapTint");

    public static UMaterialInstanceDynamic Create(bool masked, UTexture2D? diffuse, UTexture2D? lightmap = null,
        BspLightmapSettings lighting = default)
    {
        string name = masked ? "M_Pal4Surface_Masked" : "M_Pal4Surface";
        UMaterialInterface parent = UObject.StaticLoadObject<UMaterialInterface>($"/Game/PAL4/Materials/{name}.{name}")
            ?? throw new InvalidOperationException($"Cannot load PAL4 material '{name}'.");
        UMaterialInstanceDynamic material = MaterialLibrary.CreateDynamicMaterialInstance(parent)
            ?? throw new InvalidOperationException($"Cannot create PAL4 material '{name}'.");

        if (diffuse != null) material.SetTextureParameterValue(Diffuse, diffuse);
        if (lightmap != null)
        {
            material.SetTextureParameterValue(Lightmap, lightmap);
            material.SetScalarParameterValue(LightmapEnabled, 1);
            material.SetScalarParameterValue(LightmapIntensity, Math.Max(0, lighting.Intensity));
            var tint = lighting.Tint;
            material.SetVectorParameterValue(LightmapTint, new FLinearColor(tint.X, tint.Y, tint.Z, 1));
        }
        return material;
    }
}
