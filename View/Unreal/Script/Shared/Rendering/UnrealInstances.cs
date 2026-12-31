using System.Numerics;
using UnrealSharp.CoreUObject;
using UnrealSharp.Engine;

namespace ManagedPalUnreal.Rendering;

public static class UnrealInstances
{
    // Canonical axes (x,y,z) become (z,-x,y). Quaternion axes also
    // change sign under the reflection, while scale is only permuted.
    public static void SetTransform(USceneComponent component, Matrix4x4 transform)
    {
        if (!Matrix4x4.Decompose(transform, out var scale, out var q, out var p))
            throw new InvalidOperationException("Cannot represent an affine transform as an FTransform");
        var local = new FTransform(new FQuat(-q.Z, q.X, -q.Y, q.W), new FVector(p.Z, -p.X, p.Y),
            new FVector(scale.Z, scale.X, scale.Y));
        component.SetRelativeTransform(local, false, out _, true);
    }
}
