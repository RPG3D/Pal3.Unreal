# 场景运行时与碰撞

## 空间索引

[Pal.SceneRuntime](../../Script/Pal.SceneRuntime) 是只依赖 .NET 的通用程序集。当前使用者是仙剑五和前传。CLI、GameHost 与 UE 共用 `Pal5.Core` 的采高逻辑。仙剑四、三的原有路径保持不变。

- [CellCoord 和 PatchGrid](../../Script/Pal.SceneRuntime/SpatialGrid.cs) 用世界 XZ 坐标向下取整。渲染沿用 1,280 单位的分块，地形查询按 320 单位的 Patch 建索引。用实际原点建表，边界闭合，同一点命中多个 Patch 时保留原始加载顺序。索引构建后不再增删 Patch。
- [StaticBvh](../../Script/Pal.SceneRuntime/StaticBvh.cs) 沿用仙剑四的深度优先、无栈遍历思路。室内 DFF 支撑面按竖直柱筛选，再按原重心坐标公式取最高面，未命中时回退地形。剧情定位仍沿用旧采高规则，手动行走另按当前脚高选择支撑面。
- [TriangleMesh](../../Script/Pal.SceneRuntime/TriangleMesh.cs) 查询线段最近的双面交点，返回位置、法线、比例和原始表面码。只在首次访问 `Pal5Scene.CollisionMesh` 时解码当前地图的 CTR 显式面、去除完全相同的记录并构建 BVH。有玩家控制路线的场景在交接控制权时准备索引，避免首次输入时才加载。诊断可视化和 CLI 仍可单独访问各块的 CTR。

## CTR v8

实测本传 190 个、前传 237 个文件。另有 8 个 v7 文件，配套旧版 MP，当前跳过。解析器见 [Pal5CtrFile](../../Script/Pal5.Core/Formats/Pal5CtrFile.cs)。

| 数据 | 当前读取方式 |
|---|---|
| 文件头 | 16 字节，依次是魔数、版本、压缩和解压字节数。v8 正文为 zlib。 |
| 树节点 | 两个浮点高度，递归深度 5，叶层 32×32。 |
| 叶头 | 9 个 32 位整数。前两个字段为有地形记录的 Patch 列号、行号，随后是地形三角形数、四个格坐标、顶点数和总三角形数。 |
| 地形部分 | 样本中地形三角形数为 0 或 128。后者跟随 8×8 字节地表码。`PAL5_CTR_OVERLAY` 仅在 CPU 混合诊断中按地表码选择匹配的实际地形层。 |
| 显式面 | 顶点为 float3，面数为总数减地形数。每面 12 字节，包含 3 个局部 uint16 索引、2 字节填充、两个 uint16 原始字段 `kind`、`tag`。大三角形可跨叶重复出现。 |

共读到本传 846,602 条、前传 2,770,765 条显式面记录，包含跨叶重复。实测 `kind=2` 和 `4` 都有水平、竖直和倾斜面。不可按标记直接判墙。明州街道起点 (6326, 4307) 的角色脚高约 300，向下追踪显式面会命中约 1.75 的 `kind=16` 平面。地形仍须单独采高。明州室内和狂风寨房间则能直接命中地板。

## 显式面与行走规则

在两作全部 319,904 个含地形记录的 v8 叶节点中，前两个整数均等于叶 X、Z 坐标分别整除 2，随后格范围对应 Patch 内四个象限之一。将同一 Patch 中只对应一种 `T_textureConfig.ini` 材质的叶节点与其 64 字节逐一对照，本传 106,478 / 107,408、前传 117,896 / 119,700 个叶节点完全一致。按地表材质解释有数据支撑，仍有例外，移动不据此判通行。

将 DFF 辅助网格按 NOD 和帧层级变换到世界坐标，用重心和三个顶点匹配 CTR 三角形。明州街道 7,170 个 kind 2 面中有 6,504 个匹配 `[^]`，6,169 个 kind 4 面中有 5,967 个匹配 `[^~]`。狂风寨室内 411 个显式面均为 kind 2，均匹配 `[^]`。明州室内存在同位置的重叠辅助面。当前采用以下近似规则，尚未逐项复现原版运行时的碰撞筛选逻辑。

