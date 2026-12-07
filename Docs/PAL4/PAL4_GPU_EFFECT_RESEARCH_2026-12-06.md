# PAL4 GPU 特效研究（2026-12-06）

状态：研究归档，未实施。目标是在**不降低现有 LOD、不减少特效更新频率、不改变 EFT 语义**的前提下，把 CPU 特效的几何构建/提交成本降下来。

## 1. 当前实测

平板 24091RPADC，Development，柳府 `M04/1`，2152×1440：

| 指标 | 数值 |
|---|---:|
| `stat unit` Frame | 16.64 ms |
| Game | 9.59 ms |
| Draw | 6.96 ms |
| RHIT | 7.43 ms |
| GPU | 12.26 ms |
| `tick-profile` total | 5.37 ms |
| effects | 3.33 ms |
| `fx.build` | 1.27 ms |
| `fx.submit` | 1.98 ms |
| leader | 0.83 ms |
| camera | 0.77 ms |
| entities | 0.13 ms |

柳府当前有 58 个 EFT placement，近距离同时活跃约 15 个实例；`fx.build`/`fx.submit` 的调用数约 15/帧，说明近距离特效仍逐帧走 CPU 几何构建和 `UpdateMeshSection`。`effects-upload-stats` 在约 20 秒内记录 `updates=510371`、`vertices=22091218`，上传量也印证了这条路径。

## 2. 当前实现

- `Pal4EffectView` 读取 EFT，按对象类型保留 billboard、strip、particle、clump、cylinder 等 renderable。
- CPU 版每个实例一个 `UProceduralMeshComponent`，每个 additive 批次是一个 section；`BuildInstance` 计算姿态/粒子/UV/颜色，`FlushBatch` 把数组交给 `UpdateMeshSection`。
- 已有 `Pal4GpuBillboard`：对**固定轨道、单纹理、独立批次**的 billboard，顶点阶段在材质里生成面向镜头的 quad，正常帧不再上传几何；当前约 43 个 GPU billboard。
- 这一步已证明材质顶点路径可行，但覆盖面受“单纹理/不破坏合批”限制。

## 2.1 为什么不能全走现有材质/GPU billboard 路径

这里说的“全 GPU”如果指**把现有 billboard 材质化路径推广到所有 EFT 对象**，做不到；如果指**重新实现一套 GPU 粒子/几何系统**，理论可行，但不是材质 DSL 能解决的，成本和风险也远高于当前收益。

具体原因：

1. **EFT 是带状态的模拟，不是固定顶点轨道。** `Pal4EffectObject` 有随机发射数量（`EmitCountBias`）、粒子寿命/速度/方向偏置、Force/Gravity/GravityPosition、`DecressTask` 发射上限衰减、`PreRenderTime`、随机尺寸/颜色/旋转等状态。材质顶点着色器只能变换已有顶点，不能创建/销毁粒子或保存每个粒子的随机状态。
2. **动态拓扑。** Particle/Strip/Trail 的顶点数随存活粒子和历史采样变化；`ParticleStrip` 还要按发射顺序连接相邻粒子。Billboard 的固定四顶点可以材质化，但 ribbon/trail 没有固定拓扑，必须用 compute/indirect draw + 自定义 VF，或者继续 CPU 构网格。
3. **任务/事件语义不能只用时间曲线表达。** EFT task 包括 Show/Hide、PlayEffect（重置子对象时钟/循环）、StopEffect、Scale/Position/Rotate/Revolute、ChangeColor、Decress、RumpShadow、PlaySound3D 等；其中子对象时钟、循环边界、音频触发、发射上限和可见性都需要 CPU 侧状态。当前 `SampleFrame` 还会处理父子对象的任务和不同本地时间。
4. **几何类型与合批边界。** Clump/Cylinder 可以走固定拓扑/实例化，但每种纹理、混合模式（additive/alpha/masked）、`Render_Last`/`BeforeClump` 排序和父级变换不同；把所有对象都变成独立 GPU renderable 会产生大量 MID/draw，抵消 CPU 收益。现有 GPU billboard 只对“固定轨道、单纹理、独立批次”启用，就是为了不破坏合批。
5. **CPU 还承担非渲染职责。** 特效实例的锚点/NPC/角色变换、暂停恢复、声音任务、`Decress` 发射控制、生命周期和 EFT 任务求值都在 C#。全 GPU 粒子系统仍需要把这些事件/参数从 CPU 同步到 GPU，不能简单删除 CPU 路径。
6. **平台/后端限制。** 本项目是 UE5.9 + Android Vulkan Mobile；自定义 VF、structured buffer、间接绘制和 shader 变体需要单独验证。DreamShader 的 Custom Pass 只支持 UE5.8 桌面 deferred，移动端不可用；当前也没有可用的 GPU compute 特效通道。
7. **复刻与验收约束。** 原版 EFT 是运行时解释的资源；要求保留原版资源、时序和视觉，不做离线 Niagara/VAT 资产转换。全 GPU 方案需要重建 EFT 语义、随机数、任务和音频同步，验收面会扩大到所有地图/所有特效。

