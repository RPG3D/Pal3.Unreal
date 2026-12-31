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
    using Engine.Animation;
    using Engine.Core.Abstraction;
    using Engine.Core.Implementation;
    using Data;
    using Engine.Extensions;
    using Color = Core.Primitives.Color;

    public sealed class WaterSurfaceObject : SceneObject
    {

        public WaterSurfaceObject(ScnObjectInfo objectInfo, GameScene owner)
            : base(objectInfo, owner)
        {
        }

        public override bool IsDirectlyInteractable(float distance) => false;

        public override bool ShouldGoToCutsceneWhenInteractionStarted() => true;

        public override IEnumerator InteractAsync(InteractionContext ctx)
        {
            if (!IsInteractableBasedOnTimesCount()) yield break;

            PlaySfxIfAny();

            UETransform transform = GetGameEntity().Transform;
            var motion = MechanismRoutes.Water(ObjectInfo, transform.Position.Y);
            yield return transform.MoveAsync(transform.Position with { Y = motion.Height },
                motion.Seconds, AnimationCurveType.Sine);

            ChangeAndSaveActivationState(false);
        }
    }

    public sealed class WaterSurfaceRoadBlockerObject : SceneObject
    {


        public WaterSurfaceRoadBlockerObject(ScnObjectInfo objectInfo, GameScene owner)
            : base(objectInfo, owner)
        {
        }

        public override GameEntity Activate(GameResourceProvider resourceProvider, Color tintColor)
        {
            if (IsActivated) return GetGameEntity();
            GameEntity sceneObjectGameEntity = base.Activate(resourceProvider, tintColor);

            UpdateTileMapWhenConditionMet(true);

            return sceneObjectGameEntity;
        }

        public override bool IsDirectlyInteractable(float distance) => false;

        public override bool ShouldGoToCutsceneWhenInteractionStarted() => true;

        public override IEnumerator InteractAsync(InteractionContext ctx)
        {
            if (!IsInteractableBasedOnTimesCount()) yield break;

            var transform = GetGameEntity().Transform;
            var motion = MechanismRoutes.Water(ObjectInfo, transform.Position.Y);
            PlaySfx("wc007");
            yield return transform.MoveAsync(transform.Position with { Y = motion.Height },
                motion.Seconds, AnimationCurveType.Sine);

            ChangeAndSaveActivationState(false);
        }

        public override void Deactivate()
        {
            UpdateTileMapWhenConditionMet(false);
            base.Deactivate();
        }

        // 仙三霹雳堂水面机关对TileMap地砖通过性的特殊处理:
        // * 当水面机关开启之前，需要将地砖类型为土壤的地砖设置为不可通过
        // * 当水面机关开启之后，需要将地砖类型为土壤的地砖设置为可通过
        private void UpdateTileMapWhenConditionMet(bool setSoilFloorAsObstacle)
        {
            if (SceneInfo.IsCity("m09"))
            {
                Owner.GetTilemap()
                    .MarkFloorTypeAsObstacle(FloorType.Soil, setSoilFloorAsObstacle);
            }
        }
    }
}