- [玩家移动](../../Script/Pal5.Core/Game/Pal5Scene.cs)使用原版坐标系。kind 2 和 4 的陡面参与阻挡。kind 2 中朝上、坡度不超过 45° 的面可支撑行走，结合 MP 高度，在脚下 15 到脚上 10 单位内选取落脚面。kind 16 的大水平面不参与阻挡或采高。`tag` 原样保留。
- [滑墙](../../Script/Pal.SceneRuntime/WallSlide.cs)先用 BVH 过滤，按角色脚上 10 至 42 单位裁切三角形，在 XZ 平面扫掠半径 9 的圆，取最早接触，剩余位移投影到切线，最多处理三次接触。数值为本项目估计，两作主角待机模型高约 43 单位。缺失碰撞数据时沿用原有高度和坡度检查。
- 只影响 `MovePlayer` 的手动输入，键鼠、摇杆和 GameHost 共用。脚本定位、浮空、NPC、触发器和镜头逻辑不套用墙体过滤。苍木山仍沿用路径引导，受阻时修正路径进度。镜头遇到屋檐仍可能遮住角色。
### 地图通行区域

[Pal5WalkGrid](../../Script/Pal5.Core/Formats/Pal5WalkGrid.cs) 读取 `Map/<地图名>/servermap.bpd`，补充墙体碰撞和地形高度无法表达的路线边界。Steam 本传 50 份、前传 74 份 v2 文件通过解压和尺寸核对。缺失、旧版 LZO 或不支持的网格沿用 CTR 和 MP。

- 原版数据加载函数 0x739D40、落脚查询 0x739630 和邻格查询 0x7397B0。文件标识 123457，版本 2，长度包含 12 字节文件头。解压后前 16 字节为宽、高、地形格边长和细分数。已核对的数据每格 20 / 2 = 10 地图单位。XZ 转网格后按 Z 行、X 列索引。
- 原版移动调用方传入位号 5。判定方式为 `(cell & 0x20) != 0`，山地常见 0 和 32，城镇常见 223 和 255。不能用字节非零代替。猿啼峰 512 × 1024，17,290 个格允许通行。狂风寨山口的触发圆中心落在禁止格，圆边仍然可达。
- 每个移动子步先走墙体滑动，再用网格验证落脚点，受阻时尝试沿轴滑动。原版会查询相邻九格和四个轴向远格，目前滑动行为仍为近似。剧情定位不做网格拦截。网格不负责自动寻路。
- `check-actors` 验证猿啼峰 (1685, 5415) 负 Z 方向的陡坡边界，覆盖 30、60、90 Hz。青荷镇桥上的 MP 高度是河床，使用 `warp` 验证时应从桥头 (4700, 5071) 向正 X 步行到还笛事件，靠 CTR 取得桥面支撑。

### 手动移动、脚本采高与镜头

- 本传移动状态初始化 0x7BA8C0、0x7BA950 读取同一角色倍率，步行和跑步基值分别为 40、100。目标点移动 0x7BB430、0x7BB4E0 同样使用这两档。角色初始化 0x7A6FD0 设倍率 1。已核对的本传脚本中，雪石路 `xueshilu.lua` 设置 1.2。这里是静态推导，未对原版实机计时。移植版按手感取本传满杆 120，前传仍为 165。手动移动按杆量线性缩放，超过 0.6 播放跑步。脚本 NPC 速度独立：`npc.SetSpeed(handle, value)` 在原版 CCharacter +0x408（`sub_7DFEA0`）保存原始倍率（默认 1），目标点移动的步行/跑步状态再乘 40/100（`sub_7BB430`/`sub_7BB4E0`）；移植版 `Speed` 同样是倍率，步行=40×倍率、跑步/FloatTo=100×倍率，巡逻按步行速度。此前移植误把 `SetSpeed` 乘 60 且默认速度写成 90，导致 NPC 约为原版 1.5–2.25 倍速，2026-12-14 已按原版反汇编修正。
- 室外脚本只给 XZ 时，若通行网格明确拒绝该点则沿用地形高度，否则补查 CTR 朝上的 kind 2 支撑面。缺少可读网格且初次定位垂直探测落空时，用 16、32、48 半径的八方向邻点补查。移动中按脚下高度逐步取样，避免从桥底线性插值到岸上。室内保留 DFF 地板，浮空与显式三维坐标独立。初次定位时重叠可行走层仍可能选错楼层。
- [跟随镜头](../../Script/Pal5.Frontend/Pal5SceneView.Camera.cs) 用 CTR、树冠卡片范围和植被模型的局部空间三角形检测遮挡，复用 `StaticBvh`。收缩和回拉都做指数过渡（拉近 4.5/s、拉远 1.6/s，参数取自仙剑四的跟随臂；遮挡出现后保持 0.4s 才允许回拉，避免树干、树冠边缘抖动导致镜头抽动）。不回写 Lua 相机或改变移动方向。树叶范围未精确采样风摆和纹理透明度。GameHost 的 `camera-avoid off/on` 可同机位对比，`arm` 为实际距离比例，`clear` 为未缓动的碰撞安全值（`arm` 与 `clear` 的差即为过渡中的量）。`status` 的 `eye/look` 是未经避障处理的逻辑镜头。

