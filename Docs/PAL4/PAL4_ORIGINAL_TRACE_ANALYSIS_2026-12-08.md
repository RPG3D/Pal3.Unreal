# PAL4 原版 D3D9 Trace 分析（Q08 清风涧，2026-12-08）

状态：**仅分析记录，未根据本文件改代码**。数据来自本机 Steam 正版 `launch.exe` 的 apitrace 抓帧，用于对照 UE 移植的 RenderWare 材质、植被层和粒子预算。

## 1. 抓帧方法

- **IAT 注入方式会在场景加载时丢帧**：标题/菜单能录，进游戏时 D3D9 设备 reset 后不再入库。
- 可用方式：

```bash
cd "E:/Program Files (x86)/Steam/steamapps/common/Chinese Paladin 4"
"D:/Tools/apitrace-14.0-win32/apitrace-14.0-win32/bin/apitrace.exe" trace -m -a d3d9 -o <trace> -- ./launch.exe
```

  `-m`（Mhook）能跨过设备 reset；需要 `steam_appid.txt`（681820）或 Steam 已运行。
- 产物：
  - `Saved/Review/Pal4OriginalQ08/q08-game-mhook2.trace`（549 MB / 3514 帧，Q08 存档点 gameplay）
  - `Saved/Review/Pal4OriginalQ08/q08-user3.trace`（1.37 GB / 8097 帧，完整读档 + Q08 gameplay）
  - 参考帧：`g3512_0008562378.png`（dock 视角）
- 已知坑：用 Q09 存档改 scene/位置伪造的 85 号槽会让原版在**读档上传 256×256 纹理**时崩（fault offset `0x26f767`）；原版请用 77「清风涧」或 31「三寒器」等真实 Q08 存档。

## 2. 水面绘制（`_shui`）

对 draw `NumVertices=666 / primCount=1245` 做 `d3dretrace -D <call> --dump-format json`，绑定纹理为 **128×128 DXT5，像素均值 (0,196,182,110)**，即 `Q08/w0001.dds`。

| 状态 | 原版值 |
|---|---|
| PixelShader | 无（固定管线） |
| 颜色混合 | `ALPHABLENDENABLE=1`，`SRCALPHA / INVSRCALPHA` |
| Alpha 测试 | `ALPHATESTENABLE=1`，`FUNC=GREATER`，`REF=0` |
| 深度 | `ZWRITE=1`，`D3DRS_ZENABLE=1` |
| 剔除 | `CULL=CCW` |
| 光照 | `LIGHTING=1`；`SetMaterial` Diffuse/Ambient 全白；整个 trace 未调用 `SetLight` |
| 纹理阶段 | stage0 `COLOROP/ALPHAOP = MODULATE` |
| 采样 | `MINFILTER/MAGFILTER/MIPFILTER = LINEAR`，纹理带完整 mip 链 |
| 雾 | 查表线性雾 `FOGTABLEMODE=3`，start=1461，end=9371，color=`0xFF91FFEC`（RGB 145,255,236） |
| UV 动画 | `D3DTS_TEXTURE0` 变换矩阵 + `D3DTTFF_COUNT2`（部分水层） |

瀑布层（PB01 draw：`NumVertices=63 / primCount=99`）状态相同，纹理为 256×512 DXT5。

## 3. 植被层

- 植被 draw 使用 256×256 / 512×512 纹理，状态同样是 `ALPHATEST=1 + ALPHABLEND=1 + ZWRITE=1`。
- 结论：`_clip.dff` / `_clipNA.dff` 是**可见植被**（草、荷、树叶、竹、棚架），不是不可见的相机裁剪体。
- 尚未从 trace 区分原版实际加载 `_clip` 还是 `_clipNA`（两套含重复的 T01/HEXIHUA/HEHUA2 几何）；UE 当前默认只渲染 `_clipNA`（含 CAO 草）。

## 4. 四边形绘制统计

- Q08 dock 单帧约 700 次绘制，其中约 **170 次**符合 `primCount=2, NumVertices=4` 的四边形条件。该计数覆盖整帧。
- 抽查到的粒子绘制依次使用 `SetTexture(32×32 DXT5 mask)`、`SetRenderState(TEXTUREFACTOR, 逐粒子颜色)` 和 `DrawIndexedPrimitive`。该样本的 alpha 高字节为 `0x3D/0x3E`，RGB 约为 (195,201,249)。
- 雾量差异有待按发射器核对。需要先识别原版各 draw 的归属，再在同一机位和播放时刻比较两端 H_225 的可见粒子数、透明度和叠加层数。

## 5. 与 UE 实现的差异（待决策）

1. **Alpha test + blend + z-write 组合**：原版同时开启；UE 半透明材质只能 blend，不能同时 alpha test / depth write（Masked 只能 test，不能 blend）。
2. **固定管线线性雾**：原版 `FOGTABLEMODE=3`（start/end），UE 当前用指数雾近似（`1.2/(end-start)` + `StartDistance`）。
3. **顶点光照**：原版 `LIGHTING=1`，材质白，无 SetLight；实际颜色仍来自固定管线光照/顶点色组合，UE 水面/植被目前 unlit。
4. **水雾差异**有待逐发射器对照。当前全帧四边形计数可作为抓帧线索。

## 6. 复现命令

```bash
# 状态转储（水面 draw 示例）
d3dretrace -D 21554180 --dump-format json q08-user3.trace > state_shui.json
# 每帧 draw / quad 统计
apitrace dump --grep "Present|DrawIndexedPrimitive|DrawPrimitive" q08-user3.trace > draws.txt
```

## 7. 边界

- 以上状态是 Q08 单个场景/时刻的实测值，尚未验证其他地图（M01/M04/Q01 等）是否共用同一固定管线设置。
- `_clip` vs `_clipNA` 的选择规则、粒子距离裁剪阈值仍需后续 trace/运行实验确认。