因此合理目标是**混合架构**：billboard/固定拓扑尽量 GPU 材质化，strip/particle 用自定义 VF + 紧凑 buffer/实例化，CPU 保留任务、声音、随机和生命周期；而不是把全部 EFT 逻辑塞进材质。

## 2.2 当前 CPU 更新粒度

LOD 只决定**实例这一帧是否更新**，不是逐对象/逐顶点选择：

- 到达更新帧时，`BuildInstance` 会对实例内所有非 GPU-billboard 的 renderable 采样 `SampleFrame` 和 `ObjectTransform`。
- **Particle / Strip / Trail**：重新推进粒子/历史，并重建本次所有存活粒子或 trail 采样点的顶点、颜色；即使数组复用，也要从头填满。
- **静态 Billboard / Clump / Cylinder**：只有 `Vertices == null`、transform/pose 改变，或相机 yaw/pitch 变化超过阈值才重建；否则不重算几何、不置 batch dirty。
- **GPU billboard**：首次上传后跳过 CPU 几何；正常帧不重传。
- `FlushBatch` 只处理 dirty batch；但 batch 一旦 dirty，单成员直接整段上传，多成员会把**所有成员**的 vertices/colors 重新 `Array.Copy` 到合并数组并整段 `UpdateMeshSection`；不是只提交变化粒子/顶点。原生 `UpdateMeshSection` 也不支持只更新一段索引范围，传空 UV 只表示保留属性，底层仍会重写多个流。

所以准确说法是：**命中 LOD 的实例里，动态粒子/带状物每一更新帧都会重建并整批提交；静态对象和 GPU billboard 会跳过；但当前没有“只提交变化顶点”的能力。**

## 2.3 借助 native C++ 的可行性

**可行，且项目已有可复用的 interop 先例**：`UPal3DebugOverlay::CreateProceduralSection/UpdateProceduralVertices` 已经接受 `UProceduralMeshComponent*` 和 `TArray<FVector>`，C# 侧通过 UnrealSharp 生成的 `UPal3DebugOverlay.*` 调用；生成代码内部是 `ArrayCopyMarshaller<FVector>`。所以 C# 把 mesh 组件指针传给 C++、C++ 直接更新 section 没有 ABI 障碍。

但要分清“native helper”能做到什么：

### 方案 A：C++ 接管顶点生成 + 直接 UpdateMeshSection

- **初始化一次**：把 section 的 topology/indices、UV、初始颜色、纹理/材质绑定、每个 renderable 的静态参数传给 C++；C++ 为每个 section 预留 `TArray<FVector>`/`TArray<FLinearColor>` 顶点缓冲，避免每次重新分配。
- **每帧只传变化参数**：实例变换、每个对象的 pose（position/rotation/scale/color/visible）、粒子状态（位置/寿命/尺寸/旋转/颜色）或已由 C# 算好的任务结果；C++ 负责展开 quad、ribbon 和颜色，直接调用 `UProceduralMeshComponent::UpdateMeshSection`。
- **收益**：避免 C# 端逐顶点循环和 `ArrayCopyMarshaller<FVector>` 的大数组封送；C++ 可以复用原生 `TArray` 和 `FVector` 运算，`fx.build`/`fx.submit` 都会下降。尤其是当前上传 2200 万顶点/20 秒，每帧把 4 倍顶点数组从托管封送到 native 是明显浪费。
- **局限**：`UProceduralMeshComponent::UpdateMeshSection` 仍然会重写 native 顶点/颜色/tangent/UV 流并重建 RHI 缓冲，C++ 只是省掉 managed loop + 封送，**不能消除全量 section 上传**。它适合作为低风险中间步骤，不是最终“全 GPU”。

### 方案 B：native custom vertex factory / scene proxy

- C++ 新建 `UPal4EffectMeshComponent`/`FPal4EffectSceneProxy`，用自定义 vertex factory + structured buffer：C# 只上传每实例/每粒子的紧凑状态，shader 展开 billboard/ribbon；不再走 `UProceduralMeshComponent` 的完整顶点数组。
- 这才是能真正降低 `fx.submit` 的路径，但工作量、移动端 Vulkan shader 变体和排序/包围盒风险都高；建议在方案 A 验证 interop/ownership 后，用 `H_M04_A` 或 `H_087` 做单类型原型。

