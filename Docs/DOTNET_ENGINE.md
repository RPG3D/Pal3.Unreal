# .NET Engine 与三代仙剑

**初期目标是让仙三、仙四、仙五共用一套 C# 引擎能力。每个原生后端只实现一次，且可以在没有任何一代游戏程序集的情况下编译。** 三外传和五前传沿用各自同代的适配层。

.NET Engine 表示这组共享能力。渲染模块沿用 `Pal.Rendering` 的程序集名。现有的 `Pal.SceneRuntime` 继续负责 CPU 空间查询。各代的脚本、玩法、存档和资源格式保留各自语义。

## 谁依赖谁

下图画的是目标依赖方向。箭头从使用者指向它需要的契约。宿主入口负责选游戏、创建运行时、注入后端和结束会话。

```mermaid
flowchart TB
    Start["宿主入口 · 选择游戏并装配"]
    A["仙三 / 三外 · POL、CVD、MV3"]
    B["仙四 · BSP、DFF、UVA"]
    C["仙五 / 五前 · ENV、NOD、DFF"]
    Engine[".NET Engine · 资源、场景、时间、材质、输入和音频"]
    R["Pal.Rendering · 网格、表面、相机、上传契约"]
    G["Pal.Rendering.Godot"]
    U["Pal.Rendering.Unreal"]
    Y["Pal.Rendering.Unity"]
    N["Pal.Rendering.NullRhi"]
    Start --> A & B & C
    Start --> G & U & Y
    A & B & C --> Engine
    Engine --> R
    G & U & Y --> R
    N --> R
    G --> GodotSharp
    U --> UnrealSharp & RuntimeAssets
    Y --> UnityEngine
```

- **游戏层**知道文件名、材质名、剧情和资源覆盖规则。比如如何找到同名 UVA、哪一层是湖面、仙五哪些材质需要波纹。每代在共享 C# 中解释一次。
- **.NET Engine**处理资源身份、有效期、网格和实例、动画采样、变更收集。提交给后端的数据只描述需要执行的操作。控制器仍可以独立运行 CLI 与测试。
- **原生后端**知道纹理格式、坐标和缓冲区约定、着色器实现、主线程限制、合批及 GPU 对象释放。它不打开游戏归档，也不根据标题、场景名或贴图名分支。
- **装配入口**可以同时引用游戏和宿主。当前各 View 中的旧游戏前端仍混合了适配与装配职责，迁移时逐条收缩。仅把旧代码移动到名为 Engine 的目录无法验证依赖方向。

## 已接通的第一项能力

[RGBA8 上传描述](../View/Shared/Pal.Rendering/RgbaTexture.cs) 统一宽高、字节区间、首行方向、线性数据与 mipmap 请求。来源可以是完整数组或租用缓冲区的一段。调用期间借用输入，调用者拥有返回的纹理。首行方向一致时可直接借用原区间。后端若要求整个数组而来源只是其中一段，则只复制有效像素。

| 接入点 | 当前执行路径 |
| --- | --- |
| [Godot](../View/Godot/Rendering/) | 仙三使用原生解码后的 Image 和白图，仙四使用 DDS 解码像素与 PNG/JPG，仙五使用解码像素和图集裁剪。统一创建 ImageTexture。是否做颜色解码由 Shader 的采样声明决定 |
| [Unity](../View/Unity/Assets/Scripts/View/Rendering/) | 三代共用 Texture2D 上传。仙三 DDS 的存储顺序已经是自下而上，TGA/BMP 与仙四、仙五的标准像素按自上而下传入。原生解码和裁剪得到的 Color32 数组可以直接上传 |
| [Unreal](../View/Unreal/Script/Shared/Rendering/) | 仙三解码图、仙四湖面修色后的像素、仙五地形权重与特效等使用 RuntimeAssets。保留压缩 DDS 和异步读取路径。旧蓝图函数转发到通用实现。仙四与仙五原先分别编译的 MeshBatch 现在只编译一次 |

