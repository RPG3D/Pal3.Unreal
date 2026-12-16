// ---------------------------------------------------------------------------------------------
//  Copyright (c) 2021-2025, Jiaqi (0x7c13) Liu. All rights reserved.
//  See LICENSE file in the project root for license information.
// ---------------------------------------------------------------------------------------------

namespace Pal3.Core.Command.SceCommands
{
    [SceCommand(20, "查找一个到TileMap上（X，Y）的路径，并使角色按此路径移动，参数：角色ID，TileMap中X坐标，TileMap中Y坐标，运动模式（0走，1跑，2后退）")]
    public sealed class ActorPathToCommand(int actorId, int tileXPosition, int tileYPosition, int mode) : ICommand
    {
        [SceActorId] public int ActorId { get; set; } = actorId;
        public int TileXPosition { get; } = tileXPosition;
        public int TileYPosition { get; } = tileYPosition;
        public int Mode { get; } = mode;
    }

    [SceCommand(21, "瞬间移动角色到TileMap中该点，参数：角色ID，TileMap中X坐标，TileMap中Y坐标")]
    public sealed class ActorSetTilePositionCommand(int actorId, int tileXPosition, int tileYPosition) : ICommand
    {
        [SceActorId] public int ActorId { get; set; } = actorId;
        public int TileXPosition { get; } = tileXPosition;
        public int TileYPosition { get; } = tileYPosition;
    }

    [SceCommand(22, "使角色执行一个动作，参数：角色ID，动作编号，播放次数（-1表示一直循环播放,-2表示播放一次后保持）")]
    public sealed class ActorPerformActionCommand(int actorId, string actionName, int loopCount) : ICommand
    {
        [SceActorId] public int ActorId { get; set; } = actorId;
        public string ActionName { get; } = actionName;
        public int LoopCount { get; } = loopCount;
    }

    [SceCommand(23, "瞬间使角色面向的方向改变，参数：角色ID，方向（方向值为0-7）")]
    public sealed class ActorSetFacingDirectionCommand(int actorId, int direction) : ICommand
    {
        [SceActorId] public int ActorId { get; set; } = actorId;

        public int Direction { get; } = direction;
    }

    [SceCommand(24, "转动角色面向的方向，参数：角色ID，转过多少角度（-360~360）")]
    public sealed class ActorRotateFacingCommand(int actorId, int degrees) : ICommand
    {
        [SceActorId] public int ActorId { get; set; } = actorId;

        public int Degrees { get; } = degrees;
    }

    [SceCommand(28, "设置角色是否激活，参数：角色ID，是否激活（1是0否）")]
    public sealed class ActorActivateCommand(int actorId, int isActive) : ICommand
    {
        [SceActorId] public int ActorId { get; set; } = actorId;
        public int IsActive { get; } = isActive;
    }

    [SceCommand(29, "设置角色的对话脚本，参数：角色ID，脚本ID")]
    public sealed class ActorSetScriptCommand(int actorId, int scriptId) : ICommand
    {
        [SceActorId] public int ActorId { get; set; } = actorId;
        public int ScriptId { get; } = scriptId;
    }

    [SceCommand(41, "设置角色某项属性值的数值参数：角色ID，属性值类型，数值")]
    public sealed class ActorSetAttributeValueCommand(int actorId, int attributeType, int value) : ICommand
    {
        [SceActorId] public int ActorId { get; set; } = actorId;
        public int AttributeType { get; } = attributeType;
        public int Value { get; } = value;
    }

    [SceCommand(51, "某个主角学会新特技，参数：主角ID，特技ID")]
    public sealed class ActorAddSkillCommand(int actorId, int skillId) : ICommand
    {
        [SceActorId] public int ActorId { get; set; } = actorId;
        public int SkillId { get; } = skillId;
    }

    [SceCommand(54, "设置主角的某项属性为满值，例如精加满，参数：角色ID，属性值类型")]
    public sealed class ActorSetAttributeToFullCommand(int actorId, int attributeType) : ICommand
    {
        [SceActorId] public int ActorId { get; set; } = actorId;
        public int AttributeType { get; } = attributeType;
    }

