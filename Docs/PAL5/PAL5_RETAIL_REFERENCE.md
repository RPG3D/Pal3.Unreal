# PAL5 原版复刻依据（Retail Reference）

> 本文汇总从原版游戏（Steam 版 Pal5.exe / Shader / 数据文件 / apitrace / IDA）实测得到、可直接用于复刻的依据。
> 所有条目均标注来源；未标注来源的数值一律不得使用。
> 生成日期：2026-12-12。相关实现文档：`PAL5_PORTING_IMPLEMENTATION_2026-12-11.md` 第 23–29 节。

## 1. 渲染管线（D3D9）

### 1.1 地形（terra_sm4p.vsh / terra1_sm4p.psh）
- 顶点格式（原版 VB 实测，`D3DFVF_XYZ|D3DFVF_NORMAL|D3DFVF_DIFFUSE|D3DFVF_TEX2`，44B/顶点）：
  - +0 pos(3f) / +12 normal(3f) / +24 **D3DCOLOR 顶点色** / +28 uv0(2f) / +36 uv1(2f)
- VS：
  - `o1.rgb = v4.rgb`（**v4 = 每顶点烘焙色**，ARGB8，alpha=255；无烘焙处为 `0xFFFFFFFF`）
  - `o1.w = dot(N, -L)`（漫反射项）
  - `o2.w = specular(lit)`；`o9` = 点光累加
- PS 合成（terra1_sm4p.psh 尾部）：
  - `light = ambient(c2) + (c3*lit + c7*…) * shadowTerm`
  - `color = texture * light * v4`
- 每 320u patch 17×17 顶点（20u 一格）。原版地面使用 `.alp` 混合最多四层贴图，再与顶点烘焙色和阴影合成。狂风寨截帧中的 512×512 DXT5 经解码确认是苔藓和碎石漫反射层。
- 来源：Shader 汇编直读；apitrace `IDirect3DVertexBuffer9::Lock` blob（call 11808343–11809928，12716B/289 顶点）。

### 1.2 草（grass.vsh / grass.psh / grass_shadow.*）
- VS：`sway = sin(angle) * v1.z * c4.y`
  - `c4 = (angle, 2.0, junk, angle)`（trace 实测）
  - 只对 **v1.y < 0.2（叶尖）** 生效，根部固定
  - 偏移**同时加 x 和 z 且同号**（对角）
  - **没有每丛相位**
- 相位演化：`angle` 每逻辑 tick 增加 **0.00458 rad**；trace 中相邻帧步进只出现 0.00458/0.00918/0，配合时间常量 c15.z（秒）推算 **50 Hz 逻辑 tick → ω ≈ 0.229 rad/s**（周期 ≈ 27.4 s）。
- 每丛权重：生成器 `sub_6D7C20(rand, 0.5, 1.0)` → uv0.z ∈ [0.5,1]。
- 生成几何（0x6d4510）：每实例 **3 个 quad，间隔 60°**，32B/顶点（pos3f + uv0 3f + uv1 2f），12 顶点/实例；随机 yaw；三个索引缓冲 36/24/12B = 3/2/1 quad LOD。
- 狂风寨末帧的主画面草 draw 使用带四级阴影的 `grass_sm`。stage 1 绑定一张共享阴影图。普通 `grass.psh` 的 stage 1 为草用亮度图。UE 当前用地形颜色估计草的亮度，并让草向地面投影。
- 生成几何（0x6d4510）：每丛 3 个 quad，间隔 60°，32B/顶点，随机 yaw。原版有供 3/2/1 quad LOD 使用的索引缓冲。

### 1.3 草实例与图集

- `.mp` 地形 patch 尾部保存一组 `(17×17 网格顶点号, 草图集帧号)`，后接该 patch 的草纹理 ID。每条记录对应一丛。
- 狂风寨 54 块共 2,264 条。截帧中的 (4160,4480)、(4480,4480)、(4800,4480) 三块分别为 15、93、6 丛，顶点数为 180、1,116、72。
- `Config/Data/G_textureConfig.ini` 保存贴图名、各帧 UV、半宽和基准高度。狂风寨用 51（`grassPack24`）和 52（`TEST34`）。`TEST34` 有 8 帧，包含两行。
- 生成器在记录对应的地形顶点附近抖动 X/Z，草根比该顶点低 4u。UE 采用确定性随机数生成偏移、高度、方向和风力，按原版记录铺草并取图集帧。

