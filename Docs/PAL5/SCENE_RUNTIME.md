# 场景运行时与碰撞

## 第一阶段

[Pal.SceneRuntime](../../Script/Pal.SceneRuntime) 是只依赖 .NET 的通用程序集。当前使用者是仙剑五和前传。CLI、GameHost 与 UE 共用 `Pal5.Core` 的采高逻辑。仙剑四、三的原有路径保持不变。

- [CellCoord 和 PatchGrid](../../Script/Pal.SceneRuntime/SpatialGrid.cs) 用世界 XZ 坐标向下取整。渲染沿用 1,280 单位的分块，地形查询按 320 单位的 Patch 建索引。用实际原点建表，边界闭合，同一点命中多个 Patch 时保留原始加载顺序。索引构建后不再增删 Patch。
- [StaticBvh](../../Script/Pal.SceneRuntime/StaticBvh.cs) 沿用仙剑四的深度优先、无栈遍历思路。室内 DFF 支撑面按竖直柱筛选，再按原重心坐标公式取最高面，未命中时回退地形。玩家移动复用通过坡度检查的目标高度。相同 XZ 的多层楼板仍沿用旧选择规则。
- [TriangleMesh](../../Script/Pal.SceneRuntime/TriangleMesh.cs) 查询线段最近的双面交点，返回位置、法线、比例和原始表面码。只在首次访问 `Pal5Scene.CollisionMesh` 时解码当前地图的 CTR 显式面、去除完全相同的记录并构建 BVH。常规场景加载及行走不触发该查询。诊断可视化和 CLI 仍可单独访问各块的 CTR。

## CTR v8

实测本传 190 个、前传 237 个文件。另有 8 个 v7 文件，配套旧版 MP，当前跳过。解析器见 [Pal5CtrFile](../../Script/Pal5.Core/Formats/Pal5CtrFile.cs)。

| 数据 | 当前读取方式 |
|---|---|
| 文件头 | 16 字节，依次是魔数、版本、压缩和解压字节数。v8 正文为 zlib。 |
| 树节点 | 两个浮点高度，递归深度 5，叶层 32×32。 |
| 叶头 | 9 个 32 位整数。保留前两个字段，随后是地形三角形数、四个格坐标、顶点数和总三角形数。 |
| 地形部分 | 样本中地形三角形数为 0 或 128。后者跟随 64 字节，原有 `PAL5_CTR_OVERLAY` 仍可作诊断，字节语义待核实。 |
| 显式面 | 顶点为 float3，面数为总数减地形数。每面 12 字节，包含 3 个局部 uint16 索引、2 字节填充、两个 uint16 原始字段 `kind`、`tag`。大三角形可跨叶重复出现。 |

共读到本传 846,602 条、前传 2,770,765 条显式面记录，包含跨叶重复。实测 `kind=2` 和 `4` 都有水平、竖直和倾斜面。不可按标记直接判墙。明州街道起点 (6326, 4307) 的角色脚高约 300，向下追踪显式面会命中约 1.75 的 `kind=16` 平面。地形仍须单独采高。明州室内和狂风寨房间则能直接命中地板。

## 验证

在项目根目录把 `--data` 指向对应游戏的原版数据目录。以下命令使用 PowerShell 环境变量。

```powershell
dotnet run --project Script/Pal5.Cli -c Release -- --data "$env:PAL5_DATA" check-spatial
dotnet run --project Script/Pal5.Cli -c Release -- --data "$env:PAL5Q_DATA" check-spatial
dotnet run --project Script/Pal5.Cli -c Release -- --data "$env:PAL5_DATA" trace 101 860 200 788 860 -10 788
```

`check-spatial` 扫描当前游戏 v8 文件，检查负坐标、未对齐边界、空树和多层命中，抽样对照 BVH 与全量遍历。本传另对照床面、床边、厅堂、台阶的 CTR 与 DFF 采高。`trace` 后依次给出地图编号、起点 XYZ、终点 XYZ。示例床面约为 22.90。

本机另将六张地图的索引查询与 `f5468a6` 编译产物逐点比较，包含 Patch 边角和随机点。223,968 个命中标志及单精度高度均逐字节一致。明州街道 36,144 次采高从约 18.2 ms 降至 6.6 ms，明州室内 43,536 次从约 152 ms 降至 20.5 ms。数字为桌面 .NET 单次批量查询耗时，未计加载和建树。

新增程序集需在 `Pal5.Core` 之前加载。部署时核对 `Pal.SceneRuntime.dll`、用户程序集加载顺序及游戏清单，旧基包单换游戏 DLL 会缺依赖。

## 后续验证顺序

1. 以原版可通行路线和阻挡点确认碰撞面语义，再做角色半径、墙面滑动和相机避障。剧情强制定位、浮空移动及事件触发独立验证。
2. 明州 810 个 DFF 摆放对应 76 个模型。先按 Cell 对同模型、同材质及相同旋转缩放的路沿做 ISM 对照。现有 UV2 包含世界空间光照项，跨朝向共享前需验证光照、法线、切线和背面剔除。
3. 将共享资源与 Cell 实例分开管理。动态卸载要覆盖跨 Cell 建筑、镜头预取、异步取消、过期回调和最后引用释放。保留逻辑、触发器和必要碰撞数据。
4. 静态三角形 LOD 先测投影误差、烘焙色和边界裂缝。碰撞采样独立于渲染精度，保留角色和特效的播放时序。
