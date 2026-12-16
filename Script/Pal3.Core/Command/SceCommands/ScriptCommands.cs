// ---------------------------------------------------------------------------------------------
//  Copyright (c) 2021-2025, Jiaqi (0x7c13) Liu. All rights reserved.
//  See LICENSE file in the project root for license information.
// ---------------------------------------------------------------------------------------------

namespace Pal3.Core.Command.SceCommands
{
    [SceCommand(1, "脚本在一定时间后才执行下一条指令（不影响游戏系统和其它脚本的执行），参数：time（秒）")]
    public sealed class ScriptRunnerWaitUntilTimeCommand(float time) : ICommand
    {
        public float Time { get; } = time;
    }

    [SceCommand(2, "设置脚本运行模式，参数：1为异步执行，2为同步（顺序）执行")]
    public sealed class ScriptRunnerChangeExecutionModeCommand(int mode) : ICommand
    {
        public int Mode { get; } = mode;
    }

    [SceCommand(3, "使脚本跳转到指定位置，参数：脚本数据offset偏移值位置")]
    public sealed class ScriptRunnerGotoCommand(int offset) : ICommand
    {
        public int Offset { get; } = offset;
    }

    [SceCommand(5, "指定逻辑指令与标志变量的操作，参数：0：赋值/替换，1：与，2：或")]
    public sealed class ScriptRunnerSetOperatorCommand(int operatorType) : ICommand
    {
        public int OperatorType { get; } = operatorType;
    }

    [SceCommand(12, "如果当前计算值为true的话就继续执行下一行指令，否则使脚本跳转至Offset处运行，参数：条件判定失败时所执行的脚本数据offset偏移值位置")]
    public sealed class ScriptRunnerGotoIfNotCommand(int offset) : ICommand
    {
        public int Offset { get; } = offset;
    }

    [SceCommand(16, "调用另一段脚本，参数：脚本ID")]
    public sealed class ScriptExecuteCommand(int scriptId) : ICommand
    {
        public int ScriptId { get; } = scriptId;
    }

    [SceCommand(6, "判断变量是否大于给定值并与临时变量计算结果")]
    public sealed class ScriptEvaluateVarIsGreaterThanCommand(ushort variable, int value) : ICommand
    {
        [SceUserVariable] public ushort Variable { get; } = variable;
        public int Value { get; } = value;
    }

    [SceCommand(7, "判断变量是否小于给定值并与临时变量计算结果")]
    public sealed class ScriptEvaluateVarIsLessThanCommand(ushort variable, int value) : ICommand
    {
        [SceUserVariable] public ushort Variable { get; } = variable;
        public int Value { get; } = value;
    }

    [SceCommand(8, "判断变量是否等于给定值并与临时变量计算结果")]
    public sealed class ScriptEvaluateVarIsEqualToCommand(ushort variable, int value) : ICommand
    {
        [SceUserVariable] public ushort Variable { get; } = variable;
        public int Value { get; } = value;
    }

    [SceCommand(9, "判断变量是否不等于给定值并与临时变量计算结果")]
    public sealed class ScriptEvaluateVarIsNotEqualToCommand(ushort variable, int value) : ICommand
    {
        [SceUserVariable] public ushort Variable { get; } = variable;
        public int Value { get; } = value;
    }

    [SceCommand(10, "判断变量是否大于等于给定值并与临时变量计算结果")]
    public sealed class ScriptEvaluateVarIsGreaterThanOrEqualToCommand(ushort variable, int value) : ICommand
    {
        [SceUserVariable] public ushort Variable { get; } = variable;
        public int Value { get; } = value;
    }

    [SceCommand(10, "判断变量A的值是否大于等于变量B的值并与临时变量计算结果")]
    public sealed class ScriptEvaluateVarIsGreaterThanOrEqualToAnotherVarCommand(ushort variableA, ushort variableB) : ICommand
    {
        [SceUserVariable] public ushort VariableA { get; } = variableA;
        [SceUserVariable] public ushort VariableB { get; } = variableB;
    }