新后端分成三个独立程序集。实际产物去掉标准库后，Godot 只依赖 `Pal.Rendering` 和 `GodotSharp`，Unity 只依赖 `Pal.Rendering` 和 `UnityEngine.CoreModule`，Unreal 只依赖 `Pal.Rendering`、`UnrealSharp` 和 `RuntimeAssets`。Unity 的 asmdef 显式列出允许的预编译项目 DLL。其他两个后端用项目引用隔离。[边界检查](../Tools/verify-boundaries.ps1) 对这三处源码与共享渲染核心检查反向依赖。

上传契约和下文的资源生命周期是首批接入的能力。原生快速解码、材质实例、网格转换和渲染循环还有旧调用路径。当前 `IRgbaTextureBackend<TTexture>` 的返回值由持有者管理，不能把具体的 Texture2D 类型传回游戏业务。

### 验证范围

- [共享检查](../Tests/Pal4Tests/PalRenderChecks.cs)覆盖尺寸溢出、无效长度、租用缓冲区的偏移、非对称图像纵向翻转和不改写源数据。两个目标框架都参与构建。
- Godot 4.9 无窗口进程与 Unity 7 隔离编辑器工程分别检查了 2×3 RGBA 图像、仙三 1024×1024 DDS、仙五 64×512 DDS 和仙四多个区块。Unity 另做了三组跨包加载对照。这些是本机探针，常规测试不会启动编辑器。
- UE 5.9 用 `-RenderOffscreen` 执行 `PalUnreal.RuntimeTexture` 的 Decode、BC5 和 [RGBA](../View/Unreal/Source/RuntimeAssets/Private/RuntimeTextureTests.cpp) 三项自动化检查，并分别启动仙三、仙四和仙五。空渲染设备模式在自动化开始前退出，未用它验收。
- 当前结果覆盖 Windows 上的初始化和资源检查。整段剧情、原生设备恢复、移动端包和长期显存占用仍需单独验证。

## 纹理生命周期

一次加载涉及两种身份。资源键决定两次请求能否共用内容，持有者决定何时停止借用和释放。即使两张图同名，也要先确认它们来自同一来源、使用相同的采样和像素处理选项。

### 共享契约

[TextureCache](../View/Shared/Pal.Rendering/TextureCache.cs) 在一个持有者内管理纹理。每个会话、场景或角色批次可以有自己的缓存。按需传入宿主的有效性判断和释放方法。共享层不知道 Godot、Unity 或 UE 的对象类型。

- `TextureKey` 包含当前来源内的路径、mipmap、线性采样和像素转换标识。路径按当前三代虚拟文件系统的规则忽略大小写，路径分隔符由来源适配器规范化。若一个缓存跨越多个挂载点，调用方还需带上归档身份。像素处理不同的湖面和普通水面必须分开。UV 动画属于材质实例。
- `TryGet` 同时识别已经加载和已知缺失的条目。已知缺失可以避免每帧重复访问磁盘，清理场景后允许重试。异常的处理策略由资源读取器决定。
- `Begin` 记录当前场景代次。上传完成后，`Publish` 只让同一代的首份结果进入缓存。迟到的上传由原持有者释放，不能获取新地图的同名条目。每次成功交付都必须提供独立的所有权，不能把借来的纹理重新交付。
- 清理时，宿主先取消未完成的工作、解除网格和材质对资源的借用，再调用 `Clear`。即使缓存为空，也要推进代次。缓存可以复用，`Dispose` 后则不再接受新工作。后台线程可以准备数据，查询和交付都在宿主线程执行。
- 角色和 UI 有时需要跨场景保留原生资源。[OwnerTrackedResources](../View/Shared/Pal.Rendering/OwnerTrackedResources.cs) 使用托管持有者的弱引用辅助回收。显式释放、持有者消失和会话结束都能触发回收。是否安排 GC 与实际 GPU 释放时机仍由宿主决定。

### 三代的实际接入

