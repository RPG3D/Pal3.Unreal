// ---------------------------------------------------------------------------------------------
//  Copyright (c) 2021-2025, Jiaqi (0x7c13) Liu. All rights reserved.
//  See LICENSE file in the project root for license information.
// ---------------------------------------------------------------------------------------------

namespace Pal3.Core.Command.SceCommands
{
    [SceCommand(30, "设置摄像机锁定角色，参数：角色ID")]
    public sealed class CameraFocusOnActorCommand(int actorId) : ICommand
    {
        [SceActorId] public int ActorId { get; set; } = actorId;
    }

    [SceCommand(31, "设置摄像机视角锁定一个定点，参数：原GameBox引擎下的一个三维坐标（X，Y，Z）")]
    public sealed class CameraFocusOnPositionCommand(
            float gameBoxXPosition,
            float gameBoxYPosition,
            float gameBoxZPosition) : ICommand
    {
        public float GameBoxXPosition { get; } = gameBoxXPosition;
        public float GameBoxYPosition { get; } = gameBoxYPosition;
        public float GameBoxZPosition { get; } = gameBoxZPosition;
    }

    [SceCommand(32, "镜头推动作，参数：最后from与lookAt之间的距离（原GameBox引擎下的距离单位），动作时间，插值类型（0：Linear，1：Sine），同步（1暂停当前脚本运行，0异步进行动画且继续执行脚本）")]
    public sealed class CameraPushCommand : ICommand
    {
        public CameraPushCommand(
            float gameBoxDistance,
            float duration,
            int curveType)
        {
            GameBoxDistance = gameBoxDistance;
            Duration = duration;
            CurveType = curveType;
        }

        public CameraPushCommand(
            float gameBoxDistance,
            float duration,
            int curveType,
            int synchronous)
        {
            GameBoxDistance = gameBoxDistance;
            Duration = duration;
            CurveType = curveType;
            Synchronous = synchronous;
        }

        public float GameBoxDistance { get; }
        public float Duration { get; }
        public int CurveType { get; }
        [EditionOnly(Pal3Edition.SideStory)]
        public int Synchronous { get; }
    }

    [SceCommand(33, "镜头环绕LookAt位置旋转（LookAt点固定），参数：目标Yaw，Pitch，运动时间，插值类型（0：Linear，1：Sine）")]
    public sealed class CameraOrbitCommand(float yaw, float pitch, float duration, int curveType) : ICommand
    {
        public float Yaw { get; } = yaw;
        public float Pitch { get; } = pitch;
        public float Duration { get; } = duration;
        public int CurveType { get; } = curveType;
    }

    [SceCommand(34, "镜头当前位置移动（保持当前角度），参数：原GameBox引擎下的一个三维坐标（X，Y，Z），动作时间，插值类型，同步（1暂停当前脚本运行，0异步进行动画且继续执行脚本）")]
    public sealed class CameraMoveCommand : ICommand
    {
        public CameraMoveCommand(
            float gameBoxXPosition,
            float gameBoxYPosition,
            float gameBoxZPosition,
            float duration,
            int curveType)
        {
            GameBoxXPosition = gameBoxXPosition;
            GameBoxYPosition = gameBoxYPosition;
            GameBoxZPosition = gameBoxZPosition;
            Duration = duration;
            CurveType = curveType;
        }

        public CameraMoveCommand(
            float gameBoxXPosition,
            float gameBoxYPosition,
            float gameBoxZPosition,
            float duration,
            int curveType,
            int synchronous)
        {
            GameBoxXPosition = gameBoxXPosition;
            GameBoxYPosition = gameBoxYPosition;
            GameBoxZPosition = gameBoxZPosition;
            Duration = duration;
            CurveType = curveType;
            Synchronous = synchronous;
        }

        public float GameBoxXPosition { get; }
        public float GameBoxYPosition { get; }
        public float GameBoxZPosition { get; }
        public float Duration { get; }
        public int CurveType { get; }
        [EditionOnly(Pal3Edition.SideStory)]
        public int Synchronous { get; }
    }

    [SceCommand(35, "镜头摇动（from点固定），参数：目标Yaw，Pitch，运动时间，插值类型（0：Linear，1：Sine），                         同步（1暂停当前脚本运行，0异步进行动画且继续执行脚本）")]
    public sealed class CameraRotateCommand : ICommand
    {
        public CameraRotateCommand(
            float yaw,
            float pitch,
            float duration,
            int curveType)
        {
            Yaw = yaw;
            Pitch = pitch;
            Duration = duration;
            CurveType = curveType;
        }

        public CameraRotateCommand(
            float yaw,
            float pitch,
            float duration,
            int curveType,
            int synchronous)
        {
            Yaw = yaw;
            Pitch = pitch;
            Duration = duration;
            CurveType = curveType;
            Synchronous = synchronous;
        }

        public float Yaw { get; }
        public float Pitch { get; }
        public float Duration { get; }
        public int CurveType { get; }
        [EditionOnly(Pal3Edition.SideStory)]
        public int Synchronous { get; }
    }

