# PAL4 Android RHIT 与 Game 优化记录

> 状态（2026-12-05）：性能研究已按用户要求暂停。本文保留阶段证据；当前材质方案、最新 APK 与验证边界以 [固定特效材质化记录](PAL4_EFFECT_MATERIAL_ANIMATION_2026-12-05.md) 为准，不再继续调参或扩展优化。

用户在柳府现场观察到 RHIT 接近 40 ms。本轮先采样，再修复特效资源重复创建与上传路径，没有降低特效数量或分辨率。最新 APK 已安装到 Android；RHIT 显著下降，Game 仍需拆分分析。用户随后转去测试青鸾峰，柳府现场的 Insights 记录已独立保存，分析不依赖手机继续停在该地图。

Windows 初遇柳梦璃的手动对白现场在前几轮优化期间保持不变；为避免热重载，构建使用隔离工程。之后按用户要求退出 Windows 编辑器，并恢复原来的 `OnScriptSave` 自动热重载设置。没有自动推进该对白。

## 基线

- 设备型号：`24122RKC7C`，Android 17，arm64，Development APK。设备序列号只留在本机执行记录中。
- APK SHA-256：`fd486c2e041af73b25592b98437612da851a6d55c4ddf80ab1be94f090fed2d5`，设备上的安装文件与输出包一致。
- 负载：用户正在操作的柳府场景；本次没有重启、移动或改变画质以制造另一套负载。该次是现场采样，不是已固定相机的前后性能对比。
- Simpleperf：`cpu-clock`、1000 Hz、调用栈，实际记录 11.6888 秒，28,023 个样本，0 丢失。
- 原始数据、符号化报告和 Perfetto 记录位于 `Saved/Review/AndroidRhi-20261205-0124/`。本机 Android 未剥离库的 Build ID 为 `d1a1c54afc0dd86bcc48a387f8acdbd000134a5a`；使用 NDK binary cache 工具按记录匹配符号。

## 已定位的开销

符号化后的 CPU 样本显示：

| 路径 | inclusive 样本占比 | 含义 |
|---|---|---|
| `FRHIThread::Run`（设备线程名 `Thread-9`） | 39.34% | RHI 线程是主要 CPU 消耗者 |
| `TOpenGLBuffer<FOpenGLBaseBuffer>` 初始化路径 | 16.79% | 进入创建 OpenGL 缓冲的驱动调用 |
| `FRHIResource::DeleteResources` | 10.82% | 大量 RHI 资源销毁 |
| `UProceduralMeshComponent::CreateMeshSection_LinearColor` | 11.11% | GameThread 频繁重建 procedural section |
| `UProceduralMeshComponent::UpdateCollision` | 10.55% | section 创建连带执行的碰撞更新路径 |

这些百分比以本次应用所有线程的 CPU 样本为分母，inclusive 路径有重叠，不能相加，也不能直接换算成“每帧节省多少 ms”。Perfetto 已采集，尚未完成时间线分析；最终帧耗时收益需修复后在同一负载复测。

设备限制了内核地址符号，Adreno 库内部符号也已混淆，因此本次只能确定进入驱动的引擎调用路径，不能声称已解释驱动内部算法。已匹配的引擎符号足以把频繁缓冲创建/销毁与 procedural mesh 重建关联起来。

源码对应：

- `Pal4EffectView.Upload` 每次调用 `CreateMeshSection`。旋转、颜色和粒子更新触发后，重复创建 section，而非更新已有顶点缓冲。
- `AdvanceInstance` 每帧提交显隐，即使显隐没变；相机变化还会让不依赖相机的 Strip/Clump 重建。
- 引擎 `OpenGLResources.h` 的这条构造路径执行 `GenBuffers` 和 `glBufferData`，与采样中驱动创建缓冲的高开销对应。

