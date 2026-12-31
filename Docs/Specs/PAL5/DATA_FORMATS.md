# PAL5 Data Formats Spec

| 项 | 值 |
| --- | --- |
| 状态 | Active（试点） |
| 适用范围 | PAL5 / PAL5Q |
| 权威实现 | `ModelController/Pal5.Core/Archive/`、`ModelController/Pal5.Core/Formats/`、`ModelController/Pal5.Core/Game/` |
| 证据来源 | `[MC]` 解析器与字段注释、原版文件解析验证 |
| 最后更新 | 2026-12-23 |

## 1. 目的

定义 PAL5 / PAL5Q 原版数据的读取契约，确保三端共享同一解析结果、同一容错策略和同一坐标/文本语义。二进制布局的权威实现是 `Pal5.Core` 解析器（可执行规范）；本文记录稳定的文件入口、格式约束和已知边界，避免 View 重复实现。

## 2. 通用读取契约

| ID | 级别 | 要求 | 证据 |
| --- | --- | --- | --- |
| `PAL5.DATA.VFS.001` | 必须 | `Pal5Vfs` 以只读方式映射本机原版安装目录；接受安装根或其下层 `gamedata/` 父目录；VFS 路径统一正斜杠，原版资源中的反斜杠路径在入口归一化；精确路径不存在时按目录段做大小写不敏感回退。 | `[MC]` `Pal5Vfs.cs` |
| `PAL5.DATA.VFS.002` | 必须 | Steam 版通常以解包目录（`Config/`、`Map/`、`Model/`、`script/`、`flash/` 等）提供数据，直接读取文件；缺失的可选文件/损坏的可选地图块应返回 `null` 或跳过，不得让整张地图或整个会话失败。 | `[MC]` |
| `PAL5.DATA.TEXT.001` | 必须 | 文本 INI/配置/脚本索引使用 GBK（CP936）解码：`Pal5Gbk` 通过 `Pal.Compat.TextEncodingCompat` 兼容 .NET 10 与 Unity 的 `netstandard2.1`；文件名/字符串读取支持 NUL 结尾与固定容量字段。 | `[MC]` `Pal5Gbk.cs` |
| `PAL5.DATA.COORD.001` | 必须 | 解析器保留原版坐标系与字段含义；跨引擎展示换算只经 MC `SceneUnits` 规则完成，不在 View 解析代码里改轴/缩放。 | `[MC]` `SHARED.COORD.001` |

## 3. 配置与索引

| ID | 文件/入口 | 契约 | 证据 |
| --- | --- | --- | --- |
| `PAL5.DATA.MAPINFO.001` | `Config/Data/MapInfo.ini` | GBK INI：地图 id ↔ 场景名、世界空间太阳方向；可选覆盖 `PreLit`、`DLit`、`Ambient`、`HDRExp`、`ScatterExposure`、`HDRBright`、`UseFog`、`VolumeFog`、`SkyRot`、`VisLenScale`、显示名、音乐 id、脚本 id。 | `[MC]` `Pal5MapCatalog.cs` |
| `PAL5.DATA.SCRIPT.001` | `Config/Data/scriptlist.ini` | GBK INI，节名映射 `script/<section>/`，条目名即文件主名和 Lua 入口函数名（如 `7001 → script/mainline/m001_1.lua → m001_1()`）。 | `[MC]` `Pal5ScriptIndex.cs` |
| `PAL5.DATA.FLASH.001` | `Config/Data/flash.ini`、`Config/SETable.tb` | `flash.ini` 将 `FLA=` 映射到 `flash/<name>.log`；`SETable.tb` 以 `SED\0` 开头，供 Flash 屏幕效果和 type-3 场景特效（216 字节组件、48 字节关键帧）使用。 | `[MC]` `Pal5Flash.cs`、`Pal5EffectTable.cs` |
| `PAL5.DATA.ROLE.001` | `Config/role_00.bin` .. `role_05.bin` | 资产索引（版本 105）：先模型表再动画组表，条目为 `(id, offset, size)`；模型记录变长，映射模型路径与动画绑定/挂点动画路径。 | `[MC]` `Pal5RoleIndex.cs` |
| `PAL5.DATA.UVL.001` | `Config/uvlist.tb` |  foliage UV 表：文件头 `UVL\0`；DFF 卡片标签 `{t<id>}` 绑定 `entries[id - 1]`；逐帧记录 `U0/U1/V0/V1` 与图集名；尾部 4 字节 trailer 前为 12 字节 `(id, offset, length)` 索引。 | `[MC]` `Pal5UvList.cs` |
| `PAL5.DATA.GRASS.001` | `Config/Data/G_textureConfig.ini`、`Texture/shader/randommap.tga` | 草丛图集帧配置（TextureID/UVCount/帧尺寸）；`randommap.tga` 仅取每像素 Alpha 通道组成字节表，草生成器按 `4 * terrainVertex` 读取 X/Z 抖动、高度和偏航四个字节。 | `[MC]` `Pal5GrassTexture.cs`、`Pal5GrassRandom.cs` |
| `PAL5.DATA.CONFIG.001` | `Config/Data/*` | 战斗/角色/队伍/对话/音频路径/地形贴图 id 等小型 GBK 配置表由 `Pal5ConfigTables` 解析；`msdata` 野外模板由 `Pal5CombatTables` 读取。新增配置字段优先加到 Core 表模型，不在 View 里临时解析。 | `[MC]` `Pal5ConfigTables.cs` |

