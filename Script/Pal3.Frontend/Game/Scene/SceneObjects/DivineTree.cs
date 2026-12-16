// ---------------------------------------------------------------------------------------------
//  Copyright (c) 2021-2025, Jiaqi (0x7c13) Liu. All rights reserved.
//  See LICENSE file in the project root for license information.
// ---------------------------------------------------------------------------------------------

namespace Pal3.Game.Scene.SceneObjects
{
    using Engine.Core.Implementation;
    using System;
    using System.Collections;
    using Common;
    using Core.Contract.Enums;
    using Core.DataReader.Scn;
    using Data;
    using Engine.Core.Abstraction;
    using Engine.Extensions;
    using State;
    using Bounds = global::Pal3.Presentation.Bounds;
    using Color = Core.Primitives.Color;
    using System.Threading;
    using Actor.Controllers;
    using Command;
    using Core.Command;
    using Core.Command.SceCommands;
    using Core.Contract.Constants;
    using Engine.Animation;
    using Engine.Coroutine;

    public sealed class DivineTreeFlowerObject : SceneObject
    {
        private StandingPlatformController _platformController;

        private readonly SceneStateManager _sceneStateManager;

        public DivineTreeFlowerObject(ScnObjectInfo objectInfo, GameScene owner)
            : base(objectInfo, owner)
        {
            _sceneStateManager = Owner.Story.SceneState;
        }

        public override GameEntity Activate(GameResourceProvider resourceProvider, Color tintColor)
        {
            if (IsActivated) return GetGameEntity();

            bool isFlowerInOpenState;

            // The flower object state is controlled by the master flower located
            // in the scene m16 4
            if (_sceneStateManager.TryGetSceneObjectStateOverride(
                    "m16", "4", 22, out SceneObjectStateOverride state) &&
                state.SwitchState == 1)
            {
                isFlowerInOpenState = false;
                ModelFileVirtualPath = ModelFileVirtualPath.Replace("1.pol", "2.pol",
                    StringComparison.OrdinalIgnoreCase);
            }
            else
            {
                isFlowerInOpenState = true;
                ModelFileVirtualPath = ModelFileVirtualPath.Replace("2.pol", "1.pol",
                    StringComparison.OrdinalIgnoreCase);
            }

            GameEntity sceneObjectGameEntity = base.Activate(resourceProvider, tintColor);

            // Add a standing platform controller to the flower if it is in the open state
            if (isFlowerInOpenState)
            {
                Bounds bounds = new()
                {
                    center = new Vector3(0f, -1f, 0f),
                    size = new Vector3(17f, 2f, 17f),
                };

                _platformController = sceneObjectGameEntity.Attach(new StandingPlatformController(Owner.Story.Player));
                _platformController.Init(bounds, ObjectInfo.LayerIndex);
            }

            return sceneObjectGameEntity;
        }

        public override bool IsDirectlyInteractable(float distance) => false;

        public override bool ShouldGoToCutsceneWhenInteractionStarted() => true;

        public override IEnumerator InteractAsync(InteractionContext ctx)
        {
            yield break;
        }

        public override void Deactivate()
        {
            if (_platformController != null)
            {
                _platformController.Destroy();
                _platformController = null;
            }

            base.Deactivate();
        }
    }

    public sealed class DivineTreePortalObject : SceneObject
    {
        private float MOVEMENT_ANIMATION_DURATION = 3f;

        private StandingPlatformController _platformController;
        private CancellationTokenSource _cancellationTokenSource = new ();
        private bool _isInteractionInProgress;

        public DivineTreePortalObject(ScnObjectInfo objectInfo, GameScene owner)
            : base(objectInfo, owner)
        {
        }

        public override GameEntity Activate(GameResourceProvider resourceProvider,
            Color tintColor)
        {
            if (IsActivated) return GetGameEntity();

            GameEntity sceneObjectGameEntity = base.Activate(resourceProvider, tintColor);

            Bounds bounds = new()
            {
                center = new Vector3(0f, -1f, 0f),
                size = new Vector3(9f, 2f, 9f),
            };

            _platformController = sceneObjectGameEntity.Attach(new StandingPlatformController(Owner.Story.Player));
            _platformController.Init(bounds, ObjectInfo.LayerIndex);

            _platformController.OnPlayerActorEntered += OnPlayerActorEntered;
            _platformController.OnPlayerActorExited += OnPlayerActorExited;

            return sceneObjectGameEntity;
        }