### 1.4 水（waterX2.vsh / waterX2.psh）
- VS：4 层 UV = 世界坐标 × scale ×(1/2/4/8) + 滚动偏移；滚动 = `frac(time*0.01)` 驱动的锯齿，`c5 = (scaleX, scaleY, time)`
- PS：4 层水面纹理叠加 → 法线；Fresnel；`RefrBump` 折射（s1 场景折射图）、`RerlBump` 反射（s2）、WaterColor/WaveColor 混合、`transScale` 深度透明
- `envinfo.env` 含独立水面表。加载函数 `sub_73CD00` 从每条记录读取位置、旋转和比例，实例化资产 29001（`BuildingP5/water.dff`）。狂风寨一条水面记录，中心约为 (2186.4, 576.6, 4536.8)。
- UE 已接入平面，并用原版 `Texture/shader/wavesbump0.tga` 实现 4 层滚动波纹。当前以半透明和菲涅尔近似背景混合。单独的反射与折射、深水颜色和其他水参数待同机位对照。
- NOD 水流和瀑布贴片继续走半透明滚动路径。

### 1.5 丁达尔（lightScatter.psh）
- 80 次径向模糊：`uv -= (ScreenLightPos-uv) * Density * (1/128)`，每次 `weight *= Decay`，最终 `* Exposure`
- 强度由 MapInfo `scatterExp` 控制；**狂风寨无 scatterExp → 原版该场景没有丁达尔**

### 1.6 HDR / 阴影
- `finalPass2.psh`：曝光 `fExposure/(lum+0.001)` + filmic 曲线 + bloom；`bright.psh` 阈值 HDRBright
- 阴影：shadowmap/shadowmapping/shadowblend/grass_shadow 一整套；原版有实时阴影图
- MapInfo 字段（Config/Data/MapInfo.ini，GBK）：`PreLit/DLit/Ambient/HDRExp/HDRBright/SkyRot/Reflection/scatterExp/UseFog/MusicId/loadBackID/...`
  - 狂风寨：PreLit=0.3，Ambient=0.65，DLit=0.6，HDRExp=0.08，HDRBright=0.3，UseFog=0，MusicId=1

## 2. 数据格式

### 2.1 .mp 地形块（Pal5Terrain）

- Steam version 20 为 GameBox magic `0x0001e240`，头部 0x38 保存压缩长度，zlib 数据从 0x3c 开始，按行存 16×16 个 patch。
- 每个 patch 包含 32B 头、17×17 高度、17×17×3 法线、17×17 烘焙色、四层地面贴图 ID、草记录条数。条数非零时依次存草记录和草纹理 ID。
- 烘焙颜色槽保存以 IEEE float 表示的有符号 ARGB8 整数。先转为整数，再拆 RGB。狂风寨全图 73,984 个顶点都与原版截帧的 VB 色值吻合。
- 地面层 UV 在原版 VB 中按 `(row,col)` 排列。狂风寨每 patch 重复 2 次，和 version 20 头部 0x34 的值一致。权重 UV 用正常轴顺序，边缘有半个 512px texel 的内缩。
- 多区块地图用文件内 patch 行列索引关联 `.alp`。抽样检查的 53 个非零区块中，有 44 个和此前按文件名推算的原点不同。
- 数据检查覆盖 190 个 version-20 地图块、48,640 个 patch 和 125,431 条草记录。另有 7 个旧版本文件，使用不同的压缩路径。

### 2.2 .ctr 碰撞树

- 地图块加载器 `sub_7846F0` 把 `.ctr` 交给 `sub_77B390`。同批的 `.mp` 和 `.nod` 分别负责地形和物件。
- 植被的运行时输入是 `.mp` 和 `G_textureConfig.ini`。早期用 `.ctr` 估计草丛密度的记录仅供历史对照。

### 2.3 .alp 地形混合权重

- `alphamap_x_z.alp`：256 项偏移表 + LZO 压缩的每 patch (64×64×4 + 0x40C) 数据；4 平面 = 4 层权重（PS 手动 4-tap 双线性）

### 2.4 envinfo.env（Map/<map>/envinfo.env）
- GameBox + 0x44 固定头：Ambient(3f @0x00)、SunColor(3f @0x0C)、FogColor(RGBA8 @0x30)、FogA @0x38、FogB @0x3C、**SkyboxId @0x40**
- 狂风寨：Ambient=(0.804,0.784,0.745)，Sun=(1,1,1)，Fog=(180,160,116,255)，A=0.08，B=0.82，SkyboxId=**2003**

### 2.5 天空盒
- `role_00.bin` 索引：id 2003 → `BuildingP5\yingdi\_skybox_B.dff`（7193B）
- 贴图：`Texture/BuildingP5/yingdi/skybox_B.dds`（512×512 DXT1，蓝天+云+远山）
- 已确认渲染正常（仰视=天顶深蓝、地平线=云带）