### 关键工程约束

- **所有权/生命周期**：C# 传入的 `UProceduralMeshComponent*` 不能在 C++ 里长期裸存；推荐每次调用传组件，或 C++ 存 `TWeakObjectPtr` 并检查 `IsValid()`；更稳的是由 C++ 组件自己持有 section，C# 只持有 UObject 引用。
- **线程**：C# Tick 在游戏线程调用 C++；`UpdateMeshSection` 也是游戏线程 API，渲染资源由组件/RHI 排队，不要从 C++ 工作线程直接改 UObject。
- **封送成本**：每帧传 `TArray<FPal4ParticleState>` 仍会复制，但每粒子状态远小于每粒子 4 个顶点/颜色；不要每帧把完整顶点数组再传一次。
- **绑定/构建**：C++ 放在项目 `Source/SharpDemo`，不改 UnrealSharp 插件；新增 UFUNCTION 后需要 `BuildUserGlue`/`BuildUserSolution`，并验证 Android arm64 cook/链接。

### 2026-12-07 后续实验结论

Plan A 已按此设计做过一版 C++ 粒子模拟+批量程序网格提交，并在 PIE/Android A/B 后回退：真机 `effects 3.531→3.217ms`、`total 6.116→5.883ms`，收益约 0.23–0.31ms，但增加 native 模块和生命周期复杂度；`fx.submit` 仍约 1.84ms，因为 stock `UProceduralMeshComponent` 的整段 RHI 流重写没有改变。因此后续不再扩展 Plan A，改为 [Plan B 自定义渲染设计](PAL4_EFFECT_CUSTOM_RENDERER_2026-12-07.md)：C# 保留 EFT 求值，native 只接收紧凑实例数据，用自定义 VF + instanced draw 绕开 `UpdateMeshSection`。

### 推荐顺序

1. 先用方案 A 对 `H_M04_A`（10 个 billboard、1 个 particle、3 个 strip）做单实例原型，量 `fx.build`、`fx.submit`、managed allocation 和 native section update 时间；
2. 若收益主要来自封送/循环，方案 A 可保留并扩展；
3. 若 `UpdateMeshSection` 仍是主成本，再上方案 B 的自定义 VF/structured buffer，逐步替换动态粒子/ribbon，不一次性重写全部 EFT。

## 3. 可选方案

| 方案 | 做法 | 收益 | 风险/限制 |
|---|---|---|---|
| 扩大 GPU billboard | 放宽现有 `Pal4GpuBillboardTrack` 的对象/纹理/批次条件，更多 billboard 走材质顶点路径 | 直接消除对应几何上传；改动集中在 C#/现有 HLSL | 多纹理会增 draw；轨道不支持的任务必须回退 CPU；需要逐 EFT 对照 |
| 自定义 vertex factory + structured buffer | native component/proxy/VF；C# 上传每实例/每粒子紧凑数据，shader 展开 quad/ribbon | 可覆盖 strip/trail/particle/clump；避免完整顶点数组上传；支持实例化 | 项目侧 native 代码；UE5.9 mobile Vulkan shader 变体、SRV/实例数据绑定、包围盒/排序 |
| WPO + 参数/纹理 | 静态几何 + 材质 WPO 从参数/纹理采样计算位移 | 不改 native；可快速原型 | 只能覆盖可表达为顶点位移的对象；移动端 vertex texture fetch、包围盒不更新；仍需 CPU 提供数据 |
| VAT/顶点动画纹理 | 每特效烘焙逐帧粒子/顶点到纹理，材质按时间采样 | 运行时 CPU 近零 | 内存/烘焙成本；随机粒子、实例位移、循环边界复杂；不适合全量 EFT |
| GPU compute/custom pass | 自定义 pass/Compute 模拟粒子 | 理论上最彻底 | DreamShader Custom Pass 仅桌面 deferred、UE5.8；本机 UE5.9 + Vulkan Mobile 不适用；引擎改动或自研 RHI 风险高 |

## 4. DreamShader 评估

仓库：<https://github.com/TypeDreamMoon/DreamShader>（本地 clone `D:\Code\DreamShader`，`f05d193`，v2.3.0，MIT）。

它是什么：DreamShaderLang 文本 → 标准 `UMaterial`/`UMaterialFunction`/Material Layer 资产；支持 HLSL/GLSL 风格、参数、MaterialAttributes/Substrate、WPO/Custom Primitive Data 参数节点，以及 UE5.8 的 `.dsp` Custom Pass。

结论：**本阶段不需要引入 DreamShader。**

原因：

