# PalRender 与仙四静态场景

项目已经接入仙四静态场景的第一版共享渲染路径，覆盖 Godot、Unreal 和 Unity。后续优先按[.NET Engine 的三代迁移顺序](DOTNET_ENGINE.md)推进。本文记录仙四的实现边界与对照结果，后半部分保留 PalScene 的命名评估和长期设计。

仙三、仙四、仙五已经共用 RGBA8 纹理上传契约。三个原生渲染后端独立编译，均不引用游戏程序集。仙四跨包同名纹理与动态材质的实测见[动态材质调查](PAL4_DYNAMIC_MATERIALS.md)。

三代静态网格现可交给 [NullRHI](NULL_RHI.md) 无窗口回归。下文记录仙四最初接入时的基准与设计取舍。

## 已实现的路径

```mermaid
flowchart LR
    Asset["Pal4.Core<br/>Pal4WorldAssets"] --> Plan["Pal4.Rendering<br/>Pal4StaticWorld.Prepare"]
    Plan --> Scene["Pal.Rendering<br/>RenderScene"]
    Scene --> Upload["RenderUpload<br/>按层提交"]
    Upload --> Test["记录后端"]
    Upload --> GD["Godot<br/>ArrayMesh"]
    Upload --> UE["Unreal<br/>MeshBatch"]
    Upload --> UN["Unity<br/>Mesh"]
```

| 模块 | 责任 |
| --- | --- |
| [Pal.Rendering](../View/Shared/Pal.Rendering/) | 规范空间的顶点与索引、包围盒、逻辑表面、层次顺序、场景内绘制编号、上传进度和取消。无引擎或游戏依赖 |
| [Pal4.Rendering](../View/Shared/Pal4.Rendering/) | 从 [Pal4WorldAssets](../ModelController/Pal4.Core/Game/Pal4WorldAssets.cs) 收集 BSP、天空和背景植被，保留原有的档案顺序、雾与光照贴图语义。这一层引用 Pal4.Core，保持通用契约独立 |
| 各 View | 根据纹理实际尺寸、透明通道和平台约定生成 GPU 资源，处理引擎坐标、原生合批、上传预算与释放 |
| [PalRenderChecks](../Tests/Pal4Tests/PalRenderChecks.cs) | 用记录后端验证提交顺序、重复使用、失败和取消。提供本机数据时进一步逐顶点核对三张地图 |

[RenderMesh](../View/Shared/Pal.Rendering/RenderMesh.cs) 接管输入数组，校验三角形、索引和位置，计算包围盒并规范法线。调用方交出数组后不得再写入。非有限 UV 分量分别归零，另一分量和另一套 UV 保持独立。根据实际光照贴图宽高计算半纹素内缩，随后执行宿主的 V 轴翻转。[Pal4MeshView](../View/Shared/Pal4.Rendering/Pal4MeshView.cs) 也可以直接读取带局部变换的原始 DFF 段，这样动态物件可以复用同一套绕序与 UV 规则，避免每次更新都再分配整份静态快照。

[RenderScene](../View/Shared/Pal.Rendering/RenderScene.cs) 是一次加载的只读提交计划。一个批次保留一个原始层的边界，`StaticDraw.Id` 仅在本次计划内有效。后端读取网格和表面定义，实际贴图来自当前场景的资源提供者。带天空标记的表面忽略光照贴图。文件名中的 SHUI 不足以判定水面，水面和覆盖层仍由专门的通道处理。

- Godot 在一次 Build 中消费计划。Unity 按 StepBuild 的步数推进，随后上传水面和覆盖层。
- UE 给每个非空层保留独立的 Flush 步骤，同时保留原有的材质槽与顶点合批上限。场景切换时先取消未完成的上传，再丢弃未封口的批次。
- 上传结束或 Dispose 时，游标解除对计划及回调的引用。引擎自己的 Clear / Dispose 继续负责原生资源。绘制期间没有逐帧重新生成静态网格。
- 首版会在加载时生成一次规范化的 CPU 缓冲。Q08 按单顶点 40 字节、单索引 4 字节计算，顶点与索引数组约 3.32 MiB。这个数值不含源数据、临时缓冲、纹理、引擎副本和分配器开销，不能代替实测峰值。

当前没有跨关卡常驻资源池、异步代次处理、通用实例更新或共享 GPU 驱动接口。水面时间轴、动态植被、人物、粒子、相机和阴影策略仍由已有实现负责。

## 可复现的检查

在仓库根目录运行以下命令。无游戏数据时运行合成测试。设置 `PAL4_DATA_PATH` 指向本机仙四的 gamedata 后，测试还会加载原始 BSP 和 DFF 并核对几何与材质。原版数据、截图和构建输出只保留在本机。

