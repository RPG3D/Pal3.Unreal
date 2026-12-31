using System.Numerics;
using Pal3.Core.Command.SceCommands;
using Pal3.Core.Contract.Constants;
using Pal3.Core.Contract.Enums;
using Pal3.Core.DataReader.Scn;
using Pal3.Core.Primitives;
using Pal3.Game.Command.Extensions;
using Pal3.Runtime.Navigation;
using Pal3.Game.Scene;

namespace Pal3.Runtime;

/// <summary>One traversal per initiating interaction, including nested activations.</summary>
public sealed class MechanismChain(int first)
{
    private readonly HashSet<int> _visited = [first];

    public bool Visit(int id) => id != ushort.MaxValue && _visited.Add(id);
    public bool Seen(int id) => _visited.Contains(id);
}

public enum LinkTransition { Stop, Immediate, Delayed, Focus }
public enum SwitchSequence { ScriptOnly, ScriptThenLink, LinkThenScript, WaitForScript, None }
public readonly record struct SwitchPlan(SwitchSequence Sequence, bool Inspect, bool FocusLink,
    bool HideEffect, bool RotateHalfTurn, bool DelayLink, bool ReleaseCollider, bool RefreshFlowers,
    bool PlayLinkSound, bool ResetAfterLink, float PlaybackSpeed);

public readonly record struct PushPlan(Vector3 Direction, Vector3 Grip, float Distance, int? SwitchState, ushort Link);

/// <summary>Linear movement of a scene object in canonical metres.</summary>
public sealed class ScriptedObjectMove(Vector3 start, Vector3 target, float duration)
{
    public Vector3 Target => target;
    public float Duration => duration;
    public float Elapsed { get; private set; }
    public bool Complete => Elapsed >= duration;

    public Vector3 Advance(float seconds)
    {
        if (seconds < 0 || !float.IsFinite(seconds)) throw new ArgumentOutOfRangeException(nameof(seconds));
        Elapsed = Math.Min(Elapsed + seconds, duration);
        return Complete ? target : Vector3.Lerp(start, target, Elapsed / duration);
    }
}

public sealed partial class Pal3StoryController
{
    public ScriptedObjectMove? BeginObjectMove(ScnFile scene, ScnObjectInfo loaded, Vector3 current,
        SceneMoveObjectCommand command)
    {
        if (loaded.Id != command.ObjectId || !float.IsFinite(command.Duration)) return null;
        var delta = new GameBoxVector3(command.GameBoxXOffset, command.GameBoxYOffset, command.GameBoxZOffset);
        // Some entry scripts (e.g. the ladder in M08/3) replay a move whose
        // destination was already restored from the save.
        foreach (var original in scene.ObjectInfos)
        {
            if (original.Id != loaded.Id) continue;
            if (loaded.GameBoxPosition != original.GameBoxPosition &&
                GameBoxVector3.Distance(original.GameBoxPosition + delta, loaded.GameBoxPosition) < .01f)
                return null;
            break;
        }
        Vector3 target = current + SceneUnits.FromGameBox(delta);
        if (!float.IsFinite(target.LengthSquared())) return null;
        SaveMechanismPosition(scene.SceneInfo, command.ObjectId, target);
        return new ScriptedObjectMove(current, target, Math.Max(0, command.Duration));
    }


    // The upstream types 2 and 27 have different meanings in the two games.
    public bool CanOperateSwitch(ScnObjectInfo obj, float distance) =>
        obj.Times > 0 && distance < 3 && (_session.Profile.IsPal3A
            ? obj.Type == SceneObjectType.ToggleSwitch ||
              obj.Type == SceneObjectType.ElementSwitch && obj.Parameters[1] is 0 or 2
            : obj.Type == SceneObjectType.Switch && obj.Parameters[1] is 0 or 2);

