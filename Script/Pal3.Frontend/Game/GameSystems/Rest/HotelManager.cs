// ---------------------------------------------------------------------------------------------
//  Copyright (c) 2021-2025, Jiaqi (0x7c13) Liu. All rights reserved.
//  See LICENSE file in the project root for license information.
// ---------------------------------------------------------------------------------------------

namespace Pal3.Game.GameSystems.Rest
{
    using System;
    using Command;
    using Command.Extensions;
    using Core.Command;
    using Core.Command.SceCommands;
    using Core.Contract.Constants;
    using Core.Utilities;
    using Scene;
    using Script;
    using State;

    public sealed class HotelManager : IDisposable,
        ICommandExecutor<UIShowHotelMenuCommand>
    {
        private readonly SceneManager _sceneManager;

        private readonly Runtime.Pal3StoryController _story;

        public HotelManager(Runtime.Pal3StoryController story,
            SceneManager sceneManager)
        {
            _story = story;
            _sceneManager = Requires.IsNotNull(sceneManager, nameof(sceneManager));
            ActivePal3.Session.Executors.Register(this);
        }

        public void Dispose()
        {
            ActivePal3.Session.Executors.UnRegister(this);
        }

        private void Rest(string sceneCityName, string sceneName, uint afterRestTalkScript, Action? afterRest = null)
        {
            _sceneManager.BeginLoadScene(sceneCityName, sceneName, () =>
            {
                _story.Execute(new GameStateChangeRequest(GameState.Cutscene));
                _story.Execute(new CameraFadeInCommand());
                _story.Scripts.AddScript(afterRestTalkScript);
                afterRest?.Invoke();
            });
        }

        public void Execute(UIShowHotelMenuCommand command)
        {
            if (!ActivePal3.IsPal3A)
            {
                if (command.HotelScriptName.Equals("DealScript\\rest\\q01rest.txt", StringComparison.OrdinalIgnoreCase) &&
                    _story.Variables.Get(ScriptConstants.MainStoryVariableId) == 11101)
                {
                    _story.Variables.Set(ScriptConstants.MainStoryVariableId, 11200);
                    Rest("Q01", "xn01", (uint)command.AfterRestScriptId);
                }
                else if (command.HotelScriptName.Equals("DealScript\\rest\\q13rest.txt", StringComparison.OrdinalIgnoreCase) &&
                         _story.Variables.Get(ScriptConstants.MainStoryVariableId) == 120301)
                {
                    _story.Variables.Set(ScriptConstants.MainStoryVariableId, 120302);
                    Rest("Q13", "n06", (uint)command.AfterRestScriptId,
                        () => _story.Execute(new CameraSetDefaultTransformCommand(2)));
                }
                else
                {
                    // TODO: Remove this
                    _story.Execute(new UIDisplayNoteCommand("住店功能暂未实现，仅剧情需要的情况下才可交互。"));
                }
            }
            else
            {
                if (command.HotelScriptName.Equals("DealScript\\rest\\q10rest.txt", StringComparison.OrdinalIgnoreCase) &&
                    _story.Variables.Get(ScriptConstants.MainStoryVariableId) == 140300)
                {
                    Rest("q10", "n02y", 2007);
                }
                else
                {
                    // TODO: Remove this
                    _story.Execute(new UIDisplayNoteCommand("住店功能暂未实现，仅剧情需要的情况下才可交互。"));
                }
            }
        }
    }
}
