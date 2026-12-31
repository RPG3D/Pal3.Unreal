// ---------------------------------------------------------------------------------------------
//  Copyright (c) 2021-2025, Jiaqi (0x7c13) Liu. All rights reserved.
//  See LICENSE file in the project root for license information.
// ---------------------------------------------------------------------------------------------

namespace Pal3.Core.Command.SceCommands
{
    [SceCommand(63, "切换场景，参数：场景城市/关卡（文件）名称，场景名称")]
    public sealed class SceneLoadCommand(string sceneCityName, string sceneName) : ICommand
    {
        public string SceneCityName { get; } = sceneCityName;
        public string SceneName { get; } = sceneName;
    }

    [SceCommand(85, "设置某个物件出现或隐藏，参数：物件ID，是否出现（0隐藏，1出现）")]
    public sealed class SceneActivateObjectCommand(int objectId, int isActive) : ICommand
    {
        public int ObjectId { get; } = objectId;
        public int IsActive { get; } = isActive;
    }

    [SceCommand(87, "播放门打开的动画")]
    public sealed class SceneOpenDoorCommand(int objectId) : ICommand
    {
        public int ObjectId { get; } = objectId;
    }

    [SceCommand(90, "移动场景物体到某处，参数：物件ID，原GameBox引擎下的一个三维坐标插值（X，Y，Z），动画时间")]
    public sealed class SceneMoveObjectCommand(
            int objectId,
            float gameBoxXOffset,
            float gameBoxYOffset,
            float gameBoxZOffset,
            float duration) : ICommand
    {
        public int ObjectId { get; } = objectId;
        public float GameBoxXOffset { get; } = gameBoxXOffset;
        public float GameBoxYOffset { get; } = gameBoxYOffset;
        public float GameBoxZOffset { get; } = gameBoxZOffset;
        public float Duration { get; } = duration;
    }

    [SceCommand(117, "旋转整个场景，参数：原GameBox坐标系下的X轴旋转角度, Y轴旋转角度, Z轴旋转角度，动画时间，旋转正反向")]
    public sealed class SceneRotateWorldCommand : ICommand
    {
        public SceneRotateWorldCommand(int xDegrees, int yDegrees, int zDegrees)
        {
            XDegrees = xDegrees;
            YDegrees = yDegrees;
            ZDegrees = zDegrees;
        }

        public SceneRotateWorldCommand(int xDegrees, int yDegrees, int zDegrees, int duration, int inverse)
        {
            XDegrees = xDegrees;
            YDegrees = yDegrees;
            ZDegrees = zDegrees;
            Duration = duration;
            Inverse = inverse;
        }

        public int XDegrees { get; }
        public int YDegrees { get; }
        public int ZDegrees { get; }
        [EditionOnly(Pal3Edition.SideStory)]
        public int Duration { get; }
        [EditionOnly(Pal3Edition.SideStory)]
        public int Inverse { get; }
    }

    [EditionOnly(Pal3Edition.Original)]
    [SceCommand(128, "反方向旋转整个场景，参数：原GameBox坐标系下的X轴旋转角度, Y轴旋转角度, Z轴旋转角度")]
    public sealed class SceneRotateWorldInverseCommand(int xDegrees, int yDegrees, int zDegrees) : ICommand
    {
        public int XDegrees { get; } = xDegrees;
        public int YDegrees { get; } = yDegrees;
        public int ZDegrees { get; } = zDegrees;
    }

    [SceCommand(158, "设置某个物件出场时候的不从存档里拿状态，参数：物件ID")]
    public sealed class SceneObjectDoNotLoadFromSaveStateCommand(int objectId) : ICommand
    {
        public int ObjectId { get; } = objectId;
    }

    [EditionOnly(Pal3Edition.Original)]
    [SceCommand(159, "初始化神树之花")]
    public sealed class SceneInitDivineTreeFlowerCommand : ICommand { }

    [EditionOnly(Pal3Edition.SideStory)]
    [SceCommand(162, "设置并开启场景内的雾气显示，参数：起始距离（原GameBox引擎下的距离单位），结束距离（原GameBox引擎下的距离单位），强度值，蓝色(0f-255f)，绿色(0f-255f)，红色(0f-255f)，透明度(0f-1f)")]
    public sealed class SceneEnableFogCommand(
            float startDistance,
            float endDistance,
            float intensity,
            float blue,
            float green,
            float red,
            float alpha) : ICommand
    {
        public float StartDistance { get; } = startDistance;
        public float EndDistance { get; } = endDistance;
        public float Intensity { get; } = intensity;
        public float Blue { get; } = blue;
        public float Green { get; } = green;
        public float Red { get; } = red;
        public float Alpha { get; } = alpha;
    }

    [EditionOnly(Pal3Edition.SideStory)]
    [SceCommand(187, "播放门关闭的动画")]
    public sealed class SceneCloseDoorCommand(int objectId) : ICommand
    {
        public int ObjectId { get; } = objectId;
    }
}