```powershell
dotnet build DotNetPal.sln -c Debug
dotnet run --project Tests/Pal4Tests -c Release
powershell -ExecutionPolicy Bypass -File Tools/verify-boundaries.ps1
```

| 剧情点 | 区块 | 静态段 | 顶点 | 三角形 | 含水面总段数 |
| --- | --- | ---: | ---: | ---: | ---: |
| `flow-shouyang-guestroom` | Q03 / XN03Y | 9 | 3,095 | 2,152 | 9 |
| `flow-house-before-weapons` | Q01 / Q01 | 65 | 67,010 | 44,820 | 69 |
| `three-cold-artifacts` | Q08 / Q08 | 54 | 67,942 | 63,319 | 57 |

Q08 原始数据有 24 个非有限 UV 分量。测试单独核对其归零结果，同时逐项比较所有有效坐标、法线、两套 UV、索引、材质、雾和天空标记。

本轮 Windows 对照在修改前抓取原路径结果，随后用相同剧情点重跑新路径。保留的是独立基准数据，产品代码只有一条静态上传路径。

- Godot 4.9 使用固定 60 Hz，在约 2.27 和 3.52 秒各抓一帧。三张地图的六份 PNG 均与原路径逐字节相同。另在同一个世界视图中连续两轮加载 XN03Y、Q01、Q08、XN03Y，检查每次的节点数，并在 Clear 后确认无残留网格节点和 UV 动画。
- Unity 7 隔离编辑器工程将每个 Mesh 的位置、法线、两套 UV 和三角形写入有序摘要，另核对材质与 Shader 名称、步数和段数。三个区块及再次加载 XN03Y 的记录均与原路径一致。该检查没有比较最终像素。
- UE 5.9 等待 `worldLoad=False`、`screen=False` 和网格检查通过后抓取 1600×720 帧。三张图的 RGB 平均绝对误差分别为 0.0684、0.1834、1.0055，通道范围 0 至 255。截图没有锁定动画相位，不能据此断言像素完全一致。依次切换 XN03Y、Q01、Q08、XN03Y，四次均可行走，原生网格、材质槽和物件检查通过。
- UE 和 Godot 的 Android ARM64 包验证了签名、16 KB 对齐和两份新程序集。UE 启动清单将这两份程序集放在 Pal4.Frontend 之前。[打包脚本](../View/Unreal/Tools/PackageGame.ps1) 在 Cook 后重新补齐编辑器清单并复检，以处理启动 Cook 编辑器时重新生成的清单。本次未进行移动设备上的画面或性能对照。
- 已知基线问题包括寿阳客房的横梁遮挡角色。Godot 部分验证进程退出时报告两个 MP3 播放对象残留。两项均在迁移前出现，需分别跟进相机遮挡及音频生命周期。

## 建议先明确谁决定画面内容

**建议用 PalRender 作为这一方向的简称，用 `Pal.Rendering` 作为首个共享程序集和命名空间。** 让 C# 决定一帧需要哪些可见对象、材质、实例和相机参数。引擎将这些数据转成自己的资源和绘制调用。把原设想中的 PalScene 具体化为该模块内的 `RenderScene`，表示一份可独立创建、增量更新和释放的场景表现数据。

这个划分有一个实际检验办法。仙四的场景多了一层植被，开发者应当只修改共享层的资源解析和实例生成。假如仍要同时修改三个 View 里的遍历、排序和显隐规则，就还有业务决策留在宿主里。只有这层植被需要新的 GPU 能力时，才需要为相应后端补充实现。

### 名称的取舍

| 名称 | 最适合承载的职责 | 在 DotNetPal 的建议 |
| --- | --- | --- |
| PalScene / `Pal.Scene` | 场景组成、对象层级、空间变换、加载与卸载 | 保留为原设计名。若将来有编辑器和运行时共同使用的完整场景模型，再考虑单独的模块 |
| PalWorld / `Pal.World` | 游戏实体、空间分区、模拟、跨地图生命周期 | 当前三代的剧情与玩法各有运行时。建立公共世界模型会扩展本轮边界 |
| PalRender / `Pal.Rendering` | 从游戏状态生成可绘制的数据，管理资源、实例、材质和相机 | 最符合当前三端重复代码的分布。可用于标题预览、地图和离屏展示 |
| PalGraphics / `Pal.Graphics` | GPU 资源、管线和命令提交 | 适合直接面向图形设备的独立后端，当前由引擎承担 |
| PalRHI | 显式设备、队列、缓冲、屏障、同步与交换链 | 等 C# 真正负责这些资源和调度，再使用这个名称 |
| `Pal.SceneRuntime` | 已经存在的 CPU 空间查询 | 保持项目名、命名空间和程序集名不变 |

