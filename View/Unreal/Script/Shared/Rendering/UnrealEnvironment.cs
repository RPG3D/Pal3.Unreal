using UnrealSharp;
using Pal.Rendering;
using UnrealSharp.CoreUObject;
using UnrealSharp.Engine;

namespace ManagedPalUnreal.Rendering;

public static class UnrealEnvironment
{
    public static void ApplyFog(ref AExponentialHeightFog? actor, SceneFog fog, float units = 1)
    {
        if (actor != null && !actor.IsValid()) actor = null;
        if (actor == null && fog.Target == FogTarget.Scene)
            actor = UObject.SpawnActor(actorType: new TSubclassOf<AExponentialHeightFog>(typeof(AExponentialHeightFog)),
                spawnTransform: default, spawnMethod: ESpawnActorCollisionHandlingMethod.AlwaysSpawn);
        if (actor?.Component is { } component) ApplyFog(component, fog, units);
    }

    public static void ReleaseFog(ref AExponentialHeightFog? actor)
    {
        if (actor != null && actor.IsValid()) actor.DestroyActor();
        actor = null;
    }

    private static void ApplyFog(UExponentialHeightFogComponent component, SceneFog fog, float units)
    {
        if (fog.Target != FogTarget.Scene)
        {
            component.FogDensity = 0;
            return;
        }
        component.FogHeightFalloff = 0;
        component.StartDistance = fog.Start * units;
        // UE height fog approximates the linear ramp over the source span.
        component.FogDensity = Math.Max(.00001f, (fog.Density > 0 ? fog.Density : 1.2f * fog.InverseSpan) / units);
        var color = fog.LinearColor;
        component.FogInscatteringColor = new FLinearColor(color.X, color.Y, color.Z, 1);
    }
}
