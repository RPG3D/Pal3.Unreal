namespace Pal4.Core.Formats;

using System;
using System.Numerics;

/// <summary>PAL4 effect transforms before the frontend's PAL4-to-UE axis conversion.</summary>
public static class Pal4EffectTransforms
{
    public static Matrix4x4 Placement(Vector3 rotationDegrees, float scale)
    {
        Vector3 r = rotationDegrees * (MathF.PI / 180f);
        // GOB applies local Z, Y, X in column-vector notation. System.Numerics
        // uses row vectors, so transpose/reverse that product: X * Y * Z.
        // X=Z=180 is common in Liu's gates and cannot be reduced to the saved Y.
        return Matrix4x4.CreateScale(scale) * Matrix4x4.CreateRotationX(r.X) *
            Matrix4x4.CreateRotationY(r.Y) * Matrix4x4.CreateRotationZ(r.Z);
    }

    public static Matrix4x4 Local(Pal4EffectPose pose)
    {
        Vector3 r = pose.Rotation * (MathF.PI / 180f);
        // The native EFT matrix rotates before applying its non-uniform scale.
        // Reversing these makes a gate's stretched spiral tumble as an ellipse.
        // Verified against the D3D9 matrices of H_M04_B, not just a round fixture.
        return Matrix4x4.CreateFromYawPitchRoll(r.Y, r.X, r.Z) *
            Matrix4x4.CreateScale(pose.Scale) *
            Matrix4x4.CreateTranslation(pose.Position);
    }

    // EffectObject parents use the existing scale-before-rotation convention.
    // Starting a delayed child must not change a parent's static basis.
    public static Matrix4x4 Parent(Pal4EffectPose pose)
    {
        Vector3 r = pose.Rotation * (MathF.PI / 180f);
        return Matrix4x4.CreateScale(pose.Scale) *
            Matrix4x4.CreateFromYawPitchRoll(r.Y, r.X, r.Z) *
            Matrix4x4.CreateTranslation(pose.Position);
    }

    public static Matrix4x4 Object(Pal4EffectObject definition, Pal4EffectPose pose,
        Vector3 placementRotation, float placementScale, Matrix4x4? parentTransform = null)
    {
        return Local(pose) * (parentTransform ?? definition.ParentTransform) *
            Placement(placementRotation, placementScale);
    }
}