因此首要修复目标是动态特效的资源重复创建。该证据比单看 `stat unit` 更能定位到具体路径；仍需后续 A/B 验证收益及是否存在其他瓶颈。

## 已实施

1. `Pal4EffectView` 在拓扑不变时调用 `UpdateMeshSection`，首次上传或容量变化才创建 section。粒子使用固定上限容量，空槽退化，不随每帧存活数量重建缓冲。
2. 显隐仅在变化时提交；相机旋转只刷新依赖相机的 billboard。每帧共用一次相机基向量，减少重复调用 UE API。
3. PAL4 当前使用的六种材质均经编辑器检查为 Unlit。相应 procedural mesh 关闭 `CastShadow`，避免无效的阴影提交；没有修改 PAL3/PAL3A 的灯光配置。
4. 仅在同一个特效实例内合并相同材质的加法混合节点。Clump 和普通 alpha 混合保留独立 section，避免改变透明排序。各节点的变换、颜色、显隐任务仍独立计算。
5. 复用 billboard、strip、cylinder、clump 等顶点/颜色数组；缓存 EFT task 的结束时间和显隐元信息，以索引循环避免枚举器分配。
6. UnrealSharp 的通用数组封送路径：数组和标准 `List<T>` 直接索引读取，避免 `ToList()` 产生一整份临时副本；自定义集合、派生 List、延迟枚举仍物化。原生数组初始化/销毁和 ABI 不变。本轮没有为 PAL4 添加插件专用 native API。
7. 新增 `effects-upload-stats` 与 `tick-profile on|dump|off|reset`。后者默认关闭，统计 C# 各阶段 wall time 和特效路径分配量；不是整条 GameThread 的 CPU 计时。

主要实现位于 `Script/Pal4.Frontend/Pal4EffectView.cs`、`Pal4TickProfile.cs`，以及插件 `UnrealArray.cs` / `MarshallingCollection.cs`。Core 的 task 元信息缓存位于 `Pal4EffectDefinition.cs` / `Pal4EffectNodes.cs`。

## Android 采样结果与限制

各轮从 `start-story liu-residence` 进入，再执行 `script-fn func2002`，关闭自动对白，停在第一句。原始文件在 `Saved/Review/RhiFix-20261205/`。以下是对应 CSV 的整段均值，单位 ms：

| 记录 | RHIT | Game | 说明 |
|---|---:|---:|---|
| `020233` | 23.95 | 23.76 | 修复前第一句对白 |
| `020429` | 8.40 | 13.20 | section 复用与固定粒子容量 |
| `022509` | 7.61 | 13.03 | 关闭 Unlit 网格阴影提交 |
| `023818` | 5.82 | 12.53 | 加法节点合批、共用相机基向量 |
| `030518` | 6.41 | 12.65 | 几何数组复用、task 缓存 |
| `031821` | 6.94 | 14.79 | 最新封送优化包，开启 Insights + CSV 同采 |

这些是迭代过程的单次采样，不是控制设备温度、CPU 频率和采集开销后的严格基准。不能据此声称最后一轮带来固定百分比收益或回退。最初用户看到的 40 ms 是实时读数，不能与某次采样均值当作同一指标相除。RHIT 缓冲创建/销毁热点消退和后续时间下降共同支持修复方向有效。

`InteropRun/CSV/Profile(20261205_031008).csv` 中途发生 onPause/onResume，存在约 2.95 秒长帧。该记录的 Game 中位数 5.35 ms **不能代表用户当前看到的约 14 ms**，也不能作为稳定前台性能结论。此前引用它时未充分区分采样条件，现作更正。

随后重新采集 `Insights/CSV/Profile(20261205_031821).csv`：853 帧，10 次前台检查全部为游戏，采集窗口内没有后台/恢复事件。Frame 均值 16.69 ms；Game 均值 14.79、中位数 10.72、P95 24.02 ms；`Exclusive/GameThread/TickActors` 均值 12.01 ms。需要继续拆开 actor Tick 和同步范围，不能将此时的 Game 偏高全部归为等待。

