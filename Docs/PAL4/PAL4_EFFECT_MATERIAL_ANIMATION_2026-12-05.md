# PAL4 固定特效材质化：第一批实现与验证

> 状态（2026-12-05）：按用户要求归档暂停。保留已通过默认引擎设置下 Windows/Android 验证的固定 billboard GPU 路径和 `effects-gpu on|off|stats`，本阶段收益有限，不继续扩大优化范围或采集性能数据。下一阶段优先 review 本地成果并准备提交。后续重启研究时，从文末的剩余 CPU 特效、初始化/MID 成本和可信 GPU 计时限制继续。

## 目标与边界

用户要求优先保证 C# 开发效率，gameplay 不向 native 迁移；native 保持 JSON UMG、视频解码等通用能力。本轮将固定图形规律交给材质顶点阶段计算，C# 保留实例、生命周期、暂停/恢复和外部参数管理。特效逻辑没有迁移到 UE 或 UnrealSharp 的 C++。

先做固定 additive billboard 光晕，不一次重写全部 EFT。标准 alpha 混合、任意位移/旋转/显隐任务、粒子吸引力与随机发射等仍走原路径。未实施视锥剔除；视野判断可以后续叠加，不替代检查实现本身的冗余工作。

## Tick 路径核查

Android 第一批同段 660 tick 中，driver 约 10.68 ms，特效约 6.33 ms。第二批新增 `PAL4.Effects.Build` / `PAL4.Effects.Submit` 两类事件，Vulkan 新基线中约为 3.74 / 3.38 ms。不同后端、时段和采集开销不可直接相减。

代码核查发现：

- 定义、贴图与 clump 经 `Pal4EffectLibrary` 缓存；正常已加载实例的逐帧更新不重复读 CPK。首次进入范围、天气变化、创建实例仍可能触发读取与创建，不应与稳态 Tick 混为一谈。
- 轨道采样、对象矩阵、四边形位置及颜色转换在 C# 执行。灯笼固定的缩放/颜色循环也走此路径，每次变化都把几何和颜色送入 `UpdateMeshSection`。
- 给 stock procedural mesh 传空 UV/法线只表示保留这些属性。其 `UpdateSection_RenderThread` 仍重写位置、颜色、切线与 UV 缓冲，不能声称已经做到只上传变化的流。
- 天气/附着对象静止时仍有无效的位置设置和零位移粒子平移。本轮已避免未移动时的 native 位置调用，以及对天气粒子逐个减零；保留必要的模拟。

因此第一步采用固定动画材质化，消除整次动态网格提交，而不先增加更多细碎计算优化或 native 游戏专用接口。

## 原版 apitrace 如何使用

`Saved/Review/LiuNightReference-20261204/FinalFxCalls.txt` 中，原版特效段的调用 `63776812` / `63776813` 分别设置 `SetVertexShader(NULL)` / `SetPixelShader(NULL)`；后续沿用固定管线状态。此段没有可直接移植的原版 shader 程序。

apitrace 的价值是保留真实矩阵、顶点/索引、纹理、顶点色、纹理阶段、混合和深度状态，并能逐 draw 重放。UE 材质应重建等价运算，动画来源仍是 EFT。不能由“使用原版纹理/材质化”推出与原版逐像素、逐时刻完全相同。

本批画面对照验证的是新 GPU 路径与现有已校核的 CPU 路径等价；原版整体画面的进一步精修仍需按 [地图精修方法](../MAP_REFINEMENT_WORKFLOW.md) 做动态对照。

## 第一批结构

- `Pal4GpuBillboardTrack`：引擎无关的固定轨道导出，最多 8 个任务，支持持续显示、缩放和颜色插值；保留 EFT 原顺序、相对缩放、重叠淡入淡出及循环边界。遇到不支持的任务回退 CPU，不按地图/效果名硬编码。
- `Pal4GpuBillboard`：一次性几何、保守 3D 包围盒与材质常量。仅对不会破坏当前合批的独立纹理节点启用，避免为减少 Tick 引入大量额外 draw。
- `M_Pal4Effect_GpuBillboard`：Unlit additive 材质。顶点阶段按时钟计算面向镜头的 quad、缩放和颜色，经 VertexInterpolator 送出 tint；材质表达式采用全精度，并保留现有颜色空间与 `FColor` 量化行为。
- `Script/Tools/shaders/Pal4GpuBillboard.hlsl` 与 `make_pal4_gpu_billboard_material.py`：源码生成上述材质。HLSL 嵌入资产并正常 cook，游戏运行时不读取 HLSL、不现场编译材质。
- C# `effects-gpu on|off|stats`：在同一实例上切换路径并立即刷新，供对照使用。固定轨道正常播放不逐帧设置 MID 参数或上传顶点；暂停/恢复、帧 delta 被限制和诊断切换时校正时钟。

