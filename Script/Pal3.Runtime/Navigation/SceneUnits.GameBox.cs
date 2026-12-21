using System;
using System.Numerics;
using Pal3.Core.Primitives;

namespace Pal3.Runtime.Navigation;

/// <summary>
/// Raw game-format to canonical scene-coordinate conversions. See
/// <see cref="SceneUnits"/> for the canonical space and view-boundary contract.
/// All values returned here are canonical; engines with different native axes
/// (Godot right-handed mirror, Unreal Z-up/cm) convert only at their boundary.
/// </summary>
public static partial class SceneUnits
{
    private const float DegreesToRadians = MathF.PI / 180f;
    private const float RadiansToDegrees = 180f / MathF.PI;

    /// <summary>Canonical GameBox position from raw components: (-x/20, y/20, z/20) metres.</summary>
    public static Vector3 FromGameBox(float x, float y, float z, float scale = UnitsPerMetre)
        => new(-x / scale, y / scale, z / scale);

    /// <summary>Raw GameBox X axis converted to a canonical scalar position (metres).</summary>
    public static float FromGameBoxX(float x, float scale = UnitsPerMetre) => -x / scale;

    /// <summary>Raw GameBox Y axis converted to a canonical scalar position (metres).</summary>
    public static float FromGameBoxY(float y, float scale = UnitsPerMetre) => y / scale;

    /// <summary>Raw GameBox Z axis converted to a canonical scalar position (metres).</summary>
    public static float FromGameBoxZ(float z, float scale = UnitsPerMetre) => z / scale;

    /// <summary>Raw GameBox distance to canonical metres.</summary>
    public static float FromGameBoxDistance(float distance, float scale = UnitsPerMetre) => distance / scale;

    /// <summary>Raw GameBox normal to canonical Y-up space: (-x, y, z), not normalized.</summary>
    public static Vector3 FromGameBoxNormal(GameBoxVector3 n) => new(-n.X, n.Y, n.Z);

    /// <summary>Raw GameBox normal to canonical space, normalized (fallback +Y).</summary>
    public static Vector3 FromGameBoxUnitNormal(GameBoxVector3 n) => NormalizeOrUp(FromGameBoxNormal(n));

    /// <summary>
    /// Raw CVD position to canonical Y-up space: (-x/scale, z/scale, -y/scale).
    /// CVD uses a different source-axis convention from POL/SCN (X/Z swapped).
    /// </summary>
    public static Vector3 FromCvd(GameBoxVector3 p, float scale = UnitsPerMetre)
        => new(-p.X / scale, p.Z / scale, -p.Y / scale);

    /// <summary>Raw CVD position components to canonical Y-up space.</summary>
    public static Vector3 FromCvd(float x, float y, float z, float scale = UnitsPerMetre)
        => new(-x / scale, z / scale, -y / scale);

    /// <summary>Raw CVD normal (scale = 1) to canonical space, normalized (fallback +Y).</summary>
    public static Vector3 FromCvdUnitNormal(GameBoxVector3 n) => NormalizeOrUp(FromCvd(n, 1f));

    /// <summary>Raw CVD scale axes to canonical scale: (x, z, y).</summary>
    public static Vector3 FromCvdScale(GameBoxVector3 s) => new(s.X, s.Z, s.Y);

    /// <summary>Raw CVD quaternion to canonical quaternion: (-x, z, -y, w).</summary>
    public static Quaternion FromCvdQuaternion(GameBoxQuaternion q) => new(-q.X, q.Z, -q.Y, q.W);

    /// <summary>Raw MV3 vertex position to canonical Y-up metres: (-x/1270, y/1270, z/1270).</summary>
    public static Vector3 FromMv3(float x, float y, float z, float scale = Mv3UnitsPerMetre)
        => new(-x / scale, y / scale, z / scale);

    /// <summary>Raw MV3 position components (already in MV3 units) to canonical metres.</summary>
    public static Vector3 FromMv3Position(GameBoxVector3 p, float scale = Mv3UnitsPerMetre)
        => new(-p.X / scale, p.Y / scale, p.Z / scale);

    /// <summary>
    /// Raw GameBox scene-object Euler angles (degrees) to canonical Unity/UE-space
    /// Euler angles before quaternion construction: (x, -y, z).
    /// </summary>
    public static Vector3 FromGameBoxEulerAngles(GameBoxVector3 euler)
        => new(euler.X, -euler.Y, euler.Z);