    [SceCommand(71, "使角色结束当前行为，并站立在当前位置，参数：角色ID")]
    public sealed class ActorStopActionAndStandCommand(int actorId) : ICommand
    {
        [SceActorId] public int ActorId { get; set; } = actorId;
    }

    [SceCommand(72, "在角色头顶出现表情符号，参数：角色ID，表情编号ID")]
    public sealed class ActorShowEmojiCommand(int actorId, int emojiId) : ICommand
    {
        [SceActorId] public int ActorId { get; set; } = actorId;
        public int EmojiId { get; } = emojiId;
    }

    [SceCommand(74, "使当前玩家操纵角色攀爬场景物品，参数：场景物品ID，向上或向下（1上0下）")]
    public sealed class ActorPerformClimbActionCommand(int objectId, int climbUp) : ICommand
    {
        public int ObjectId { get; } = objectId;
        public int ClimbUp { get; } = climbUp;
    }

    [SceCommand(116, "给角色更换纹理贴图参数：角色ID，贴图名")]
    public sealed class ActorChangeTextureCommand(int actorId, string textureName) : ICommand
    {
        [SceActorId] public int ActorId { get; set; } = actorId;
        public string TextureName { get; } = textureName;
    }

    [SceCommand(135, "角色淡出")]
    public sealed class ActorFadeOutCommand(int actorId) : ICommand
    {
        [SceActorId] public int ActorId { get; set; } = actorId;
    }

    [SceCommand(136, "角色淡入")]
    public sealed class ActorFadeInCommand(int actorId) : ICommand
    {
        [SceActorId] public int ActorId { get; set; } = actorId;
    }

    [SceCommand(150, "使角色预加载一个动作，参数：角色ID，动作编号")]
    public sealed class ActorLoadActionCommand(int actorId, string actionName) : ICommand
    {
        [SceActorId] public int ActorId { get; set; } = actorId;
        public string ActionName { get; } = actionName;
    }

    [EditionOnly(Pal3Edition.SideStory)]
    [SceCommand(173, "在角色头顶出现表情符号，参数：角色ID，表情编号ID")]
    public sealed class ActorShowEmoji2Command(int actorId, int emojiId) : ICommand
    {
        [SceActorId] public int ActorId { get; set; } = actorId;
        public int EmojiId { get; } = emojiId;
    }

    [SceCommand(178, "给角色设置Y坐标参数：角色ID，Y坐标（原GameBox引擎下的Y坐标单位）")]
    public sealed class ActorSetYPositionCommand(int actorId, float gameBoxYPosition) : ICommand
    {
        [SceActorId] public int ActorId { get; set; } = actorId;
        public float GameBoxYPosition { get; } = gameBoxYPosition;
    }

    [EditionOnly(Pal3Edition.SideStory)]
    [SceCommand(179, "查找一个到TileMap上（X，Y）的路径，并使角色按此路径走动，参数：角色ID，TileMap中X坐标，TileMap中Y坐标，动作名")]
    public sealed class ActorWalkToUsingActionCommand(int actorId, int tileXPosition, int tileYPosition, string action) : ICommand
    {
        [SceActorId] public int ActorId { get; set; } = actorId;
        public int TileXPosition { get; } = tileXPosition;
        public int TileYPosition { get; } = tileYPosition;
        public string Action { get; } = action;
    }

    [EditionOnly(Pal3Edition.SideStory)]
    [SceCommand(184, "更改角色透明度，参数：角色ID，透明度(0-1f)")]
    public sealed class ActorChangeTransparencyCommand(int actorId, float alpha) : ICommand
    {
        [SceActorId] public int ActorId { get; set; } = actorId;
        public float Alpha { get; } = alpha;
    }

