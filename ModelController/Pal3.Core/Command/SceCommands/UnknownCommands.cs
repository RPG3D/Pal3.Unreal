// ---------------------------------------------------------------------------------------------
//  Copyright (c) 2021-2025, Jiaqi (0x7c13) Liu. All rights reserved.
//  See LICENSE file in the project root for license information.
// ---------------------------------------------------------------------------------------------

namespace Pal3.Core.Command.SceCommands
{
    [EditionOnly(Pal3Edition.SideStory)]
    [SceCommand(166, "???")]
    public sealed class UnknownCommand166(int unknown1, int unknown2) : ICommand
    {
        public int Unknown1 { get; } = unknown1;
        public int Unknown2 { get; } = unknown2;
    }

    [EditionOnly(Pal3Edition.SideStory)]
    [SceCommand(167, "在场景固定位置处播放特效（蜀山雷电特效）")]
    public sealed class UnknownCommand167(
            string unknown1,
            int unknown2,
            float unknown3,
            float unknown4,
            float unknown5,
            float unknown6,
            float unknown7,
            float unknown8) : ICommand
    {
        public string Unknown1 { get; } = unknown1;
        public int Unknown2 { get; } = unknown2;
        public float Unknown3 { get; } = unknown3;
        public float Unknown4 { get; } = unknown4;
        public float Unknown5 { get; } = unknown5;
        public float Unknown6 { get; } = unknown6;
        public float Unknown7 { get; } = unknown7;
        public float Unknown8 { get; } = unknown8;
    }

    [EditionOnly(Pal3Edition.SideStory)]
    [SceCommand(176, "南宫煌开启摄灵法阵")]
    public sealed class UnknownCommand176(int unknown1, int unknown2, int unknown3) : ICommand
    {
        public int Unknown1 { get; } = unknown1;
        public int Unknown2 { get; } = unknown2;
        public int Unknown3 { get; } = unknown3;
    }

    [EditionOnly(Pal3Edition.SideStory)]
    [SceCommand(181, "???")]
    public sealed class UnknownCommand181(float unknown1, float unknown2, float unknown3, float unknown4) : ICommand
    {
        public float Unknown1 { get; } = unknown1;
        public float Unknown2 { get; } = unknown2;
        public float Unknown3 { get; } = unknown3;
        public float Unknown4 { get; } = unknown4;
    }

    [EditionOnly(Pal3Edition.SideStory)]
    [SceCommand(185, "PAL3A打开算命小游戏UI")]
    public sealed class UnknownCommand185(
            int unknown1,
            int unknown2,
            int unknown3,
            int unknown4,
            int unknown5,
            int unknown6,
            int unknown7,
            int unknown8) : ICommand
    {
        public int Unknown1 { get; } = unknown1;
        public int Unknown2 { get; } = unknown2;
        public int Unknown3 { get; } = unknown3;
        public int Unknown4 { get; } = unknown4;
        public int Unknown5 { get; } = unknown5;
        public int Unknown6 { get; } = unknown6;
        public int Unknown7 { get; } = unknown7;
        public int Unknown8 { get; } = unknown8;
    }

    [EditionOnly(Pal3Edition.SideStory)]
    [SceCommand(193, "???")]
    public sealed class UnknownCommand193(int unknown1, int unknown2) : ICommand
    {
        public int Unknown1 { get; } = unknown1;
        public int Unknown2 { get; } = unknown2;
    }

    [EditionOnly(Pal3Edition.SideStory)]
    [SceCommand(196, "???")]
    public sealed class UnknownCommand196 : ICommand { }

    [EditionOnly(Pal3Edition.SideStory)]
    [SceCommand(197, "设置风雅颂宿主角色ID？")]
    public sealed class UnknownCommand197(int actorId, int enable) : ICommand
    {
        [SceActorId] public int ActorId { get; set; } = actorId;
        public int Enable { get; } = enable;
    }

    [EditionOnly(Pal3Edition.SideStory)]
    [SceCommand(198, "???")]
    public sealed class UnknownCommand198(int unknown1, int unknown2) : ICommand
    {
        public int Unknown1 { get; } = unknown1;
        public int Unknown2 { get; } = unknown2;
    }

    [EditionOnly(Pal3Edition.SideStory)]
    [SceCommand(216, "???")]
    public sealed class UnknownCommand216 : ICommand { }
}