托管 profiler 的较早 360 tick 记录中，特效分配从约 454 KB/tick 降到约 1.22 KB/tick；effects 均值约 3.18 ms，driver total 约 5.17 ms。该记录也横跨后台切换，只用于说明已记录代码路径的分配变化与调查方向，不与前台 Game 数值直接比较。

上述封送优化阶段 APK SHA-256：`6daef2aecfae466eba9d951d87ebe5dd836fdc67fec1433e387784c28747091f`。实际嵌入 PAK 中的托管程序集、布局与材质已核对，设备安装包哈希也匹配。验证明细：`Saved/Review/RhiFix-20261205/PackageVerification/ApkVerification.json`。之后已安装下文的第一批 C# 插桩包。

## Frame Sync 计时口径

本机引擎源码 `Engine/Source/Runtime/Engine/Private/UnrealClient.cpp` 计算 `GGameThreadTime` 时，从两次采样的经过时间扣除 `FThreadIdleStats.Waits`；界面再使用 0.9/0.1 的平滑系数显示。因此 Game 既不等于 C# driver total，也不能简单认为包含所有 Frame Sync 睡眠。

`FFrameEndSync::Sync` 会等待渲染/RHI fence，并且可能处理 GameThread task；同步范围内可以同时存在执行和等待。`GameThreadWaitForTask` 的耗时不能整段作为可消除的空闲时间相减。Insights 要查看其嵌套事件与跨线程关系，再决定是否需调度证据补充。

当前原始记录：`Saved/Review/RhiFix-20261205/Insights/Pal4Insights-20261205-01.utrace`，约 41 MB，启用 `cpu,frame,bookmark,counters,task`。已停止采集；后续解析不需要重启或控制手机。

## Insights 分析结果

本机从同一份 UE 源码构建 `UnrealInsights Win64 Development` 成功，使用其 `-NoUI -AutoQuit -ExecOnAnalysisCompleteCmd=@=...` 原生导出功能解析上述 trace。没有启动 UE 编辑器或 Windows 游戏客户端。导出路径与命令见证据目录的 `export.rsp` / `Analysis.log`。

trace 中包含启动阶段的少量保留事件，不能用 session 的约 595 秒长度作分母。`Insights/analyze.py` 选择实际 Game Frames 内的完整窗口，剔除开头 60 帧和结尾 30 帧，保留进程时间 `[581.170103, 594.319499]` 的 789 帧。结果在 `Insights/TraceSummary.json`：

| 范围 | 平均 ms/帧 | 解释 |
|---|---:|---|
| Game Frame | 16.64 | 整帧经过时间 |
| `Pal4Driver_C` | 11.91 | driver Tick 的 inclusive wall time；中位数 7.66、P95 20.49 ms |
| `Sync_RenderingThread` | 1.83 | 整个 Frame Sync 范围；其中 `GameThreadWaitForTask` 约 1.82 ms/帧 |
| GameThread `InvokeNativeFunctionOutParms` | 2.69 | 通用 native 调用范围，共约 214 次/帧；已包含在 driver 等上层范围内，不可再相加 |
| RHI `STAT_OpenGLSwapBuffersTime` | 9.49 | 呈现/帧节奏相关范围，不能当作 9.49 ms 的纯 CPU 工作 |
| RHI `WorldTick` | 2.20 | 世界更新命令范围，包含动态缓冲更新等工作；仍需 finer scope / CPU 采样分解 |
| RHI `MobileBasePass` | 2.11 | 场景基础绘制提交范围 |
| RenderThread `SceneRender` | 4.90 | 渲染范围的 wall time，包含其子项；不是独立可相加预算 |