### 特效节点的时序（蝴蝶）

苍木山等地图的 NOD 把蝴蝶拆成两类资产，原版由 PRT 粒子系统驱动（`Config/Particle.tb` 引用 `Model/spline/EX_hudielujing*.rws`），静态渲染只会停在绑定姿势：

- `Effect/LHuiling/EX_hudie0N.dff`：8 顶点、6 三角形、5 骨骼的贴图翅膀，ANM 0 号动作 0.33 s 循环扇动。
- `Effect/LHuiling/EX_hudie0N_path[_long].dff`：不可见导引架（几何无 UV，静态路径不产生 section），2 骨骼，ANM 0 号动作 30/60 s 循环。`boneframes=[1,2]`，track 0 的平移是一条飞行回路，父帧 0 带旋转基（约 11 单位抬高），关键帧间隔不均匀，原版本来就有快速折返段。

[Pal5SceneView.Butterflies.cs](../../Script/Pal5.Frontend/Pal5SceneView.Butterflies.cs) 在物件阶段结束时扫描 `_buildNodes`，按翅膀模型把所有实例合并成一个 CPU deforming mesh（本传地图 14 = 3 个 mesh / 129 只，其中 72 只沿导引飞行；地图 24 = 2 / 15；地图 7 = 2 / 5）。姿势在构建时按 24 帧预采样；每帧叠加导引 track 0 的平移（先乘父帧绑定世界），NOD 缩放/旋转仍走 `Pal5DffUtil.NodeMatrix`，翅膀模型与导引共用同一 `Material` 缓存键。实例相位由节点坐标生成的确定性哈希给出，避免整群同步扇动。`butterflies` 诊断命令输出 `groups/butterflies/path/probe/flap`：`probe` 是最后一只导引蝴蝶的 PAL 坐标，`flap` 是第一组首顶点的 UE 坐标，用于确认运动；导引架本身不再产生静态网格。

### 蒙皮场景摆件动画（旗帜等）

`zs_shiliqizi03_ani.dff` 等场景摆件带 HAnim 骨架、skin 和同名 `.anm`。此前只有单个骨骼的刚性转轴（水车 2807）会走 `Rotor`，其余蒙皮几何在静态构建里停在绑定姿势，例如狂风寨 7 面旗帜 `3744` 不动。

- `Pal5RoleIndex` 在唯一动画路径与模型同名 `.anm` 匹配时同时保存 `Pal5AnimationBinding`（`PropAnimation`，含 `Speed`/`Loop`）。`Pal5SceneView.ReadModel` 对 `BuildingP5/` 与前传 `BuildingP5W/` 的这类模型先尝试 `TryReadRotor`；失败则保留 `AnimatedProp`（模型、clip、速度、循环与根帧），静态路径跳过其 actor 几何，避免在绑定姿势上重复绘制。只有 rigid attachment frame、没有 skin 扩展的摆件（如明州雕像/伞）也走同一路径。
- [Pal5SceneView.AnimatedProps.cs](../../Script/Pal5.Frontend/Pal5SceneView.AnimatedProps.cs) 在物件阶段结束时按资产汇总 NOD 实例，每个蒙皮 section 合成一个 CPU deforming mesh（与蝴蝶相同的 `AttachDeformingMesh`/`UpdateDeformingMesh`），`UpdateSceneMotion` 每帧按 `speed` 和 `loop` 采样 `Pal5ActorModel.SamplePositions` 并变换各实例。`[pal5] animated prop <id> ...: instances=N sections=M` 可在日志核对；2026-12-15 狂风寨 3744 为 7 个实例、3 个 section，2.67 s 循环 ×0.86，PC 两帧差分确认旗面摆动。`TryPlaceStatic` 拒绝带 `AnimatedProp` 的模型，保持 NOD 变换与裁剪。
- DFF 的 `[ST]` 几何是阴影贴片（常为扁多边形、UV 塌缩到一行、顶点色为黑），不能按普通纹理面绘制。原先把 `zs_shuiyuanshitou` 的 `[ST]` 8 边形画成石头纹理的一行拉伸，形成悬空的木纹大椭圆；现在与 `[^]`、`[^~]` 辅助几何一起跳过。狂风寨/苍木山/猿啼峰共用这些石头模型。

### 地形草丛散布（randommap）

