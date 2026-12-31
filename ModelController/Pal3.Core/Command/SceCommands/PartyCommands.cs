// ---------------------------------------------------------------------------------------------
//  Copyright (c) 2021-2025, Jiaqi (0x7c13) Liu. All rights reserved.
//  See LICENSE file in the project root for license information.
// ---------------------------------------------------------------------------------------------

namespace Pal3.Core.Command.SceCommands
{
    [SceCommand(25, "玩家队伍散开")]
    public sealed class TeamOpenCommand : ICommand { }

    [SceCommand(26, "玩家队伍合并")]
    public sealed class TeamCloseCommand : ICommand { }

    [SceCommand(27, "是否允许玩家控制当前主角，参数：0不可以，1可以")]
    public sealed class PlayerEnableInputCommand(int enable) : ICommand
    {
        public int Enable { get; } = enable;
    }

    [SceCommand(46, "增加物品，参数：物品ID，个数")]
    public sealed class InventoryAddItemCommand(int itemId, int count) : ICommand
    {
        public int ItemId { get; } = itemId;
        public int Count { get; } = count;
    }

    [SceCommand(47, "拿走一个物品，参数：物品ID")]
    public sealed class InventoryRemoveItemCommand(int itemId) : ICommand
    {
        public int ItemId { get; } = itemId;
    }

    [SceCommand(48, "增减金钱，参数：增减量")]
    public sealed class InventoryAddMoneyCommand(int changeAmount) : ICommand
    {
        public int ChangeAmount { get; } = changeAmount;
    }

    [SceCommand(111, "学会合成术，参数：合成物品的ID")]
    public sealed class PlayerLearnComposeCommand(int objectId) : ICommand
    {
        public int ObjectId { get; } = objectId;
    }

    [SceCommand(124, "与指定场景物品交互，参数：场景物品ID")]
    public sealed class PlayerInteractWithObjectCommand(int sceneObjectId) : ICommand
    {
        public int SceneObjectId { get; } = sceneObjectId;
    }

    [SceCommand(145, "设置目标角色等级（所有当前角色等级的平均值+增加值），参数：角色ID，等级增加值")]
    public sealed class PlayerSetActorLevelCommand : ICommand
    {
        public PlayerSetActorLevelCommand(int actorId, int levelIncrease)
        {
            ActorId = actorId;
            LevelIncrease = levelIncrease;
        }

        public PlayerSetActorLevelCommand(int actorId, int unknown1, int unknown2, int levelIncrease)
        {
            ActorId = actorId;
            Unknown1 = unknown1;
            Unknown2 = unknown2;
            LevelIncrease = levelIncrease;
        }

        [SceActorId] public int ActorId { get; set; }
        [EditionOnly(Pal3Edition.SideStory)]
        public int Unknown1 { get; }
        [EditionOnly(Pal3Edition.SideStory)]
        public int Unknown2 { get; }
        public int LevelIncrease { get; }
    }

    [SceCommand(153, "瞬间回满全队精气神")]
    public sealed class TeamSetAttributeToFullCommand : ICommand { }

    [SceCommand(202, "设置某个主角是否在队伍中出现，参数：主角ID，是否出现（1出现0不出现）")]
    public sealed class TeamAddOrRemoveActorCommand(int actorId, int isIn) : ICommand
    {
        [SceActorId] public int ActorId { get; set; } = actorId;
        public int IsIn { get; } = isIn;
    }

    [SceCommand(211, "进入情节关时队伍散开")]
    public sealed class TeamOpenOnSceneChangeCommand : ICommand { }

    [SceCommand(212, "出情节关时队伍合并")]
    public sealed class TeamCloseOnSceneChangeCommand : ICommand { }
}
