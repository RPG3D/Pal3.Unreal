// ---------------------------------------------------------------------------------------------
//  Copyright (c) 2021-2025, Jiaqi (0x7c13) Liu. All rights reserved.
//  See LICENSE file in the project root for license information.
// ---------------------------------------------------------------------------------------------

namespace Pal3.Game.Scene.SceneObjects
{
    using System;
    using System.Collections;
    using Common;
    using Core.Contract.Enums;
    using Core.DataReader.Scn;
    using Data;
    using Engine.Core.Abstraction;
    using Engine.Extensions;
    using Engine.Renderer;
    using Color = Core.Primitives.Color;
    using System.Threading;
    using Core.Utilities;
    using Engine.Core.Implementation;
    using Engine.Coroutine;
    using global::Pal3.Presentation;
    using Rendering.Renderer;

    public sealed class GeneralSceneObject : SceneObject
    {
        private SceneObjectMeshCollider _meshCollider;

        public GeneralSceneObject(ScnObjectInfo objectInfo, GameScene owner)
            : base(objectInfo, owner)
        {
        }

        public override GameEntity Activate(GameResourceProvider resourceProvider, Color tintColor)
        {
            if (IsActivated) return GetGameEntity();

            GameEntity sceneObjectGameEntity = base.Activate(resourceProvider, tintColor);

            // Don't cast shadow on the map entrance/exit indicator.
            // Those indicators are general objects which have Info.Parameters[0] set to 1
            if (ObjectInfo.Parameters[0] == 1)
            {
                foreach (StaticMeshRenderer meshRenderer in
                         sceneObjectGameEntity.GetComponentsInChildren<StaticMeshRenderer>())
                {
                    meshRenderer.ReceiveShadows = false;
                }
            }

            if (!ActivePal3.IsPal3A)
            {
                // The general object 18 in M10-5 scene should block player
                if (ObjectInfo is { Id: 18 } &&
                    SceneInfo.Is("m10", "5"))
                {
                    _meshCollider = sceneObjectGameEntity.Attach(new SceneObjectMeshCollider());
                }
                // The general object 15 in M15-2 scene should block player
                if (ObjectInfo is { Id: 15 } &&
                    SceneInfo.Is("m15", "2"))
                {
                    _meshCollider = sceneObjectGameEntity.Attach(new SceneObjectMeshCollider());
                }
                // All general objects (except indicators or object 45 in M22-3)
                // in M22 scene should block player
                if (SceneInfo.IsCity("m22") &&
                    ObjectInfo.Parameters[0] == 0 &&
                    !(SceneInfo.IsScene("3") && ObjectInfo is { Id: 45 }))
                {
                    _meshCollider = sceneObjectGameEntity.Attach(new SceneObjectMeshCollider());
                }
                // All general objects (except indicators) in M24 scene should block player
                if (SceneInfo.IsCity("m24") &&
                    ObjectInfo.Parameters[0] == 0)
                {
                    _meshCollider = sceneObjectGameEntity.Attach(new SceneObjectMeshCollider());
                }
            }
            else
            {
                // Object 46 in scene M03-1 should block player
                if (SceneInfo.Is("m03", "1") && ObjectInfo.Id == 46)
                {
                    _meshCollider = sceneObjectGameEntity.Attach(new SceneObjectMeshCollider());
                }
                // Object 15 in scene M12-1 should block player
                if (SceneInfo.Is("m12", "1") && ObjectInfo.Id == 15)
                {
                    _meshCollider = sceneObjectGameEntity.Attach(new SceneObjectMeshCollider());
                    _meshCollider.Init(new Vector3(2.5f, 0f, 0f));
                }
                // Object 11 in scene M18-4 should block player
                if (SceneInfo.Is("m18", "4") && ObjectInfo.Id == 11)
                {
                    _meshCollider = sceneObjectGameEntity.Attach(new SceneObjectMeshCollider());
                    _meshCollider.Init(new Vector3(1f, 0f, 1f));
                }
            }

            return sceneObjectGameEntity;
        }

        public override bool IsDirectlyInteractable(float distance) => false;

        public override bool ShouldGoToCutsceneWhenInteractionStarted() => false;

        public override IEnumerator InteractAsync(InteractionContext ctx)
        {
            yield break;
        }