    public static bool IsMasterFlower(ScnSceneInfo scene, ScnObjectInfo obj) =>
        obj.Id == 22 && obj.Parameters[2] == 1 && scene.Is("m16", "4");

    public bool SwitchBlocks(ScnSceneInfo scene, ScnObjectInfo obj) =>
        _session.Profile.IsPal3A && obj.Type == SceneObjectType.ToggleSwitch ||
        obj.IsNonBlocking == 0 && !(obj.SwitchState == 1 && obj.Parameters[0] == 1) &&
        (_session.Profile.IsPal3A || !IsMasterFlower(scene, obj));

    public bool FlowersOpen => !SceneState.TryGetSceneObjectStateOverride("m16", "4", 22, out var state) ||
        state.SwitchState != 1;

    public SwitchPlan? BeginSwitch(ScnSceneInfo scene, ref ScnObjectInfo obj, bool player, SceneObjectType? linked)
    {
        bool side = _session.Profile.IsPal3A;
        bool element = side && obj.Type == SceneObjectType.ElementSwitch;
        bool toggle = side && obj.Type == SceneObjectType.ToggleSwitch;
        if (!element && !toggle && (side || obj.Type != SceneObjectType.Switch)) return null;
        if (side && obj is { Times: byte.MaxValue, CanOnlyBeTriggeredOnce: 1 }) obj.Times = 1;
        if (!TryConsumeUse(scene, ref obj)) return null;

        int mode = obj.Parameters[1];
        bool delayed = toggle && scene.Is("m06", "2");
        bool focus = linked.HasValue && (element || toggle && !delayed &&
            linked is not (SceneObjectType.LiftingPlatform or SceneObjectType.MovableCarrier or SceneObjectType.WaterSurface));
        SwitchSequence sequence;
        if (!side) sequence = mode == 2 ? SwitchSequence.ScriptOnly : SwitchSequence.ScriptThenLink;
        else if (!linked.HasValue) sequence = element ? SwitchSequence.None : SwitchSequence.WaitForScript;
        else sequence = element || mode == 1 ? SwitchSequence.LinkThenScript : SwitchSequence.ScriptThenLink;
        return new SwitchPlan(sequence,
            Inspect: player && (side || mode == 0),
            FocusLink: focus,
            HideEffect: side && obj.EffectModelType != 0,
            RotateHalfTurn: toggle && mode == 180,
            DelayLink: delayed && mode != 1,
            ReleaseCollider: !toggle && obj.Parameters[0] == 1,
            RefreshFlowers: !side && IsMasterFlower(scene, obj),
            PlayLinkSound: element,
            ResetAfterLink: side && linked.HasValue,
            PlaybackSpeed: !side && obj.SwitchState != 0 ? -1f : 1f);
    }

    public LinkTransition NextLink(ScnObjectInfo source, ScnObjectInfo target,
        IEnumerable<ScnObjectInfo> objects, ISet<int> active)
    {
        if (source.LinkedObjectId == ushort.MaxValue || source.LinkedObjectId != target.Id) return LinkTransition.Stop;
        if (!_session.Profile.IsPal3A) return LinkTransition.Delayed;
        foreach (var obj in objects)
            if (obj.LinkedObjectId == target.Id && !active.Contains(obj.Id)) return LinkTransition.Stop;
        return source.Type == target.Type ? LinkTransition.Immediate : LinkTransition.Focus;
    }

    public bool PressSwitch(ScnSceneInfo scene, ref ScnObjectInfo obj)
    {
        if (obj.Times == 0) return false;
        if (obj.Type == SceneObjectType.GravitySwitch)
        {
            if (Team.GetActorsInTeam().Count < obj.Parameters[0])
            {
                Execute(new UIDisplayNoteCommand("重量不足，无法激活"));
                return false;
            }
            if (obj.Times == byte.MaxValue) obj.Times = 1;
        }
        return TryConsumeUse(scene, ref obj);
    }