首版已拆分通用渲染契约与仙四转换模块。命名中的 `Scene` 用于数据对象，`Renderer` 用于执行渲染的实现，`World` 留给有模拟状态的世界。后续迁移可逐步统一三端的 WorldView、SceneWorld 与 SceneView 命名。

## 迁移前的代码基线

| 位置 | 已有共享能力 | 仍然分散的工作 |
| --- | --- | --- |
| [Pal.SceneRuntime](../ModelController/Pal.SceneRuntime/) | `PatchGrid<T>`、`StaticBvh`、`TriangleMesh` 和墙面滑动 | 没有可见实例、材质、GPU 资源驻留或绘制队列。CLI 也会使用其中的空间能力 |
| [仙三运行时](../ModelController/Pal3.Runtime/) | 坐标约定、[场景加载阶段](../ModelController/Pal3.Runtime/Pal3SceneLoadStages.cs)、灯光、相机时间轴、[场景目录和落点](../ModelController/Pal3.Runtime/Pal3SceneCatalog.cs) | 模型组装、世界对象和动画绑定仍由各端维护。场景切换与存档恢复涉及脚本执行，必须由游戏运行时保持权威 |
| [仙四世界资源](../ModelController/Pal4.Core/Game/Pal4WorldAssets.cs) | BSP/DFF 已产生 `BspDrawSection`，包含材质绑定、顶点、两个 UV 通道和索引 | 三端分别组织背景、天空、水面及纹理，准备网格、执行上传并销毁对象 |
| [仙五场景](../ModelController/Pal5.Core/Game/Pal5Scene.cs) | 地形块、放置数据、环境、碰撞、行走网格和[跟随相机](../ModelController/Pal5.Core/Game/Pal5FollowCamera.cs) | 地形几何、权重、[植被与环境](VEGETATION_ENVIRONMENT.md) 已共享。水面、动画物件和分帧上传仍有宿主专用实现 |

仙五和前传最能体现维护成本。[Godot 的 Pal5WorldView](../View/Godot/Scripts/Story/Pal5WorldView.cs)、[Unity 的 Pal5SceneWorld](../View/Unity/Assets/Scripts/View/Pal5SceneWorld.cs)、[UE 的 Pal5SceneView](../View/Unreal/Script/Pal5.Frontend/Pal5SceneView.cs) 都各有 BeginBuild、StepBuild、BuildTerrainPatch、BuildGrass 和 BuildWaterPlanes 一类方法。应先比较方法中各步的输入输出，同名方法可能使用不同剔除、材质和批次策略。

## 希望形成的依赖方向

```mermaid
flowchart TB
    MC["游戏运行时与数据解析<br/>地图、剧情、角色和权威位置"]
    CPU["Pal.SceneRuntime<br/>空间查询与碰撞"]
    Input["各代游戏的表现转换<br/>原始数据映射和游戏特有规则"]
    Scene["Pal.Rendering · RenderScene<br/>资源引用、实例、相机与环境"]
    Changes["场景变更和上传请求<br/>常驻资源与逐帧更新分离"]
    Backend["IRenderBackend<br/>宿主能力、上传、更新与释放"]
    MC --> Input
    MC --> CPU
    Input --> Scene
    Scene --> Changes --> Backend
    Backend --> UE["Unreal · 组件、材质和场景代理"]
    Backend --> GO["Godot · RenderingServer 与原生资源"]
    Backend --> UN["Unity · Mesh、实例与 URP"]
    Backend --> Test["记录后端 · 无窗口测试"]
```

游戏代码只读写自己的状态。表现转换依赖各代的数据类型和共享渲染契约。通用契约使用 `System.Numerics`、资源标识和拥有明确生命周期的缓冲区。引擎对象、坐标转换、平台条件编译均留在 View。模型与控制器仍可独立运行 CLI 和测试。

### C# 和宿主各做什么

| 共享 C# | 引擎宿主 |
| --- | --- |
| 资源身份、实例身份、依赖关系、引用计数和取消策略 | 创建并持有实际网格、纹理和材质，执行线程切换和安全释放 |
| 关卡中放哪些东西、实例变换、可见性意图、更新频率 | 引擎坐标与单位、缓冲格式、原生可见性与实例化 API |
| 逻辑材质语义、光照贴图、颜色空间约定、动画参数 | 对应 Shader 和材质资源，处理阴影、透明排序、平台格式和降级 |
| 相机目标、镜头时间轴、曝光意图、可用的空间查询 | 投影约定、视口、原生相机、灯光与后处理 |
| 粗粒度可见集合和资源加载优先级 | 精细剔除、GPU 遮挡查询、渲染线程、帧图、图形 API 和驱动 |

