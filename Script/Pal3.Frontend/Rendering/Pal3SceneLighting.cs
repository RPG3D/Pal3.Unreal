using Engine.Core.Implementation;
using Pal3.Runtime;
using Pal3.Core.DataReader.Lgt;
using Pal3.Core.DataReader.Scn;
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

        var data = Pal3SceneLightingData.Create(lights, scene);
        int count = data.Count;
        const float cm = 100f;
        for (int i = 0; i < count; ++i)
        {
            var light = data.Lights[i];
            var position = SceneCoordinates.ToUePosition(light.Position);
            MaterialLibrary.SetVectorParameterValue(collection, new($"Pos{i}"),
                new((float)position.X, (float)position.Y, (float)position.Z, light.Outer * cm));
            MaterialLibrary.SetVectorParameterValue(collection, new($"Light{i}"),
                new(light.Color.X, light.Color.Y, light.Color.Z, light.Inner * cm));
            var origin = SceneCoordinates.ToUePosition(light.PropPosition);
            MaterialLibrary.SetVectorParameterValue(collection, new($"PropPos{i}"),
                new((float)origin.X, (float)origin.Y, (float)origin.Z, light.DecayConstant));
            MaterialLibrary.SetVectorParameterValue(collection, new($"PropFlags{i}"),
                new(light.UseDiffuse ? 1 : 0, light.UseAmbient ? 1 : 0, light.LinearDecay / cm,
                    light.QuadraticDecay / (cm * cm)));
        }
        float emission = data.PropEmission;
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
