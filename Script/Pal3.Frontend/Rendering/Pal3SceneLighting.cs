using Engine.Core.Implementation;
using Engine.Extensions;
using Pal3.Core.DataReader.Lgt;
using Pal3.Core.DataReader.Scn;
using Pal3.Core.Primitives;
using Pal3.Game.Constants;
using UnrealSharp.CoreUObject;
using UnrealSharp.Engine;

namespace Pal3.Game;

/// <summary>Translate GameBox light data once per scene, shared by all PAL3 material instances.</summary>
internal static class Pal3SceneLighting
{
    public static void Upload(ReadOnlySpan<LightNode> lights, ScnSceneInfo scene)
    {
        const string path = "/Game/PAL3/MPC_Pal3Lighting.MPC_Pal3Lighting";
        var collection = UObject.StaticLoadObject<UMaterialParameterCollection>(path);
        if (collection == null)
            throw new InvalidOperationException($"Missing PAL3 lighting collection {path}");

        int count = Math.Min(LightingConstants.VertexLightCapacity, lights.Length);
        for (int i = 0; i < count; ++i)
        {
            ref readonly LightNode light = ref lights[i];
            var m = light.GameBoxWorldMatrix;
            var position = SceneCoordinates.ToUePosition(new GameBoxVector3(m.Tx, m.Ty, m.Tz).ToEnginePosition());
            const float cmPerUnit = 100f / UnrealPrimitivesConvertor.GameBoxUnitToEngineUnit;
            // GameBox stores effectively infinite ranges as sqrt(FLT_MAX).
            float outer = light.FarEnd is > 0 and < 1e18f ? light.FarEnd * cmPerUnit : 0;
            float inner = outer > 0 ? Math.Clamp(light.FarStart * cmPerUnit, 0, outer) : 0;
            var c = light.LightColor;
            MaterialLibrary.SetVectorParameterValue(collection, new($"Pos{i}"),
                new((float)position.X, (float)position.Y, (float)position.Z, outer));
            MaterialLibrary.SetVectorParameterValue(collection, new($"Light{i}"), new(c.R, c.G, c.B, inner));

            // CVD uses a separate directional-light position and 1/(a0 + a1*d + a2*d^2).
            var origin = light.LightType == GameBoxLightType.Directional
                ? SceneCoordinates.ToUePosition(new GameBoxVector3(m.Yx * 100000, m.Yy * 100000, m.Yz * 100000).ToEnginePosition())
                : position;
            float inverseRadius = light.DecayRadius > 0 ? 1 / (cmPerUnit * light.DecayRadius) : 0;
            float linear = light.LightDecayType == GameBoxLightDecayType.Distance ? inverseRadius : 0;
            float quadratic = light.LightDecayType == GameBoxLightDecayType.Square ? inverseRadius * inverseRadius : 0;
            float constant = linear + quadratic > 0 ? 0.01f : 1;
            MaterialLibrary.SetVectorParameterValue(collection, new($"PropPos{i}"),
                new((float)origin.X, (float)origin.Y, (float)origin.Z, constant));
            MaterialLibrary.SetVectorParameterValue(collection, new($"PropFlags{i}"),
                new(light.UseDiffuse ? 1 : 0, light.UseAmbient ? 1 : 0, linear, quadratic));
        }
        float emission = LightingConstants.GetPropEmission(scene);
        // The count also invalidates every unused slot after switching to a smaller scene.
        MaterialLibrary.SetVectorParameterValue(collection, new("Scene"), new(count, emission, 0, 0));
    }

    public static void ConfigureCamera(UCameraComponent camera)
    {
        // The material already converts the original display-space result to linear.
        // Keep the neutral display transform scoped to this game's camera.
        string platform = UGameplayStatics.PlatformName;
        float gain = UnrealSharp.SharpDemo.UProjectStorageLibrary.GetEngineConfigFloat(
            "Pal3.Lighting", $"{platform}SceneBrightness", 1f);
        var display = camera.PostProcessSettings;
        display.Override_ToneCurveAmount = true;
        display.ToneCurveAmount = 0;
        display.Override_ExpandGamut = true;
        display.ExpandGamut = 0;
        display.Override_BlueCorrection = true;
        display.BlueCorrection = 0;
        display.Override_AutoExposureMethod = true;
        display.MeteringMode = EAutoExposureMethod.AEM_Manual;
        display.Override_AutoExposureApplyPhysicalCameraExposure = true;
        display.ApplyPhysicalCameraExposure = false;
        display.Override_AutoExposureBias = true;
        display.ExposureCompensation = float.IsFinite(gain) && gain > 0 ? MathF.Log2(gain) : 0;
        display.Override_LocalExposureHighlightContrastScale = true;
        display.HighlightContrast = 1;
        display.Override_LocalExposureShadowContrastScale = true;
        display.ShadowContrast = 1;
        display.Override_VignetteIntensity = true;
        display.VignetteIntensity = 0;
        camera.PostProcessSettings = display;
        camera.PostProcessBlendWeight = 1;
    }
}
