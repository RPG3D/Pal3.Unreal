// ---------------------------------------------------------------------------------------------
//  Copyright (c) 2021-2025, Jiaqi (0x7c13) Liu. All rights reserved.
//  See LICENSE file in the project root for license information.
// ---------------------------------------------------------------------------------------------

namespace Pal3.Game.Effect.PostProcessing
{
    using System;
    using Command;
    using Command.Extensions;
    using Core.Command;
    using Core.Command.SceCommands;

    public sealed class PostProcessManager : IDisposable,
        ICommandExecutor<EffectSetScreenEffectCommand>,
        ICommandExecutor<EffectShowSnowCommand>,
        ICommandExecutor<ScenePostLoadingNotification>,
        ICommandExecutor<SceneLeavingCurrentSceneNotification>,
        ICommandExecutor<ResetGameStateCommand>
    {
        // The original Unity profile had no UE backend. Retain script/save state
        // independently from presentation so a host can consume it without a fake volume.
        public bool SnowEnabled { get; private set; }
        private int _currentAppliedEffectMode = -1;

        public PostProcessManager() => ActivePal3.Session.Executors.Register(this);
        public void Dispose() => ActivePal3.Session.Executors.UnRegister(this);
        public int GetCurrentAppliedEffectMode() => _currentAppliedEffectMode;
        public void Execute(EffectSetScreenEffectCommand command) => _currentAppliedEffectMode = command.Mode;
        public void Execute(ResetGameStateCommand command)
        {
            _currentAppliedEffectMode = -1;
            SnowEnabled = false;
        }

        public void Execute(EffectShowSnowCommand command)
        {
            // Ignoring this command since now we control the snow effect based
            // on pre-configured scene list
        }

        public void Execute(ScenePostLoadingNotification command)
        {
            if (!ActivePal3.IsPal3A)
            {
                if (command.NewSceneInfo.Is("q15", "q15") ||
                    command.NewSceneInfo.IsCity("m22"))
                {
                    SnowEnabled = true;
                }
            }
            else
            {
                if (command.NewSceneInfo.Is("q02", "hs") ||
                    command.NewSceneInfo.Is("q02", "qs") ||
                    command.NewSceneInfo.Is("q02", "xs") ||
                    command.NewSceneInfo.Is("q02", "zs"))
                {
                    SnowEnabled = true;
                }
            }
        }

        public void Execute(SceneLeavingCurrentSceneNotification command)
        {
            SnowEnabled = false;
        }
    }
}
