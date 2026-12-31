# PalGameEngine 植被与环境

## 分工

[Pal.Rendering](../View/Shared/Pal.Rendering/) 定义场景环境、雾和可供上传的植被几何。各代的 Rendering 项目读取自己的数据。原生宿主负责 GPU 缓冲区、材质、灯光与分帧提交。游戏无关的后端无需加载 PAL3、PAL4 或 PAL5 程序集。

| 范围 | 共享层 | 宿主仍负责 |
| --- | --- | --- |
| 三外 | [Pal3Environment](../View/Shared/Pal3.Rendering/Pal3Environment.cs) 将脚本距离与 BGR 转为场景单位和 RGB | 场景离开时清理雾。UE 使用厘米。当前采用线性距离，原脚本强度和透明度未单独复现 |
| 仙四 | [Pal4StaticWorld](../View/Shared/Pal4.Rendering/Pal4StaticWorld.cs) 选择天空、背景植被和区块，[Pal4Environment](../View/Shared/Pal4.Rendering/Pal4Environment.cs) 解释雾模式 | 材质和原生雾实现。Unity 的非光照着色器通过公共 include 应用距离雾 |
| 仙五和前传 | [Pal5WorldPlan](../View/Shared/Pal5.Rendering/Pal5WorldPlan.cs) 选择地形块、场景节点和草丛区块。共享层解算树冠、草、雾、主光、投影方向、环境光和天空锚点 | 原生图集上传、批次、阴影投射、曝光、体积效果和 GPU 动画 |

## 植被生成

- [Pal5Vegetation](../View/Shared/Pal5.Rendering/Pal5Vegetation.cs) 在场景坐标中计算树冠中心、半径、朝向、着色和风参数。每张树冠片有四个角及一个中心，按图集分批。相机使用同一中心和半径建立遮挡索引。
- 草丛先读原版随机表，数据缺失时由地图、区块和顶点生成确定性偏移。每丛使用三片相隔 60° 的面。图集按原帧从右向左取样，裁切时同步调整位置和风权重。Godot、Unity 与 CLI 使用 [Pal5Atlas](../View/Shared/Pal5.Rendering/Pal5Atlas.cs)，UE 保留原生 DDS 图集上传和边界测量。
- 每个区块按纹理分组，每个网格最多 2,048 丛。共享枚举器区分图集、区块和可提交网格，宿主可在这些边界暂停。中途离开场景会释放枚举器、待提交网格和相机遮挡索引。不会将上一张地图的 GPU 资源带入下一张地图。
- [VegetationMesh](../View/Shared/Pal.Rendering/VegetationMesh.cs) 在上传前按面保存数据。树冠风权重、频率和相对树冠中心的偏移进入 Godot 的 Custom0、Unity 的 UV3/UV4、UE 的额外 UV 通道。Unity 镜像 X，草叶摆动也需镜像 X。最终风动和阴影由各端着色器执行。

## 光照与雾

[SceneEnvironment](../View/Shared/Pal.Rendering/SceneEnvironment.cs) 采用 Y 向上坐标。太阳方向与投影方向可以不同。仙五的 [Pal5Environment](../View/Shared/Pal5.Rendering/Pal5Environment.cs) 根据 ENV 和 MapInfo 计算参数，主光强度限定在 0 到 2，环境光系数限定在 0 到 1。地形和刚体保留各自的光照比例。天空模型按包围盒中心和天空高度对齐，再由宿主跟随相机。

仙五的有效雾距离由 ENV 起止比例和可见距离决定。反向范围和跨度不足 1 的记录禁用雾。有效时 `UseFog=0` 走材质雾，其他模式走场景雾。Unity 的非光照材质自行消费两种模式的距离参数。UE 高度雾近似线性衰减，Godot 使用深度雾。相同输入不能保证三端最终色彩和遮挡逐像素一致。

`PAL5_DISABLE_FOG=1`、`PAL4_DISABLE_FOG=1` 用于关闭对应雾效果。设置 `PAL5_GRASS_BLADES=0`、`PAL5_DISABLE_SKY=1`、`PAL5_TERRAIN=0` 或 `PAL5_OBJECTS=0` 可在图形宿主排查特定通道。仙五物件的粗筛范围沿用 UE 的 XZ 中心 (3000, 4000)，默认半径 20000，可用 `PAL5_CULL_DISTANCE` 调整。本机扫描两作共 295 张地图的 87,936 个放置节点，默认值下没有排除节点。这项粗筛没有代替运行时视锥剔除。

## 实测与复核

| 样本 | 树冠片 | 草丛 | NullRHI 植被绘制段 | 雾范围 |
| --- | ---: | ---: | ---: | --- |
| 仙五 24 狂风寨 | 2,983 | 2,264 | 9 | 材质 288–2952 |
| 仙五 14 苍木山（资源名 kuangfengshanlu） | 6,862 | 4,536 | 16 | 材质 50–2300 |
| 五前 9999 标题场景 | 390 | 0 | 4 | 材质 1100–5000 |

前两张地图在三个后端的数量一致。用自动化指令直接切至地图 14 会保留上一张地图的镜头。检查林地时可在场景就绪后用 `camera` 设置视点与目标 `3310,225,8480,3360,175,8050`，避免拍到地图下方。标题场景的数量在 Godot 和 Unity 验证。两端还做了原生顶点通道读回、中途取消和重入检查。Unity 另测了旧场景不能清除新场景的雾。UE Win64 离屏检查了 24、14 和使用场景雾的 1055。仙四验证了 Q01、Q03/XN03Y、Q08 切换。三外跑了标题、旋转和切图，未单独定位触发雾指令的原版剧情。

[NullRHI 命令](NULL_RHI.md#植被与环境回归) 可复测切图、改变预算、取消上传和修改雾开关。[环境测试](../Tests/PalRendering.Tests/EnvironmentChecks.cs) 覆盖三代雾参数、光照坐标、植被通道和指纹。移动端真机帧时间、峰值显存和风动视觉对照仍待单独测量。
