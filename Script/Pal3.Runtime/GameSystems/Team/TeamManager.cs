// ---------------------------------------------------------------------------------------------
//  Copyright (c) 2021-2025, Jiaqi (0x7c13) Liu. All rights reserved.
//  See LICENSE file in the project root for license information.
// ---------------------------------------------------------------------------------------------

namespace Pal3.Game.GameSystems.Team;

using Core;
using Core.Command;
using Core.Command.SceCommands;
using Core.Contract.Enums;
using Command.Extensions;

/// <summary>The party and formation rules of one playthrough, independent of scene actors.</summary>
public sealed class TeamManager(Pal3Profile profile) :
    ICommandExecutor<TeamAddOrRemoveActorCommand>, ICommandExecutor<ResetGameStateCommand>
{
    private readonly HashSet<PlayerActorId> _members = [];
    private readonly int[] _directions = profile.IsPal3A ? [-40, 40, 0, -80, 80] : [40, -40, 0, -80, 80];

    public bool IsActorInTeam(PlayerActorId actor) => _members.Contains(actor);
    public IReadOnlySet<PlayerActorId> GetActorsInTeam() => _members;

    public void AddActor(PlayerActorId actor)
    {
        if (actor != profile.FlyingCompanion && profile.Actors.MainActorNameMap.ContainsKey(actor))
            _members.Add(actor);
    }

    public void Execute(TeamAddOrRemoveActorCommand command)
    {
        var actor = (PlayerActorId)command.ActorId;
        if (command.IsIn == 1) AddActor(actor);
        else _members.Remove(actor);
    }

    public IEnumerable<(PlayerActorId Actor, int Angle)> Formation(int leader)
    {
        int slot = 0;
        foreach (var actor in _members)
            if ((int)actor != leader) yield return (actor, _directions[slot++]);
    }

    public bool FollowLeaderLayer => !profile.IsPal3A && IsActorInTeam(PlayerActorId.XueJian);

    public void Gather(int actorId, float distance)
    {
        if (profile.IsPal3A && distance < 13f) AddActor((PlayerActorId)actorId);
    }

    public void Execute(ResetGameStateCommand command) => _members.Clear();
}