    [SceCommand(11, "判断变量是否小于等于给定值并与临时变量计算结果")]
    public sealed class ScriptEvaluateVarIsLessThanOrEqualToCommand(ushort variable, int value) : ICommand
    {
        [SceUserVariable] public ushort Variable { get; } = variable;
        public int Value { get; } = value;
    }

    [SceCommand(19, "判断变量值是否在给定区间范围内并与临时变量计算结果")]
    public sealed class ScriptEvaluateVarIsInRangeCommand(ushort variable, int min, int max) : ICommand
    {
        [SceUserVariable] public ushort Variable { get; } = variable;
        public int Min { get; } = min;
        public int Max { get; } = max;
    }

    [SceCommand(78, "检查玩家是否拥有某个物品并与临时变量计算结果，参数：该物品的数据库ID")]
    public sealed class ScriptEvaluateVarIfPlayerHaveItemCommand(int itemId) : ICommand
    {
        public int ItemId { get; } = itemId;
    }

    [SceCommand(137, "检测角色是否在队伍里并与临时变量计算结果，参数：角色ID")]
    public sealed class ScriptEvaluateVarIfActorInTeamCommand(int actorId) : ICommand
    {
        [SceActorId] public int ActorId { get; set; } = actorId;
    }

    [SceCommand(13, "给变量赋值，Var <== Value，参数：变量名（ID），值")]
    public sealed class ScriptVarSetValueCommand(ushort variable, int value) : ICommand
    {
        [SceUserVariable] public ushort Variable { get; } = variable;
        public int Value { get; } = value;
    }

    [SceCommand(14, "给变量增加值，Var += Value，参数：变量名（ID），值")]
    public sealed class ScriptVarAddValueCommand(ushort variable, int value) : ICommand
    {
        [SceUserVariable] public ushort Variable { get; } = variable;
        public int Value { get; } = value;
    }

    [SceCommand(17, "给变量随机赋值一个正整数，参数：输出变量，随机值上限（最大值但不包括）；输出0到最大值之间的一个整数")]
    public sealed class ScriptVarSetRandomValueCommand(ushort variable, int maxExclusiveValue) : ICommand
    {
        [SceUserVariable] public ushort Variable { get; } = variable;
        public int MaxExclusiveValue { get; } = maxExclusiveValue;
    }

    [SceCommand(49, "取出当前金钱数并赋值给变量，参数：变量名")]
    public sealed class ScriptVarSetMoneyCommand(ushort variable) : ICommand
    {
        [SceUserVariable] public ushort Variable { get; } = variable;
    }

    [SceCommand(50, "取出好感值并赋值给变量，参数：用户变量，角色ID")]
    public sealed class ScriptVarSetActorFavorCommand(ushort variable, int actorId) : ICommand
    {
        [SceUserVariable] public ushort Variable { get; } = variable;
        [SceActorId] public int ActorId { get; set; } = actorId;
    }

    [SceCommand(52, "取得主角对谁的好感最高并赋值给变量，参数：变量名")]
    public sealed class ScriptVarSetMostFavorableActorIdCommand(ushort variable) : ICommand
    {
        [SceUserVariable] public ushort Variable { get; } = variable;
    }

    [SceCommand(53, "取得主角对谁的好感最低并赋值给变量，参数：变量名")]
    public sealed class ScriptVarSetLeastFavorableActorIdCommand(ushort variable) : ICommand
    {
        [SceUserVariable] public ushort Variable { get; } = variable;
    }

    [SceCommand(66, "取得选择结果并赋值给变量，参数：变量名")]
    public sealed class ScriptVarSetDialogueSelectionResultCommand(ushort variable) : ICommand
    {
        [SceUserVariable] public ushort Variable { get; } = variable;
    }

    [SceCommand(77, "取得限时选择结果并赋值给变量，参数：变量名")]
    public sealed class ScriptVarSetLimitTimeDialogueSelectionResultCommand(ushort variable) : ICommand
    {
        [SceUserVariable] public ushort Variable { get; } = variable;
    }

    [EditionOnly(Pal3Edition.Original)]
    [SceCommand(101, "取出当前当铺经营游戏的当铺等级并赋值给变量，参数：变量名")]
    public sealed class ScriptVarSetPawnshopLevelCommand(ushort variable) : ICommand
    {
        [SceUserVariable] public ushort Variable { get; } = variable;
    }