`.mp` 每个 Patch 的尾部按 `(vertexIndex, frameIndex)` 存草丛条目；顶点在 Patch 内按 `j + 17 * i` 排列，世界位置为 `(MinX + j*20, Heights[vertex] - 4, MinZ + i*20)`，每丛 3 个 60° 相交的片，宽 `2W`、高 `H + 0..10`（`W`/`H` 取 `G_textureConfig.ini` 对应 `T#` 的 `T#W`/`T#H`）。

- 原版散布随机数不在 `.mp` 里，而在 `Texture/shader/randommap.tga`。原版 `sub_6D7860` 加载该 256×256 TGA 时，循环里四次写数组都用了同一个字节下标，最终只保留最后一个字节（alpha 通道）；草丛生成器 `sub_6D4510` 再按 `4 * vertexIndex` 取连续 4 字节，依次作为 X 抖动、Z 抖动、高度随机、yaw 随机。
- 水平抖动为 `(rand - 0.5) * 10`（±5 单位，`sub_6D3D80` 把该范围初值设为 10），高度为 `H + 10 * randH`，yaw 为 `randYaw * 2π`，风权重为 `clamp(randYaw, 0.5, 1)`。[Pal5GrassRandom](../../Script/Pal5.Core/Formats/Pal5GrassRandom.cs) 读取 `randommap.tga`，`Pal5SceneView.BuildGrass` 据此计算位置；文件缺失时回退到确定性哈希。
- 此前移植版用自定义哈希且把 `(rand - 0.5)` 乘了整格 20（±10），苍木山剧情点 7002 的高草被挪到镜头与马成之间挡住 NPC。修正后对照原版 trace 的草顶点缓冲切片（调用 31851932，68 丛 26112 字节）逐丛误差 < 0.001 单位；本地 1280×720 截图 `Saved/Review/Pal5FixVerify/ma_grassfix.png` 与原版最后一帧一致，马成清晰可见。

### 场景切换箭头（NPC 1375）

场景切换提示模型 `10132`（`Effect/Screen/EX_RMjiantou1.dff`）只有 0 号 ANM（1 秒、2 条轨道、Z 轴位移动画），配置默认动作 200 没有片段。原版这样会停在绑定姿势，所以 `NpcCreateFloat` 在默认动作缺失时回退到 0 号片段（`IdleAnimation == 0`）。箭头节点还带透明 `mofazhen` 用户数据，不能当成普通角色 200 动作处理。`check-actors` 验证 `RoleIndex.Animation(10132, 200) == null && Animation(10132, 0) != null` 并检查新建 NPC 的回退动作。

### 场景特效（SETable type 3）与休息点光柱

`Config/SETable.tb` 的尾部索引按 12 字节 `(offset, length, id)` 定位记录；记录偏移相对 16 字节 SED 头，实际记录在 `offset + 4`。类型 3 记录头 40 字节（`+8` 为持续时间，0 表示常驻；`+12` 为组件数），随后是固定 216 字节组件；组件 `+56 > 0` 时紧跟对应数量的 48 字节关键帧。解析见 [Pal5EffectTable](../../Script/Pal5.Core/Formats/Pal5EffectTable.cs)，`Pal5GameData.EffectTable` 提供懒加载查询；`Pal5.Cli effect <id>` 可列出组件。

- 组件 `Kind=1` 是模型，`Kind=3` 是嵌套 SETable 特效；每个组件字段包括起始延迟、偏移、生命周期、初始颜色/缩放/旋转/位移、最终内联关键帧和额外关键帧。旋转元组按 PAL 局部 (Z, X, Y) 顺序应用；缩放与位移的静态标志决定是否按时间插值。`Kind=2` 粒子与 type 7 子特效尚未解析渲染。
- [Pal5EffectView](../../Script/Pal5.Frontend/Pal5EffectView.cs) 把 `npc.CreateSE`/`global.CreateSE` 等登记在 `Pal5ScriptContext.ScriptEffects` 的请求转换为运行时静态网格组件，最多递归两层 `Kind=3`。组件使用 `Pal5TextureCache.CreateEffectMaterial` 当前统一走 `M_Pal5Effect`（加色；`M_Pal5EffectAlpha` 透明材质已生成但尚无组件分派依据）和 `Pal5UvAnimation` 的 UV 滚动速度，每帧写入 `Tint` 与组件变换。`npc.StopSE`、`npc.SetSEVisible`、`global.ClearSE` 与 `npc.CreateScaledSE` 均已接入；切图时清空。
- 休息点脚本 `kuangfengzhaishinei.lua` 的 `npc.CreateSE(101,2259)` 解析为 10 个组件：模型 `8399`（无可渲染面，跳过）、`11757/11756/11758×2/11759` 五个光柱模型，以及嵌套 `2174/2175/2218/2219`；其中 `2175` 继续带入 `8107/8112/8108/8109/8111/8073` 等前 3 秒法阵/扩散光效。效果 2259 持续时间为 0（常驻），挂在恢复点 NPC 101（模型 `11753` 不可见圆柱）上。`check-actors` 校验 2259 的时长、组件和嵌套 2175；本地 UE 验证见 `Saved/Review/Pal5EffectVerify/rest_room_clean.png`（`effects` 输出 `parts=26 visible=13→7`：3 秒后嵌套效果消失，只留光柱）。
- 新增材质由 [make_pal5_materials.py](../../Script/Tools/make_pal5_materials.py) 的 `effect_material` 生成，参数为 `Diffuse`、`Tint`、`Scroll`。可用 `PAL5_MATERIAL_NAMES=M_Pal5Effect,M_Pal5EffectAlpha` 只重建这两个资产。