**结论：本次 Game 的主要长范围在 driver Tick 中，Frame Sync 不是约 14 ms 的主要来源。** 引擎的普通 Game 指标本身还扣除了已记录 idle；不能再从 Game 14.79 ms 中直接减去 1.83 ms，认为剩下的是精确 CPU 时间。Insights 的 scope 是 wall time，可能包含调度抢占、未细分托管运行时与原生调用，不能把 driver 11.91 ms 全部归因于 C# 业务计算。

RHI 更新仍有约 803 次/帧 `RHIUnlockBuffer_Memcpy`，但该范围累计只有约 0.41 ms/帧。次数说明动态流更新仍频繁，不足以证明 memcpy 本身是最大的热点。后续应同时看上传相关的驱动成本与 BasePass 提交，不能只为减少这个计数而改动渲染架构。

该 trace 未启用运行期 `ThreadIdleScope`、上下文切换或托管内部逐阶段事件，因此不足以精确拆出全部 CPU busy、抢占、Mono GC/JIT 和每类网格上传。日志有两项 timer metadata 去重提示（Frame、UpdateGPUScene）；这里没有依赖它们的格式化元数据作业务归因。下次采集可增加 `ThreadIdleScope`，并使用插件已有的通用 `Profiler.TraceScope` 给 driver 子阶段打点，不需要再增加 native 游戏专用接口。

建议下一轮顺序：先为 simulation、effects build/submit、人物骨骼采样与上传建立可区分的托管 scope；在同一份包中短时交替采集 trace 开/关，确认采集开销；再基于耗时最高的路径继续优化 Game。RHIT 并行核查动态上传和基础绘制，保持画面、粒子数量与正常帧节奏不变。暂不通过关闭 VSync/Swappy 或改变 `r.GTSyncType` 来把等待移到其他线程。

## 第一批 C# 插桩与设备结论

用户要求分批推进，本批只在 C# 增加四种命名区间：`PAL4.Tick`、`PAL4.Entities.Update`、`PAL4.Effects.Update`、`PAL4.Leader.Update`。没有增加顶点/骨骼/单个角色级别的细粒度事件，也没有改动 gameplay 算法或 native 代码。复用插件已经存在的 `Profiler.TraceScope`。

独立开关沿用 `tick-profile` 命令：

- `trace-on` / `trace-off`：仅控制 Insights scope，不启用 Stopwatch/分配统计。
- `on`：原有 Stopwatch/分配统计；可与 trace 独立启用。
- `off`：两种收集均关闭；`dump` 包含 `enabled` 和 `traceEnabled`。
- 默认均关闭。关闭路径是托管空 scope，不编码名称、不分配、不调用 native。作用域各自捕获开启状态，因此 Tick 内开关变化也能正确配对；异常路径用 `using` 关闭。

Editor/Android 托管编译和完整 Android 打包通过。临时独立检查使用实际 `Pal4TickProfile.cs` 与 SDK `Profiler.cs`、测试用回调 shim，验证关闭路径零分配/零 native 调用、嵌套 LIFO、异常关闭、Tick 内开关切换及两个开关互不干扰，共 8 项通过。随后设备 trace 中四种事件真实出现并配对，验证了实际 native binder；不把 shim 检查当作设备集成测试。

本批 APK SHA-256：`cd925e54c54666c46faa8c5573877eb3ef21fbac0acfb3751634a388fb8b4405`，247,233,104 字节；签名沿用原包。真实 PAK 内已核对全部四个标签、程序集哈希、布局、材质和依赖；实际安装 APK 哈希匹配。安装前备份 PAL4 存档，8 个手动槽的内容安装/采样前后均未改变；自动槽因测试入口更新，原文件保存在本批证据的 `BeforeSaves`。

使用相同柳府第一句对白，保持手动对话，采集前关闭 Stopwatch。trace 开启 `cpu,gpu,frame,bookmark,counters,task,ThreadIdleScope`，原始文件 `TraceBatch1/DeviceRun/Pal4TraceBatch1.utrace`。首尾各去掉 30 个完整的 `PAL4.Tick`，对剩余 **660 个同批 tick** 统计：