    [SceCommand(36, "设置镜头参数，参数：Yaw，Pitch，Distance（原GameBox引擎下的距离单位），原GameBox引擎下的一个三维坐标（X，Y，Z）")]
    public sealed class CameraSetTransformCommand(
            float yaw,
            float pitch,
            float gameBoxDistance,
            float gameBoxXPosition,
            float gameBoxYPosition,
            float gameBoxZPosition) : ICommand
    {
        public float Yaw { get; } = yaw;
        public float Pitch { get; } = pitch;
        public float GameBoxDistance { get; } = gameBoxDistance;
        public float GameBoxXPosition { get; } = gameBoxXPosition;
        public float GameBoxYPosition { get; } = gameBoxYPosition;
        public float GameBoxZPosition { get; } = gameBoxZPosition;
    }

    [SceCommand(37, "调用默认镜头参数，参数：镜头参数ID")]
    public sealed class CameraSetDefaultTransformCommand(int option) : ICommand
    {
        public int Option { get; } = option;
    }

    [SceCommand(38, "保存镜头状态")]
    public sealed class CameraPushStateCommand : ICommand { }

    [SceCommand(39, "取出镜头状态")]
    public sealed class CameraPopStateCommand : ICommand { }

    [SceCommand(69, "屏幕淡出")]
    public sealed class CameraFadeOutCommand : ICommand { }

    [SceCommand(70, "屏幕淡入")]
    public sealed class CameraFadeInCommand : ICommand { }

    [SceCommand(81, "屏幕淡出（白色）")]
    public sealed class CameraFadeOutWhiteCommand : ICommand { }

    [SceCommand(91, "屏幕淡入(白色）")]
    public sealed class CameraFadeInWhiteCommand : ICommand { }

    [SceCommand(118, "摇晃镜头（模拟地震）效果，参数：持续时间，振幅")]
    public sealed class CameraShakeEffectCommand(float duration, float amplitude) : ICommand
    {
        public float Duration { get; } = duration;
        public float Amplitude { get; } = amplitude;
    }

    [SceCommand(155, "相机设置Yaw角度")]
    public sealed class CameraSetYawCommand(float yaw) : ICommand
    {
        public float Yaw { get; } = yaw;
    }

    [SceCommand(174, "镜头朝向固定点左右Orbit参数：目标Yaw，Pitch，目标镜头距离（原GameBox引擎下的距离单位），运动时间，插值类型（0：Linear，1：Sine），同步（1暂停当前脚本运行，0异步进行动画且继续执行脚本）")]
    public sealed class CameraOrbitHorizontalCommand : ICommand
    {
        public CameraOrbitHorizontalCommand(
            float yaw,
            float pitch,
            float gameBoxDistance,
            float duration,
            int curveType,
            int synchronous)
        {
            Yaw = yaw;
            Pitch = pitch;
            GameBoxDistance = gameBoxDistance;
            Duration = duration;
            CurveType= curveType;
            Synchronous = synchronous;
        }

        public float Yaw { get; }
        public float Pitch { get; }
        public float GameBoxDistance { get; }
        public float Duration { get; }
        public int CurveType { get; }
        public int Synchronous { get; }
    }

    [SceCommand(175, "镜头朝向固定点上下Orbit参数：目标Yaw，Pitch，目标镜头距离（原GameBox引擎下的距离单位），运动时间，插值类型（0：Linear，1：Sine），同步（1暂停当前脚本运行，0异步进行动画且继续执行脚本）")]
    public sealed class CameraOrbitVerticalCommand : ICommand
    {
        public CameraOrbitVerticalCommand(
            float yaw,
            float pitch,
            float gameBoxDistance,
            float duration,
            int curveType,
            int synchronous)
        {
            Yaw = yaw;
            Pitch = pitch;
            GameBoxDistance = gameBoxDistance;
            Duration = duration;
            CurveType= curveType;
            Synchronous = synchronous;
        }

        public float Yaw { get; }
        public float Pitch { get; }
        public float GameBoxDistance { get; }
        public float Duration { get; }
        public int CurveType { get; }
        public int Synchronous { get; }
    }

    [EditionOnly(Pal3Edition.SideStory)]
    [SceCommand(188, "移动相机并看向固定点")]
    public sealed class CameraMoveToLookAtPointCommand(
            float gameBoxXPosition,
            float gameBoxYPosition,
            float gameBoxZPosition,
            int synchronous) : ICommand
    {
        public float GameBoxXPosition { get; } = gameBoxXPosition;
        public float GameBoxYPosition { get; } = gameBoxYPosition;
        public float GameBoxZPosition { get; } = gameBoxZPosition;
        public int Synchronous { get; } = synchronous;
    }

    [EditionOnly(Pal3Edition.SideStory)]
    [SceCommand(189, "相机移动至默认焦距点（主角）")]
    public sealed class CameraMoveToDefaultLookAtPointCommand(int duration) : ICommand
    {
        public int Duration { get; } = duration;
    }

    [SceCommand(250, "镜头是否锁定并跟随在主角身上，参数：1锁定并跟随，0解锁")]
    public sealed class CameraFollowPlayerCommand(int follow) : ICommand
    {
        public int Follow { get; } = follow;
    }

    [SceCommand(251, "设置摄像机锁定场景物品，参数：物品ID")]
    public sealed class CameraFocusOnSceneObjectCommand(int sceneObjectId) : ICommand
    {
        public int SceneObjectId { get; } = sceneObjectId;
    }
}
