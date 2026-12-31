using System;

namespace Pal4.Core.Formats;

/// <summary>
/// Stateful easing for the free-follow camera boom. The collision probe can
/// jump between two nearby walls while the player walks, so extension waits
/// for a short hold after an occlusion; retraction still happens immediately
/// (but smoothly) to keep the wall behind the player from being visible.
/// Scripted camera shots bypass this class entirely.
/// </summary>
public sealed class Pal4FollowCameraDistance
{
    /// <summary>How long the boom stays retracted after the probe shortens it.</summary>
    public const float OcclusionHoldSeconds = 0.4f;

    /// <summary>A safe distance this much shorter than the current boom counts as an occlusion.</summary>
    public const float OcclusionDrop = 4f;

    /// <summary>Current boom length; negative until the first sample.</summary>
    public float Distance { get; private set; } = -1f;

    /// <summary>Remaining hold before an extension is allowed again.</summary>
    public float HoldSeconds { get; private set; }

    public void Reset()
    {
        Distance = -1f;
        HoldSeconds = 0f;
    }

    /// <summary>
    /// Samples the collision-safe distance and returns the eased boom length.
    /// The first sample snaps to the safe distance; later samples retract at
    /// <see cref="Pal4CameraPose.FollowRetractRate"/> and extend at
    /// <see cref="Pal4CameraPose.FollowExtendRate"/>. A minimum distance keeps
    /// the camera from ending up on the character's body.
    /// </summary>
    public float Tick(float safeDistance, float deltaSeconds, float minDistance = 0f)
    {
        float floor = float.IsFinite(minDistance) ? MathF.Max(0f, minDistance) : 0f;
        float safe = float.IsFinite(safeDistance)
            ? safeDistance
            : Distance >= 0f ? Distance : floor;
        float target = MathF.Max(safe, floor);

        if (Distance < 0f || !float.IsFinite(Distance))
        {
            Distance = target;
            HoldSeconds = 0f;
            return Distance;
        }

        float dt = float.IsFinite(deltaSeconds) ? Math.Clamp(deltaSeconds, 0f, 0.1f) : 0f;
        if (target < Distance - OcclusionDrop) HoldSeconds = OcclusionHoldSeconds;
        else HoldSeconds = MathF.Max(0f, HoldSeconds - dt);

        // Changing camera mode can raise the minimum above the current boom;
        // that is not an occlusion, so never let the hold block it.
        if (Distance < floor) HoldSeconds = 0f;

        float steer = HoldSeconds > 0f && target > Distance ? Distance : target;
        Distance = Pal4CameraPose.SmoothFollowDistance(Distance, steer, dt, floor);
        return Distance;
    }
}