| 区间 | 平均 ms/tick | 占 driver 范围 |
|---|---:|---:|
| `PAL4.Tick` | 10.684 | 100% |
| `PAL4.Effects.Update` | 6.333 | 59.3% |
| `PAL4.Entities.Update` | 2.816 | 26.4% |
| `PAL4.Leader.Update` | 1.367 | 12.8% |
| driver 内其余部分 | 0.167 | 1.6% |

这些子区间互不重叠，且本次每个区间都记录 660 次。人物采样有原有的 30 Hz 限制，Entities/Leader 中位数很低、部分帧集中执行，不能用某个快帧代替平均成本。该窗口内 driver 中没有记录到 `FScopeIdle`，但这些仍是 wall time，不能由此排除 OS 抢占或无显式 idle scope 的等待。

`InvokeNativeFunctionOutParms` 在这些 tick 中合计约 2.55 ms/tick，包含在上述各区间内，不能另加，也不能视为纯跨语言开销。**下一批优先只拆特效计算与提交**，再决定优化哪条路径；人物骨骼/上传留到其后，保持小批次。继续在 C# 优化 gameplay，native 只提供通用基础能力。

同包短时 CSV 对照为：A1 trace 关闭 Game 12.92 ms、B trace 开启 Game 13.27 ms、A2 trace 关闭 Game 14.26 ms。三段前台检查均通过，但 A2 出现额外 `stat StreamingDetails` 命令，而且 CPU 频率在变化，不能把三段差值当作插桩开销百分比。B 的 GPU 总时间约 10.12 ms；其含义见下一节。分析脚本排除 CSV 尾部元数据行，不能将其当成短帧。

本批证据位于 `Saved/Review/RhiFix-20261205/TraceBatch1/`，关键结果为 `DeviceRun/ScopeSummary.json`、`CsvSummary.json`、`Analysis.log`、`PackageVerification/ApkVerification.json`、`SaveVerification.json`。采集结束后已关闭 trace 和两种 profiler；没有推进对白，没有启动 Windows 编辑器，未提交/推送。

## Android GPU 约 10 ms：已确认的统计限制与推进方案

设备为 Adreno 830、OpenGL ES 3.2。尽管驱动报告 `GL_EXT_disjoint_timer_query`，本机引擎 `OpenGLDrv/Private/Android/AndroidOpenGL.h` 的 `SupportsTimestampQueries()` 和 `SupportsDisjointTimeQueries()` 均硬编码返回 false。启动日志对应 `OpenGL RHI profiler not supported`。本次确已启用 `Gpu` trace 通道，Insights 仍报告 **1 queue、0 GPU timers**，导出的 `GpuStats.csv` 只有表头；不能伪造逐 pass 结果。

总 GPU 时间的实际路径是：`FAndroidOpenGLFramePacer::SwappyPostWaitCallback` 接收 `gpu_time_ns` → `RHISetExternalGPUTime` → GPU profiler frame time。随引擎附带的 Swappy 源码进一步显示，OpenGL 的 `getPrevFrameGpuTime()` 返回 `EGL::getFencePendingTime()`，即辅助线程在 `eglClientWaitSyncKHR` 上测得的经过时间。它是 GPU 完成 fence 的估计，并非硬件逐 pass 时间戳之和；不能把接近 10 ms 直接当作 shader 一直执行了 10 ms，也不能仅凭此宣布 GPU 没有问题。

本轮 `perfetto --query` 只发现 `android.gpu.memory`，未发现 GPU renderstage/counter 数据源。此项只能说明当前列出的采集入口不足，不能断言芯片或所有厂商工具均不支持。

