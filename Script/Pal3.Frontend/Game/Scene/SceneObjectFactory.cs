// ---------------------------------------------------------------------------------------------
//  Copyright (c) 2021-2025, Jiaqi (0x7c13) Liu. All rights reserved.
//  See LICENSE file in the project root for license information.
// ---------------------------------------------------------------------------------------------

namespace Pal3.Game.Scene
{
    using Core.DataReader.Scn;
    using SceneObjects;
    using System;
    using Core.Contract.Enums;

    internal static class SceneObjectFactory
    {
        // SCN reuses numeric IDs 2 and 27 across editions. Keep those choices explicit.
        internal static SceneObject? Create(ScnObjectInfo obj, GameScene scene, bool sideStory) =>
            obj.Type switch
            {
                SceneObjectType.Arrow => new DisabledSceneObject(obj, scene),
                SceneObjectType.AutoTrigger => new AutoTriggerObject(obj, scene),
                SceneObjectType.Billboard => new DisabledSceneObject(obj, scene),
                SceneObjectType.Chest => new ChestObject(obj, scene),
                SceneObjectType.Climbable => new ClimbableObject(obj, scene),
                SceneObjectType.ColdWeapon => new DisabledSceneObject(obj, scene),
                SceneObjectType.Collectable => new CollectableObject(obj, scene),
                SceneObjectType.DivineTreePortal => new DivineTreePortalObject(obj, scene),
                SceneObjectType.Door => new DoorObject(obj, scene),
                SceneObjectType.FallableWeapon => new DisabledSceneObject(obj, scene),
                SceneObjectType.General => new GeneralSceneObject(obj, scene),
                SceneObjectType.InvestigationTrigger => new InvestigationTriggerObject(obj, scene),
                SceneObjectType.JumpableArea => new JumpableAreaObject(obj, scene),
                SceneObjectType.LiftingPlatform => new LiftingPlatformObject(obj, scene),
                SceneObjectType.MovableCarrier => new MovableCarrierObject(obj, scene),
                SceneObjectType.PedalSwitch => new PedalSwitchObject(obj, scene),
                SceneObjectType.PiranhaFlower => new PiranhaFlowerObject(obj, scene),
                SceneObjectType.PreciseTrigger => new DisabledSceneObject(obj, scene),
                SceneObjectType.RareChest => new RareChestObject(obj, scene),
                SceneObjectType.SavingPoint => new DisabledSceneObject(obj, scene),
                SceneObjectType.SceneSfx => new SceneSfxObject(obj, scene),
                SceneObjectType.Shakeable => new CollidableObject(obj, scene),
                SceneObjectType.SlideWay => new SlideWayObject(obj, scene),
                SceneObjectType.StaticOrAnimated => new StaticOrAnimatedObject(obj, scene),
                SceneObjectType.Trap => new TrapObject(obj, scene),
                SceneObjectType.VirtualInvestigationTrigger => new InvestigationTriggerObject(obj, scene),
                SceneObjectType.WindBlower => new DisabledSceneObject(obj, scene),

                SceneObjectType.Collidable when !sideStory => new CollidableObject(obj, scene),
                SceneObjectType.DivineTreeFlower when !sideStory => new DivineTreeFlowerObject(obj, scene),
                SceneObjectType.Elevator when !sideStory => new ElevatorObject(obj, scene),
                SceneObjectType.ElevatorDoor when !sideStory => new ElevatorDoorObject(obj, scene),
                SceneObjectType.ElevatorPedal when !sideStory => new ElevatorPedalObject(obj, scene),
                SceneObjectType.EyeBall when !sideStory => new EyeBallObject(obj, scene),
                SceneObjectType.FallableObstacle when !sideStory => new FallableObstacleObject(obj, scene),
                SceneObjectType.GravitySwitch when !sideStory => new GravitySwitchObject(obj, scene),
                SceneObjectType.Impulsive when !sideStory => new ImpulsiveObject(obj, scene),
                SceneObjectType.Pushable when !sideStory => new PushableObject(obj, scene),
                SceneObjectType.RotatingBridge when !sideStory => new RotatingBridgeObject(obj, scene),
                SceneObjectType.SpecialSwitch when !sideStory => new SpecialSwitchObject(obj, scene),
                SceneObjectType.SuspensionBridge when !sideStory => new SuspensionBridgeObject(obj, scene),
                SceneObjectType.Switch when !sideStory => new SwitchObject(obj, scene),
                SceneObjectType.SwordBridge when !sideStory => new SwordBridgeObject(obj, scene),
                SceneObjectType.WaterSurfaceRoadBlocker when !sideStory => new WaterSurfaceRoadBlockerObject(obj, scene),
                SceneObjectType.WishPool when !sideStory => new DisabledSceneObject(obj, scene),

                SceneObjectType.ElementSwitch when sideStory => new ElementSwitchObject(obj, scene),
                SceneObjectType.MushroomBridge when sideStory => new MushroomBridgeObject(obj, scene),
                SceneObjectType.Paperweight when sideStory => new PaperweightObject(obj, scene),
                SceneObjectType.PaperweightDesk when sideStory => new PaperweightDeskObject(obj, scene),
                SceneObjectType.RetractableBlocker when sideStory => new RetractableBlockerObject(obj, scene),
                SceneObjectType.RoadElevatorOrBlocker when sideStory => new RoadElevatorOrBlockerObject(obj, scene),
                SceneObjectType.RotatingWall when sideStory => new RotatingWallObject(obj, scene),
                SceneObjectType.SectorBridge when sideStory => new SectorBridgeObject(obj, scene),
                SceneObjectType.Teapot when sideStory => new TeapotObject(obj, scene),
                SceneObjectType.ThreePhaseBridge when sideStory => new ThreePhaseBridgeObject(obj, scene),
                SceneObjectType.ThreePhaseSwitch when sideStory => new ThreePhaseSwitchObject(obj, scene),
                SceneObjectType.ToggleSwitch when sideStory => new ToggleSwitchObject(obj, scene),
                SceneObjectType.WaterSurface when sideStory => new WaterSurfaceObject(obj, scene),
                _ => null
            };
    }

    public enum SceneObjectModelType
    {
        None          = 0,
        PolModel      = 2,
        CvdModel      = 3,
        EffectModel   = 4,
    }

    public static class SceneObjectModelTypeResolver
    {
        public static SceneObjectModelType GetType(string fileName)
        {
            if (string.IsNullOrEmpty(fileName))
            {
                return SceneObjectModelType.None;
            }

            if (fileName[0] == '+')
            {
                return SceneObjectModelType.EffectModel;
            }

            if (fileName.EndsWith(".pol", StringComparison.OrdinalIgnoreCase))
            {
                return SceneObjectModelType.PolModel;
            }

            if (fileName.EndsWith(".cvd", StringComparison.OrdinalIgnoreCase))
            {
                return SceneObjectModelType.CvdModel;
            }

            return SceneObjectModelType.None;
        }
    }
}
