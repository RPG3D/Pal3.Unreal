// ---------------------------------------------------------------------------------------------
//  Copyright (c) 2021-2025, Jiaqi (0x7c13) Liu. All rights reserved.
//  See LICENSE file in the project root for license information.
// ---------------------------------------------------------------------------------------------

namespace Pal3.Game.GamePlay
{
    using System;
    using System.Collections.Generic;
    using Command;
    using Command.Extensions;
    using Core.Command;
    using Core.Command.SceCommands;
    using Core.Contract.Enums;

    public partial class PlayerGamePlayManager :
        ICommandExecutor<SwitchPlayerActorRequest>
    {
        public void Execute(SwitchPlayerActorRequest command)
        {
            if (_sceneManager.GetCurrentScene().GetSceneInfo().SceneType == SceneType.Maze)
            {
                SwitchPlayerActorInCurrentTeam(true);
            }
        }

        private void SwitchToNextPlayerActorPerformed()
        {
            SwitchPlayerActorInCurrentTeam(true);
        }

        private void SwitchToPreviousPlayerActorPerformed()
        {
            SwitchPlayerActorInCurrentTeam(false);
        }

        private void SwitchPlayerActorInCurrentTeam(bool next)
        {
            if (!_story.Player.IsPlayerActorControlEnabled() ||
                !_story.Player.IsPlayerInputEnabled() ||
                _sceneManager.GetCurrentScene().GetSceneInfo().SceneType != SceneType.Maze)
            {
                return;
            }

            var actorsInTeam = _story.Team.GetActorsInTeam();
            if (actorsInTeam.Count <= 1) return; // Makes no sense to change player actor if there is only one actor in the team

            int playerActorIdLength = ActivePal3.Profile.Actors.MainActorNameMap.Count;
            int targetPlayerActorId = _playerActor.Id;

            do
            {
                targetPlayerActorId = (targetPlayerActorId + playerActorIdLength + (next ? +1 : -1)) % playerActorIdLength;
            } while (!actorsInTeam.Contains((PlayerActorId) targetPlayerActorId));

            _story.Execute(new ActorEnablePlayerControlCommand(targetPlayerActorId));
        }
    }
}
