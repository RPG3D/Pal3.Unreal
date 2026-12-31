// ---------------------------------------------------------------------------------------------
//  Copyright (c) 2021-2025, Jiaqi (0x7c13) Liu. All rights reserved.
//  See LICENSE file in the project root for license information.
// ---------------------------------------------------------------------------------------------

namespace Pal3.Core.Command.SceCommands
{
    [EditionOnly(Pal3Edition.Original)]
    [SceCommand(42, "设置龙葵形象，参数：0蓝，1红")]
    public sealed class LongKuiSwitchModeCommand(int mode) : ICommand
    {
        public int Mode { get; } = mode;
    }

    [SceCommand(43, "增减好感增，参数：角色ID，增减值")]
    public sealed class FavorAddCommand(int actorId, int changeAmount) : ICommand
    {
        [SceActorId] public int ActorId { get; set; } = actorId;
        public int ChangeAmount { get; } = changeAmount;
    }

    [SceCommand(88, "设置花盈的行为模式,参数：0：隐藏，1：跟随雪见，2：单飞")]
    public sealed class HuaYingSwitchBehaviourModeCommand(int mode) : ICommand
    {
        public int Mode { get; } = mode;
    }

    [SceCommand(89, "让飞行角色飞到某空间点参数：原GameBox引擎下的一个三维坐标（X，Y，Z）")]
    public sealed class FlyingActorFlyToCommand(float gameBoxXPosition, float gameBoxYPosition, float gameBoxZPosition) : ICommand
    {
        public float GameBoxXPosition { get; } = gameBoxXPosition;
        public float GameBoxYPosition { get; } = gameBoxYPosition;
        public float GameBoxZPosition { get; } = gameBoxZPosition;
    }

    [SceCommand(102, "选择当前渲染状态")]
    public sealed class GameSwitchRenderingStateCommand(int state) : ICommand
    {
        public int State { get; } = state;
    }

    [EditionOnly(Pal3Edition.Original)]
    [SceCommand(109, "打开或关闭魔剑养成功能，参数：0关闭1打开")]
    public sealed class FeatureEnableSwordPurifyingCommand(int enable) : ICommand
    {
        public int Enable { get; } = enable;
    }

    [SceCommand(110, "打开或关闭降妖谱功能，参数：0关闭，1打开")]
    public sealed class FeatureEnableJusticeBookCommand(int enable) : ICommand
    {
        public int Enable { get; } = enable;
    }

    [SceCommand(125, "大地图打开或关闭某个区域，参数：区域ID，0关闭，1显示但不可飞行，2显示且可以飞行")]
    public sealed class WorldMapEnableRegionCommand(int region, int enablementFlag) : ICommand
    {
        public int Region { get; } = region;
        public int EnablementFlag { get; } = enablementFlag;
    }

    [EditionOnly(Pal3Edition.Original)]
    [SceCommand(138, "打开或关闭魔剑技功能，参数：0关闭，1打开")]
    public sealed class FeatureEnableSwordSkillCommand(int enable) : ICommand
    {
        public int Enable { get; } = enable;
    }

    [SceCommand(147, "退出游戏到主菜单")]
    public sealed class GameSwitchToMainMenuCommand : ICommand { }

    [SceCommand(154, "控制引路蜂飞向指定位置参数：Nav层，TileMap中X坐标，TileMap中Y坐标")]
    public sealed class NavigationBeeFlyToCommand(int navLayerIndex, int tileXPosition, int tileYPosition) : ICommand
    {
        public int NavLayerIndex { get; } = navLayerIndex;
        public int TileXPosition { get; } = tileXPosition;
        public int TileYPosition { get; } = tileYPosition;
    }

    [EditionOnly(Pal3Edition.SideStory)]
    [SceCommand(164, "控制雷元戈头上鸟（风雅颂）的显示与隐藏参数：模型类型（0=风，1=雅，2=颂，3=关闭），动作类型（0=静止，1=飞行）")]
    public sealed class FengYaSongCommand(int modelType, int actionType) : ICommand
    {
        public int ModelType { get; } = modelType;
        public int ActionType { get; } = actionType;
    }

    [EditionOnly(Pal3Edition.SideStory)]
    [SceCommand(169, "开启主线或支线任务，参数：任务ID")]
    public sealed class TaskOpenCommand(string taskId) : ICommand
    {
        public string TaskId { get; } = taskId;
    }

    [EditionOnly(Pal3Edition.SideStory)]
    [SceCommand(170, "完成主线或支线任务，参数：任务ID")]
    public sealed class TaskCompleteCommand(string taskId) : ICommand
    {
        public string TaskId { get; } = taskId;
    }

    [EditionOnly(Pal3Edition.SideStory)]
    [SceCommand(177, "设置开启/关闭王蓬絮战斗中变身（朱仙变），参数：0关闭，1开启")]
    public sealed class WangPengXuEnableCombatTransformCommand: ICommand
    {
        public WangPengXuEnableCombatTransformCommand(
            int enabled)
        {
            Enabled = enabled;
        }

        public int Enabled { get; }
    }

    [EditionOnly(Pal3Edition.SideStory)]
    [SceCommand(194, "PAL3A游戏结束的最后一个指令，标示游戏通关")]
    public sealed class GameCompleteCommand : ICommand { }

    [EditionOnly(Pal3Edition.SideStory)]
    [SceCommand(199, "开启南宫煌身体异常时（快要变身）的特效")]
    public sealed class NanGongHuangEnableTransformEffectCommand : ICommand { }

    [EditionOnly(Pal3Edition.SideStory)]
    [SceCommand(200, "关闭南宫煌身体异常时（快要变身）的特效")]
    public sealed class NanGongHuangDisableTransformEffectCommand : ICommand { }
}
