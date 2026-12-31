// ---------------------------------------------------------------------------------------------
//  Copyright (c) 2021-2025, Jiaqi (0x7c13) Liu. All rights reserved.
//  See LICENSE file in the project root for license information.
// ---------------------------------------------------------------------------------------------

namespace Pal3.Core.Command.SceCommands
{
    [SceCommand(79, "播放音效，参数：音效名，循环次数（0表示开始无限循环，-1表示结束循环）")]
    public sealed class PlaySfxCommand(string sfxName, int loopCount) : ICommand
    {
        public string SfxName { get; } = sfxName;
        public int LoopCount { get; } = loopCount;
    }

    [SceCommand(115, "播放动画")]
    public sealed class PlayVideoCommand(string name) : ICommand
    {
        public string Name { get; } = name;
    }

    [SceCommand(133, "播放剧情音乐")]
    public sealed class PlayScriptMusicCommand(string musicName, int loop) : ICommand
    {
        // Music名为"NONE"的时候代表停止播放当前音乐
        public string MusicName { get; } = musicName;
        public int Loop { get; } = loop;
    }

    [SceCommand(134, "停止剧情音乐")]
    public sealed class StopScriptMusicCommand : ICommand { }

    [SceCommand(140, "开启下雪特效，参数：0关闭，1开启")]
    public sealed class EffectShowSnowCommand(int active) : ICommand
    {
        public int Active { get; } = active;
    }

    [SceCommand(141, "设置全局镜头（屏幕）特效，参数：特效模式（-1清除所有特效，0水下效果，1黑白色阶）")]
    public sealed class EffectSetScreenEffectCommand(int mode) : ICommand
    {
        public int Mode { get; } = mode;
    }

    [SceCommand(142, "设置VFX特效位置，参数：原GameBox引擎下的一个三维坐标（X，Y，Z）")]
    public sealed class EffectSetPositionCommand(float gameBoxXPosition, float gameBoxYPosition, float gameBoxZPosition) : ICommand
    {
        public float GameBoxXPosition { get; } = gameBoxXPosition;
        public float GameBoxYPosition { get; } = gameBoxYPosition;
        public float GameBoxZPosition { get; } = gameBoxZPosition;
    }

    [SceCommand(143, "播放VFX特效，参数：VFX特效GroupID")]
    public sealed class EffectPlayCommand(int effectGroupId) : ICommand
    {
        public int EffectGroupId { get; } = effectGroupId;
    }

    [SceCommand(144, "在角色位置播放特效，参数：角色ID")]
    public sealed class EffectAttachToActorCommand(int actorId) : ICommand
    {
        [SceActorId] public int ActorId { get; set; } = actorId;
    }

    [SceCommand(148, "预加载VFX特效Group，参数：VFX特效GroupID")]
    public sealed class EffectPreLoadCommand(int effectGroupId) : ICommand
    {
        public int EffectGroupId { get; } = effectGroupId;
    }

    [SceCommand(152, "在玩家角色周身渲染水特效，参数：0关闭，1开启")]
    public sealed class EffectShowWaterMagicCommand(int active) : ICommand
    {
        public int Active { get; } = active;
    }

    [SceCommand(62, "显示对话，等待用户确定后脚本继续")]
    public sealed class DialogueRenderTextCommand(string dialogueText) : ICommand
    {
        public string DialogueText { get; } = dialogueText;
    }

    [SceCommand(65, "对话选择框，参数：候选项（字符串列表）")]
    public sealed class DialogueAddSelectionsCommand(object[] selections) : ICommand
    {
        public object[] Selections { get; } = selections;
    }

    [SceCommand(67, "渲染人物头像立绘，参数：角色ID，头像图片编号，问或答（0头像在左，1头像在右）")]
    public sealed class DialogueRenderActorAvatarCommand(int actorId, string avatarTextureName, int rightAligned) : ICommand
    {
        [SceActorId] public int ActorId { get; set; } = actorId;
        public string AvatarTextureName { get; } = avatarTextureName;
        public int RightAligned { get; } = rightAligned;
    }

    [SceCommand(68, "显示提示框信息")]
    public sealed class UIDisplayNoteCommand(string note) : ICommand
    {
        public string Note { get; } = note;
    }

    [SceCommand(76, "显示对话，等待用户确定后或者时间结束时脚本继续")]
    public sealed class DialogueRenderTextWithTimeLimitCommand(string dialogueText) : ICommand
    {
        public string DialogueText { get; } = dialogueText;
    }

    [SceCommand(86, "显示全屏字幕（例如显示诗句等），参数：字幕序号（对应美术图片，每个字幕一个图片），列数，是否还有下一行")]
    public sealed class UIDisplayCaptionCommand : ICommand
    {
        public UIDisplayCaptionCommand(string textureName, int numberOfLines)
        {
            TextureName = textureName;
            NumberOfLines = numberOfLines;
        }

        public UIDisplayCaptionCommand(string textureName,
            int numberOfLines,
            int hasNextRow)
        {
            TextureName = textureName;
            NumberOfLines = numberOfLines;
            HasNextRow = hasNextRow;
        }

        public string TextureName { get; }
        public int NumberOfLines { get; }
        [EditionOnly(Pal3Edition.SideStory)]
        public int HasNextRow { get; }
    }

    [SceCommand(100, "调用买卖系统，参数：商店数据文件名")]
    public sealed class UIShowDealerMenuCommand(string dealerScriptName) : ICommand
    {
        public string DealerScriptName { get; } = dealerScriptName;
    }

    [SceCommand(119, "显示客栈入住菜单参数：客栈脚本文件名，可以入住脚本ID，不可以入住脚本ID，住宿脚本ID")]
    public sealed class UIShowHotelMenuCommand(
            string hotelScriptName,
            int canRestScriptId,
            int cannotRestScriptId,
            int afterRestScriptId) : ICommand
    {
        public string HotelScriptName { get; } = hotelScriptName;
        public int CanRestScriptId { get; } = canRestScriptId;
        public int CannotRestScriptId { get; } = cannotRestScriptId;
        public int AfterRestScriptId { get; } = afterRestScriptId;
    }

    [SceCommand(146, "打开冶炼菜单")]
    public sealed class UIShowSmeltingMenuCommand(int smeltingScriptId) : ICommand
    {
        public int SmeltingScriptId { get; } = smeltingScriptId;
    }

    [EditionOnly(Pal3Edition.Original)]
    [SceCommand(156, "UI展示雪见图片")]
    public sealed class UIDisplayXueJianPictureCommand : ICommand { }

    [EditionOnly(Pal3Edition.SideStory)]
    [SceCommand(183, "显示全屏字幕（例如显示诗句等），参数：字幕序号（对应美术图片，每个字幕一个图片），列数")]
    public sealed class UIDisplayNextCaptionCommand(string textureName, int numberOfLines) : ICommand
    {
        public string TextureName { get; } = textureName;
        public int NumberOfLines { get; } = numberOfLines;
    }
}