### 2.6 音频
- `Config/Data/music.lst`：id → `map\NNN.mp3` 等；真机必须有 `Music/` 目录（255 个文件，282MB）
- 音效/语音：`sound.lst` + `Sound/`（真机已具备）

## 3. 素材规格
- 草贴图：grassPack 系列 **1024×128 DXT5**，4 列（每列 256 宽）4 个草型
- 地形层贴图：512×512 DXT5（苔藓/碎石/土等）
- 角色/建筑：RenderWare DFF + DDS；动画 ANM（`Pal4Animation` 可读）
- 参考库：`D:/Code/librw`（RenderWare 语义参考，非依赖）

## 4. 工具与产物位置
| 内容 | 路径 |
|---|---|
| apitrace 原始 trace（1.24GB，21904 帧） | `Saved/Review/Pal5VegTrace/vegetation.trace` |
| 地形 VB blobs（289×44B/个） | `Saved/Review/Pal5VegTrace/terrain_blobs/` |
| 狂风寨地形顶点色逐点对照 | `Saved/Review/Pal5VegTrace/Pal5TerrainLight.bin` 与同目录的提取脚本，仅供本地验证 |
| 512×512 DXT5 地面层解码 | `Saved/Review/Pal5VegTrace/lightmap/blob_call16614251.bin` + `lightmap512.png` |
| 天空盒贴图解码 | `Saved/Review/Pal5Compare/Sky/skybox_B_view.png` |
| IDA 反编译 | `Saved/Review/Pal5Dump/`（grass_generator.c、terrain_loader.c、ctr_parse.txt、ctr_loader.txt） |
| 材质生成脚本 | `Script/Tools/make_pal5_materials.py` |
| 对比截图 | `Saved/Review/Pal5Compare/Compare2/`、`Sky/` |

## 5. 已实现 / 待实现对照
| 项 | 状态 | 依据 |
|---|---|---|
| 草几何（3×60°、随机 yaw） | ✅ | 0x6d4510 |
| 草风摆（ω=0.229、amp=2.0、对角、无相位、权重 0.5~1） | ✅ | grass.vsh + trace c4 |
| 草分布、图集与基准尺寸 | ✅ | `.mp` 草记录与 `G_textureConfig.ini` |
| 地形烘焙光 | ✅ 从地形块读取 | 与狂风寨 trace VB 全部逐点吻合 |
| Steam v20 地形块 | ✅ | 190 块 / 48,640 patch |
| 阴影（PC CSM） | ✅ | 原版 shadowmap |
| 移动端阴影 | ⚠️ 配置已加，待验证 | — |
| 天空盒 | ✅ | envinfo 2003 |
| 水面网格、四层滚动与 Fresnel | ✅ 首版 | `envinfo.env` + waterX2 波纹结构 |
| 独立反射与折射 | ❌ | waterX2 s1/s2 |
| 丁达尔 | ❌（狂风寨本无） | lightScatter + scatterExp |
| 水车动画 / 瀑布粒子 | ❌ | ANM / EFT |

## 6. 场景回归

- C# 数据验证读取 40 张地图的 57 个水面实例。开封的有效水面保留到格式异常的尾部记录前。
- Win64 狂风寨加载 255 个地形渲染区块、2,264 丛草、1 个水面和 0 个水流贴片。原先命中的 3 个材质属于水车与点将台。蜀山七宫仍识别到 3 个瀑布贴片。水流识别要求贴图有透明通道，并匹配独立的水流名称字段。
- 植被阶段按 patch 烘焙并生成网格，复用地形阶段解码的 DDS。每个网格最多 2,048 丛，单次上传后交还控制权。4 ms 为两次操作间检查的软预算，一次解码或上传仍可能超时。Win64 一次实测晴碧坡 41,436 丛、26 个网格、250 步，最慢一步 35.88 ms。该计时仅覆盖游戏线程上的植被构建步骤。
- 狂风寨同一机位的草地采样均值在分帧前后均为 RGB (86.6, 101.0, 32.8)，风摆相位会影响像素差。画面与日志见 `Saved/Review/Pal5SixFix/Verified`。
- PC 的 ES 3.1 预览通过同一地图的地面与水边截图。滇池 CLI 加载六个区块，并核实原点在 (10240,0) 的 patch 能读到对应的地面混合权重。
- 下一轮同机位对照优先核实水面的独立反射和折射、草的受光，以及场景模型的顶点预照明。地形原始烘焙色已通过逐顶点核对。