    public bool PlacePaperweight(ScnSceneInfo scene, ref ScnObjectInfo obj)
    {
        int item = obj.Id switch { 20 => 6657, 21 => 6659, 22 => 6658, _ => 0 };
        if (item == 0) return false;
        if (!Inventory.HaveItem(item))
        {
            Execute(new UIDisplayNoteCommand("还没有找到合适的东西"));
            return false;
        }
        if (!TryConsumeUse(scene, ref obj)) return false;
        BeginInspection(obj);
        return true;
    }

    public bool BeginSkillSwitch(ScnObjectInfo obj, PlayerActorId actor, out string sound)
    {
        sound = string.Empty;
        if (!Enum.IsDefined(typeof(PlayerActorId), actor)) return false;
        if ((int)actor != obj.Parameters[0])
        {
            Execute(new UIDisplayNoteCommand("我不能打开这个机关..."));
            return false;
        }
        Execute(new ActorStopActionAndStandCommand(ActorConstants.PlayerActorVirtualID));
        Execute(new PlayerActorLookAtSceneObjectCommand(obj.Id));
        Execute(new ActorPerformActionCommand(ActorConstants.PlayerActorVirtualID,
            _session.Profile.Actors.ActionToNameMap[ActorActionType.Skill], 1));
        sound = actor switch
        {
            PlayerActorId.JingTian => "we026", PlayerActorId.XueJian => "we027",
            PlayerActorId.LongKui => "we028", PlayerActorId.ZiXuan => "we029",
            PlayerActorId.ChangQing => "we030", _ => string.Empty
        };
        return true;
    }

    public (float Rise, int Script) DivinePortal(ScnObjectInfo obj, PlayerActorId actor)
    {
        int upper = obj.Parameters[0], lower = obj.Parameters[1];
        if (_session.Profile.IsPal3A) return (upper == 1 ? 10 : -10, (int)obj.ScriptId);
        bool up = lower == ScriptConstants.InvalidScriptId || upper != ScriptConstants.InvalidScriptId &&
            actor is PlayerActorId.JingTian or PlayerActorId.XueJian;
        return up ? (10, upper) : (-10, lower);
    }

    public bool BeginInvestigation(ScnSceneInfo scene, ref ScnObjectInfo obj, bool direct, out float delay)
    {
        delay = 0;
        if (!TryConsumeUse(scene, ref obj)) return false;
        if (direct) Execute(new ActorStopActionAndStandCommand(ActorConstants.PlayerActorVirtualID));
        if (_session.Profile.IsPal3A && obj.Parameters[0] == 1)
        {
            Execute(new ActorPerformActionCommand(ActorConstants.PlayerActorVirtualID,
                _session.Profile.Actors.ActionToNameMap[ActorActionType.Check], 1));
            delay = 1;
        }
        return true;
    }

    public bool TryOpenOnce(ScnSceneInfo scene, ref ScnObjectInfo obj, bool spendUse = false)
    {
        if (obj.SwitchState == 1 || (spendUse && !TryConsumeUse(scene, ref obj))) return false;
        ToggleSwitch(scene, ref obj);
        return true;
    }

    public int? BeginFlowerTransfer(ScnObjectInfo obj)
    {
        Execute(new ActorStopActionAndStandCommand(ActorConstants.PlayerActorVirtualID));
        Execute(new ActorActivateCommand(ActorConstants.PlayerActorVirtualID, 0));
        Execute(new CameraFocusOnSceneObjectCommand(obj.Id));
        Execute(new PlaySfxCommand("wg008", 1));
        return _session.Profile.IsPal3A ? null : obj.Parameters[2];
    }