### 剧情点 loading 与快照直读

- **任务更新快照**。游戏菜单通过 Pal5GameData.StorySnapshots 加载内嵌的 `Resources/StorySnapshots/{GameId}.json.gz`。本传 139 条，前传 198 条。缺失或损坏时记录错误，不回退手写目录。
- **外部录制文件**。`check-snapshots <文件>` 支持 JSON 和 gzip，拒绝空目录。旧版与新版快照可能同为 v2。校验器用输入快照和原版地图独立计算允许迁移的位置，再与读档后重新捕获的结果精确比较。仅修正可识别的地面占位和原点编队，模型、朝向、相机、事件、旗标等字段仍按原值检查。
- **内嵌目录**。`story --snapshots x.json.gz` 在写出前调用同一套位置归一化逻辑。`check-saves` 对内嵌目录保持严格往返比较，原始位置需要修正时应当报错。抽查可选本传 48（高度）、120（队长交接）和前传 58（负高度占位）。
- **点击立即 loading 并直读**：`StartDirectStory` 对带快照的条目先 `ClosePause()` 并创建目标地图 `Pal5LoadingScreen`（z-order 240、无取消按钮），再通过 `Pal5StoryController.Restore` 直接恢复完整存档；成功则 `ShowRestoredScene()` 复用同一 loading 进入场景构建（0–90%，角色 90–99%，`SetProgress` 每次最多推进 6%），失败则关闭 loading、恢复剧情列表并显示错误。该路径不运行任何 Lua 重放，也不受默认选项重建影响；剧情点没有回放回退路径。UE `-game` 实测（`Pal5Snapshots/verify_snapshot_direct.py`）：前传菜单第 3 条（夏侯府 flag 14/quest 503）选中后 0.26s 状态为 `loading=1` 且目标地图/旗标已恢复，5.57s 场景完成，队伍 1/NPC 35 与快照一致；本传第 3 条（猿啼峰 flag 7/quest 507）0.30s 进入 loading、2.47s 完成，队伍 2/NPC 3 一致；两边目标地图的 `loading screen map=` 日志均只有一次，证明 `BeginSceneLoad` 复用了准备期的 loading 界面。
- **菜单输入**。非编辑器环境的 FName 可能复用全局名称表中的大小写，例如 `slot_1` 显示为 `Slot_1`。暂停菜单在触摸与 RC 共用的 `Pal5MenuController.Dispatch` 中统一转小写。标题、HUD 和对话也忽略按钮 ID 大小写。`Slate.JsonWidget.LogTouch 1` 仅输出点中行的判定和按钮 ID，默认关闭。
- **NPC 交互状态**。存档与剧情快照记录 `npc.Disable` 的结果，旧存档缺字段时沿用原来的可交互默认值，避免重放有副作用的初始化脚本。更新采集资源时跑完整的 `story --snapshots` 和 `check-saves`，后者比对序列化后的 Disabled 字段。
- **跟随**。编队变化后保留有效槽位，主控角色使用脚本给定的位置。日常拥挤时按跟随速度分步避让，只有首次重叠、超过 200 单位或持续受阻 1 秒才尝试沿可走区域重新集合。前传地图 1068、1059、34 覆盖折返，1085 和 28 覆盖旧队形与换队长。
- **battle.GetRndNumber 固定种子范围随机**：故事会话此前只在标题会话注册该函数，常规会话落入未知 API 兜底返回 0，前传 `xuanguangdianhuanjing.lua` 的 `npc.CreateFloat(b,a,x,50,z)` 因此用 nil 表项创建出 handle/model 0 的占位 NPC；`Pal5Save.Parse` 拒绝这种 NPC，任务 601 快照无法恢复。现常规会话按 `[low, high]` 闭区间（支持负区间）用固定种子 xorshift 返回整数，标题会话仍固定返回首个编排；前传 1063 的 6 面光壁恢复为真实 NPC 100–105/模型 4111–4120。