        public override void Deactivate()
        {
            if (_meshCollider != null)
            {
                _meshCollider.Destroy();
                _meshCollider = null;
            }

            base.Deactivate();
        }
    }

    /// <summary>
    /// Disabled scene objects will not be loaded to the scene.
    /// </summary>
    public sealed class DisabledSceneObject : SceneObject
    {
        public DisabledSceneObject(ScnObjectInfo objectInfo, GameScene owner)
            : base(objectInfo, owner, hasModel: false)
        {
        }

        public override bool IsDirectlyInteractable(float distance) => false;

        public override bool ShouldGoToCutsceneWhenInteractionStarted() => false;

        public override IEnumerator InteractAsync(InteractionContext ctx)
        {
            yield break;
        }
    }

    public sealed class StaticOrAnimatedObject : SceneObject
    {
        public StaticOrAnimatedObject(ScnObjectInfo objectInfo, GameScene owner)
            : base(objectInfo, owner)
        {
        }

        public override GameEntity Activate(GameResourceProvider resourceProvider, Color tintColor)
        {
            if (IsActivated) return GetGameEntity();
            GameEntity sceneObjectGameEntity = base.Activate(resourceProvider, tintColor);

            // Should block the player if Parameters[0] is 0
            if (ObjectInfo.Parameters[0] == 0)
            {
                sceneObjectGameEntity.Attach(new SceneObjectMeshCollider());
            }

            sceneObjectGameEntity.Attach(new StaticOrAnimatedObjectController()).Init(ObjectInfo.Parameters);
            return sceneObjectGameEntity;
        }

        public override bool IsDirectlyInteractable(float distance) => false;

        public override bool ShouldGoToCutsceneWhenInteractionStarted() => true;

        public override IEnumerator InteractAsync(InteractionContext ctx)
        {
            if (IsActivated && ModelType == SceneObjectModelType.CvdModel)
            {
                GetCvdModelRenderer().StartOneTimeAnimation(true);
            }

            yield break;
        }
    }

    internal sealed class StaticOrAnimatedObjectController : TickableGameEntityScript
    {
        private int[] _parameters;
        private float _initYPosition;
        private CancellationTokenSource _animationCts;

        protected override void OnEnableGameEntity()
        {
        }

        protected override void OnDisableGameEntity()
        {
            if (_animationCts is {IsCancellationRequested: false})
            {
                _animationCts.Cancel();
            }
        }

        public void Init(int[] parameters)
        {
            _parameters = parameters;

            _initYPosition = Transform.LocalPosition.Y;

            // Randomly play animation if Parameters[1] == 0 for Cvd modeled objects.
            if (_parameters[1] == 0)
            {
                if (GameEntity.GetComponent<CvdModelRenderer>() is {} cvdModelRenderer)
                {
                    _animationCts = new CancellationTokenSource();
                    StartCoroutine(PlayAnimationRandomlyAsync(cvdModelRenderer, _animationCts.Token));
                }
            }
        }

        // Play animation with random wait time.
        private IEnumerator PlayAnimationRandomlyAsync(CvdModelRenderer cvdModelRenderer,
            CancellationToken cancellationToken)
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                yield return CoroutineYieldInstruction.WaitForSeconds(RandomGenerator.Range(0.5f, 3.5f));
                if (cancellationToken.IsCancellationRequested) yield break;
                yield return cvdModelRenderer.PlayOneTimeAnimationAsync(true);
            }
        }

        protected override void OnLateUpdateGameEntity(float deltaTime)
        {
            switch (_parameters[2])
            {
                // Parameters[2] describes animated object's default animation.
                // 0 means no animation.
                // 1 means the object is animated up and down (sine curve).
                // 2 means the object is animated with constant rotation.
                case 1:
                {
                    Vector3 currentPosition = Transform.LocalPosition;
                    Transform.LocalPosition = new Vector3(currentPosition.X,
                        _initYPosition + MathF.Sin((float)GameClock.Seconds) / 6f,
                        currentPosition.Z);
                    break;
                }
                case 2:
                {
                    Transform.RotateAround(Transform.Position,
                        Transform.Up,
                        deltaTime * 80f);
                    break;
                }
            }
        }
    }
}