    public void EndFlowerTransfer(ScnObjectInfo obj)
    {
        Execute(new ActorActivateCommand(ActorConstants.PlayerActorVirtualID, 1));
        if (_session.Profile.IsPal3A)
        {
            Vector3 point = SceneUnits.FromGameBox(new(obj.Parameters[0], 0, obj.Parameters[1]));
            Execute(new ActorSetWorldPositionCommand(ActorConstants.PlayerActorVirtualID, point.X, point.Z));
        }
        else Execute(new ActorSetTilePositionCommand(ActorConstants.PlayerActorVirtualID, obj.Parameters[0], obj.Parameters[1]));
        Execute(new CameraFollowPlayerCommand(1));
    }

    public bool LiftIsRaised(ScnSceneInfo scene, ScnObjectInfo obj) =>
        obj.SwitchState == 1 || _session.Profile.IsPal3A && !string.IsNullOrEmpty(obj.DependentSceneName) &&
        SceneState.TryGetSceneObjectStateOverride(scene.CityName, obj.DependentSceneName, obj.DependentObjectId,
            out var state) && state.SwitchState == 1;

    public bool BeginLift(ScnSceneInfo scene, ref ScnObjectInfo obj, out float height)
    {
        height = (obj.SwitchState == 0 ? obj.Parameters[0] : obj.GameBoxPosition.Y) / SceneUnits.UnitsPerMetre;
        return (_session.Profile.IsPal3A || !scene.Is("m22", "4")) && TryConsumeUse(scene, ref obj);
    }

    public void SaveMechanismPosition(ScnSceneInfo scene, int id, Vector3 position)
    {
        var p = SceneUnits.ToGameBox(position);
        Execute(new SceneSaveGlobalObjectPositionCommand(scene.CityName, scene.SceneName, id, p.X, p.Y, p.Z));
    }

    public void SaveSwitchPhase(ScnSceneInfo scene, ScnObjectInfo obj, SwitchPhase phase) =>
        Execute(new SceneSaveGlobalThreePhaseSwitchStateCommand(scene.CityName, scene.SceneName, obj.Id,
            phase.Previous, phase.Current));

    // Probing must not spend a use or change a switch. The player may fail to reach the grip.
    public PushPlan? PlanPush(ScnSceneInfo scene, ScnObjectInfo obj, Tilemap map, Vector3 player,
        Vector3 center, Vector3 forward, Vector3 right, Vector3 size)
    {
        if (obj.Times == 0 || MathF.Abs(player.Y - center.Y) > 1f) return null;
        bool rail = obj.Parameters[0] == 2;
        var delta = (center - player) with { Y = 0 };
        float along = Vector3.Dot(delta, forward), across = Vector3.Dot(delta, right);
        bool useRight = !rail && MathF.Abs(across) > MathF.Abs(along);
        var direction = useRight ? (across < 0 ? -right : right) : (along < 0 ? -forward : forward);
        float distance = (size.X + size.Z) * 0.5f;
        var grip = (center - direction * (distance * 0.8f)) with { Y = player.Y };
        if (distance <= 0 || Vector3.DistanceSquared(player, grip) >= 1) return null;
        if (!rail)
        {
            if (!map.TryGetTile(center + direction * distance, obj.LayerIndex, out var tile) || !tile.IsWalkable())
                return null;
            return new(direction, grip, distance, null, ushort.MaxValue);
        }
        int current = SceneState.TryGetSceneObjectStateOverride(scene.CityName, scene.SceneName, obj.Id, out var state)
            ? state.BidirectionalPushableObjectState ?? 0 : 0;
        int goal = current + (along < 0 ? -1 : 1);
        if (goal is < -1 or > 1) return null;
        // Returning to the center toggles the link on the bank just vacated.
        return new(direction, grip, distance, goal, (ushort)obj.Parameters[(goal == 0 ? current : goal) < 0 ? 1 : 2]);
    }

    public void FinishPush(ScnSceneInfo scene, ScnObjectInfo obj, PushPlan plan)
    {
        if (plan.SwitchState is int value)
            Execute(new SceneSaveGlobalBidirectionalPushableObjectStateCommand(scene.CityName, scene.SceneName, obj.Id, value));
    }
}
