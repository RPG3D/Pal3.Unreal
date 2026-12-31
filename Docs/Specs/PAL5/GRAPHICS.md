# PAL5 Graphics Spec

| 项 | 值 |
| --- | --- |
| 状态 | Active（试点） |
| 适用范围 | PAL5 / PAL5Q |
| 权威实现 | `ModelController/Pal5.Core/Formats/`、各 View 场景/材质/阴影实现 |
| 证据来源 | `[Retail]` 桌面 D3D9 APItrace（`Pal5.3.trace` 等）；`[MC]` 共享场景数据；`[Approx]` 当前 View |
| 最后更新 | 2026-12-23 |

## 1. 目的

固定 PAL5 场景的渲染语义，优先解决三端最容易各自跑偏的部分：显示空间光照、三级联阴影与 alpha 裁剪、草地/树/地形的材质公式、雾与散射。所有结论在没有抓帧证据前一律标 `[Approx]` / `[Open]`。

## 2. Retail 渲染证据（D3D9 抓帧）

下列数值来自 PAL5.3 桌面 APItrace 的标题场景与地图抓帧，作为当前阴影/光照对齐的基线：

| ID | 级别 | 契约 | 证据 |
| --- | --- | --- | --- |
| `PAL5.GFX.SHADOW.001` | 必须 | 零售阴影使用 3 列级联阴影图集：单个 6144×2048 `R32F` 渲染目标，每级视口 2048×2048，列步长 `c0.w = 1/3`；另有 4 张 2048² `R32F` 临时阴影 RT（句柄以 trace 为准）。清屏深度为白色 `0xFFFFFFFF`。 | `[Retail]` `Pal5.3.trace`（RT `e1432c0/e1438a0/e143d40/e143f80/e143760`） |
| `PAL5.GFX.SHADOW.002` | 必须 | 标题场景启用 2 级活动级联：级联参数 `c6.z=1.9`、`c6=(6144,2048,1.9,1257.895)`；正交宽度约 736（`2/0.002717`）与约 1813（`2/0.001103`）。第三级在需要覆盖更远时启用；当前地图规范以三级联实现。 | `[Retail]` `Pal5.3.trace` |
| `PAL5.GFX.SHADOW.003` | 必须 | 接收端使用 4×4 bilinear depth comparison PCF；级联边缘混合参数等价于 `c1=(0.5,0.3,5,0.01)`；深度偏移约 0.01（retail 阴影空间单位）。 | `[Retail]` `Pal5.3.trace` |
| `PAL5.GFX.SHADOW.004` | 必须 | Alpha 裁剪阈值：树影 `tree_shadow.psh` 0.8；草影 `grass_shadow.psh` 0.1；通用 masked 阴影 `shadowmap_r32_t.psh` 0.4；草主通道为不透明 2/3 阈值 + 半透明边缘 pass（`alpha * 1.5 >= 100/255` 且 `< 1`）。 | `[Retail]` 原版 shader 反汇编/抓帧 |
| `PAL5.GFX.SHADOW.005` | 必须 | 投影方向使用 `envinfo.env` 的 `ShadowElevation` 计算阴影太阳射线；渲染相机与级联中心/可见距离按相机水平前向计算，近裁剪处不需要把地形/水面当阴影投射体（retail 只投射树、草、角色/道具等）。 | `[Retail]` trace + `Pal5EnvFile.cs` |
| `PAL5.GFX.COLOR.001` | 必须 | 零售材质在显示空间（sRGB 编码后的 D3D9 像素）计算光照，最后由引擎做最终 sRGB 转换；View 在主材质边界用 `to_display` / `to_linear` 显式桥接，不得把原始显示空间纹理直接当线性值相乘。 | `[Retail]` 抓帧/原版 shader |
| `PAL5.GFX.TERRAIN.001` | 必须 | 地形显示空间光照：`light = ambient + shadow * (direct * N·L + fill * saturate(5 * N·L))`，再乘纹理与 D3DCOLOR 预烘焙顶点色，clamp，最后按线性雾范围与雾色 lerp。 | `[Retail]` 原版地形 shader |
| `PAL5.GFX.GRASS.001` | 必须 | 草显示空间光照：`tex * min(1, ambient + (1 - ambient) * shadow)`；`ambient` 取 MapInfo 的 Ambient（无时默认约 0.65），阴影可见度在 `[0,1]` 时按端点线性插值；边缘 pass 用 `alpha * 1.5 >= 100/255` 裁剪。风吹摆动：`sin(t * 0.229) * vertexColor.r * 2`，同时加到 PAL5 空间的 X 和 Z。 | `[Retail]` 原版 grass/grass_shadow shader |
| `PAL5.GFX.TREE.001` | 建议 | 树冠卡片为双面 alpha cutout（主通道 0.4 / 阴影 0.8），使用相机朝向的卡片角法线重建；零售顶点光照可概括为 `tex * (c8 + (crownFacing + N·L) * c250.y * c10)`，并带 retail 风偏 WPO。当前三端 shader 用 `crown * 2 + max(0, N·L)` 近似，精确常数仍 `[Open]`。 | `[Retail]` `tree.vsh/psh`；`[Approx]` 当前 View |
| `PAL5.GFX.FOG.001` | 必须 | 场景雾为线性雾：`fog = saturate((depth - fog_span.x) * fog_span.y)`；雾色/范围来自 ENV 与 MapInfo（`UseFog`、`VolumeFog`、`VisLenScale`），显示空间内与材质色 lerp。 | `[Retail]` + `Pal5EnvFile.cs` / `Pal5MapCatalog.cs` |
| `PAL5.GFX.SKY.001` | 建议 | 天空盒资产 id、`SkyRot`、HDR 曝光/亮度、散射曝光与 ENV glow 参数共同驱动天空/全屏散射；散射包含 ENV glow、lightScatter、太阳圆盘与 12 个镜头光晕。 | `[MC]` `Pal5EnvFile.cs`、`Pal5Scatter*.cs` |
| `PAL5.GFX.TITLE.001` | 必须 | 标题相机使用共享 `ModelController/Shared/Data/Pal5TitleCamera.json`（PAL5Q 用 `Pal5QTitleCamera.json`）的 eye/forward/right/fovX/nearPlaneDistance（来源为 D3D9 抓帧），三端不得各自硬编码另一套标题相机。 | `[Retail]` + `[MC]` |