### 地图脚本执行时机、章节诗词 Flash

- **地图加载与角色分帧**。若地图初始化脚本已经启动，前端保留加载界面等待脚本完成（最多 2 秒），通过 `SyncActors()` 分帧准备角色，再调用 `SnapFollowCamera()` 和 `UpdateCamera()` 后揭示场景。剧情有时需要先展示临时角色，等对白结束才执行地图初始化。最后一次恢复 Lua 协程会清除 `MapScriptRunning`，因此要在 `Update()` 前记住状态，返回后再检查新增的可见角色。若超出单批预算，复用角色加载阶段，保留地形和已有资源，等贴图和蒙皮准备好后再开放操作。
- **前传开场回归**。从「初」经过账房 112 进入明州 1065，等同行对白结束、任务 501 交还控制，再向前走触发瑕卖艺（7003）。开启 `diag on`，检查 `[PAL5DIAG]` 先出现临时角色的 `reveal`，随后是 `staged map actors` 和街道角色的 `reveal`。直接读明州自动存档会在首次加载时就拿到全部 NPC，无法覆盖这次延迟创建。CLI 的 `check-prequel` 只验证脚本和控制权，角色上传峰值需在 UE 真机验证。
- **CPU 蒙皮与 GPU 蒙皮开关**：`skinning cpu` 现在从一开始就不创建 `Pal5SkinCache.Job` 与 `URuntimeSkinComponent`（此前仅切绘制路径，仍会建 GPU 代理并派发 compute pose）；`skinning gpu` 恢复默认，`skinning stats` 输出 `mode/models/skinMiB/gpu/cpu/verts`。游戏中从 CPU 热切回 GPU 会触发当前地图重新 `BeginSceneLoad`（CPU 期间创建的模型没有 SkinJob）；标题页热切回 GPU 只影响下一次进入地图，已有标题角色保持原模式，命令会返回对应提示。K80 Pro（Adreno 830）实测明州 143 人：GPU 模式 140 GPU/3 CPU（`rawDt≈0.017s`），CPU 模式 143 CPU（`sampleMs+uploadMs≈45–70ms`）。
- **地图脚本时序**。本传 NewGame 在 `map.Change` 恢复后立即执行地图脚本。苍木山要在 `m001_1` 把旗标 5001 从 1 改为 2 前创建马成、雨柔等角色。CLI 采集和游戏使用同一个 NewGame 入口。后续连续切图及前传保留延迟初始化，在剧情脚本返回后执行最终地图的入口。前传 `m001_6` 换到夏侯府夜图（1090）后创建并最终销毁临时 NPC 1/2/3/5/11/12，地图脚本 `xiahoujia_ye`（10842）随后按 flag 16 重新创建夏侯/姜承/夏侯韬（1/3/11）与魔兽 51–63 和事件 7007，供 `m001_7/m001_8` 使用；此前 `map.Change` 内同步执行地图脚本，上述 NPC 被 `m001_6` 销毁后不再重建，导致除妖结束剧情中姜承、夏侯无模型，且 `SyncOverlays` 通过 `Npcs[handle]` 查不到说话人而缺少名字。修复后 `Pal5.Cli check-prequel` 连续校验 `m001_5`→`m001_9`，并检查 1/3/11 名称与 75651/75652 台词说话人。
- **`global.CreateCameraSE(owner, sedGroup, wait)`**：读取 `Config/SETable.tb` 的 SED 分组，按 `flash.ini`/`flash/*.log` 生成 JSON UMG 时序（`Pal5ScreenEffect.CreateCameraEffect`，z-order 106，被动控件），支持 `WaitForCameraSE`、`ClearCameraSE` 与第三参 `1` 的同步等待；`FastForward` 时立即完成等待。`Pal5Flash` 解析 Flash 颜色变换（`red/green/blueMultiplier+Offset`、alpha 变换），[Pal5GameData.UiImagePath](../../Script/Pal5.Core/Game/Pal5GameData.cs) 支持 uvlist 的 `Texture/` 相对图集路径（如 `Effect/LHuiling/EXW_Chapter01_shi@`），`JsonWidget.cpp` 的 image 元素支持 `color` 着色（仅相机 SED 层消费 Flash 颜色变换，地图名/标题保持既有渲染）；超过组时长的关键帧在非标题效果中裁剪，避免 UMG 拒绝越界关键帧。前传章节诗词 SED 组：3890（`m001_9`，`EXW_Chapter01_shi01..10` 十列 + `EXW_Chapter08_bai` 烟墨底，50s，cue 263 + 542–551）、3891（`m005_3`，第 6 章）、3892（`m011_8`，第 11 章，异步 + `ClearCameraSE`）。