1. **不是 GPU 特效运行时**：它生成材质图，不提供自定义 vertex factory、structured buffer、粒子模拟或实例数据布局；无法替代 `UProceduralMeshComponent`/native VF 的核心改造。
2. **版本不匹配**：README 标注 UE **5.3–5.8**，本项目是 **UE5.9 源码版**；5.9 未声明支持，插件 runtime/editor API 需要自行 port，风险和维护成本不低。
3. **Custom Pass 不适用**：仅 UE5.8、桌面 deferred RHI；项目是 Android Vulkan Mobile-only，官方文档明确不支持移动渲染器。
4. **收益不对位**：它最大的价值是材质文本化/可 diff/可生成。当前 GPU billboard 材质已由 Python + HLSL 生成并验证；再引入插件只改善“写材质”的体验，不会直接降低 `fx.build/fx.submit`。
5. **依赖面增加**：插件启用 WebSocketNetworking、SQLiteCore，包含 editor/compiler/runtime 模块和生成资产；对 Android cook、插件版本升级和 CI 都是额外变量，MIT 许可本身没问题。

可选定位：如果以后需要大量手写 WPO/自定义材质，且 DreamShader 正式支持 UE5.9 + 项目只做材质作者工具，可以在**材质源维护**层面单独评估；不应把它作为 GPU 粒子的前置依赖。

## 5. 推荐分阶段方案

### 阶段 0：扩大现有 GPU billboard 覆盖（低风险）

- 统计每个 EFT 对象的轨道能力、纹理/批次关系；把可导出为固定轨道的 billboard 从“仅 loop placement 单纹理”扩展到更多对象。
- 保持现有 CPU fallback：不支持的任务（随机/任意位移/复杂显隐）继续走原路径。
- 不改变 LOD/更新频率；只消除能由材质时钟完全表达的那部分几何提交。
- 目标：先验证柳府 15 个活跃实例中 billboard 占比和 draw 增量。

### 阶段 1：降低 CPU 提交的重复工作（不改语义）

- 合并同一实例内可安全合批的透明 section；只在 batch 内容/可见性变化时提交。
- 复用顶点/UV/颜色数组，避免逐帧临时分配；对静止/未变化对象跳过原生上传。
- 这部分不需要 native 改动，可用于确认 `fx.submit` 的真实下限。

### 阶段 2：native 自定义 vertex factory（核心 GPU 方案）

- `UPal4EffectMeshComponent` + custom proxy/VF；C# 保留 EFT 解析/生命周期/时间轴，上传：
  - 每实例：origin/rotation/scale/clock/颜色/纹理索引；
  - 每粒子/ribbon 段：位置、尺寸、UV/frame、颜色、旋转；
- shader 展开 billboard/ribbon clump，按纹理/材质合批；不再上传完整顶点数组。
- CPU 粒子模拟可先保留（上传紧凑粒子状态），或后续把确定性粒子模拟迁到 GPU；这能先降 `fx.submit`，再评估 `fx.build`。
- 需要确认 UE5.9 Android Vulkan 的自定义 VF/SRV/实例数据路径；先做单个 `H_M04_A` 或 `H_087` 原型。

### 阶段 3：仅对确定性特效做 GPU/VAT 化（可选）

- 对完全确定、无 CPU 交互的 EFT 才考虑烘焙粒子纹理/顶点动画；随机发射和运行时吸附仍保留 CPU。
- 不做全量 EFT 转换，避免资产和内存膨胀。

## 6. 验收

同一存档/机位（柳府 M04/1，2152×1440）A/B：

- `tick-profile` effects、fx.build、fx.submit、total；
- `stat unit` Game/Draw/RHIT/GPU；
- `effects-upload-stats` 的 updates/vertices/sections；
- 逐帧截图对照 CPU/GPU 路径；保留 313 项回归测试；
- 成功标准：LOD 和视觉时序不变，`fx.build+fx.submit` 明显下降，Draw/GPU 不恶化，Android 真机复测通过。

## 7. 参考

- 现有 billboard 材质化记录：[PAL4_EFFECT_MATERIAL_ANIMATION_2026-12-05.md](PAL4_EFFECT_MATERIAL_ANIMATION_2026-12-05.md)
- 角色 GPU 蒙皮研究：[PAL4_GPU_SKINNING_RESEARCH_2026-12-05.md](PAL4_GPU_SKINNING_RESEARCH_2026-12-05.md)
- DreamShader：<https://github.com/TypeDreamMoon/DreamShader>；本地 `D:\Code\DreamShader`
- 当前效果实现：[Pal4EffectView.cs](../../Script/Pal4.Frontend/Pal4EffectView.cs)