从业务代码看，Unreal、Godot 和 Unity 逐步成为可替换的高层渲染后端。它们仍然提供光照、阴影、后处理、着色器编译、窗口和 GPU 调度。把这些能力留给引擎，才能继续利用各自的长处。若要求三端逐像素相同，还需统一着色、曝光、色调映射和渲染通道，工程成本会明显上升。

### 后续资源与实例契约

先验证四种操作，以下名称仅表示语义。

1. `PrepareResources` 提交一次性的网格、纹理和材质依赖，返回稳定资源句柄。资源键至少区分游戏版本、来源、子资源、解码配置及颜色空间。
2. `CreateInstances` 提交实例与资源句柄的关联、初始变换和所属层。相同网格可以服务多个实例。由后端决定使用批次、实例化或独立组件。
3. `ApplyChanges` 批量提交改变的实例、相机和环境。静止帧无需重传顶点、索引和纹理，避免每个对象每帧跨一次托管与原生边界。
4. `ReleaseScene` 停止接收旧场景的新工作。异步结果携带场景代次，过期结果直接释放。共享资源在最后一个使用者离开后，由宿主在安全时机销毁。

首版应区分资源句柄和实例句柄，明确批量数据的有效期。输入只读到本次调用结束，若后端要延迟上传，则复制或显式接管缓冲区。解码可以在后台运行，已有归档读取器的并发性需要单独验证。创建引擎对象、提交和回收遵守各引擎线程要求。不要把异步上传完成的时间当成剧情的唯一时钟。

## 分阶段验证与后续计划

仙四已经给出了三端都能消费的几何数据。以此为起点，可以只改一条渲染路径就检验接口边界，暂时保留水面、骨骼动画、粒子、动态阴影和特殊透明材质。

| 源码观察 | 迁移处理 |
| --- | --- |
| [Godot 材质库](../View/Godot/Scripts/Pal4/Pal4MaterialLibrary.cs) 保留输入 XYZ 和 UV，依据局部变换决定三角形绕序 | 固定一份规范空间数据，在后端执行变换和索引适配 |
| [Unity 世界渲染器](../View/Unity/Assets/Scripts/View/Pal4/Pal4WorldRenderer.cs) 对 X 取反，两个 UV 通道都翻转 V | 单测覆盖方向、负缩放、非对称 UV 和光照贴图边界 |
| [UE 世界视图](../View/Unreal/Script/Pal4.Frontend/Pal4WorldView.cs) 使用 `(z,-x,y)` 映射并按局部变换处理绕序。[MeshBatch](../View/Unreal/Script/Shared/Rendering/MeshBatch.cs) 负责材质槽和通道对齐 | 共享层描述资源与实例，保留 UE 原有批处理策略。先记录现有单位映射，不能给所有游戏套用同一比例 |
| [Godot 世界视图](../View/Godot/Scripts/Pal4/Pal4WorldView.cs) 同步遍历，Unity 和 UE 有分步构建路径 | 共享准备结果支持分批消费，宿主根据帧预算决定每帧上传量 |

验证流程建议如下。

1. **建立对照**。选一间室内场景和一张室外地图，固定存档、相机和时刻。记录三端原路径的可见物件、材质槽、几何数量、首个可操作帧、上传量和内存。
2. **先做记录后端**。从相同的 `BspDrawSection` 生成相同的资源清单、实例、包围盒和材质语义。测试空段、无效索引、法线缺失、镜像变换和两个 UV 通道。使用合成数据进仓库，原版数据留在本地。
3. **接入 Godot 和 UE**。保留原路径的截图和网格记录作同场景对照。先验证面朝向、UV、水面之外的材质、曝光和裁剪。两端均能复用同一份转换逻辑后，再接 Unity 验证 `netstandard2.1` 和 IL2CPP 边界。
4. **验证生命周期**。连续执行 A→B→A、半途取消、重复加载、设备恢复及背景切换。旧任务不得污染新地图，资源计数回落到可解释的缓存基线。记录后端和真实设备都要验证。
5. **扩展到仙五和仙三**。优先迁移仙五地形、树卡与草丛的实例生成和水面参数。随后检验仙三静态 POL、动态 CVD、角色动画和附着物。遇到第二个使用者再提炼公共能力。

通过条件是添加一类已有材质能力可以表达的场景对象时，三个宿主都无需改业务代码。若抽象导致每帧重传几何、后端丢失原有合批能力，或新增内容仍需在三个 View 中写相同分支，就应先修正接口，再扩大迁移范围。
