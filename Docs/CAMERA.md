# 三代仙剑的共享相机

**每一代游戏在 C# 中解算一次镜头，原生后端只消费一帧的姿态与视野。** 三外使用仙三的适配层，五前使用仙五的适配层。新增原生后端只需要理解 [CameraFrame](../View/Shared/Pal.Rendering/CameraFrame.cs)。它不需要解析脚本，也不需要知道哪一座城的房间需要缩短镜头。

```mermaid
flowchart LR
    Runtime["各代 Runtime / Core<br/>脚本、存档、主角与碰撞数据"] --> Rig["各代共享 CameraRig<br/>选择镜头、跟随和反馈"]
    Input["宿主输入与视口"] --> Rig
    Rig --> F["Pal.Rendering.CameraFrame"]
    F --> G["GodotCamera"]
    F --> U["UnrealCamera"]
    F --> Y["UnityCamera"]
    F --> N["NullRHI 逐帧记录"]
```

## 坐标和视野

- `Eye`、`Target` 与静态几何处在同一套 Y 向上的渲染坐标中，长度沿用本代地图单位。相机朝向由 `Forward` 和 `Up` 确定。视点重合时使用指定的备用方向，缺省为正 Z。正上、正下视角也能生成正交基。
- 屏幕右方向为 `Forward × 世界上方向`。正滚转角绕前向旋转。角度单位为度。剧情固定机位转头时，旋转中心可能偏离画面中心。仙三用时间轴的四元数确定朝向，保留原有运动支点供下一条环绕指令使用。
- `VerticalFov` 是垂直视野。设宽高比为 a，水平半角的正切等于垂直半角的正切乘以 a。屏幕大小尚不可用时用 16:9。部分游戏规则还会根据实际宽高比决定垂直视野。
- `TryProject` 返回左上角为原点、向右和向下增大的归一化坐标。镜头后方的点返回失败。画框外的点保留超出范围的数值，调用方可据此判断屏幕边缘方向。它只做透视投影，不检测墙体遮挡。

| 后端 | 如何提交 |
| --- | --- |
| [Godot](../View/Godot/Rendering/GodotCamera.cs) | 使用右、上、负前方向构成 Basis，保持垂直视野 |
| [Unity](../View/Unity/Assets/Scripts/View/Rendering/UnityCamera.cs) | 镜像 X，用前、上方向构造旋转，写入垂直视野 |
| [Unreal](../View/Unreal/Script/Shared/Rendering/UnrealCamera.cs) | 映射到 (Z, −X, Y)，仙三另乘 100。采用 MaintainYFOV，镜头存储 16:9 参考画幅的水平角。自动化状态按当前视口回算实际水平角 |
| [NullRHI](../View/Cli/Pal.Rendering.NullRhi/InstanceRecorder.cs) | 不转换原生坐标。逐帧保存位置、朝向、滚转、画幅和视野，参与回放比较 |

## 各代规则

### 仙三和三外

[Pal3CameraRig](../View/Shared/Pal3.Rendering/Pal3CameraRig.cs) 在会话开始时注册一组命令处理器，结束时注销并释放时间轴等待。沿用 [相机策略](../ModelController/Pal3.Runtime/Pal3CameraState.cs) 和 [剧情时间轴](../ModelController/Pal3.Runtime/Pal3CameraTimeline.cs)。原生宿主提供角色、场景物件的坐标查询以及相机写入。

室外自由镜头距离 46，默认水平角按 4:3 下的 26° 换算。室内固定镜头距离 34，默认按 24.05° 换算。房间预加载会应用默认镜头，因此标题镜头要等房间就绪再写入原有的 14° 或 16° 垂直视野。跟随时平移镜头，手动环绕保留滚转。切换到另一张地图时重新读取预设，同模型返回和存档恢复沿用原有策略。

UE 仍保留旧战斗系统直接定位相机的入口。只修改视野的命令不能重写战斗机位。原生输入采样、幕布绘制、近远裁剪面配置和存档桥接仍由宿主接线。

### 仙四

[Pal4CameraRig](../View/Shared/Pal4.Rendering/Pal4CameraRig.cs) 按调试固定镜头、剧情镜头、跟随镜头的顺序选择姿态。前两者绕过墙体查询并重置跟随距离。跟随结果写回会话，供剧情镜头插值使用。

室外、室内、近景的水平距离分别为 350、190、110，缩放范围为 0.55 到 1.8。移动方向和环绕共享偏航角。切换区块清理环绕、缩放和遮挡历史。碰撞沿用区块空间查询和带 0.4 秒保持的距离平滑。横屏的水平角按宽高比乘 33.75°，上限 170°。竖屏和方形视口保持垂直 45°。标题独立采用垂直 60°。

### 仙五和五前

[Pal5CameraRig](../View/Shared/Pal5.Rendering/Pal5CameraRig.cs) 读取脚本相机，处理跟随、选择框中隐藏主角的替身、震屏和战斗反馈。修正后的视点只用于显示，不回写剧本。普通镜头以 16:9 为水平视野的参考画幅。战斗按实际画幅计算，将水平角限制在 72° 到 98°。两代标题数据均经 [Pal5TitleCamera](../View/Shared/Pal5.Rendering/Pal5TitleCamera.cs) 解析。

[Pal5FollowCamera](../ModelController/Pal5.Core/Game/Pal5FollowCamera.cs) 根据角色位置和方向生成理想跟随视点。地图加载时按资源编号复用树干局部三角网格，按放置矩阵注册实例，树冠使用卡片中心及半径。加载结束构建空间索引，换图清除模型缓存、索引与跟随历史。运行时只修正允许跟随的镜头和战斗镜头，保留剧情指定机位。

## 验证与边界

```powershell
dotnet run --project Tests/PalRendering.Tests -c Release
dotnet run --project Tests/Pal3Runtime.Tests -c Release
dotnet run --project Tests/Pal4Tests -c Release
```

[共享测试](../Tests/PalRendering.Tests/CameraChecks.cs) 覆盖投影、横竖屏、退化视角、剧情转镜、滚转、变焦、遮挡保持和植被缓存。配置本机仙四数据后还会检查真实区块的跟随、调试机位切换和地图重置。另见 [NullRHI 轨迹回归](NULL_RHI.md#相机轨迹回归)。

本轮在 Godot 和 Unity 隔离工程各读回 15 组姿态与视野。UE 离屏进入仙三横屏、三外竖屏，检查标题、手动旋转和切图。仙四在 21:9 下进入 Q01、Q03/XN03Y、Q08，水平视野均为 78.75°。仙五加载狂风寨并检查场景网格。上述验证不覆盖移动设备实机、全部战斗和过场，也没有逐像素比较三端画面。

后续可把原生拾取和头顶标记的投影与 `TryProject` 对照，先检查分辨率缩放、黑边和安全区，再迁移调用点。原生裁剪、后处理、抖动采样和渲染目标仍属后端职责。
