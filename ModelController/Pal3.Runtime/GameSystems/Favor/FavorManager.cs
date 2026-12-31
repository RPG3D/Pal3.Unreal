// ---------------------------------------------------------------------------------------------
//  Copyright (c) 2021-2025, Jiaqi (0x7c13) Liu. All rights reserved.
//  See LICENSE file in the project root for license information.
// ---------------------------------------------------------------------------------------------

namespace Pal3.Game.GameSystems.Favor
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using Command.Extensions;
    using Core.Command;
    using Core.Command.SceCommands;
    using Core.Contract.Enums;

    public sealed class FavorManager :
        ICommandExecutor<FavorAddCommand>,
        ICommandExecutor<ResetGameStateCommand>
    {
        private const int BASE_FAVOR_AMOUNT = 20;

        private readonly Dictionary<int, int> _actorFavor = new ();

        internal FavorManager(Core.Pal3Profile profile)
        {
            // Only female characters are supported (by OG game design)
            if (!profile.IsPal3A)
            {
                _actorFavor[(int)PlayerActorId.XueJian] = 0;
                _actorFavor[(int)PlayerActorId.LongKui] = 0;
                _actorFavor[(int)PlayerActorId.ZiXuan] = 0;
                _actorFavor[(int)PlayerActorId.HuaYing] = 0;
            }
            else
            {
                _actorFavor[(int)PlayerActorId.WenHui] = 0;
                _actorFavor[(int)PlayerActorId.WangPengXu] = 0;
            }
        }

        public IReadOnlyDictionary<int, int> GetAllActorFavorInfo()
        {
            return _actorFavor;
        }

        public int GetFavorByActor(int actorId)
        {
            return _actorFavor.TryGetValue(actorId, out var favor) ?
                favor + BASE_FAVOR_AMOUNT :
                BASE_FAVOR_AMOUNT;
        }

        public void Execute(FavorAddCommand command)
        {
            if (_actorFavor.ContainsKey(command.ActorId))
            {
                _actorFavor[command.ActorId] += command.ChangeAmount;
            }
        }

        public void Execute(ResetGameStateCommand command)
        {
            // Mono invalidates a dictionary enumerator even when only a value changes.
            foreach (int id in _actorFavor.Keys.ToArray()) _actorFavor[id] = 0;
        }

        public int GetMostFavorableActorId()
        {
            return _actorFavor.MaxBy(f => f.Value).Key;
        }

        public int GetLeastFavorableActorId()
        {
            return _actorFavor.MinBy(f => f.Value).Key;
        }
    }
}