    /// <summary>
    /// Raw GameBox scene-object Euler angles (degrees) to canonical quaternion.
    /// Uses Unity's Z-X-Y Euler order; System.Numerics CreateFromYawPitchRoll(yaw, pitch, roll)
    /// has the same component convention as Unity Quaternion.Euler.
    /// </summary>
    public static Quaternion FromGameBoxEuler(GameBoxVector3 euler)
    {
        Vector3 angles = FromGameBoxEulerAngles(euler);
        return FromEulerDegrees(angles.X, angles.Y, angles.Z);
    }

    /// <summary>Converts Unity/-space Z-X-Y Euler degrees to canonical quaternion.</summary>
    public static Quaternion FromEulerDegrees(float xDegrees, float yDegrees, float zDegrees)
        => Quaternion.CreateFromYawPitchRoll(yDegrees * DegreesToRadians,
            xDegrees * DegreesToRadians, zDegrees * DegreesToRadians);

    /// <summary>Forward (+Z) direction of a canonical camera rotation.</summary>
    public static Vector3 CameraForward(Quaternion rotation) => Vector3.Transform(Vector3.UnitZ, rotation);

    /// <summary>
    /// Inverse camera orientation: canonical forward direction to shared camera
    /// quaternion (<see cref="Pal3CameraTimeline.Rotation"/>), matching pitch/yaw semantics.
    /// </summary>
    public static Quaternion CameraRotationFromForward(Vector3 forward)
    {
        if (forward.LengthSquared() < 1e-10f) forward = -Vector3.UnitZ;
        else forward = Vector3.Normalize(forward);
        float pitch = MathF.Asin(Math.Clamp(forward.Y, -1f, 1f)) * RadiansToDegrees;
        float yaw = MathF.Atan2(-forward.X, -forward.Z) * RadiansToDegrees;
        return global::Pal3.Runtime.Pal3CameraTimeline.Rotation(pitch, yaw);
    }

    /// <summary>
    /// Raw GameBox facing direction (degrees; 0..7 compass steps or explicit degrees)
    /// to canonical actor yaw around +Y: -facing (Unity/UE adapter convention).
    /// </summary>
    public static float ActorYawFromFacingDirection(float gameBoxFacingDegrees)
        => -gameBoxFacingDegrees;

    /// <summary>Canonical actor yaw for ActorSetFacingCommand: Euler Y = +degrees.</summary>
    public static float ActorYawFromFacingDegrees(float degrees) => degrees;

    /// <summary>
    /// Canonical actor yaw for ActorSetFacingDirectionCommand: -direction * 45 degrees.
    /// </summary>
    public static float ActorYawFromFacingDirectionCommand(int direction)
        => -direction * 45f;

    /// <summary>
    /// Canonical actor yaw after ActorRotateFacingCommand. Non-side-story rotates
    /// relative (subtract degrees); PAL3A assigns Euler(0, -degrees, 0) absolutely.
    /// </summary>
    public static float RotateActorYawDegrees(float currentYawDegrees, float degrees, bool absoluteAssignment)
        => absoluteAssignment ? -degrees : currentYawDegrees - degrees;

    /// <summary>Canonical actor yaw (degrees around +Y) facing a canonical direction vector.</summary>
    public static float ActorYawFromDirection(Vector3 direction)
        => MathF.Atan2(direction.X, direction.Z) * RadiansToDegrees;

    /// <summary>Canonical actor forward (+Z rotated by canonical yaw): (sin yaw, 0, cos yaw).</summary>
    public static Vector3 ActorForwardFromYawDegrees(float yawDegrees)
    {
        float radians = yawDegrees * DegreesToRadians;
        return new Vector3(MathF.Sin(radians), 0f, MathF.Cos(radians));
    }

    /// <summary>Canonical actor rotation quaternion around +Y from canonical yaw degrees.</summary>
    public static Quaternion ActorRotationFromYawDegrees(float yawDegrees)
        => Quaternion.CreateFromAxisAngle(Vector3.UnitY, yawDegrees * DegreesToRadians);

    /// <summary>Rotates a canonical vector around +Y (Unity/UE positive-yaw convention).</summary>
    public static Vector3 RotateY(Vector3 v, float yawDegrees)
    {
        float radians = yawDegrees * DegreesToRadians;
        float cos = MathF.Cos(radians), sin = MathF.Sin(radians);
        return new Vector3(v.X * cos + v.Z * sin, v.Y, -v.X * sin + v.Z * cos);
    }

    /// <summary>Normalizes a canonical normal, falling back to +Y for degenerate input.</summary>
    public static Vector3 NormalizeOrUp(Vector3 v)
    {
        float lengthSquared = v.LengthSquared();
        return lengthSquared > 1e-8f ? v / MathF.Sqrt(lengthSquared) : Vector3.UnitY;
    }
}
