# PAL4 GPU 蒙皮研究（2026-12-05）

2026-12-08 已接入运行时 GPU 蒙皮。Loading 阶段在后台读取原版 ANM 并打包网格、关节层级和关键帧，游戏线程轮询结果并提交 UE 资源。同地图内使用同一模型的角色共享数据。C# 提交动作编号、时间和武器显示状态，计算着色器在 GPU 上求骨骼姿势，顶点着色器执行蒙皮。

常规启动默认启用 GPU 蒙皮，支持的平台会在加载阶段准备 GPU 数据。平台或动作无法使用 GPU 蒙皮时回退到 CPU。在已预载数据的同一现场用 `skinning cpu` 或 `skinning gpu` 切换。先用 `skinning stats` 确认 `switching=false` 和 `pending=0`，再开始采样。CPU 模式的 `sceneActive` 应为 0。GPU 模式的 `sceneFallback` 显示仍走 CPU 的队友和 NPC 数量，主角通过 `playerActive` 单独确认。

独立 Vulkan 测试覆盖云天河原版 56 个动作的 225 个姿势，包含 134 根骨骼及挂点。RX 6800 XT 和 Adreno 830 与 CPU 参考值的最大矩阵分量差分别为 0.000376 和 0.000084。四名队员的 193 个原版动作全部装入当次预载，总关键帧与骨架数据约 59 MiB。

Android 首包在索引绘制时出现 Vulkan 存储缓冲区描述符缺失，角色不可见。蒙皮矩阵改由顶点工厂 uniform buffer 的资源表绑定。修复包在 Adreno 830 的寿阳城同一机位完成 GPU、CPU、GPU 切换，主角和视野内 NPC 正常显示，日志中未再出现该告警。Win64 编辑器 PIE 在同一场景也通过了 GPU、CPU 画面对照。Android 同机位性能仍待测量。

以下为 2026-12-05 的研究记录，当时拟由 CPU 写入骨骼矩阵。

## 1. 背景与当前数据

2026-12-05 在 Android 平板（24091RPADC，Development，Q03/Q03S 寿阳城，66 NPC，同一存档）实测：

| 项 | 优化前 | LOD 后 1072×720 | LOD 后 2152×1440 |
|---|---:|---:|---:|
| Game | 54.5 ms | 10.5 ms | 17.0 ms |
| Draw | 26.1 ms | 9.7 ms | 14.2 ms |
| GPU | 20.6 ms | 7.4 ms | 10.0 ms |
| `tick-profile` entities | 48.6 ms | 5.4 ms | 5.4 ms |
| `tick-profile` total | 51.5 ms | 7.66 ms | 7.66 ms |

- `stat scenerendering`：Mesh draw calls 251–255；世界加载 201 个 section（`场景网格 N/201`），BSP 按材质拆分是 draw 的大头。
- 当前 CPU 蒙皮路径：`Pal4PlayerView.Tick` 30 Hz 采样 → `Pal4ActorModel.Sample`（骨骼 + 逐顶点蒙皮）→ `PoseUpload.CopyPose`（PAL4→UE 坐标转换）→ 每个 section `UpdateMeshSection` 上传。NPC LOD（900/1800 距离、视野锥、每帧 10 次采样预算、静止 transform 跳过）已把 entities 从 48.6 ms 降到 5.4 ms。
- **结论：现在 GPU 蒙皮最多再省约 3–4 ms Game；Draw/GPU 是更大的下一目标。必要性低。**

## 2. 约束（用户 2026-12-05 明确）

- 核心诉求是**复刻代码 + 原版资源**；不做离线转换 SkeletalMesh/AnimSequence/资产管线。
- 只接受 UE 内创建材质等极少数无法绕开的资产；项目侧 native 代码可以接受，但不修改 UnrealSharp 插件。
- PAL4 角色材质是 unlit；法线可忽略，GPU 蒙皮只需位置/UV。
- 原始数据保留：DFF bind pose、HAnim clip、bone hierarchy、纹理都从原版 CPK 运行时读取。

## 3. 方案比较

| 方案 | 做法 | 优点 | 问题 |
|---|---|---|---|
| 标准 `USkeletalMesh` | 运行时/离线把 DFF+HAnim 转成 UE 骨骼资产 | 引擎自带 GPU 蒙皮、LOD、动画 | 违反“原版资源/无离线转换”；转换工作量和资产管线最大 |
| Material WPO + bone texture | 绑定姿态静态网格；WPO Custom HLSL 从 bone texture 采样矩阵 | 不改 native、只需材质资产 | 移动端 vertex texture fetch；per-character MID/bone texture；WPO 不改包围盒；材质较脆 |
| **自定义 vertex factory + structured buffer** | 自定义 component/proxy/VF/usf；顶点带 bone index/weight；每帧 palette 写 structured buffer | 无离线资产；GPU 蒙皮；structured buffer 比纹理稳定；可扩展实例化 | 项目侧 native 500–1000 行；UE5.9 移动端 Vulkan shader 变体/材质绑定风险 |
| VAT（顶点动画纹理） | 每 clip 把逐帧顶点位置烘焙到纹理，材质按时间采样 | 无每帧骨骼计算 | 内存/烘焙大；动作混合/切换复杂；不适合当前“少量角色”问题 |

**推荐：自定义 vertex factory + structured buffer**。Material WPO 可作为单角色快速原型，但不作为最终方案。

## 4. 推荐架构

### 4.1 C# 侧（保留原版数据与动画选择）

