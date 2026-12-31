using Pal.Rendering;
using UnrealSharp.CoreUObject;
using UnrealSharp.Engine;

namespace ManagedPalUnreal.Rendering;

public static class UnrealCamera
{
    // UE stores a horizontal angle at the lens reference aspect. MaintainYFOV
    // keeps the vertical angle stable even when a paused viewport resizes.
    public static void Configure(UCameraComponent lens, float verticalFov)
    {
        lens.OverrideAspectRatioAxisConstraint = true;
        lens.AspectRatioAxisConstraint = EAspectRatioAxisConstraint.AspectRatio_MaintainYFOV;
        lens.AspectRatio = CameraFrame.Wide;
        SetLens(lens, verticalFov);
    }

    public static float ViewportAspect()
    {
        var size = UnrealSharp.UMG.UWidgetLayoutLibrary.ViewportSize;
        return CameraFrame.Aspect(size.X, size.Y);
    }

    public static float? ViewportHorizontalFov(UCameraComponent? lens) => lens == null ? null :
        CameraFrame.ToHorizontal(CameraFrame.ToVertical(lens.FieldOfView, lens.AspectRatio), ViewportAspect());

    public static void Apply(AActor actor, UCameraComponent? lens, in CameraFrame frame,
        float units = 1f)
    {
        var p = frame.Eye * units;
        var f = frame.Forward;
        actor.SetActorLocation(new FVector(p.Z, -p.X, p.Y));
        var rotation = new FRotator(new FVector(f.Z, -f.X, f.Y)) { Roll = frame.Roll };
        if (f.X * f.X + f.Z * f.Z < 1e-8f)
        {
            rotation.Yaw = Math.Atan2(-frame.Right.Z, -frame.Right.X) * 180 / Math.PI;
            rotation.Roll = 0;
        }
        actor.SetActorRotation(rotation);
        if (lens != null) SetLens(lens, frame.VerticalFov);
    }

    public static void SetLens(UCameraComponent lens, float verticalFov)
    {
        float horizontalFov = CameraFrame.ToHorizontal(verticalFov, CameraFrame.Wide);
        if (Math.Abs(lens.FieldOfView - horizontalFov) >= .001f) lens.FieldOfView = horizontalFov;
    }
}