## 4. 地图与场景二进制

| ID | 文件/入口 | 契约 | 证据 |
| --- | --- | --- | --- |
| `PAL5.DATA.MAPBLOCK.001` | `Map/<map>/<map>_<row>_<column>.mp` | 地形块入口，GameBox 魔数 `0x0001e240`，内部为压缩块；每个 `Pal5TerrainPatch` 为 320×320 世界单位、17×17 共享边顶点网格（步长 20）；包含高度、法线、4 层贴图表、D3DCOLOR 预烘焙顶点色、草地放置与草贴图 id。 | `[MC]` `Pal5Terrain.cs`、`Pal5GameData.cs` |
| `PAL5.DATA.ALPHA.001` | `Map/<map>/alphamap_<row>_<column>.alp` | 地形四层权重/调色板数据，解压后生成 64×64 权重纹理与查找表，供地形 splat 使用。 | `[MC]` `Pal5Terrain.cs`（`Pal5AlpFile`） |
| `PAL5.DATA.NOD.001` | `Map/<map>/<map>_<row>_<column>.nod` | 场景对象块：魔数 `0x0001e240`；每块 `(version, count)` 后接固定 212 字节节点（100 字节 GBK 名称、position/scale/rotation 三个 float3、三个保留 float、id、assetId、flags、AABB 24 字节、28 字节保留）；各块坐标为绝对世界坐标，按拼接合并。 | `[MC]` `Pal5NodFile.cs` |
| `PAL5.DATA.ENV.001` | `Map/<map>/envinfo.env` | GameBox 头 12 字节后为未压缩正文，固定头 0x44：环境光、太阳颜色/方位/高度、阴影太阳高度、雾颜色与线性雾范围、天空盒资产 id、水面/辉光参数。 | `[MC]` `Pal5EnvFile.cs` |
| `PAL5.DATA.PATH.001` | `Map/<map>/PathFile.pth` | 命名点轨道表；原版地图常成对出现等点数的 `pathN`（玩家/地面）与 `cameraN`（相机）轨道，供 `camera.ChangeCameraPath` 使用。 | `[MC]` `Pal5PathFile.cs` |
| `PAL5.DATA.CTR.001` | `Map/<map>/<map>_<row>_<column>.ctr` | Steam v8 碰撞四叉树（深度 5）：叶节点包含可选地形网格与独立索引三角形表；保留表层码，按实际世界顶点包围盒查询，支持大三角形跨叶。 | `[MC]` `Pal5CtrFile.cs` |
| `PAL5.DATA.BPD.001` | `Map/<map>/servermap.bpd` | 行走网格：头部 int32 `123457`、版本 `2`；偏移 22/24/26/28 的 4 字节分别异或 `d`,`d`,`k`,`d`；zlib 流给出宽、高、`unit` 与 `divisions`（格宽 `unit / divisions`）及字节格；格字节 bit 5（`0x20`）表示可行走。 | `[MC]` `Pal5WalkGrid.cs` |
| `PAL5.DATA.ROLEMODEL.001` | `Model/<role path>` | 角色/道具模型为 RenderWare DFF；PAL5 扩展解析在 `Pal5DffSurface`：读取 `[prt]` 标签、MatFX bump 法线贴图、Bump/Specular/Exponent、材质地板与柔边标志，并据此选 shader 变体，不仅凭材质名/图集猜。 | `[MC]` `Pal5DffSurface.cs` |

## 5. 贴图与资源

| ID | 级别 | 要求 | 证据 |
| --- | --- | --- | --- |
| `PAL5.DATA.TEX.001` | 必须 | 纹理主要为 DDS（BC1/BC2/BC3/BC5 等）；UI 屏幕遮罩等有 32 位 TGA（未压缩或 RLE），由 `Pal5Tga` 解码；TGA 顶点原点标志位按 descriptor bit 5 处理。 | `[MC]` `Pal5Tga.cs` |
| `PAL5.DATA.TEX.002` | 必须 | 原版贴图按显示空间作者数据接入；各 View 的 sRGB/线性转换只在材质边界执行（见 `PAL5.GFX.COLOR.001`）。 | `[MC]` `PAL5/GRAPHICS.md` |
| `PAL5.DATA.SAVE.001` | 必须 | 游戏内存档只在 Lua 交接点序列化，不序列化挂起的 Lua VM、引擎对象、地形或动画资源；存档位置/朝向使用 PAL 单位；`Pal5Save` JSON 字段版本 1/2，含地图/进度/任务/音乐/天气/角色/NPC/怪物/事件/已执行脚本等；反序列化校验非法坐标、模式和引用后拒绝坏档。 | `[MC]` `Pal5Save.cs` |

## 6. 解析器与规范同步

- 新增格式或修正二进制布局时，先补 `ModelController/Pal5.Core/Formats/` 解析器与回归测试，再在本文件增加/更新条目。
- View 只可调用 Core 的公开数据模型；不得在 `View/*` 中复制二进制解析、GBK 表读取或地图块遍历逻辑。
- 原版样例数据、密钥、解包文件不得进入仓库或测试夹具；测试使用合成字节或本机环境变量指向的数据目录。