- `Pal4ActorModel` 拆分：
  - 保留 bind-pose positions/normals/UVs、bone index/weight（DFF 已解析）。
  - 新增 `EvaluateBonePalette(clip, time)`：只做 HAnim 层级/TRS 求值，输出每根骨的 3×4 蒙皮矩阵；不做逐顶点蒙皮。
- 顶点属性：
  - 4 个 bone index（uint8/uint16）+ 4 个 weight（uint8 normalized 或 float）；可放入独立 vertex buffer，也可复用 UV/顶点色通道（优先独立 buffer，避免与材质 UV 冲突）。
- 每角色 bone palette：
  - 最多 172 根骨 × 3×4 float ≈ 8 KB；29 个角色 ≈ 240 KB/帧，带宽可接受。
  - 双缓冲 structured buffer，避免 GPU 读取时 CPU 覆写；每帧只更新变化的角色。
- 动画选择、LOD、动作/移动逻辑继续在 C#；GPU 蒙皮后 LOD 可以放宽（GPU 顶点成本低），但骨骼求值仍是 CPU，保留每帧预算。
- 主角/队友优先接入；NPC 按模型共享。

### 4.2 Native 侧（项目 `Source/SharpDemo`，不改插件）

- `UPal4SkinnedMeshComponent` / `FPal4SkinnedSceneProxy`：
  - 静态 bind-pose 顶点/索引 buffer（每个 DFF section 或按材质合并）。
  - bone index/weight vertex buffer。
  - bone palette structured buffer（SRV），按角色/实例绑定。
  - 自定义 `FMeshBatch`/vertex factory；每帧更新 palette，避免与渲染线程竞争。
- `FPal4SkinnedVertexFactory` + `Pal4SkinnedVertexFactory.ush`：
  - 顶点着色器读 4 个 bone 的 3×4 矩阵，按权重混合位置；UV 直接传递。
  - unlit pixel shader 使用原版 diffuse 纹理/tint；不需要法线变换。
  - 可加 per-instance palette offset，支持相同模型实例化。
- 材质：
  - 一个使用该 VF 的 unlit 材质/材质实例（原版纹理参数化）；这是允许的“极少数 UE 资产”。
- 包围盒：
  - 用 bind pose 包围盒（可能偏大）或 CPU 更新骨骼包围盒；宁可略大，避免被错误剔除。
- 兼容性：
  - 先确认 UE5.9 自定义 VF 在 Android Vulkan 的 shader 编译/排列组合；准备一个最小 sample cube 验证。

### 4.3 可选：实例化

重复 NPC 模型（守卫/村民）可用 per-instance bone palette 的 instanced draw，把 66×4 section 的 draw 降为“唯一模型×section”。这需要 custom VF 支持实例数据；也是 GPU 蒙皮相对当前 CPU 路径的额外 draw 收益。但 BSP 201 section 仍是 draw 大头，应先做静态 BSP 合并。

## 5. 实施阶段与工作量

| 阶段 | 内容 | 估算 |
|---|---|---|
| 0 | 单角色 101 + C01：palette 求值、顶点属性、custom VF、材质、PIE 对照 | 3–5 天（含 shader 调试） |
| 1 | 主角/队友接入；palette 双缓冲/更新 | 2–3 天 |
| 2 | NPC 模型接入、共享模型缓存；LOD/预算调整 | 3–5 天 |
| 3 | 可选实例化；draw call A/B | 3–5 天 |
| 4 | 移除 CPU `UpdateMeshSection` 路径、回归/设备验收 | 2–3 天 |

Native 约 500–1000 行，C# 约 200–400 行，加 1 个材质/1 个 usf；风险主要在移动端 Vulkan 的 custom VF/材质绑定，而不是数据转换。

### 风险

- UE5.9 自定义 vertex factory API/材质兼容性；Android Vulkan shader 变体。
- structured buffer 在移动端的支持/性能；palette 上传与渲染线程同步。
- 包围盒/剔除、阴影（PAL4 角色当前不投阴影）、透明排序。
- 没有引擎 SkeletalMesh 的动画 LOD/压缩；需要自己维护 per-instance palette。

## 6. 验证计划

- 同一存档/场景（Q03/Q03S，坐标 425.96863, -13.790638, 219.2052，angle -101.46618）做 A/B：
  - `tick-profile` entities/total；
  - `exec "stat scenerendering"` 的 Mesh draw calls / Total GPU rendering；
  - 面板 Frame/Game/Draw/GPU；
  - 角色动作/脚滑/材质与 CPU 路径逐帧对照。
- 成功标准：entities 明显下降；GPU 增量 <2–3 ms；Game <10 ms（2152×1440）；draw 不变差；无视觉回归。
- Android 真机必须复测；Windows 通过不能替代。

## 7. 决策

- **暂缓实施**。先做 BSP 按材质合并（251 draw / 201 BSP section），把 Draw 降下来；之后如果某类场景 entities 仍 >10–15 ms，或需要靠实例化降角色 draw，再按本方案做单角色原型。
- 若只做 Material WPO+bone texture 原型，仅用于验证 palette/动画正确性和 GPU 增量，不作为最终交付。

## 8. 证据与相关文档

- `Saved/Review/AndroidPlayerMissing/perf-after-lod.log`、`perf-stat-scenerendering.png`、`perf-scale2-scenerendering.png`、`after-loaded-clean.png`。
- 当前 LOD 实现：`Pal4SceneEntitiesView.Tick`、`Pal4PlayerView.Tick`。
- 相关：[D3D9 对照记录](PAL4_D3D9_REFERENCE_2026-12-05.md)、[Android RHI 记录](PAL4_ANDROID_RHI_2026-12-05.md)、[特效材质化](PAL4_EFFECT_MATERIAL_ANIMATION_2026-12-05.md)。