| 游戏 | Godot、Unity 共用部分 | UE 保留的适配 |
| --- | --- | --- |
| 仙三 | [Pal3TextureSet](../View/Shared/Pal3.Rendering/Pal3TextureSet.cs) 查找 DDS，必要时回退原文件，缓存透明信息和失败结果。界面、角色和场景仍共用会话缓存，空白图由会话持有 | 原生压缩 DDS、图集与材质引用方式保持原样。场景卸载清除查询表，贴图和材质通过弱持有者跟踪，避免提前释放仍在使用的 UI 资源 |
| 仙四 | 三端使用同一个 `TextureCache`。Unity 将地图与物件的材质工厂从角色工厂中分离。Godot 在清空世界时释放该世界的材质库 | 每个世界独立管理纹理，保留引擎对压缩格式及湖面颜色的处理。原生资源仍通过 RuntimeAssets 延迟回收 |
| 仙五 | [Pal5TextureSet](../View/Shared/Pal5.Rendering/Pal5TextureSet.cs) 共用 DDS/TGA 解码、图集取样、尺寸判断和裁剪。整图上传后只在裁剪或测量需要时保留 CPU 像素。裁出的新图由调用者释放 | [Pal5DdsBatch](../View/Unreal/Script/Pal5.Frontend/Pal5NativeTexture.cs) 复用共享缓存和提交代次。保留原生压缩、最多两个在途预取、手动取消和角色借用场景纹理的逻辑 |

Godot 和 Unity 使用独立的 `Pal3.Rendering`、`Pal5.Rendering` 来解释各代资源。它们可以依赖对应游戏数据和共享渲染契约。原生后端不能反向引用这些项目。UE 的压缩 DDS 快速路径直接处理文件或字节，以免为了共享规则强制解码所有像素。

### 切图实验

在 Unity 7 隔离工程中，对同一组仙四区块只加载 BSP、天空和背景植被实际引用的纹理，比较复用会话工厂和按场景释放工厂两种策略。数字是成功缓存的条目数。测试在编辑器中读回对象有效性，设备上的销毁和 GPU 释放可能更晚。

| 区块顺序 | 原会话工厂累计持有 | 新场景工厂本次加载 | 新场景工厂卸载后持有 |
| --- | ---: | ---: | ---: |
| Q01 | 61 | 61 | 0 |
| Q08 | 98 | 37 | 0 |
| Q06Q | 238 | 140 | 0 |
| 再次 Q01 | 238 | 61 | 0 |

四次加载合计从 238 次变为 299 次。重访 Q01 要再上传 61 张，换来旧地图不再常驻。另用 Q08 完整世界视图验证第三个加载步骤后取消和全部构建后卸载。前者已有 5 张贴图，后者有 69 张，两次清理后缓存和场景子节点均为 0。不能用条目数推算节省的显存。若重访耗时明显，应先测纹理字节数和重用率，再决定是否保留带容量上限的跨场景缓存。

Godot 无窗口测试按 Q01、Q06Q、Q09、Q08、m02 的区块 1、Q01 顺序反复构建和清空。逐次检查根节点、抽查材质对象失效。两端另验证了仙三大小写别名、缺图缓存和仙五裁剪图跨清理存活。UE 分别启动三代验证启动路径。旧请求跨场景完成由合成测试模拟，尚未在手机或 UE 原生后台线程上强制复现这类竞态。

### 重复验证

```powershell
dotnet run --project Tests/PalRendering.Tests -c Release
dotnet run --project Tests/Pal4Tests -c Release
powershell -ExecutionPolicy Bypass -File Tools/verify-boundaries.ps1
```

[资源测试](../Tests/PalRendering.Tests/Program.cs)使用合成数据和记录后端，可以独立于编辑器运行。仙四真实区块测试需要设置 `PAL4_DATA_PATH`。上表和三个客户端的探针来自本机实验。

## 静态几何与第四个后端

三代的静态物件通过 [IMeshSource](../View/Shared/Pal.Rendering/RenderMesh.cs) 暴露位置、法线、UV、可选顶点色和三角形绕序。Godot 与 Unity 直接向各自的 Mesh 缓冲区写入。UE 的静态合批保留自己的材质槽、切线和光照通道，仙三仍使用其程序化组件。CLI 通过 [NullRHI](NULL_RHI.md) 检查同一批输入并生成可对照的报告。

