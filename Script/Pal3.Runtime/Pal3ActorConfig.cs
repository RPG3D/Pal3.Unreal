using System;
using System.Collections.Generic;
using Pal3.Core;
using Pal3.Core.Contract.Constants;
using Pal3.Core.Contract.Enums;
using Pal3.Core.DataReader.Ini;
using Pal3.Core.DataReader.Scn;

namespace Pal3.Runtime;

/// <summary>
/// Engine-neutral PAL3 actor action configuration parsed from an MV3/MOV ini.
/// Views supply the ini bytes, actor folder and error sink; action selection
/// rules stay here so Unity, Godot and Unreal do not drift.
/// </summary>
public sealed class Pal3ActorConfig
{
    public string Name { get; }
    public bool VertexAnimation { get; }
    public Dictionary<string, string> Actions { get; } = new(StringComparer.OrdinalIgnoreCase);
    public string ActorFolder { get; }

    public Pal3ActorConfig(string name, string actorFolder, byte[]? iniBytes, Pal3Session session,
        int codepage, Action<string>? reportError = null)
    {
        Name = name;
        ActorFolder = actorFolder;
        if (iniBytes == null)
        {
            VertexAnimation = false;
            return;
        }

        string header = System.Text.Encoding.ASCII.GetString(iniBytes, 0, Math.Min(iniBytes.Length, 6));
        if (header.StartsWith(";#MV3#", StringComparison.Ordinal))
        {
            VertexAnimation = true;
            Mv3ActionConfig config = session.Readers.Get<Mv3ActionConfig>().Read(iniBytes, codepage);
            foreach (ActorAction action in config.ActorActions) Actions[action.ActionName] = action.ActionFileName;
        }
        else
        {
            VertexAnimation = false;
            try
            {
                MovActionConfig config = session.Readers.Get<MovActionConfig>().Read(iniBytes, codepage);
                foreach (ActorAction action in config.ActorActions) Actions[action.ActionName] = action.ActionFileName;
            }
            catch (Exception error)
            {
                reportError?.Invoke("actor config " + name + " failed: " + error.Message);
            }
        }
    }

    public bool HasAction(string? action) => Pal3ActorActions.HasAction(Actions, action);
    public string ActionPath(string action) => ActorFolder + Actions[action];
    /// <summary>Model-family check for 101-107 animation names; scene NPCs may also use these models.</summary>
    public bool IsMainActor => Pal3ActorActions.IsMainActor(Name);
    public bool IsMonsterActor => Pal3ActorActions.IsMonsterActor(Name);
    public bool IsPlayerActor(ScnNpcInfo info) => Pal3ActorActions.IsPlayerActor(info);
    public string IdleAction(Pal3Profile profile) => Pal3ActorActions.IdleAction(profile, Name, Actions);
    public string MovementAction(Pal3Profile profile, MovementMode mode) =>
        Pal3ActorActions.MovementAction(profile, Name, Actions, mode);
    public string InitialAction(Pal3Profile profile, ScnNpcInfo info) =>
        Pal3ActorActions.InitialAction(profile, Name, Actions, info);
    public bool InitialAutoStand(ScnNpcInfo info) => Pal3ActorActions.InitialAutoStand(info);
    public bool ShouldPauseInitialHold(ScnNpcInfo info) => Pal3ActorActions.ShouldPauseInitialHold(info);
}

/// <summary>Shared PAL3 actor action-name selection rules.</summary>
public static class Pal3ActorActions
{
    /// <summary>Model filename family (101-107), not the scene actor's gameplay type.</summary>
    public static bool IsMainActor(string name) => name.StartsWith("1", StringComparison.Ordinal);
    public static bool IsMonsterActor(string name) =>
        !IsMainActor(name) && !name.StartsWith("2", StringComparison.Ordinal);

    public static bool IsPlayerActor(ScnNpcInfo info) => info.Type == ActorType.MainActor;

    public static bool HasAction(IReadOnlyDictionary<string, string> actions, string? action) =>
        !string.IsNullOrEmpty(action) && actions.ContainsKey(action);

    /// <summary>
    /// Scene activation action: player actors use idle; Hold NPCs use InitAction
    /// (e.g. q01/yn09a actor 11 is a sleeping 101-model Dealer with InitAction c11);
    /// other NPCs use idle.
    /// </summary>
    public static string InitialAction(Pal3Profile profile, string name,
        IReadOnlyDictionary<string, string> actions, ScnNpcInfo info)
    {
        if (IsPlayerActor(info) || info.InitBehaviour != ActorBehaviourType.Hold)
            return IdleAction(profile, name, actions);
        return !string.IsNullOrWhiteSpace(info.InitAction) && HasAction(actions, info.InitAction)
            ? info.InitAction
            : IdleAction(profile, name, actions);
    }

    public static bool InitialAutoStand(ScnNpcInfo info) =>
        info.InitBehaviour != ActorBehaviourType.Hold;

    public static bool ShouldPauseInitialHold(ScnNpcInfo info) =>
        !IsPlayerActor(info) && info.InitBehaviour == ActorBehaviourType.Hold && info.LoopAction == 0;

    public static string IdleAction(Pal3Profile profile, string name, IReadOnlyDictionary<string, string> actions)
    {
        if (IsMainActor(name)) return profile.Actors.ActionToNameMap[ActorActionType.Stand];
        if (IsMonsterActor(name) && HasAction(actions, ActorConstants.MonsterIdleAction))
            return ActorConstants.MonsterIdleAction;
        if (HasAction(actions, profile.Actors.ActionToNameMap[ActorActionType.NpcStand1]))
            return profile.Actors.ActionToNameMap[ActorActionType.NpcStand1];
        if (HasAction(actions, profile.Actors.ActionToNameMap[ActorActionType.NpcStand2]))
            return profile.Actors.ActionToNameMap[ActorActionType.NpcStand2];
        foreach (string key in actions.Keys) return key;
        return profile.Actors.ActionToNameMap[ActorActionType.Stand];
    }

    public static string MovementAction(Pal3Profile profile, string name,
        IReadOnlyDictionary<string, string> actions, MovementMode mode)
    {
        if (IsMainActor(name))
        {
            string walk = profile.Actors.ActionToNameMap[ActorActionType.Walk];
            if (mode == MovementMode.Run)
            {
                string run = profile.Actors.ActionToNameMap[ActorActionType.Run];
                return HasAction(actions, run) ? run : walk;
            }
            if (mode == MovementMode.StepBack) return profile.Actors.ActionToNameMap[ActorActionType.StepBack];
            return walk;
        }
        if (IsMonsterActor(name) && HasAction(actions, ActorConstants.MonsterWalkAction))
            return ActorConstants.MonsterWalkAction;
        return mode switch
        {
            MovementMode.Walk => profile.Actors.ActionToNameMap[ActorActionType.NpcWalk],
            MovementMode.Run => profile.Actors.ActionToNameMap[ActorActionType.NpcRun],
            _ => profile.Actors.ActionToNameMap[ActorActionType.NpcWalk]
        };
    }
}