    [SceCommand(201, "使角色向指定位置走,直到走出屏幕（不一定走到指定的点），参数：角色ID，TileMap中X坐标，TileMap中Y坐标，运动模式（0走，1跑）")]
    public sealed class ActorMoveOutOfScreenCommand(int actorId, int tileXPosition, int tileYPosition, int mode) : ICommand
    {
        [SceActorId] public int ActorId { get; set; } = actorId;
        public int TileXPosition { get; } = tileXPosition;
        public int TileYPosition { get; } = tileYPosition;
        public int Mode { get; } = mode;
    }

    [SceCommand(203, "设置角色所在的地层，参数：ID，层数（0或1）")]
    public sealed class ActorSetNavLayerCommand(int actorId, int layerIndex) : ICommand
    {
        [SceActorId] public int ActorId { get; set; } = actorId;
        public int LayerIndex { get; } = layerIndex;
    }

    [SceCommand(204, "设置玩家控制哪个主角，参数：主角ID")]
    public sealed class ActorEnablePlayerControlCommand(int actorId) : ICommand
    {
        [SceActorId] public int ActorId { get; set; } = actorId;
    }

    [SceCommand(205, "设置某个角色是否可以重叠（关闭碰撞）,参数：角色ID，是否可重叠(1可0不可)")]
    public sealed class ActorChangeColliderSettingCommand(int actorId, int disableCollider) : ICommand
    {
        [SceActorId] public int ActorId { get; set; } = actorId;
        public int DisableCollider { get; } = disableCollider;
    }

    [SceCommand(206, "指定角色的缩放系数，参数：角色ID，缩放系数")]
    public sealed class ActorChangeScaleCommand(int actorId, float scale) : ICommand
    {
        [SceActorId] public int ActorId { get; set; } = actorId;
        public float Scale { get; } = scale;
    }

    [SceCommand(207, "指定角色是否在PerformAction指令完成后自动切换成站立的动作，参数：角色ID，是否自动站立（1是0否）")]
    public sealed class ActorAutoStandCommand(int actorId, int autoStand) : ICommand
    {
        [SceActorId] public int ActorId { get; set; } = actorId;
        public int AutoStand { get; } = autoStand;
    }

    [SceCommand(208, "角色向后平移，参数：角色ID，距离（原GameBox引擎下的距离单位）")]
    public sealed class ActorMoveBackwardsCommand(int actorId, float gameBoxDistance) : ICommand
    {
        [SceActorId] public int ActorId { get; set; } = actorId;
        public float GameBoxDistance { get; } = gameBoxDistance;
    }

    [SceCommand(209, "设定一个角色面向另一个角色（的位置），参数：被设置的角色的ID，面向的角色的ID")]
    public sealed class ActorLookAtActorCommand(int actorId, int lookAtActorId) : ICommand
    {
        [SceActorId] public int ActorId { get; set; } = actorId;

        [SceActorId] public int LookAtActorId { get; set; } = lookAtActorId;
    }

    [SceCommand(210, "转动角色的方向，参数：ID，方向（方向值为0-7）")]
    public sealed class ActorRotateFacingDirectionCommand(int actorId, int direction) : ICommand
    {
        [SceActorId] public int ActorId { get; set; } = actorId;

        public int Direction { get; } = direction;
    }

    [SceCommand(214, "查找一个到TileMap上（X，Y）的路径，并使角色按此路径移动，移动中使用指定动作参数：角色ID，TileMap中X坐标，TileMap中Y坐标，动作类型（0走，1跑，2后退）")]
    public sealed class ActorMoveToCommand(int actorId, int tileXPosition, int tileYPosition, int mode) : ICommand
    {
        [SceActorId] public int ActorId { get; set; } = actorId;
        public int TileXPosition { get; } = tileXPosition;
        public int TileYPosition { get; } = tileYPosition;
        public int Mode { get; } = mode;
    }

    [SceCommand(221, "ActorPerformActionCommand的循环次数为-1或-2时需要用此命令结束，参数：角色ID")]
    public sealed class ActorStopActionCommand(int actorId) : ICommand
    {
        [SceActorId] public int ActorId { get; set; } = actorId;
    }
}
