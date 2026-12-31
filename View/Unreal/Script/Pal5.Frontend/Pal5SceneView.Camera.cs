namespace ManagedPalUnreal;

using Pal5.Core.Game;

internal sealed partial class Pal5SceneView
{
    public Pal5FollowCamera FollowCamera { get; } = new();
    public void ResetCameraArm() => FollowCamera.ResetCameraArm();
    public float CameraArm => FollowCamera.CameraArm;
    public float ClearArm => FollowCamera.ClearArm;
}