- [仙三 POL](../View/Shared/Pal3.Rendering/Pal3PolSection.cs) 统一纹理槽、UV 通道和顶点色的选择，Unity 的同步和分步构建共享一个实现。
- [仙四](../View/Shared/Pal4.Rendering/Pal4MeshView.cs) 沿用 BSP 快照和按需读取的 DFF。光照图边界按实际纹理尺寸处理。
- [仙五](../View/Shared/Pal5.Rendering/Pal5ModelReader.cs) 的三端共用 DFF 解析、物件变换、光束轴、树冠支点和贴图流速规则。原先散落在标题与地图中的五份水面名称判定已合并到 [Pal5MaterialRules](../View/Shared/Pal5.Rendering/Pal5MaterialRules.cs)。

迁移前后在 Unity 7 隔离工程对照了 18 份网格记录。七个仙三 POL 各用同步和分步路径构建，另测仙四三个区块和仙五地图 14 前 90 个节点。位置、法线、两套 UV、顶点色、索引、网格名及 Shader 名称的有序摘要一致。Godot 的同场景抽查和 UE 三代启动也通过。各引擎的像素结果仍需要独立验证。

## 场景实例与增量更新

上传网格和材质后，[RenderInstances](../View/Shared/Pal.Rendering/RenderInstances.cs) 负责管理实例。一个资源可供多个实例使用。宿主将绑定编号映射到已经创建的节点、组件或绘制段。资源、实例和游戏对象的身份相互独立。

```mermaid
flowchart LR
    Session["游戏会话 · 可见性与浮台姿态"] --> Props["Pal4PropInstances"]
    Clip["ANM · 局部矩阵"] --> Props
    Props --> Changes["RenderInstances · 合并同帧更新"]
    Changes --> Batch["IInstanceBackend.Apply"]
    Batch --> GD["Godot · Node3D"]
    Batch --> UN["Unity · Transform"]
    Batch --> UE["UE · USceneComponent"]
    Batch --> Headless["NullRHI · 逐帧记录"]
```

- `Create` 产生带场景身份的句柄，第一次提交包含初始姿态和显隐。切图后即使复用本地编号，旧句柄也无法写入下一张地图。
- `SetTransform`、`SetVisible` 和 `Destroy` 在宿主线程写入。每次 `Flush` 只检查有写入的实例，按首次修改的顺序生成批次。恢复到上一帧状态的写入会抵消，首次提交前销毁的对象不进入后端。
- `Apply` 同步消费借用的批次。空闲帧没有后端调用。拒绝批次时保留待提交状态，后端应在修改前拒绝或支持重复应用同一状态。
- `Clear` 清除实例并更换场景身份。原生视图继续负责销毁已准备的节点与组件，包括加载取消时尚未提交的部分。网格和贴图在使用者解绑后由所属场景释放。

第一条实机代码路径是[仙四场景物件](../View/Shared/Pal4.Rendering/Pal4PropInstances.cs)。静态物件保留原先烘焙进顶点的初始旋转和缩放。浮台随游戏会话更新位置和相对偏航。入口箭头、悬挂物等刚体动画保留局部网格，按 DFF 原子段更新矩阵。隐藏时暂停动作，脚本显隐版本变化时才重查所有物件。角色骨骼蒙皮和真实顶点变形继续使用专用通道。

本机检查了 32 种动画物件的 192 个网格段，每种动作取 20 个时间点。样本均能分解为平移、旋转和缩放。Unity 和 UE 的变换接口要求可分解矩阵，未覆盖带剪切的自定义资源。

Godot 与 Unity 依次构建 Q01、Q02、M15/2、Q01。Q01 有 28 个网格段，推进 23 次后有 17 个发生运动，所有原生网格引用均保持不变。抽查入口物件 `entrance0` 的全部顶点，两端与原先 CPU 计算的世界位置最大差值均约 0.000244 个场景单位。M15 的 `trans01` 跟随实际游戏会话移动。UE 离屏执行 Q01 → Q08 → Q01，三次 `meshcheck` 均返回 `propsValid=True` 和 `badGobs=0`。

