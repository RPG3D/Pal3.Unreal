using System.Numerics;
using Pal.Rendering;
using Pal5.Core.Game;
using Pal5.Runtime;

namespace Pal5.Rendering;

/// <summary>The script context owns authored camera motion. Resolve follow,
/// occlusion and feedback once, without feeding the corrected eye back into it.</summary>
public static class Pal5CameraRig
{
    public static CameraFrame Story(Pal5ScriptContext context, Pal5FollowCamera? arm, float dt, float time,
        bool avoidObstacles = true)
    {
        var eye = context.CameraEye;
        var look = context.CameraLook;
        if (avoidObstacles && arm != null && context.Scene is { } scene && context.FollowAnchor is { } follow)
        {
            // During a choice the script can replace the hidden leader with a
            // nearby NPC using the same model. Keep the framing offset intact.
            if (context.IsChoiceOpen && context.Players.TryGetValue(context.MainPlayerId, out var player) &&
                !player.Visible)
            {
                foreach (var npc in context.Npcs.Values)
                {
                    if (!npc.Visible || npc.ModelId != player.ModelId ||
                        Vector3.DistanceSquared(follow, npc.Position) > 100 * 100) continue;
                    eye += npc.Position - follow;
                    look += npc.Position - follow;
                    follow = npc.Position;
                    break;
                }
            }
            arm.ResolveCamera(follow, scene, dt, ref eye, ref look);
        }
        else arm?.ResetCameraArm();
        if (context.ShakeSeconds > 0) eye += Shake(time, context.ShakeStrength);
        return Authored(eye, look, context.CameraFieldOfView);
    }

    public static CameraFrame Authored(Vector3 eye, Vector3 look, float horizontalFov, float roll = 0) =>
        new(eye, look, CameraFrame.ToVertical(horizontalFov, CameraFrame.Wide), roll);

    public static Vector3 Shake(float time, float strength)
    {
        float t = time * 31f;
        return new Vector3(MathF.Sin(t), MathF.Cos(t * 1.7f), MathF.Sin(t * .6f)) * strength;
    }

    public static float BattleVerticalFov(float aspect)
    {
        float horizontal = Math.Clamp(2 * MathF.Atan(.44f * aspect) * 180f / MathF.PI, 72, 98);
        return CameraFrame.ToVertical(horizontal, aspect);
    }

    public static CameraFrame Battle(Pal5Battle battle, Pal5Scene? scene, Pal5FollowCamera? arm,
        float dt, float aspect)
    {
        var (eye, look) = battle.CameraPose();
        if (scene != null) arm?.ResolveCamera(battle.Hero.Pose.Position, scene, dt, ref eye, ref look);
        if (battle.FeedbackTime < .14f &&
            battle.Feedback is BattleEvent.Hurt or BattleEvent.Deflected or BattleEvent.Hit)
            eye.Y += MathF.Sin(battle.FeedbackTime * 95f) * (1f - battle.FeedbackTime / .14f) * 2f;
        return new CameraFrame(eye, look, BattleVerticalFov(aspect),
            fallback: new Vector3(battle.Forward.X, 0, battle.Forward.Y));
    }
}