procedural mesh 的 UV 为半精度，本批将支点拆成高、低两段保存；尺寸、父级缩放等常量放入材质参数，避免支点精度检查使实际灯笼全部回退。GPU 的静态包围盒/颜色缓存与 CPU 可写数组分离，CPU→GPU 往返不污染它们。

未改变原有粒子数量、EFT 轨道含义或正常帧节奏。天气紫雾、门圈和复杂粒子仍使用既有路径。

## 已完成验证

### 核心与 shader

原版数据核心回归 **139 项通过**，包含对 `H_068` / `H_069` 导出行在多次循环边界、重叠淡入淡出下与原 EFT 求值器的比较。该检查验证导出语义，不等于 GPU 端验收。

材质经 DX12 与 Android Vulkan shader 编译。当前修正包的实际托管程序集、布局、材质、Vulkan shader archive 和签名已核对，实际安装 APK 哈希匹配：

- `Binaries/Android/SharpDemo-arm64.apk`，259,053,504 字节。
- SHA-256：`7853e9592cd8bd31de6cef4deb1bd3ccdac997b35a7fcc0d214c8f753e00ff16`。
- 证据：`Saved/Review/AndroidMaterialAcceptance-20261205-100009/MidFix/ApkVerification.json`、`InstalledIdentity.txt`。较早原型包不作为当前交付。

### Windows 离屏画面对照

仅为这次测试启动独立 `UnrealEditor-Cmd -game -RenderOffscreen`，经 RC 调游戏命令，不模拟移动/对话输入。实际测试需要 `-RCWebControlEnable`；进程启动参数关闭自动热重载，编辑器用户的设置保持原值。测试停在 `M04.func2002` 第一句，自动对白关闭，fault/abort 为 0。

现场有 **73 个 billboard** 进入新路径。在菜单暂停后的同一逻辑时刻进行 GPU→CPU→GPU 截图，再恢复短时间并重复，覆盖三个时间点。CPU/GPU 平均 RGB 绝对差约 **0.07–0.08 / 255**，与同一路径重复截图的噪声相当；一组对照约为 `0.00001 / 255`。不将该结果推广为全部材质或原版逐像素验收。

早期比较暴露并修复两项原型问题：UV 半精度导致全部回退，以及 CPU 回退复用 GPU 缓存造成错误参考画面。对应旧记录不作为通过证据。有效记录为 `OffscreenShots-AlignedSdk/Result.json`、`MultiPhaseResult.json`。

### Windows CPU 与上传计数（此前 CPD 原型）

统一到包含此前数组封送 fast path 的 Editor SDK 后，在同一包、60 FPS、固定第一句对白中交替采样两轮，每轮约 301 tick：

| 模式 | 特效 ms/tick | 几何构建 | 提交 | 网格更新/tick |
|---|---:|---:|---:|---:|
| CPU 1 | 2.320 | 1.162 | 1.119 | 185.85 |
| GPU 1 | 1.900 | 1.006 | 0.865 | 136.90 |
| CPU 2 | 2.131 | 1.090 | 1.011 | 185.54 |
| GPU 2 | 1.975 | 1.038 | 0.906 | 136.93 |

网格更新约减少 **49 次/tick（约 26%）**；平均特效范围约从 2.23 降到 1.94 ms。该数字是 Windows wall time，场景有自身循环和计数波动；不能作为 Android 收益，也不能将 GPU 的新增代价视为零。

Editor SDK 对齐前的临时记录曾包含旧 `ToList` 路径，分配约 270 KB/tick；对齐后约 1 KB/tick。此分配变化属于此前已有的通用数组封送优化，不归功于材质化。

全部本机证据位于 `Saved/Review/RhiFix-20261205/MaterialResearch/`。没有提交或推送。

## Vulkan ES3.1 白块调查与修正

解锁手机后的真实验收发现，旧 GPU 原型显示白色多边形，动画外观不正确。Windows DX12/SM6 与 D3D11/ES3.1 的通过结果不能推广为 Vulkan/ES3.1 验收。`UnrealEditor-Cmd -game -vulkan -FeatureLevelES31` 在 `VULKAN_PCES3_1` 下复现相同问题。

材质编辑器使用的 `MaterialEditingLibrary.GetStatistics` 接口在实际 Vulkan/ES3.1 进程返回有效统计，没有材质编译错误；旧版为 VS 753、PS 22 条指令、1 个 sampler。实际导出的 HLSL/SPIR-V 包含动画与 UV 输入，`spirv-val` 通过。颜色、常量 WPO、完整 shader 标志和固定姿态探针排除了若干假设；早退改写、局部位移改写均未解决问题，全部已撤回。

同一现场的开关对照定位到旧 CPD 参数方案与 Vulkan Mobile 批量 `BuildRenderingCommands` 的组合：

| DynamicInstancing | AllowBatchedBuildRenderingCommands | 旧 CPD 方案结果 |
|---|---|---|
| 1 | 1 | 白块、动画外观异常 |
| 0 | 1 | 仍异常 |
| 1 | 0 | 恢复正常 |