详细命令和无窗口验证范围见 [NullRHI 连续帧回归](NULL_RHI.md#连续帧与实例更新)。

## 动态网格与转轮

[动态网格](../View/Shared/Pal.Rendering/DynamicMesh.cs) 固定三角形拓扑和顶点数。共享层为每个播放实例保留独立的位置、法线和 UV 数组，原始资源只读。采样器判断实际变化的通道，`SetGeometry` 在同一帧合并通道标记。`Flush` 返回后可以复用数组，后端不能保留待提交的引用。销毁会撤销尚未提交的网格修改。

| 内容 | 共享层决定 | 宿主责任 |
| --- | --- | --- |
| 仙三和三外的场景 CVD | [Pal3CvdPlayer](../View/Shared/Pal3.Rendering/Pal3CvdPlayer.cs) 解析层级、节点关键帧、旋转缩放轴与逐顶点动画。场景循环沿用 0.2 倍速 | 创建一次网格。Godot 更新顶点和属性缓冲区，Unity 更新变化的 Mesh 通道，UE 沿用程序化网格组件的整段更新接口 |
| 仙三的门和脚本移动 | 门按开关方向播放到端点。移动目标、存档恢复时的重复位移判断和目标位置保存归入 [Pal3StoryController](../ModelController/Pal3.Runtime/Pal3StoryController.Mechanisms.cs) | Godot 和 Unity 按时间推进并同步交互位置。UE 保留现有协程、等待与完成回调 |
| 仙五刚体转轮 | [Pal5Rotors](../View/Shared/Pal5.Rendering/Pal5Rotors.cs) 复用单骨骼转轴、枢轴位置和原始关键时刻，半圈结束后继续下一半圈 | 加载时上传局部几何，之后提交旋转变换。倾斜或轴向缩放不匹配的对象沿用静态放置 |

### 为什么需要两个更新通道

本机 22 个仙三同名场景 CVD 的 66 个有效段都有 UV 变化，其中 16 个段还会改变位置。三外同类场景的 32 个段中有 19 个会改变位置。只提交实例矩阵无法表现这类动画。采样位置和 UV 时使用相邻帧线性插值，法线沿用较早关键帧。对坏数据只将非有限 UV 分量归零，保持其余分量。几何节点上含有旋转缩放轴的非均匀缩放直接在共享层计算，避免将剪切矩阵强行分解为宿主 TRS。

狂风寨地图 24 和 129 复用同一转轮模型。它的动画是半圈，四段关键帧的间隔不完全相等。加载时只取参与运动的骨骼及其祖先的关键时刻，按行向量的旋转约定确定方向。每帧只需插值角度和设置实例变换。将 17 个时刻的 30,124 个世界空间顶点与原始骨骼采样对照，匀速近似的最大误差约 0.335，保留原始时刻后约 0.00651 个场景单位。五前传当前扫描的资源没有匹配同样条件的转轮，其他蒙皮物件继续走各自的动画路径。

### 本轮验证

- [合成测试](../Tests/PalRendering.Tests/MotionChecks.cs) 覆盖正放、倒放、循环余量、暂停、通道合并、销毁、UV 摘要和非匀速转轮。
- [可选本机测试](../Tests/PalRendering.Tests/InstalledMotionChecks.cs) 在本机读取 406 个仙三 CVD、432 个三外 CVD，合计 1,806 段。每个文件取含首尾在内的七个时刻检查位置、法线和 UV，并执行狂风寨的逐顶点对照。详见 [NullRHI 命令](NULL_RHI.md#仙三和仙五动态回归)。
- Godot 4.9 Vulkan 和 Unity 7 隔离编辑器分别读取两代的五组 CVD 样本。位置与 UV 读回值均与共享采样一致。Godot 的法线经过八面体编码，读回的最大向量差约 0.000105。Godot 的空设备会忽略局部缓冲区写入，所以用真实 Vulkan 设备验证这一步。
- UE 5.9 离屏运行仙三、三外并切换场景。仙五从标题切至地图 24，加载一套转轮，原生网格检查返回有效。这个检查没有逐像素比较或测量移动端性能。

## 角色姿态与动态材质

[仙四播放控制器](../View/Shared/Pal4.Rendering/Pal4AnimationPlayer.cs) 每个角色持有一份，负责待机、走跑回退、动作重复、遮屏暂停与采样节流。离屏时继续推进时间。移动状态切换时用 120 毫秒混合两个片段，快速反向切换时交换片段并补足权重，剧情指令直接切到指定动作。120 毫秒是当前体验参数。播放结果只带片段名、时间与权重，UE 可直接使用显存中的片段编号。

[共享骨骼求值](../ModelController/Pal.Rw/RwSkeleton.cs) 在局部空间球面插值旋转、线性插值平移，再按父子顺序计算世界姿态和蒙皮矩阵。仙四把武器顶点保留在手部挂点空间。仙五保留剧情动画时间，由 [Pal5Attachments](../View/Shared/Pal5.Rendering/Pal5Attachments.cs) 根据 `RefItems` 差异创建、移动和释放挂件。只需要挂点时沿祖先链采样，避免读取同模型另一演员的临时姿态。仙三的 MV3 顶点动画继续使用原有路径。

- Godot、Unity 共用 C# 模型解析、绑定顶点、权重和矩阵纹理布局。每个实例在求值后立刻上传到自己的纹理。共享矩阵数组只用作串行上传暂存，不能跨帧持有或并行改写。
- UE 的 [RuntimeSkinPose](../View/Unreal/Source/RuntimeSkinRenderer/Shaders/RuntimeSkinPose.usf) 在计算着色器里执行局部混合。任一片段未驻留时，仙四用 CPU 采样整个过渡。运行时切换蒙皮方式和武器显隐会保留已采样的姿态。
- [仙四动态材质](PAL4_DYNAMIC_MATERIALS.md) 共用场景时间轴、轨道解析、材质实例区分与水面选帧。宿主执行纹理上传、坐标换算和原生材质参数写入。[角色与材质回归](NULL_RHI.md#角色与材质回归) 可在无图形设备环境执行。

## 共享相机

三代游戏共用 [CameraFrame](../View/Shared/Pal.Rendering/CameraFrame.cs) 表达视点、朝向、滚转和垂直视野。各代的 CameraRig 连接游戏状态、时间轴和空间查询。原生渲染后端负责坐标转换和镜头写入，NullRHI 可以按帧检查同一套输出。详见[相机架构与验证](CAMERA.md)。

## 共享 UI

[PalUiFramework](PAL_UI_FRAMEWORK.md) 负责页面、事件、输入动作、样式和动画。[容器布局](PAL_UI_FRAMEWORK.md#容器布局与样式继承) 由共享 C# 计算横排、竖排和叠放的控件位置，视口或文案变化后只更新受到影响的控件。[组合式控件](PAL_UI_FRAMEWORK.md#组合式控件) 在挂载前展开，主题按作用域和页面覆盖，宿主负责提供文字尺寸并应用控件配色。三个图形宿主分别使用 Control、uGUI/TMP、UMG。[NullUI](../View/Cli/PalUiFramework.Null/) 在纯 .NET 进程中验证相同的布局、菜单状态和操作。它与 [NullRHI](NULL_RHI.md) 分别覆盖界面逻辑和场景、实例、镜头提交。

[数据绑定和虚拟列表](PAL_UI_FRAMEWORK.md#数据绑定与列表虚拟化) 已接入读写存档界面。共享层持有行窗口、逻辑动作和选择状态，后端只负责滚动位置、内容高度、行控件位置和原生事件。

## 当前优先级与渲染缺口

已有页面可复用控件、主题、数据绑定与等高虚拟列表。下一阶段优先补 Render。判据是同一资源格式是否仍由三个宿主重复解释、逻辑是否能放到共享 C#、NullRHI 能否用实际数据复现。

**第一步已完成仙五地形。** [Pal5TerrainMesh](../View/Shared/Pal5.Rendering/Pal5TerrainMesh.cs) 直接读取 MP 地形块，生成高度、法线、双 UV、烘焙色和共享索引。每块 17 × 17 个顶点，16 × 16 个格子。只翻转 Unity 的地表 UV，权重图维持原行序。UE 保留切批、额外光照通道、可选平滑法线和烘焙材质后备路径。三端继续按各自帧预算提交。

[Pal5TerrainWeights](../View/Shared/Pal5.Rendering/Pal5TerrainWeights.cs) 统一图层选择、ALP 通道顺序、空像素回退和 RGB 编码。权重图按字节内容比较，相同权重配不同图层时可以共用纹理，但各自保留材质。地形构建完释放 CPU 比较键，GPU 资源仍归当前场景，换图重新上传。验证命令和数据见[地形回归](NULL_RHI.md#仙五地形回归)。

| 顺序 | 能力 | 进入下一阶段的条件 |
| --- | --- | --- |
| 1 | [植被和环境](VEGETATION_ENVIRONMENT.md) | 已统一仙五和前传的植被生成、场景光照和雾参数，接入仙四与三外的雾。继续检查真机风动、阴影与曝光 |
| 2 | 角色姿态与动态材质 | 已接通仙四走跑混合、仙四与仙五挂点、仙四材质时间轴。继续验证移动端与跨地图换装，并评估仙三和仙五水面 |
| 3 | 资源生命周期 | 贯穿每个阶段验证切图重载、上传取消和异常释放，再做移动端内存与帧时间实测 |
| 并行维护 | PalUI | 有实际页面需要时扩展多控件行、变高列表与 IME，优先完善移动端滚动、点击和焦点回归 |

## 后续按能力横向迁移

每次选择一种能力，用三代各一个真实场景检验。共享契约只表达已经遇到的需求，保留后端原生优化。

| 顺序 | 共享层要做的事 | 三代验收场景 |
| --- | --- | --- |
| 1. 资源归属 | 已接入纹理缓存、代次和回收。下一步验证设备恢复与真实内存占用，扩展到网格和材质实例 | 仙三同名异目录贴图，仙四不同 CPK 的同名区块，仙五同一文件的颜色和线性采样 |
| 2. 静态几何 | 已接入三代静态物件、仙五地形和植被。下一步扩展实例复用 | 仙三 POL 双层贴图，仙四 BSP 与天空，仙五静态 DFF 和地形。保留 UE 切批、Unity 分步上传和 Godot 批量提交 |
| 3. 动态材质 | 用共享时钟产生 UV 变换、序列帧和材质实例变更。资源与实例分开缓存 | 仙三水面序列帧，仙四共用纹理的两段瀑布，仙五水面及带流速的材质。详见[仙四实测](PAL4_DYNAMIC_MATERIALS.md) |
| 4. 实例与环境 | 已接入仙三 CVD、仙四物件、仙五转轮和三代相机。已接入场景雾、仙五光照与阴影方向，继续验证 GPU 结果 | 仙三机关，仙四镜头，仙五植被、昼夜及环境 |
| 5. 人物、特效与平台 | 共享姿态与时间轴，逐步收拢输入、音频和视频请求 | 三代角色、对话、战斗特效、暂停和恢复。保留各后端 GPU 蒙皮与视频解码能力 |

### 如何判定一项能力完成

1. 在没有游戏程序集的工程里可以构建后端。替换原生后端后，同一份游戏数据能交给记录后端验证。
2. 新增一张地图，或修改一个已有材质的播放规则，只改游戏侧共享代码和测试。新增 GPU 能力才需要修改三个原生后端。
3. 相同场景、时刻和输入产生相同的逻辑资源、实例和参数。分别验证三端原生结果，允许不同的批次、坐标和材质实现。
4. 覆盖 A→B→A、加载中取消、缺资源、重新进入和设备恢复。静止帧不重复上传几何或纹理，旧任务不会写入下一张地图。

当前[仙四静态场景](PAL_RENDERING.md)可作为几何迁移的对照。优先补齐另外两代需要的通用能力，避免继续沿着单一游戏把宿主 API 做成特例集合。