    [EditionOnly(Pal3Edition.Original)]
    [SceCommand(108, "取出鉴定小游戏的结果并设置给变量参数：用户变量，0失败，1成功")]
    public sealed class ScriptVarSetAppraisalsResultCommand(ushort variable) : ICommand
    {
        [SceUserVariable] public ushort Variable { get; } = variable;
    }

    [EditionOnly(Pal3Edition.Original)]
    [SceCommand(120, "取出当前当铺经营游戏的当前Manage类型并赋值给变量，参数：变量名")]
    public sealed class ScriptVarSetPawnshopManageTypeCommand(ushort variable) : ICommand
    {
        [SceUserVariable] public ushort Variable { get; } = variable;
    }

    [EditionOnly(Pal3Edition.Original)]
    [SceCommand(121, "取出当前当铺经营游戏的当前Period类型并赋值给变量，参数：变量名")]
    public sealed class ScriptVarSetPawnshopPeriodTypeCommand(ushort variable) : ICommand
    {
        [SceUserVariable] public ushort Variable { get; } = variable;
    }

    [EditionOnly(Pal3Edition.Original)]
    [SceCommand(122, "取出当前当铺经营游戏的当前Accrual类型并赋值给变量，参数：变量名")]
    public sealed class ScriptVarSetPawnshopAccrualTypeCommand(ushort variable) : ICommand
    {
        [SceUserVariable] public ushort Variable { get; } = variable;
    }

    [EditionOnly(Pal3Edition.Original)]
    [SceCommand(123, "取出当前当铺经营游戏的当前UnHock类型并赋值给变量，参数：变量名")]
    public sealed class ScriptVarSetPawnshopUnHockTypeCommand(ushort variable) : ICommand
    {
        [SceUserVariable] public ushort Variable { get; } = variable;
    }

    [SceCommand(126, "脚本检查迷宫开关状态并赋值给变量，参数：场景名，场景开关ID，变量名")]
    public sealed class ScriptVarSetMazeSwitchStatusCommand(string sceneName, int objectId, ushort variable) : ICommand
    {
        public string SceneName { get; } = sceneName;
        public int ObjectId { get; } = objectId;
        [SceUserVariable] public ushort Variable { get; } = variable;
    }

    [SceCommand(130, "变量A减去B，如果减去后A小于零则A取反，并把结算结果重新赋值给变量A参数：变量名A，变量名B")]
    public sealed class ScriptVarDistractAnotherVarCommand(ushort variableA, ushort variableB) : ICommand
    {
        [SceUserVariable] public ushort VariableA { get; } = variableA;
        [SceUserVariable] public ushort VariableB { get; } = variableB;
    }

    [SceCommand(132, "取得战斗结果（0输1赢）并赋值给变量，参数：变量名")]
    public sealed class ScriptVarSetCombatResultCommand(ushort variable) : ICommand
    {
        [SceUserVariable] public ushort Variable { get; } = variable;
    }

    [EditionOnly(Pal3Edition.Original)]
    [SceCommand(149, "把背包里所获的的服装给龙葵，参数：服装ID变量")]
    public sealed class ScriptVarSetLongKuiDressIdCommand(ushort variable) : ICommand
    {
        [SceUserVariable] public ushort Variable { get; } = variable;
    }

    [EditionOnly(Pal3Edition.SideStory)]
    [SceCommand(163, "检测场景中物品（宝箱）是否被完全使用过并赋值给变量，参数：场景名，物件ID，变量名")]
    public sealed class ScriptVarSetObjectUsageStatusCommand(string sceneName, int objectId, ushort variable) : ICommand
    {
        public string SceneName { get; } = sceneName;
        public int ObjectId { get; } = objectId;
        [SceUserVariable] public ushort Variable { get; } = variable;
    }

    [EditionOnly(Pal3Edition.SideStory)]
    [SceCommand(182, "取出五灵轮当前使用次数并赋值给变量，参数：变量名")]
    public sealed class ScriptVarSetWheelOfTheFiveElementsUsageCountCommand(ushort variable) : ICommand
    {
        [SceUserVariable] public ushort Variable { get; } = variable;
    }
}