后者在引擎源码中的默认值为 1，此前项目没有主动开启。手机也复现该对照。这里只确定了交互路径，尚未定位引擎内部具体字段或生命周期错误，不能宣称已经修复引擎。

按用户要求，**不交付关闭引擎优化开关的规避配置**。临时配置已删除，手机测试进程也恢复为默认 1。正式修正在项目的材质参数提交方式：

- 每个 GPU renderable 创建自己的 MID；`Clock`、`Origin`、`GpuMode` 改为普通材质参数，不使用 Custom Primitive Data。
- 固定 EFT 轨道参数初始化一次。正常帧仍不写材质、不重建/上传 billboard 顶点；仅暂停、恢复、限制 delta 的帧、显式切换或支点变化时更新实例参数。
- 初始化时钟包含 CPU 循环预热的年龄，避免首次播放与暂停后相位不同。
- CPU 材质继续共享；私有 GPU MID 随组件/renderable 释放，不进入跨实例材质缓存，不增加 AddToRoot。
- 代价是更多 MID 和初始化参数写入；这些 procedural sections 原本各自拥有顶点缓冲。初始化耗时、原生材质对象数和实际 draw 数仍应继续观察，不由“固定动画转 GPU”推断全部成本下降。

Windows 新方案已在默认 Vulkan/ES3.1 路径验证，73 个 GPU billboard 正常；两个优化开关均由日志确认 `1 / LastSetBy: Constructor`。CPU→GPU 往返、暂停/恢复和短时运行完成，CPU/GPU 全图差异与 GPU 重复截图的背景变化同量级。新材质统计为 VS 743、PS 22、1 sampler；指令数不是 GPU 毫秒。

新方案 Android 包已覆盖安装，实际包哈希见上。手机冷启动后两个开关均为引擎构造器默认 1，未发送关闭优化的命令。73 个 GPU billboard 正常，白块消失，CPU→GPU 往返、暂停和恢复完成；停在 `M04.func2002` 第一句，未推进自动对白。8 个手动存档的前后 SHA-256 一致。

同一机位按 GPU→CPU→GPU 采样，各约 8 秒且全程前台；C# Stopwatch 开启、CPU trace 关闭：

| 模式 | 采样 tick | 特效范围 ms/tick | 网格更新/帧 | 特效分配 bytes/tick |
|---|---:|---:|---:|---:|
| GPU-1 | 547 | 6.891 | 135.96 | 1051 |
| CPU | 543 | 7.147 | 183.77 | 1033 |
| GPU-2 | 547 | 6.189 | 135.97 | 1035 |

更新次数使用上传计数两次日志之间的引擎帧号差计算，与 Stopwatch 开关覆盖的帧窗口稍有不同；三个窗口 mesh section 创建增量均为 0。约少 48 次更新/帧，固定 billboard 不再逐帧上传。短窗口有温度/频率和其他动画波动，不能把表格差值当成稳定总帧收益。Driver 总范围仍约 11–12.2ms，非本批 billboard 的 CPU 特效还有明显开销；没有用这些数字推算逐 pass GPU time。证据为 `PhoneMidDefault/Performance.json`、各模式 Metrics/log 和截图。


### 抓帧与证据限制

RenderDoc 1.47 便携版已配置，D3D11/ES3.1 抓帧成功。该机 Vulkan 注入在 GameHost 阶段即可 `VK_ERROR_DEVICE_LOST`，离屏/窗口、RHI 线程和若干进程级兼容选项未建立可靠 Vulkan 抓帧；这些尝试不是游戏原始崩溃证据，也不能作为性能样本。未把这些兼容选项写入工程。临时关闭的 RenderDoc Python 调试设置已恢复。

本轮诊断、截图、开关对照、实际 shader、打包和安装证据位于 `Saved/Review/AndroidMaterialAcceptance-20261205-100009/`。一次性探针留在 Saved，正式 HLSL 保持原动画运算，材质生成脚本会把旧 CPD 节点迁移为普通参数。没有提交、推送或修改本轮之外的插件实现。

## 后续验收与扩展

Android 保持用户已确定的 Vulkan Mobile-only 配置：`bBuildForES31=false`、`bSupportsVulkan=true`、`bSupportsVulkanSM5=false`。未覆盖 PAL3/PAL3A、CG 和全部地图的完整后端回归。

1. 持续比较默认设置下的 Game/RHIT、特效阶段、顶点上传与分配，区分等待和业务运算；跨版本需保持负载、温度和机位一致。
2. Vulkan timestamp trace 曾出现交错/倒序警告。先验证稳定时间窗口与时钟，再比较逐 pass GPU 成本；不要沿用不可信的“GPU 10ms”。
3. 再按热点扩展共享纹理多轨道 billboard、旋转平面或规则粒子，保持合批和透明排序；不要一次改完全部 EFT。