        private void OnPlayerActorEntered(object sender, GameEntity playerActorGameEntity)
        {
            if (_isInteractionInProgress) return;

            if (!ActivePal3.IsPal3A)
            {
                Owner.Story.Execute(new UIDisplayNoteCommand("等待三秒后，根据当前人物，会向上或向下传送哦。"));
            }
            else
            {
                Owner.Story.Execute(new UIDisplayNoteCommand("等待三秒后，会开始传送哦。"));
            }
            _cancellationTokenSource.Cancel();
            _cancellationTokenSource = new CancellationTokenSource();
            CoroutineScheduler.Run(CountDownForInteractionAsync(_cancellationTokenSource.Token));
        }

        private void OnPlayerActorExited(object sender, GameEntity playerActorGameEntity)
        {
            if (_isInteractionInProgress) return;
            _cancellationTokenSource.Cancel();
        }

        private IEnumerator CountDownForInteractionAsync(CancellationToken cancellationToken)
        {
            yield return CoroutineYieldInstruction.WaitForSeconds(3f);
            if (cancellationToken.IsCancellationRequested) yield break;
            _isInteractionInProgress = true;
            RequestForInteraction();
        }

        public override bool IsDirectlyInteractable(float distance) => false;

        public override bool ShouldGoToCutsceneWhenInteractionStarted() => true;

        public override IEnumerator InteractAsync(InteractionContext ctx)
        {
            int upperLevelScriptId = ObjectInfo.Parameters[0];
            int lowerLevelScriptId = ObjectInfo.Parameters[1];
            bool? shouldGoUp;
            if (ActivePal3.IsPal3A) shouldGoUp = upperLevelScriptId == 1;
            else
            {
                shouldGoUp = null;

                if (upperLevelScriptId == ScriptConstants.InvalidScriptId)
                {
                    shouldGoUp = false;
                }
                if (lowerLevelScriptId == ScriptConstants.InvalidScriptId)
                {
                    shouldGoUp = true;
                }

                if (!shouldGoUp.HasValue)
                {
                    shouldGoUp = (PlayerActorId) ctx.PlayerActorGameEntity.GetComponent<ActorController>().GetActor().Id is
                        PlayerActorId.JingTian or PlayerActorId.XueJian;
                }
            }

            GameEntity portalEntity = GetGameEntity();
            Vector3 platformPosition = _platformController.Transform.Position;
            Vector3 actorStandingPosition = new(
                platformPosition.X,
                _platformController.GetPlatformHeight(),
                platformPosition.Z);

            ActorMovementController actorMovementController = ctx.PlayerActorGameEntity.GetComponent<ActorMovementController>();

            yield return actorMovementController.MoveDirectlyToAsync(actorStandingPosition, 0, true);

            Vector3 finalPosition = portalEntity.Transform.Position;
            finalPosition.Y += shouldGoUp.Value ? 10f : -10f;

            yield return portalEntity.Transform.MoveAsync(finalPosition,
                MOVEMENT_ANIMATION_DURATION,
                AnimationCurveType.Sine);

            yield return null;

            if (!ActivePal3.IsPal3A)
            {
                Owner.Story.Execute(new ScriptExecuteCommand(shouldGoUp.Value ? upperLevelScriptId : lowerLevelScriptId));
            }
            else
            {
                ExecuteScriptIfAny();
            }

            _isInteractionInProgress = false;
        }

        public override void Deactivate()
        {
            if (!_cancellationTokenSource.IsCancellationRequested)
            {
                _cancellationTokenSource.Cancel();
            }

            _isInteractionInProgress = false;

            if (_platformController != null)
            {
                _platformController.OnPlayerActorEntered -= OnPlayerActorEntered;
                _platformController.OnPlayerActorExited -= OnPlayerActorExited;
                _platformController.Destroy();
                _platformController = null;
            }

            base.Deactivate();
        }
    }
}