随后按用户决定改走 **Vulkan Mobile 唯一后端**，不再推进修改 GLES 引擎。项目配置已为 `bBuildForES31=false`、`bSupportsVulkan=true`、`bSupportsVulkanSM5=false`；实际包已核对只有 Vulkan shader archive，设备启动日志确认 `Vulkan_ES31` 与 `Android_Adreno8xx_Vulkan`。没有修改 UE 或 UnrealSharp C++。

Vulkan 采集使用已有的 `r.Android.SupportsTimestampQueries` 能力开关。直接放入 Engine ini 的尝试因优先级低于默认 `SetByDeviceProfile` 而被忽略，首份 Vulkan trace 仍为 0 timer。这一记录不能用作成功证据。随后在本机临时 `UECommandLine.txt` 中用 `-ForceDPCVars=r.Android.SupportsTimestampQueries=1` 在 RHI 初始化前启用，已记录 **52 个 GPU timer**。设备报告 graphics/compute 时间戳能力、48 位计数与约 52.083 ns period。

采集通道已经接通，但首份记录中途切后台；另取稳定前台的短记录仍出现时间戳交错/倒序警告，最大误差约 2.55 ms。因此暂不把导出的 TAA、阴影和呈现等单项数值作为可信成本结论，也不能用它们直接解释 GLES 的 10 ms。原始数据在 `VulkanBatch2/GpuRun` 与 `GpuShort`。

后续采集要检查当前连接归属、清理遗留 channel、避开前后台和锁屏，再核实队列时间戳/校准。诊断开关与临时启动文件只用于测试，不写入正式项目默认设置。GPU 性能结论须带实际后端、分辨率、频率/温度和采集开销。

## 固定特效材质化

用户建议从实现方式减少固定规律的逐帧计算和上传。本轮先实现 additive billboard 的固定缩放/颜色轨道，保留 C# 实例和生命周期管理，未实施视锥剔除，也未搬 gameplay 到 native。

Windows 离屏同一现场有 73 个节点进入 GPU 路径，固定时刻的 CPU/GPU 画面对照与重复截图噪声相当；同包交替采样的网格更新约从 186 降到 137 次/tick。手机仍待解锁后的实际验证，不能将桌面耗时当作 Android 收益。完整实现、验证边界与后续项见 [固定特效材质化记录](PAL4_EFFECT_MATERIAL_ANIMATION_2026-12-05.md)。

## 验证与后续

- Core 实际数据回归 135 项通过；独立封送 helper 检查 7 项通过；Editor 发布和 Android 打包通过。封送测试覆盖数组/List 复用、延迟枚举、自定义/派生集合快照及空数组分配。
- 第一批 Insights 已定位 driver 内特效约 59%、场景人物约 26%、主角约 13%；下一批只拆特效计算/提交，继续保留 wall time 与 CPU busy 的区别。
- 青鸾峰等地图验证通用效果。缓冲复用和封送优化可被其他场景复用，收益取决于其动态几何负载；本轮数据不能代替其他地图回归。
- 紫雾颜色/天气入口 ABI、人物偶发不可见和剧情站位另列待办。按用户要求暂不将它们与本轮性能修复混在一起。

## Windows 同剧情现场补测

在保留的 `M04.func2002` 第一段对白中开启 `stat unit`，两次界面采样的 RHIT 为 9.34 / 8.26 ms，GPU 为 1.66 / 1.57 ms，Game 约 24 ms。当前 Windows PIE 没有复现到用户手机上观察的接近 40 ms 峰值；这些是两次实时读数，不是长期分位统计，也不能直接当作两个平台等负载的比较。

截图与当时前后业务状态保存在 `Saved/Review/LiuFirstMeeting-20261205/WinRhIT-01.png`、`WinRhIT-02.png`、`WinRhiReadOnlyCheck.json`。该次取样前后均为 `dialogs=1`、`autoDialogue=False`、fault/abort 为 0；取样没有发送 advance、停止 PIE 或热重载。之后的编辑器退出是用户另行要求，不属于该次只读采样。
