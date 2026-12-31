// ---------------------------------------------------------------------------------------------
//  Copyright (c) 2021-2025, Jiaqi (0x7c13) Liu. All rights reserved.
//  See LICENSE file in the project root for license information.
// ---------------------------------------------------------------------------------------------

using System.Collections;
using Engine.Core.Abstraction;

namespace Engine.Core.Implementation
{
    /// <summary>Explicit lifetime for a managed script attached to a UE scene entity.</summary>
    public abstract class GameEntityScript
    {
        public GameEntity GameEntity { get; private set; } = null!;
        public UETransform Transform => GameEntity.Transform;
        public bool IsAttached { get; private set; }
        public bool IsRunning { get; private set; }

        public void AttachToGameEntity(GameEntity owner)
        {
            if (GameEntity != null) throw new InvalidOperationException("A script can only be attached once.");
            GameEntity = owner;
            IsAttached = IsRunning = true;
            OnEnableGameEntity();
        }

        // A scene subtree may take several frames to release. Retire the owner
        // before its first child disappears; keep the usual child-first teardown.
        public void StopFrameUpdates()
        {
            if (!IsRunning) return;
            IsRunning = false;
            CoroutineScheduler.StopAll(this);
        }

        public void DetachFromGameEntity()
        {
            if (!IsAttached) return;
            StopFrameUpdates();
            IsAttached = false;
            OnDisableGameEntity();
        }

        public void Destroy() => GameEntity.Destroy();

        protected void StartCoroutine(IEnumerator routine)
        {
            if (!IsAttached) throw new InvalidOperationException("Cannot start a routine on a detached script.");
            if (IsRunning) CoroutineScheduler.Run(routine, this);
        }

        protected virtual void OnEnableGameEntity() { }
        protected virtual void OnDisableGameEntity() { }
        protected virtual void OnCollisionEnterGameEntity(GameEntity other) { }
        protected virtual void OnCollisionExitGameEntity(GameEntity other) { }
        protected virtual void OnTriggerEnterGameEntity(GameEntity other) { }
        protected virtual void OnTriggerExitGameEntity(GameEntity other) { }
    }

    public abstract class TickableGameEntityScript : GameEntityScript
    {
        public void Tick(float deltaTime) => OnUpdateGameEntity(deltaTime);
        public void LateTick(float deltaTime) => OnLateUpdateGameEntity(deltaTime);
        protected virtual void OnFixedUpdateGameEntity(float deltaTime) { }
        protected virtual void OnUpdateGameEntity(float deltaTime) { }
        protected virtual void OnLateUpdateGameEntity(float deltaTime) { }
    }
}