### 交互、对白样式与休息点脚本

- 本传和前传分别从各自安装目录读取 `Config/Data/str.xml` 和 GBK 编码的 `Config/Data/stringlist.ini`。后者包含商店、传送等短句，按首个等号拆分，重号优先采用 XML。选择窗口按脚本的选项数和可用高度布局，连续选择按新的选择对象重建。
- 前传验证可从“远潮初起·一”进入明州，执行 `interact 427` 并推进两句对白。应出现“您需要点什么？”和“买、卖、算卦、离开”。`choice-pick 3` 对应 Lua 第四项，写入旗标 10205 = 4。重新交互选 `choice-pick 2` 应打开“吉凶、姻缘、财运”。
- 剧情中常用隐藏的 NPC 替身演出。以任务 559 为例，天权宫找奕晓旦（地图 104、句柄 101），选择传送，依次进入脚本 15421、15422、15405。书阁幻境（地图 57）里检查对白 54442 和 54445，云凡、龙幽的句柄 51、54 应同时为 `vis=1 view=1`。玩家本体此时按原版要求隐藏。
- `npc.SetAppear(…, 1)` 恢复先前由 `SetVisible(…, 0)` 隐藏的演员。退场用模式 2，前传另有模式 0。直接设置显隐会覆盖上一条出入场命令。当前只应用最终显隐状态。普通 `ui.Popo` 与 `ui.Dialog` 共用对白等待逻辑，连续三句 59888–59890 结束后才显示传送选项。`Popo_Auto` 保持非阻塞。
- [APal5Driver](../../Script/Pal5.Frontend/APal5Driver.cs) 支持按 E、点击/触摸屏幕上的 NPC、或点击右下角原版红剑光标触发交互；按钮只在 `CanExplore` 且 120 单位内有可交互对象时显示，同一时刻只触发最近目标。可交互条件是 NPC 可见、未 `npc.Disable`、未 `SetAppear(2)` 且 `npcdata.xml` 配置了非零 `脚本id`。触发时主角转向目标、记录 `CurrentNpcHandle` 并以该 handle 作为参数启动脚本，`npc.GetCurrentID()` 返回该 handle。命中检测与 `interact-info` 使用玩家控制器投影得到的视口像素，与鼠标、触摸输入同坐标系。触摸使用按下/抬起位移 ≤28 px 且 ≤0.7 s 的点击判定，屏幕拾取阈值取 `max(72, viewportY * 0.13)`，最远 320 单位。
- 恢复点 NPC 101（配置 4351，`脚本id=9081` → `m007_e04_touch`）交互后进入 `ui.DialogChoose(8000, 9082, 70097, 70098)`（`DialogChoose` 的第二个参数是结果脚本编号，不是第二选项）。选项「再逛逛吧……」走 `m007_e04_touch_result` 的 `SetWideScreen(0)`/`EndScene` 返回；选择休息走 `player_sleep` 并触发恢复效果/`精、神回复满值`。`interact` / `interact-info` RC 命令可直接验证。
- 右上角菜单使用当前版本的标题 Logo，与标题页共用一张纹理。右下角交互取本传或前传安装目录的 `Mouse/SB_gongji.ani`。精简数据目录时保留 `Mouse`，读取和回退见[共享 HUD](../SHARED_RUNTIME.md#游戏内图标与对白)。
- 原版 `ui.Message` 走[共享临时提示](../SHARED_RUNTIME.md#临时提示)，不改当前对白、语音、选择和移动控制。原版 Lua 自己调用的等待仍生效。提示期间暂时隐藏右上任务说明，`ui.AddQuest` 不额外生成重复消息。可用 `tip-preview 71378` 在前传预览“侠道人道”，本传可用 `tip-preview 51714`。两者都读取原版 `str.xml`，用 `ui-status` 分别查看 `tip` 与 `dialog`。前传脚本 11005 在缺少避毒珠时传入字符串编号 `"89646"`，也需要查表。没有对应表项的数字字符串保留原文。
- 共享对白框 [Dialog.json](../../Script/Shared/Layouts/Dialog.json) 去掉全屏背景框（`dialog_root` 透明）并取消独立「继续」按钮，直接点击对话框区域或按空格/回车/鼠标左键推进；本传左右头像仍按角色与表情索引从 `bq-*@` 的 5×4 图集中取图。文字改为 `outlineSize=3` + `outlineColor` 的字体描边（`RuntimeWidgetLayout` 支持 `outlineSize`/`outlineColor`）加轻阴影，避免在亮场景上文字与背景颜色混淆。`Pal5StoryController.Restore` 接管现场时强制 `AutoChoose=false`，否则恢复后的 `DialogChoose` 会自动选中第一项（交互休息会被直接执行）。
- 前传 `ui.Dialog` 和 `ui.Dialog_t` 的第二个参数指定头像，语音仍按第一个参数的台词编号查找。用头像编号减一查 `Config/uvlist.tb`，按记录中的 `UI/UIP5W/js/` 图集和 UV 裁切。未命中时只显示文本，不借用相邻编号。明州脚本 7003 中，瑕的台词 75424 对应 193（`z08@`），夏侯瑾轩的 75415 对应 521（`z11@`），路人台词 75399 对应 100（无头像）。

## 验证

在项目根目录把 `--data` 指向对应游戏的原版数据目录。以下命令使用 PowerShell 环境变量。

```powershell
dotnet run --project Script/Pal5.Cli -c Release --no-launch-profile -- --data "$env:PAL5_DATA" check-spatial
dotnet run --project Script/Pal5.Cli -c Release --no-launch-profile -- --data "$env:PAL5Q_DATA" check-spatial
dotnet run --project Script/Pal5.Cli -c Release --no-launch-profile -- --data "$env:PAL5_DATA" trace 101 860 200 788 860 -10 788
dotnet run --project Script/Pal5.Cli -c Release --no-launch-profile -- --data "$env:PAL5_DATA" effect 2259
dotnet run --project Script/Pal5.Cli -c Release --no-launch-profile -- --data "$env:PAL5_DATA" check-actors
```

`check-spatial` 扫描当前游戏 v8 文件，检查负坐标、未对齐边界、空树和多层命中，抽样对照 BVH 与全量遍历。本传另对照床面、床边、厅堂、台阶的 CTR 与 DFF 采高。`trace` 后依次给出地图编号、起点 XYZ、终点 XYZ。示例床面约为 22.90。另用 `check-actors` 验证苍木山 7002、狂风寨与猿啼峰出入口、采药和唐家对峙。苍木山使用移动输入，后续用测试坐标检查原版地图事件和控制权交接。用 `check-prequel` 通过手动移动接口触发 7003 和 12010。回府路线走场景楼梯和上层街道，原先的直线捷径会穿过墙面。

明州实测墙面在 Z≈3382.98。Windows UE 中先用 `warp 5100,3450` 放置测试起点，再用 `move 0.375 0.927 0.72` 正面推墙，角色停在 (5100, 330, 3392)。`move 0.12 1 0.62` 斜推后移至 (5074, 330, 3392)。另从 (5080, 330, 3650) 走到平台及转角，脚高依次为 330、425 和 502，底层 MP 高度仍为 330。以上输入对应前传明州首次可控时的相机朝向。`check-spatial` 在 10、30、60、90、120 Hz 下检查滑墙和上下楼。

本机另将六张地图的索引查询与 `f5468a6` 编译产物逐点比较，包含 Patch 边角和随机点。223,968 个命中标志及单精度高度均逐字节一致。明州街道 36,144 次采高从约 18.2 ms 降至 6.6 ms，明州室内 43,536 次从约 152 ms 降至 20.5 ms。数字为桌面 .NET 单次批量查询耗时，未计加载和建树。

新增程序集需在 `Pal5.Core` 之前加载。部署时核对 `Pal.SceneRuntime.dll`、用户程序集加载顺序及游戏清单，旧基包单换游戏 DLL 会缺依赖。

## 后续验证顺序

- 前传明州支线 `gz01_1.lua`（14091）调用 `SetFilterTexture(10259,0)` 再发消息 71378。DX12 编辑器下从进度 21 用 RC 切到 1065 后执行该脚本，确认“侠道人道”以富文本提示出现、Dialog 保持关闭。当前按编号查找没有找到 10259 对应的遮罩，转场背景还需从正常地图入口对照原版，不能用这次直接切场的相机判断画面。

1. 继续核对原版角色尺寸、门口和多层通行策略，以及 kind 4 对相机的作用。将镜头避障单独验证。
2. 明州 810 个 DFF 摆放对应 76 个模型。已按 Cell 接入[静态网格与 ISM](SCENE_MESH.md#运行时静态网格)。现有 UV2 包含世界空间光照项，跨朝向共享前需验证光照、法线、切线和背面剔除。
3. 将共享资源与 Cell 实例分开管理。动态卸载要覆盖跨 Cell 建筑、镜头预取、异步取消、过期回调和最后引用释放。保留逻辑、触发器和必要碰撞数据。
4. 静态三角形 LOD 先测投影误差、烘焙色和边界裂缝。碰撞采样独立于渲染精度，保留角色和特效的播放时序。
