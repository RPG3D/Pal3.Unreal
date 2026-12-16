// ---------------------------------------------------------------------------------------------
//  Copyright (c) 2021-2025, Jiaqi (0x7c13) Liu. All rights reserved.
//  See LICENSE file in the project root for license information.
// ---------------------------------------------------------------------------------------------

namespace Pal3.Game.Scene.SceneObjects
{
    using System.Collections;
    using Command;
    using Command.Extensions;
    using Common;
    using Core.Command;
    using Core.Command.SceCommands;
    using Core.Contract.Constants;
    using Core.Contract.Enums;
    using Core.DataReader.Scn;
    using Data;
    using Engine.Animation;
    using Engine.Core.Abstraction;
    using Engine.Core.Implementation;
    using Engine.Extensions;
    using State;
    using Color = Core.Primitives.Color;
    using Quaternion = global::Pal3.Presentation.Quaternion;
    using Bounds = global::Pal3.Presentation.Bounds;

    public sealed class ThreePhaseSwitchObject : SceneObject,
        ICommandExecutor<ThreePhaseSwitchStateChangedNotification>
    {
        private const float MAX_INTERACTION_DISTANCE = 3f;
        private const float SWITCH_ANIMATION_DURATION = 2f;
        private const float SWITCH_ROTAION_ANGLE = 30f;

        private SceneObjectMeshCollider _meshCollider;

        private SwitchPhase _phase;

        public ThreePhaseSwitchObject(ScnObjectInfo objectInfo, GameScene owner)
            : base(objectInfo, owner)
        {
        }

        public override bool IsDirectlyInteractable(float distance)
        {
            return IsActivated &&
                   distance < MAX_INTERACTION_DISTANCE &&
                   ObjectInfo is {Times: > 0};
        }

        public override bool ShouldGoToCutsceneWhenInteractionStarted() => true;

        public override GameEntity Activate(GameResourceProvider resourceProvider, Color tintColor)
        {
            if (IsActivated) return GetGameEntity();
            GameEntity sceneObjectGameEntity = base.Activate(resourceProvider, tintColor);

            _meshCollider = sceneObjectGameEntity.Attach(new SceneObjectMeshCollider());

            _phase = Owner.Story.GetSwitchPhase(SceneInfo, ObjectInfo);
            var direction = ObjectInfo.Parameters[3] == -1 ? -1 : 1;
            sceneObjectGameEntity.Transform.Rotation *=
                Quaternion.Euler(0, 0, SWITCH_ROTAION_ANGLE * -_phase.Current * direction);

            ActivePal3.Session.Executors.Register(this);

            return sceneObjectGameEntity;
        }

        public override IEnumerator InteractAsync(InteractionContext ctx)
        {
            if (ctx.StartedByPlayer && ctx.InitObjectId == ObjectInfo.Id)
            {
                Owner.Story.Execute(new ActorStopActionAndStandCommand(ActorConstants.PlayerActorVirtualID));
                Owner.Story.Execute(new PlayerActorLookAtSceneObjectCommand(ObjectInfo.Id));
                Owner.Story.Execute(new ActorPerformActionCommand(ActorConstants.PlayerActorVirtualID,
                        ActivePal3.Profile.Actors.ActionToNameMap[ActorActionType.Check], 1));

                _phase = Owner.Story.AdvanceSwitch(ObjectInfo, _phase);
                PlaySfxIfAny();
            }

            UETransform objectTransform = GetGameEntity().Transform;
            Quaternion rotation = objectTransform.Rotation;
            int direction = _phase.RotationSteps(ObjectInfo.Parameters[3] == -1);
            Quaternion targetRotation = rotation * Quaternion.Euler(0, 0, SWITCH_ROTAION_ANGLE * -direction);

            yield return objectTransform.RotateAsync(targetRotation, SWITCH_ANIMATION_DURATION, AnimationCurveType.Sine);

            // Save my state
            Owner.Story.Execute(new SceneSaveGlobalThreePhaseSwitchStateCommand(
                SceneInfo.CityName, SceneInfo.SceneName, ObjectInfo.Id, _phase.Previous, _phase.Current));
        }

        public void Execute(ThreePhaseSwitchStateChangedNotification notification)
        {
            if (notification.ObjectId == ObjectInfo.Id) return; // Ignore self

            if (_phase.Previous != notification.PreviousState ||
                _phase.Current != notification.CurrentState)
            {
                // Sync state
                _phase = new(notification.PreviousState, notification.CurrentState);
                RequestForInteraction();
            }
        }

        public override void Deactivate()
        {
            ActivePal3.Session.Executors.UnRegister(this);

            if (_meshCollider != null)
            {
                _meshCollider.Destroy();
                _meshCollider = null;
            }

            base.Deactivate();
        }
    }

