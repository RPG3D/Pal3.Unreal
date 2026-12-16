// ---------------------------------------------------------------------------------------------
//  Copyright (c) 2021-2025, Jiaqi (0x7c13) Liu. All rights reserved.
//  See LICENSE file in the project root for license information.
// ---------------------------------------------------------------------------------------------

namespace Pal3.Game.Actor.Controllers
{
    using System;
    using System.Collections;
    using Command;
    using Command.Extensions;
    using Core.Command;
    using Core.Command.SceCommands;
    using Core.Contract.Constants;
    using Core.Contract.Enums;
    using Data;
    using Engine.Core.Abstraction;
    using Engine.Core.Implementation;
    using Engine.Coroutine;
    using Engine.Extensions;
    using Engine.Logging;
    using Engine.Renderer;
    using GamePlay;
    using Script.Waiter;
    using State;
    using global::Pal3.Presentation;

    public abstract class ActorActionController : GameEntityScript,
        ICommandExecutor<ActorStopActionAndStandCommand>,
        ICommandExecutor<ActorEnablePlayerControlCommand>,
        ICommandExecutor<ActorShowEmojiCommand>,
        ICommandExecutor<ActorShowEmoji2Command>,
        ICommandExecutor<GameStateChangedNotification>,
        ICommandExecutor<ActorPerformActionCommand>
    {
        private const float EMOJI_ANIMATION_FPS = 5f;
        private const float ACTOR_COLLIDER_RADIUS_MIN = 0.5f;
        private const float ACTOR_COLLIDER_RADIUS_MAX = 1.5f;

        private GameResourceProvider _resourceProvider;
        private ActorBase _actor;

        private bool _isDropShadowEnabled;
        private GameEntity _shadow;
        private AnimatedBillboardRenderer? _shadowSpriteRenderer;

        private string _currentAction = string.Empty;

        private bool _hasColliderAndRigidBody;
        private Rigidbody _rigidbody;
        private CapsuleCollider _collider;

        // By default, all none-player actors are kinematic.
        // Also, the player actor is only non-kinematic during gameplay state.
        private bool _isKinematic = true;

        internal void Init(GameResourceProvider resourceProvider,
            ActorBase actor,
            bool hasColliderAndRigidBody,
            bool isDropShadowEnabled)
        {
            _resourceProvider = resourceProvider;
            _actor = actor;
            _hasColliderAndRigidBody = hasColliderAndRigidBody;
            _isDropShadowEnabled = isDropShadowEnabled;
        }

        public string GetCurrentAction()
        {
            return _currentAction;
        }

        public bool IsCurrentActionIdleAction()
        {
            return !string.IsNullOrEmpty(_currentAction) &&
                   string.Equals(_currentAction, _actor.GetIdleAction(), StringComparison.OrdinalIgnoreCase);
        }

        public Rigidbody GetRigidBody()
        {
            return _rigidbody;
        }

        public CapsuleCollider GetCollider()
        {
            return _collider;
        }

        public void PerformAction(ActorActionType actorActionType,
            bool overwrite = false,
            int loopCount = -1,
            WaitUntilCanceled waiter = null)
        {
            PerformAction(ActivePal3.Profile.Actors.ActionToNameMap[actorActionType], overwrite, loopCount, waiter);
        }

        /// <summary>
        /// Start playing the specified action.
        /// </summary>
        /// <param name="actionName">Name of the action to play.</param>
        /// <param name="overwrite">Whether to overwrite the current action.</param>
        /// <param name="loopCount">How many times to play the action. -1 for infinite loop. -2 for playing until the holding point.</param>
        /// <param name="waiter">Waiter to wait until the action is done.</param>
        public virtual void PerformAction(string actionName,
            bool overwrite = false,
            int loopCount = -1,
            WaitUntilCanceled waiter = null)
        {
            _currentAction = actionName.ToLower();

            if (_isDropShadowEnabled)
            {
                SetupShadow(_currentAction);
            }

            if (_hasColliderAndRigidBody)
            {
                SetupCollider();
                SetupRigidBody();
            }
        }

        /// <summary>
        /// Perform one-time action and wait until it's done.
        /// </summary>
        public IEnumerator PerformActionAsync(string actionName)
        {
            WaitUntilCanceled waiter = new();
            PerformAction(actionName, overwrite: true, loopCount: 1, waiter);
            yield return CoroutineYieldInstruction.WaitUntil(() => !waiter.ShouldWait());
        }

        public abstract void PauseAnimation();

        public abstract float GetActorHeight();

        public abstract Bounds GetRendererBounds();

        public abstract Bounds GetMeshBounds();

        internal virtual void DisposeCurrentAction()
        {
            _currentAction = string.Empty;
        }

        internal virtual void DeActivate()
        {
            DisposeCurrentAction();

            if (_shadow != null)
            {
                _shadow.Destroy();
                _shadow = null;
                _shadowSpriteRenderer = null;
            }

            if (_rigidbody != null)
            {
                _rigidbody = null;
            }

            if (_collider != null)
            {
                _collider = null;
            }
        }

        private void SetupShadow(string actionName)
        {
            ActorActionType? actionType = ActivePal3.Profile.Actors.NameToActionMap.ContainsKey(actionName.ToLower()) ?
                ActivePal3.Profile.Actors.NameToActionMap[actionName.ToLower()] : null;

            // Disable shadow for some of the actors.
            if (!ActivePal3.IsPal3A)
            {
                if (_actor.Id == (int) PlayerActorId.HuaYing) return;
            }
            else
            {
                switch (_actor.Id)
                {
                    case (int) PlayerActorId.TaoZi:
                    case (int) FengYaSongActorId.Feng:
                    case (int) FengYaSongActorId.Ya:
                    case (int) FengYaSongActorId.Song:
                        return;
                }
            }

            // Disable shadow for some actions
            if (actionType.HasValue && ActivePal3.Profile.Actors.ActionWithoutShadow.Contains(actionType.Value))
            {
                if (!_shadow.IsNullOrDisposed()) _shadowSpriteRenderer?.SetShown(false);
            }
            else
            {
                if (_shadow.IsNullOrDisposed()) RenderShadow();
                else _shadowSpriteRenderer?.SetShown(true);
            }
        }

        private void SetupCollider()
        {
            if (_collider == null)
            {
                _collider = GameEntity.Attach(new CapsuleCollider());
            }

            Bounds bounds = GetMeshBounds();
            _collider.center = bounds.center;

            // Add a little bit of height to make sure the bottom point of the
            // collider is below the ground. This is to make sure actor can
            // interact with StandingPlatform correctly.
            _collider.height = bounds.size.Y + 1f;

            if (_actor.IsMainActor())
            {
                // Unify the radius of the collider for main actor.
                // This is to make sure the main actor can always have
                // expected behavior when interacting with standing platform.
                _collider.radius = ACTOR_COLLIDER_RADIUS_MIN;
            }
            else
            {
                _collider.radius = MathF.Min(MathF.Max(
                        MathF.Sqrt(bounds.size.X * bounds.size.X + bounds.size.Z * bounds.size.Z) * 0.3f,
                        ACTOR_COLLIDER_RADIUS_MIN),
                    ACTOR_COLLIDER_RADIUS_MAX);
            }
        }

        private void SetupRigidBody()
        {
            if (_rigidbody == null)
            {
                _rigidbody = GameEntity.Attach(new Rigidbody());
                _rigidbody.useGravity = false;
                _rigidbody.constraints = RigidbodyConstraints.FreezePositionY |
                                         RigidbodyConstraints.FreezeRotation;
            }

            GameState currentGameState = _actor.Story.State.GetCurrentState();
            _rigidbody.isKinematic = currentGameState != GameState.Gameplay || _isKinematic;
        }

        private void RenderShadow()
        {
            var sprite = _resourceProvider.GetShadowSprite(out bool usesAlpha);
            if (sprite?.Texture is not { Width: > 0, Height: > 0 } mask) return;
            _shadow = GameEntityFactory.Create("Shadow", GameEntity, worldPositionStays: false);
            // Same 60-unit footprint and 1-unit ground bias as OpenPAL3.
            float side = 60f.ToEngineDistance() * 100f;
            _shadow.Transform.LocalPosition = Vector3.UnitY * 1f.ToEngineDistance();
            _shadow.Transform.LocalScale = new Vector3(side / mask.Height, side / mask.Width, 1);
            _shadowSpriteRenderer = _shadow.Attach(new AnimatedBillboardRenderer());
            _shadowSpriteRenderer.ShowRoleShadow(sprite, usesAlpha);
        }

        private IEnumerator ShowEmojiAnimationAsync(ActorEmojiType emojiType)
        {
            if (!_actor.IsActive) yield break;

            // For some reason, there are 12 emoji types exist in the game script,
            // but only 11 sprite sheet in the data folder (PAL3A has 12 but PAL3 has 11).
            if (!Enum.IsDefined(typeof(ActorEmojiType), emojiType)) yield break;

            WaitUntilCanceled waiter = new();
            _actor.Story.Execute(new ScriptRunnerAddWaiterRequest(waiter));

            ISprite[] sprites = _resourceProvider.GetEmojiSprites(emojiType);

            GameEntity emojiGameEntity = GameEntityFactory.Create($"Emoji_{emojiType.ToString()}",
                GameEntity, worldPositionStays: false);
            emojiGameEntity.Transform.LocalScale = new Vector3(1.5f, 1.5f, 1.5f);
            emojiGameEntity.Transform.LocalPosition = new Vector3(0f, GetActorHeight(), 0f);

            AnimatedBillboardRenderer billboardRenderer = emojiGameEntity.Attach(new AnimatedBillboardRenderer());
            billboardRenderer.Init(sprites, EMOJI_ANIMATION_FPS);

            if (!ActivePal3.IsPal3A)
            {
                string emojiSfx = ActorEmojiConstants.EmojiSfxInfo[emojiType];
                if (!string.IsNullOrEmpty(emojiSfx))
                {
                    _actor.Story.Execute(new PlaySfxCommand(emojiSfx, 1));
                }
            }

            yield return billboardRenderer.PlayAnimationAsync(ActorEmojiConstants.AnimationLoopCountInfo[emojiType]);

            billboardRenderer.Destroy();
            emojiGameEntity.Destroy();
            waiter.CancelWait();
        }

        public void Execute(ActorPerformActionCommand command)
        {
            if (command.ActorId == _actor.Id)
            {
                if (!_actor.IsActive && !_actor.IsMainActor())
                {
                    EngineLogger.LogError("Failed to perform action " +
                                   $"since actor {command.ActorId} is inactive");
                    return;
                }

                // We can safely assume that when loop count > 0 or == -2 (1 time),
                // the requested action will be played for finite times, which means
                // it has to be triggered by the story script and we should wait for
                // the action sequence to complete before executing next command.
                WaitUntilCanceled waiter = null;
                if (command.LoopCount is > 0 or -2)
                {
                    waiter = new WaitUntilCanceled();
                    _actor.Story.Execute(new ScriptRunnerAddWaiterRequest(waiter));
                }
                PerformAction(command.ActionName, true, command.LoopCount, waiter);
            }
        }

        public void Execute(ActorStopActionAndStandCommand command)
        {
            if (_actor.Id != command.ActorId) return;
            PerformAction(_actor.GetIdleAction());
        }

        public void Execute(ActorEnablePlayerControlCommand command)
        {
            _isKinematic = _actor.Id != command.ActorId;

            if (_rigidbody != null)
            {
                _rigidbody.isKinematic = _isKinematic;
            }
        }

        public void Execute(GameStateChangedNotification command)
        {
            if (command.NewState != GameState.Gameplay)
            {
                _isKinematic = true;
            }
            else if (command.NewState == GameState.Gameplay)
            {
                int playerActorId = _actor.Story.Player.GetPlayerActorId();
                _isKinematic = _actor.Id != playerActorId;
            }

            if (_rigidbody != null)
            {
                _rigidbody.isKinematic = _isKinematic;
            }
        }

        public void Execute(ActorShowEmojiCommand command)
        {
            if (_actor.Id != command.ActorId) return;
            StartCoroutine(ShowEmojiAnimationAsync((ActorEmojiType) command.EmojiId));
        }

        public void Execute(ActorShowEmoji2Command command)
        {
            if (_actor.Id != command.ActorId) return;
            StartCoroutine(ShowEmojiAnimationAsync((ActorEmojiType) command.EmojiId));
        }
    }
}