## 3. 引擎映射与当前状态

### Godot

- 场景材质：`View/Godot/Scripts/Story/Pal5SceneMaterials.cs`、`Pal5WorldView.cs`、`Pal5SceneLighting.cs`、`Pal5ScatterPass.cs`、`Pal5ShaderFiles.cs`。
- Shader：`View/Godot/Shaders/inc/grass.gdshaderinc`、`tree.gdshader`、`terrain.gdshader`、`scatter.gdshader` 等；命名与变体见 `View/Godot/Docs/SHADERS.md`。
- 已对齐：草阴影 pass 使用 raw alpha 0.1、主 pass 2/3 + 边缘 `alpha*1.5` 规则；草/树改为显示空间端点转换并移除旧的 `sunGain`/`1.3`/`1.04` 线性近似。
- 现状：使用 Godot 自身方向光阴影图集/CSM（默认 `DirectionalShadowMaxDistance=2600`、`ShadowBias=0.05`、`ShadowNormalBias=1.5`，可经 `PAL5_SHADOW_*` 调参）；与 retail 的自定义 3 级联/R32F 深度图仍有结构差异，标 `[Approx]`。

### Unity

- 场景/材质：`View/Unity/Assets/Scripts/View/Pal5SceneWorld.cs`、`Pal5SceneMaterials.cs`、`Pal5ShadowMap.cs`、`Pal5PostProcess.cs`、`Pal5Scatter.cs`。
- Shader：`View/Unity/Assets/Resources/Shaders/Pal5Shadow.cginc`、`Pal5ShadowMap.shader`、`Pal5ShadowMapSkinned.shader`、`Pal5ShadowMapAlpha.shader`、`Pal5Grass.shader`、`Pal5GrassEdge.shader`、`Pal5Tree.shader`、`Pal5TitleOpaque.shader`、`Pal5TitleMasked.shader`、`Pal5TerrainSplat.shader`。
- 已实现：自建 3 级联阴影图集（默认桌面每级 2048、移动 1024；`RFloat`/`ARGBHalf`），级联半宽 368/906/2200、前向中心 300/750/1400；3×3 PCF（按纹素内位置连续加权，限制采样在当前级联内）+ 10% 边缘级联混合；绝对深度加偏移；树/草/通用 masked alpha 阈值 0.8/0.1/0.4；草/树/标题材质显示空间端点转换。
- 现状：相对 retail 仍有 3×3 vs 4×4 PCF、移动端分辨率降级、第三级宽度与偏移单位等差异，标 `[Approx]`；地图 24 桌面 Play Mode 截图已验证叶影方向/锐度明显改善。

