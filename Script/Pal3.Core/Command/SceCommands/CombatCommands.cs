// ---------------------------------------------------------------------------------------------
//  Copyright (c) 2021-2025, Jiaqi (0x7c13) Liu. All rights reserved.
//  See LICENSE file in the project root for license information.
// ---------------------------------------------------------------------------------------------

namespace Pal3.Core.Command.SceCommands
{
    [SceCommand(73, "进入普通战斗")]
    public sealed class CombatEnterNormalFightCommand(
            uint numberOfMonster,
            uint monster1Id,
            uint monster2Id,
            uint monster3Id) : ICommand
    {
        public uint NumberOfMonster { get; } = numberOfMonster;
        public uint Monster1Id { get; } = monster1Id;
        public uint Monster2Id { get; } = monster2Id;
        public uint Monster3Id { get; } = monster3Id;
    }

    [SceCommand(80, "进入Boss战")]
    public sealed class CombatEnterBossFightCommand(
            uint monster1Id,
            uint monster2Id,
            uint monster3Id,
            uint monster4Id,
            uint monster5Id,
            uint monster6Id) : ICommand
    {
        public uint Monster1Id { get; } = monster1Id;
        public uint Monster2Id { get; } = monster2Id;
        public uint Monster3Id { get; } = monster3Id;
        public uint Monster4Id { get; } = monster4Id;
        public uint Monster5Id { get; } = monster5Id;
        public uint Monster6Id { get; } = monster6Id;
    }

    [SceCommand(82, "设置战斗的最大回合数")]
    public sealed class CombatSetMaxRoundCommand(int maxRound) : ICommand
    {
        public int MaxRound { get; } = maxRound;
    }

    [SceCommand(83, "设置战斗为必败")]
    public sealed class CombatSetUnbeatableCommand : ICommand { }

    [SceCommand(131, "设置战斗失败不显示结束游戏")]
    public sealed class CombatSetNoGameOverWhenLoseCommand : ICommand { }

    [EditionOnly(Pal3Edition.SideStory)]
    [SceCommand(192, "南宫煌以变身状态下进入Boss战斗")]
    public sealed class CombatEnterBossFightUsingMusicWithSpecialActorCommand(
            uint monster1Id,
            uint monster2Id,
            uint monster3Id,
            uint monster4Id,
            uint monster5Id,
            uint monster6Id,
            string combatMusicName,
            int combatCommandId) : ICommand
    {
        public uint Monster1Id { get; } = monster1Id;
        public uint Monster2Id { get; } = monster2Id;
        public uint Monster3Id { get; } = monster3Id;
        public uint Monster4Id { get; } = monster4Id;
        public uint Monster5Id { get; } = monster5Id;
        public uint Monster6Id { get; } = monster6Id;
        public string CombatMusicName { get; } = combatMusicName;
        public int CombatCommandId { get; } = combatCommandId;
    }

    [EditionOnly(Pal3Edition.SideStory)]
    [SceCommand(195, "进入Boss战斗并使用指定音乐")]
    public sealed class CombatEnterBossFightUsingMusicCommand(
            uint monster1Id,
            uint monster2Id,
            uint monster3Id,
            uint monster4Id,
            uint monster5Id,
            uint monster6Id,
            string combatMusicName) : ICommand
    {
        public uint Monster1Id { get; } = monster1Id;
        public uint Monster2Id { get; } = monster2Id;
        public uint Monster3Id { get; } = monster3Id;
        public uint Monster4Id { get; } = monster4Id;
        public uint Monster5Id { get; } = monster5Id;
        public uint Monster6Id { get; } = monster6Id;
        public string CombatMusicName { get; } = combatMusicName;
    }

    [EditionOnly(Pal3Edition.Original)]
    [SceCommand(103, "进入当铺经营游戏，参数：当铺经营脚本ID")]
    public sealed class MiniGameStartPawnshopCommand(int scriptId) : ICommand
    {
        public int ScriptId { get; } = scriptId;
    }

    [EditionOnly(Pal3Edition.Original)]
    [SceCommand(104, "进入签定游戏")]
    public sealed class MiniGameStartAppraisalsCommand : ICommand { }

    [EditionOnly(Pal3Edition.Original)]
    [SceCommand(105, "进入打苍蝇游戏")]
    public sealed class MiniGameStartSwatAFlyCommand : ICommand { }

    [EditionOnly(Pal3Edition.Original)]
    [SceCommand(106, "进入宿营游戏")]
    public sealed class MiniGameStartEncampCommand(int flag) : ICommand
    {
        public int Flag { get; } = flag;
    }

    [EditionOnly(Pal3Edition.Original)]
    [SceCommand(107, "进入滑雪游戏，参数：游戏结束后执行的脚本ID")]
    public sealed class MiniGameStartSkiCommand(int endGameScriptId) : ICommand
    {
        public int EndGameScriptId { get; } = endGameScriptId;
    }

    [EditionOnly(Pal3Edition.Original)]
    [SceCommand(112, "进入山洞初体验游戏")]
    public sealed class MiniGameStartCaveExperienceCommand : ICommand { }

    [EditionOnly(Pal3Edition.Original)]
    [SceCommand(113, "使当前场景进入<当铺&刺使府夜间特殊战斗关>状态")]
    public sealed class MiniGameStartHideFightCommand : ICommand { }

    [EditionOnly(Pal3Edition.Original)]
    [SceCommand(127, "进入行船游戏")]
    public sealed class MiniGameStartSailingCommand(int startSegment, int endScriptId) : ICommand
    {
        public int StartSegment { get; } = startSegment;
        public int EndScriptId { get; } = endScriptId;
    }

    [EditionOnly(Pal3Edition.Original)]
    [SceCommand(157, "当铺经营游戏显示信息，参数：信息内容")]
    public sealed class MiniGamePawnshopShowNoteCommand(string note) : ICommand
    {
        public string Note { get; } = note;
    }

    [EditionOnly(Pal3Edition.SideStory)]
    [SceCommand(160, "PAL3A捉鬼（龙葵）游戏")]
    public sealed class MiniGameStartGhostHuntingCommand : ICommand { }
}