    public sealed class ThreePhaseBridgeObject : SceneObject,
        ICommandExecutor<ThreePhaseSwitchStateChangedNotification>
    {
        private const float BRIDGE_ANIMATION_DURATION = 2f;
        private const float BRIDGE_MOVEMENT_DISTANCE = 3.65f;

        private StandingPlatformController _standingPlatformController;

        private readonly SceneStateManager _sceneStateManager;

        private bool _isMovingAlongYAxis;
        private bool _isMovingTowardsNegativeAxis = true;

        public ThreePhaseBridgeObject(ScnObjectInfo objectInfo, GameScene owner)
            : base(objectInfo, owner)
        {
            _sceneStateManager = Owner.Story.SceneState;

            // Three-phase bridges in scene M13-3 and M13-4 are moving along Y axis
            if (SceneInfo.Is("m13", "3") ||
                SceneInfo.Is("m13", "4"))
            {
                _isMovingAlongYAxis = true;
            }
        }

        public override GameEntity Activate(GameResourceProvider resourceProvider, Color tintColor)
        {
            if (IsActivated) return GetGameEntity();
            GameEntity sceneObjectGameEntity = base.Activate(resourceProvider, tintColor);

            Bounds bounds = GetMeshBounds();

            // Parameters[5] == 1 means not walkable
            if (ObjectInfo.Parameters[5] == 0)
            {
                _standingPlatformController = sceneObjectGameEntity.Attach(new StandingPlatformController(Owner.Story.Player));
                _standingPlatformController.Init(bounds, ObjectInfo.LayerIndex);
            }

            if (!_sceneStateManager.TryGetSceneObjectStateOverride(
                    SceneInfo.CityName, SceneInfo.SceneName, ObjectInfo.Id, out _) &&
                _isMovingAlongYAxis)
            {
                sceneObjectGameEntity.Transform.Position +=
                    sceneObjectGameEntity.Transform.Up * -BRIDGE_MOVEMENT_DISTANCE;
            }

            ActivePal3.Session.Executors.Register(this);

            return sceneObjectGameEntity;
        }

        public override bool IsDirectlyInteractable(float distance) => false;

        public override bool ShouldGoToCutsceneWhenInteractionStarted() => true;

        public override IEnumerator InteractAsync(InteractionContext ctx)
        {
            UETransform transform = GetGameEntity().Transform;

            Vector3 movingDirection = transform.Right;

            // Bridges that move along Y axis
            if (_isMovingAlongYAxis)
            {
                movingDirection = transform.Up;
            }

            Vector3 finalPosition = transform.Position +
                                    movingDirection * ((_isMovingTowardsNegativeAxis ? -1 : 1) * BRIDGE_MOVEMENT_DISTANCE);

            yield return transform.MoveAsync(finalPosition,
                BRIDGE_ANIMATION_DURATION,
                AnimationCurveType.Sine);

            SaveCurrentPosition();
        }

        public void Execute(ThreePhaseSwitchStateChangedNotification notification)
        {
            _isMovingAlongYAxis = notification.IsBridgeMovingAlongYAxis;
            _isMovingTowardsNegativeAxis = new SwitchPhase(notification.PreviousState, notification.CurrentState).BridgeDirection < 0;
            RequestForInteraction();
        }

        public override void Deactivate()
        {
            ActivePal3.Session.Executors.UnRegister(this);

            if (_standingPlatformController != null)
            {
                _standingPlatformController.Destroy();
                _standingPlatformController = null;
            }

            base.Deactivate();
        }
    }
}
