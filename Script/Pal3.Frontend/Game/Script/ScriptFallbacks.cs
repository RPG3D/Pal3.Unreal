// ---------------------------------------------------------------------------------------------
//  Copyright (c) 2021-2025, Jiaqi (0x7c13) Liu. All rights reserved.
//  See LICENSE file in the project root for license information.
// ---------------------------------------------------------------------------------------------

namespace Pal3.Game.Script
{
    using System;
    using Core.Command;
    using Core.Command.SceCommands;
    using Core.Utilities;
    using Core.Contract.Constants;
    using Scene;

    // Script continuations for gameplay that the host does not simulate yet.
    // EditionOnly on the SCE commands already selects the available mini-games.
    internal sealed class ScriptFallbacks : IDisposable,
        ICommandExecutor<MiniGameStartAppraisalsCommand>,
        ICommandExecutor<MiniGameStartCaveExperienceCommand>,
        ICommandExecutor<MiniGameStartEncampCommand>,
        ICommandExecutor<MiniGameStartGhostHuntingCommand>,
        ICommandExecutor<MiniGameStartSwatAFlyCommand>,
        ICommandExecutor<MiniGameStartSkiCommand>,
        ICommandExecutor<MiniGameStartHideFightCommand>,
        ICommandExecutor<MiniGameStartSailingCommand>,
        ICommandExecutor<UIShowDealerMenuCommand>,
        ICommandExecutor<ScriptVarSetCombatResultCommand>,
        ICommandExecutor<ScriptVarSetAppraisalsResultCommand>,
        ICommandExecutor<ScriptVarSetWheelOfTheFiveElementsUsageCountCommand>
    {
        private readonly SceneManager _scenes;

        private readonly Runtime.Pal3StoryController _story;

        public ScriptFallbacks(Runtime.Pal3StoryController story, SceneManager scenes)
        {
            _story = story;
            _scenes = scenes;
            ActivePal3.Session.Executors.Register(this);
        }
        public void Dispose() => ActivePal3.Session.Executors.UnRegister(this);

        public void Execute(ScriptVarSetCombatResultCommand command)
        {
            bool won = RandomGenerator.Range(0f, 1f) > 0.35f;
            if (!ActivePal3.IsPal3A)
            {
                _story.Execute(won
                    ? new UIDisplayNoteCommand("你战胜了重楼")
                    : new UIDisplayNoteCommand("你输给了重楼"));
            }
            else
            {
                _story.Execute(won
                    ? new UIDisplayNoteCommand("你战胜了景小楼")
                    : new UIDisplayNoteCommand("你输给了景小楼"));
            }
            _story.Variables.Set(command.Variable, won ? 1 : 0);
        }

        public void Execute(ScriptVarSetAppraisalsResultCommand command)
        {
            _story.Variables.Set(command.Variable, 1); // Skip appraisal as a success.
        }

        public void Execute(ScriptVarSetWheelOfTheFiveElementsUsageCountCommand command)
        {
            float rand = RandomGenerator.Range(0f, 1f);
            int usageCount = rand > 0.35f ? 360 : 0;
            _story.Variables.Set(command.Variable, usageCount);
        }

        private void Note(string text) => _story.Execute(new UIDisplayNoteCommand(text));

        public void Execute(MiniGameStartAppraisalsCommand command) => Note("鉴宝小游戏暂未实现，现已跳过");
        public void Execute(MiniGameStartCaveExperienceCommand command) => Note("山洞初体验小游戏暂未实现，现已跳过");
        public void Execute(MiniGameStartEncampCommand command) => Note("宿营小游戏暂未实现，现已跳过");
        public void Execute(MiniGameStartGhostHuntingCommand command) => Note("龙葵捉鬼小游戏暂未实现，现已跳过");
        public void Execute(MiniGameStartSwatAFlyCommand command) => Note("打苍蝇小游戏暂未实现，现已跳过");

        public void Execute(MiniGameStartSkiCommand command)
        {
            _story.Scripts.AddScript((uint)command.EndGameScriptId);

            Note("滑雪小游戏暂未实现，现已跳过");
        }

        public void Execute(MiniGameStartHideFightCommand command)
        {
            if (_story.Variables.Get(ScriptConstants.MainStoryVariableId) == 71000)
            {
                _story.Execute(new ActorSetTilePositionCommand(ActorConstants.PlayerActorVirtualID, 27, 113));
            }
            _story.Execute(new ScriptExecuteCommand(1701));

            Note("此处小游戏暂未实现，现已跳过");
        }

        public void Execute(MiniGameStartSailingCommand command)
        {
            switch (command.StartSegment)
            {
                case 0:
                    _scenes.BeginLoadScene("m04", "1", () =>
                    {
                        _story.Execute(new ActorActivateCommand(ActorConstants.PlayerActorVirtualID, 0));
                        Finish();
                    });
                    break;
                case 1:
                    _scenes.BeginLoadScene("m05", "1", Finish);
                    break;
                default:
                    Finish();
                    break;
            }

            void Finish()
            {
                _story.Execute(new ScriptExecuteCommand(command.EndScriptId));
                Note("行船小游戏暂未实现，现已跳过");
            }
        }

        public void Execute(UIShowDealerMenuCommand command) => Note("交易功能暂未开启");
    }
}
