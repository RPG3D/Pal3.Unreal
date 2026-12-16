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
    using Core.Contract.Enums;
    using Core.DataReader.Scn;
    using Data;
    using Engine.Core.Abstraction;

    using Color = Core.Primitives.Color;

    public sealed class EyeBallObject : SceneObject,
        ICommandExecutor<PlayerActorTilePositionUpdatedNotification>
    {
        private readonly Tilemap _tilemap;

        public EyeBallObject(ScnObjectInfo objectInfo, GameScene owner)
            : base(objectInfo, owner)
        {
            _tilemap = Owner.GetTilemap();
        }

        public override GameEntity Activate(GameResourceProvider resourceProvider,
            Color tintColor)
        {
            if (IsActivated) return GetGameEntity();
            GameEntity sceneObjectGameEntity = base.Activate(resourceProvider, tintColor);
            ActivePal3.Session.Executors.Register(this);
            return sceneObjectGameEntity;
        }

        public void Execute(PlayerActorTilePositionUpdatedNotification command)
        {
            GameEntity eyeBallGameEntity = GetGameEntity();
            Vector3 actorPosition = _tilemap.GetWorldPosition(
                new TileCoord(command.TileXPosition, command.TileYPosition), command.LayerIndex);
            actorPosition.Y += 3f; // 3f is about the height of the player actor
            eyeBallGameEntity.Transform.LookAt(actorPosition);
        }

        public override bool IsDirectlyInteractable(float distance) => false;

        public override bool ShouldGoToCutsceneWhenInteractionStarted() => true;

        public override IEnumerator InteractAsync(InteractionContext ctx)
        {
            yield break;
        }

        public override void Deactivate()
        {
            ActivePal3.Session.Executors.UnRegister(this);
            base.Deactivate();
        }
    }
}