### Unreal

- 材质生成：`View/Unreal/Tools/ScriptTools/make_pal5_materials.py`；材质资产：`View/Unreal/Content/PAL5/Materials/`。
- 场景：`View/Unreal/Script/Pal5.Frontend/Pal5SceneView.cs`、`APal5Driver.cs` 设置方向光 `DynamicShadowDistanceMovableLight=2200`、`NumDynamicShadowCascades=3`，并保留 `grassshadow`/`treeshadow` 调试开关。
- 已对齐：`M_Pal5Grass` 使用 `ShadowReplace`：主通道裁剪 2/3，阴影 pass 将 alpha 乘以 `(2/3)/0.1` 使共享裁剪阈值等效为 0.1；`M_Pal5Tree` 阴影阈值通过 alpha×0.5 相对 0.4 的裁剪实现等效 0.8。草/树材质生成脚本已改为显示空间 `to_display`/`to_linear` 端点公式：草以 `EMISSION=shade_linear`、`BaseColor=(lit_linear-shade_linear)/SunResponse`（`SunResponse` 由 `Pal5SceneView` 传入 `SunColor * sun cosine * DLit`），树以 `EMISSION=to_linear(display*Light)` 输出；已重新生成 `M_Pal5Grass`、`M_Pal5GrassEdge`、`M_Pal5Tree` 并通过 `-AllowCommandletRendering` 重编译校验（0 error）。草阴影环境开关统一为 `PAL5_GRASS_SHADOWS`。
- 待验证：Unreal 新材质尚未做 PIE/真机同机位视觉对比（材质图编译通过）；树的精确零售常数映射仍 `[Open]`（见下）。

## 4. 验证方法

- 合成阴影探针：验证级联方向、深度、PCF 与 alpha 裁剪（使用临时外部合成探针脚本，不提交仓库）。
- 固定场景对比：PAL5 标题场景与地图 24 固定相机截图；Godot 使用 `PAL5_GODOT_DEBUG_MAP=24` + `PAL5_GODOT_DEBUG_CAMERA` + `PAL5_GODOT_DEBUG_SHOT` 环境变量；Unity 使用 Play Mode 截图/探针；Unreal 使用 PIE/真机截图。
- 验证通过标准：阴影方向、草/树 alpha 裁剪、雾/天空无明显偏差；若仍有已知差异，在 `CONFORMANCE.md` 维持 `⚠️` 并记录原因与数值。

## 5. 开放问题

| ID | 问题 | 当前处理 | 下一步 |
| --- | --- | --- | --- |
| `PAL5.GFX.TREE.O01` | 树零售光照常数 `c8` / `c250.y` / `c10` 与当前 `crown*2 + N·L` 的精确映射 | `[Open]`，三端暂用近似 | 从 `tree.vsh/psh` 反汇编和抓帧提取常数，补入 `PAL5.GFX.TREE.001` |
| `PAL5.GFX.SHADOW.O01` | 零售 4×4 bilinear depth PCF 与自定义 3 级联 R32F 图集是否要在三端完全复刻 | `[Approx]`，三端使用各自阴影实现 | 先完成 Unity 3×3/移动分辨率校准，再评估是否统一自定义阴影 pass |
| `PAL5.GFX.GRASS.O01` | Unreal 草/树显示空间端点公式与 `SunResponse` 缩放仍缺 PIE/真机同机位对比 | 已修改 `make_pal5_materials.py`、更新 `Pal5SceneView`/`Pal5SurfaceMaterial` 并重生成三张材质资产；commandlet 重编译通过 | 在 Unreal 地图 24 固定机位对比草/树亮度与阴影，确认 `SunResponse`/`Shade` 与定向光参数一致 |
| `PAL5.GFX.TERRAIN.O01` | 三端地形显示空间公式与 retail `fill*saturate(5N·L)` 的精确系数/顶点色处理差异 | `[Approx]` | 用同一地图/相机抓帧逐通道比对地形亮度 |
