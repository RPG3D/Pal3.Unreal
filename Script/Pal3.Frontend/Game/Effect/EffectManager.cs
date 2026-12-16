// ---------------------------------------------------------------------------------------------
//  Copyright (c) 2021-2025, Jiaqi (0x7c13) Liu. All rights reserved.
//  See LICENSE file in the project root for license information.
// ---------------------------------------------------------------------------------------------

namespace Pal3.Game.Effect
{
    using System;
    using Data;
    using System.Globalization;
    using Core.Contract.Enums;
    using Actor;
    using Actor.Controllers;
    using Command;
    using Command.Extensions;
    using Core.Command;
    using Core.Command.SceCommands;
    using Core.Contract.Constants;
    using Core.DataReader.Dat;
    using Core.Primitives;
    using Core.Utilities;
    using Engine.Core.Abstraction;
    using Engine.Core.Implementation;
    using Engine.Extensions;
    using Scene;

    public interface IEffect : IDisposable
    {
        public void Init(GameResourceProvider resourceProvider, uint effectParameter);
    }

    public static class EffectTypeResolver
    {
        public static GraphicsEffectType GetEffectByNameAndType(string name, uint effectModelType)
        {
            if (!ActivePal3.IsPal3A)
            {
                if (name == "+") return GraphicsEffectType.None;

                if (!string.IsNullOrEmpty(name) && name.StartsWith('+'))
                {
                    string hexName = '0' + name[^1..];
                    int effect = int.Parse(hexName, NumberStyles.HexNumber);
                    return (GraphicsEffectType)effect;
                }
                else
                {
                    return GraphicsEffectType.None;
                }
            }
            else
            {
                if (name != "+") return GraphicsEffectType.None;
                else return (GraphicsEffectType)effectModelType;
            }
        }
    }

    public sealed class EffectManager : IDisposable,
        ICommandExecutor<EffectPreLoadCommand>,
        ICommandExecutor<EffectAttachToActorCommand>,
        ICommandExecutor<EffectSetPositionCommand>,
        ICommandExecutor<EffectPlayCommand>,
        ICommandExecutor<SceneLeavingCurrentSceneNotification>,
        ICommandExecutor<ResetGameStateCommand>
    {
        private readonly GameResourceProvider _resourceProvider;
        private readonly SceneManager _sceneManager;
        private ICommand _effectPositionCommand;

        private const string EFFECT_LINKER_FILE_NAME = "efflinker.dat";
        private EffectLinkerFile _effectLinkerFile;

        private readonly Runtime.Pal3StoryController _story;

        public EffectManager(GameResourceProvider resourceProvider,
            Runtime.Pal3StoryController story, SceneManager sceneManager)
        {
            _story = story;
            _resourceProvider = Requires.IsNotNull(resourceProvider, nameof(resourceProvider));
            _sceneManager = Requires.IsNotNull(sceneManager, nameof(sceneManager));

            _effectLinkerFile = _resourceProvider.GetGameResourceFile<EffectLinkerFile>(
                FileConstants.CombatDataFolderVirtualPath + EFFECT_LINKER_FILE_NAME);

            ActivePal3.Session.Executors.Register(this);
        }

        public void Dispose()
        {
            ActivePal3.Session.Executors.UnRegister(this);
            _effectPositionCommand = null;
        }

        public void Execute(EffectPreLoadCommand command)
        {
            // No separate preload step for host effects.
        }

        public void Execute(EffectPlayCommand command)
        {
            if (_effectPositionCommand == null ||
                _sceneManager.GetCurrentScene() is not {} currentScene) return;

            if (ActivePal3.IsPal3A)
            {
                if (_effectPositionCommand is EffectAttachToActorCommand effectAttachToActorCommand)
                {
                    HandleNanGongHuangTransformEffect(effectAttachToActorCommand, command, currentScene);
                }
            }

            if (_resourceProvider.SpawnEffect is { } spawn)
            {
                GameEntity parent = null;
                Vector3 localPosition = Vector3.Zero;

                if (_effectPositionCommand is EffectSetPositionCommand positionCommand &&
                    _sceneManager.GetSceneRootGameEntity() is {} sceneRootGameEntity)
                {
                    parent = sceneRootGameEntity;
                    localPosition = new GameBoxVector3(
                            positionCommand.GameBoxXPosition,
                            positionCommand.GameBoxYPosition,
                            positionCommand.GameBoxZPosition).ToEnginePosition();
                }
                else if (_effectPositionCommand is EffectAttachToActorCommand actorCommand)
                {
                    parent = currentScene.GetActorGameEntity(actorCommand.ActorId);
                }

                if (!parent.IsNullOrDisposed())
                {
                    if (spawn(command.EffectGroupId, parent) is { } effect)
                        effect.Transform.LocalPosition += localPosition;
                }
            }

            // Play SFX if any
            if (ActivePal3.Profile.Effects.EffectSfxInfo.TryGetValue(command.EffectGroupId, out var sfxName))
            {
                _story.Execute(
                    new PlaySfxCommand(sfxName, 1));
            }
        }

        private void HandleNanGongHuangTransformEffect(EffectAttachToActorCommand effectAttachToActorCommand,
            EffectPlayCommand effectPlayCommand,
            GameScene currentScene)
        {
            int actorId = effectAttachToActorCommand.ActorId;
            switch (effectPlayCommand.EffectGroupId)
            {
                // 南宫煌切换为狼妖形态特效
                case 164:
                {
                    GameActor actor = currentScene.GetActor(actorId);
                    actor.ChangeName(ActorConstants.NanGongHuangWolfModeActorName);
                    if (actor.IsActive)
                    {
                        ActorActionController actorActionController = currentScene.GetActorGameEntity(actorId)
                            .GetComponent<ActorActionController>();
                        actorActionController.PerformAction(actor.GetIdleAction(), overwrite: true);
                    }
                    break;
                }
                // 南宫煌切换为人形态特效
                case 315:
                {
                    GameActor actor = currentScene.GetActor(actorId);
                    actor.ChangeName(ActorConstants.NanGongHuangHumanModeActorName);
                    if (actor.IsActive)
                    {
                        ActorActionController actorActionController = currentScene.GetActorGameEntity(actorId)
                            .GetComponent<ActorActionController>();
                        actorActionController.PerformAction(actor.GetIdleAction(), overwrite: true);
                    }
                    break;
                }
            }
        }

        public void Execute(EffectSetPositionCommand command) => _effectPositionCommand = command;

        public void Execute(EffectAttachToActorCommand command) => _effectPositionCommand = command;

        public void Execute(SceneLeavingCurrentSceneNotification command) => _effectPositionCommand = null;

        public void Execute(ResetGameStateCommand command) => _effectPositionCommand = null;
    }
}
