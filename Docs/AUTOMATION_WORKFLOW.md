# 自动化入口、脚本清单与完善方向

[Android DLL / JSON 快速更新、验证和回滚](ANDROID_UFS_PATCH.md)

梳理日期：2026-12-05，基于 `pal4` 工作树。本页作为跨游戏的流程入口；PAL3 命令细节仍见 [DIAGNOSTICS](DIAGNOSTICS.md#7-pal3-剧情与场景自动化)，PAL4 场景与命令见 [PAL4 开发入口](PAL4/README.md)，画面对照见[地图精修方法](MAP_REFINEMENT_WORKFLOW.md)。历史研究文档和 `Saved/Review/` 中的临时脚本用于查证，不自动视为当前推荐入口。

本文区分现有入口与待实施方向；后续 review 已补上 Windows 编辑器及 commandlet 的启动冲突保护，其他未实施能力仍不能当作现有能力使用。

## 1. 推荐执行顺序

`确认版本与现场 → 纯逻辑检查 → 串行构建/发布 → 启动或连接测试实例 → 游戏命令回归 → 实际产物核对 → 安装与设备验收 → 恢复用户现场`

每一步分别记录结果。特别是以下四个层次不能互相代替：

| 层次 | 当前做法 | 不能证明的内容 |
|---|---|---|
| 逻辑/格式 | PAL4 核心检查、CLI、托管打包计划测试 | UE 绘制、真实输入、音视频和设备性能 |
| 运行时行为 | RC 或带响应的文件命令；检查状态、触发、控制恢复 | 所有画面细节与平台表现 |
| 发布产物 | 构建退出码、程序集/布局哈希、PAK/IoStore 资源、签名 | 真机已经显示正确或性能达标 |
| 目标设备 | 安装身份、启动日志、地图画面、操作与性能采样 | 未覆盖地图或其他平台已通过 |

## 2. 当前入口清单

### 构建、发布和纯逻辑检查

| 入口 | 职责 | 使用边界 |
|---|---|---|
| [`BuildAndroid.bat`](../BuildAndroid.bat) | Win64 Game glue → Android 托管发布 → Editor 前置 → Android 原生 → cook/pak/stage/archive/Gradle | 本轮实际成功的 Android 主入口；关闭测试编辑器后串行执行。`--skip-editor` 不是冷工作树的通用捷径 |
| [`CopyGameDataToMobile.sh`](../CopyGameDataToMobile.sh) / [`CopyGameDataToMobile.bat`](../CopyGameDataToMobile.bat) | 统一数据复制入口。省略平台或指定 `both` 时逐台复制。平台可选 `android`、`ios`、`both`，游戏可选 `all`、`pal3`、`pal3a`、`pal4` | 两个平台均跳过目标大小一致的文件。自动模式会跳过缺少设备或工具的平台。iOS 要求设备已配对并解锁，Windows 还需 Python、pymobiledevice3 和 Apple Mobile Device Support |
| [`CopyGameDataToAndroid.bat`](../CopyGameDataToAndroid.bat) | 兼容入口，转发到 `CopyGameDataToMobile.bat android`；实际逻辑在 `tools/CopyGameDataToAndroid.ps1` | 相同相对路径且大小相同即跳过；支持 `all/pal3/pal3a/pal4`、`-DryRun` 和 `-Serial`，不授予存储权限或删除额外文件 |
| [`CopyGameDataToIOS.sh`](../CopyGameDataToIOS.sh) / [`CopyGameDataToIOS.bat`](../CopyGameDataToIOS.bat) | 兼容入口，转发到 `CopyGameDataToMobile ios`。两个入口共享 `tools/CopyGameDataToIOS.py` 中的传输逻辑 | 复制到应用 Documents 目录，跳过大小一致的文件。要求设备已配对并解锁，Windows 还需 Python、pymobiledevice3 和 Apple Mobile Device Support |
| [`tools/PackageGame.ps1`](../tools/PackageGame.ps1) | 参数化目标平台、配置、架构及 archive 的包装入口 | 声明支持的平台不等于都在本轮验证；其 `BuildCookRun -Build` 路径与 Android bat 的预构建/`-NoCompile` 不同，不能随意互换 |
| [`ModulePublisher`](../tools/ManagedModules/Program.cs) | 普通 UnrealSharp 方案发布及启动布局验证 | `--verify` 只检查既有布局，不能证明配置、架构、后端或 APK 中的文件正确；当前没有旧工具使用过的 `--output-root` 参数 |
| [`ManagedModules.Tests`](../tools/ManagedModules/Tests/ManagedModules.Tests.csproj) | 托管构建计划、元数据等检查 | 当前工程引用插件托管绑定，干净 CI 需先满足依赖，不能假设只 checkout 就可跑 |
| [`Pal4Tests`](../tools/Pal4Tests/Pal4Tests.csproj) | VM、格式、存档、特效、队伍及数学回归 | 有/无原版数据的覆盖范围不同；输出实际检查数 |
| [`Pal4.Cli`](../Script/Pal4.Cli/Program.cs) | `verify/smoke/play/story` 和资源、脚本探针 | `dotnet run` 必须加 `--no-launch-profile`，避免本机 IDE 的 Executable profile 意外启动编辑器；参数以当前 usage 为准 |
| [`pal4_client.py`](../tools/pal4_client.py) / [`pal4_scenario.py`](../tools/pal4_scenario.py) | 独立 client 发送业务命令、等待与断言；游戏/CLI 是 server | 沿用 PAL3 的会话目录、GUID 请求/响应文件协议，支持本地与 adb；PAL4 的流程按串行执行。Android 包已安装，文件协议尚未真机端到端验收 |
| [`pal4_checkpoints.py`](../tools/pal4_checkpoints.py) | 原存档元数据、连续流程快照合并与逐点 init 验证 | 会替换 CLI 会话；拒绝批量修改真实 UE/设备现场；输出目录由调用者确认后更新资源 |
| [`test_pal4_verify.py`](../Script/Tools/test_pal4_verify.py) | 验证器拒绝错误返回、锁定、加载、abort 等失败路径 | 不需要启动 UE，不是地图玩法验收 |
| [`test_editor_host_cleanup.py`](../tools/tests/test_editor_host_cleanup.py) | 编辑器回归清理路径的隔离检查 | 不等于所有脚本都有会话/存档保护 |

Android 的示例命令：

```powershell
# 已确认没有测试编辑器/UAT 在运行时执行。
.\BuildAndroid.bat Development
```

bat 本身没有覆盖整个项目工作流的统一锁。调用者仍需做进程与共享输出检查；本轮包装命令通过额外检查实现了这一点，不应写成 bat 已自动保证所有并发安全。

Editor 的 ModulePublisher 先在独立 Intermediate/ManagedPublisher/Editor 目录发布，验证用户清单后复制程序集及运行依赖，并按 GlueCode.LoadOrder 保留 SDK 生成的 Glue，避免 MSBuild 清理共享 Binaries 时删掉它们。这不提供跨构建进程的锁，构建仍需串行。Pal4.Cli 使用 SDK 的 IsEditorOnly 标记，不进入移动端启动清单。

### 编辑器宿主与 PAL3/PAL3A 游戏回归

| 入口 | 职责 | 使用边界 |
|---|---|---|
| [`check-editor-game-host.py`](../tools/check-editor-game-host.py) / [`CheckEditorHost.ps1`](../tools/ManagedModules/CheckEditorHost.ps1) | 普通启动、游戏选择、GC、场景、存读档；可选热重载 | 当前只接受 `pal3/pal3a`；会启动新编辑器，热重载模式会临时改 C# 源码。`-UserDir` 不能隔离托管构建输出，不在用户保留的 PIE 旁运行 |
| [`pal3-play.ps1`](../tools/pal3-play.ps1) | RC 与本地文件通道客户端，含状态条件 `wait` | 不负责启动/打包；RC 需要当前活动对象路径，文件通道需启动前启用并取得会话目录 |
| [`pal3-check-opening-animation.ps1`](../tools/pal3-check-opening-animation.ps1) | 景天/雪见开场动画指纹、位移与朝向 | PAL3 专用现场，不推广为 PAL3A/PAL4 用例 |
| [`pal3-check-dialogue-choice.ps1`](../tools/pal3-check-dialogue-choice.ps1) | 竹筏原版触发、选择拒绝与双向场景往返 | 会改变剧情现场；运行前保护存档和当前会话 |
| [`pal3-check-save-roundtrip.ps1`](../tools/pal3-check-save-roundtrip.ps1) | 空槽保存、跨图、读回并核对状态 | 显式要求空槽，但会创建测试存档；不要当作自动清理全部现场的工具 |

PAL3 的 `wait` 比只 sleep 更适合连续流程：可按状态、地图、地块、脚本、动作和对白等待。短动作仍可能被轮询漏掉，后续需事件记录补足，不能单靠缩短 sleep 保证覆盖。

### PAL4 的场景验证

| 入口 | 覆盖 | 进程行为 |
|---|---|---|
| [`verify_pal4_decisions.py`](../Script/Tools/verify_pal4_decisions.py) | 真实剧情选择、默认项、过期请求、分页、确认与提示 | 只连接已有编辑器；要求起初无 PIE；启动并停止自己的 PIE |
| [`verify_pal4_gate_directions.py`](../Script/Tools/verify_pal4_gate_directions.py) | 8 门三轴朝向、A/C 样本、中央轨道、网格指纹和传送恢复 | 同上；本体未统一备份自动存档 |
| [`verify_pal4_party_and_lanterns.py`](../Script/Tools/verify_pal4_party_and_lanterns.py) | 四主角槽位、灯笼模型、天气与切图复用 | 同上；已有自动槽备份/恢复，但清理失败与原异常仍需统一处理 |
| [`verify_pal4_jump.py`](../Script/Tools/verify_pal4_jump.py) | 双向跳跃、位置与控制恢复 | 通过 `pal4_verify.connect_or_launch` 优先连接；Windows 检测到已有 `UnrealEditor.exe` 或 `UnrealEditor-Cmd.exe` 而 RC 不通时拒绝另开 |
| [`verify_pal4_effects.py`](../Script/Tools/verify_pal4_effects.py) | 洞内/柳府环境效果与特效状态 | 同上 |
| [`verify_pal4_night_gate.py`](../Script/Tools/verify_pal4_night_gate.py) | 调试昼夜、原版夜间/传送函数和摇杆恢复 | 同上；含固定采样等待，不能当作通用剧情 runner |
| [`pal4_verify.py`](../Script/Tools/pal4_verify.py) | 连接/启动保护、业务返回值、健康状态、结果文件 | 只是部分共享能力；RC 调用、等待、截图和保存现场仍在多处重复 |

PAL4 已有独立进程 runner、93 步前段用例和 981 步从 NewGame 到琼华结局的完整脚本流程，详见 [命令通道与边界](PAL4/PAL4_CLI_AUTOMATION_2026-12-05.md)。完整流程跳过战斗、仅转码视频，显式记录空间/机关快进与余额测试桩。现有 RC 场景验证尚未全部迁移；不同旧脚本的输出路径、异常记录、存档保护和清理能力仍不一致，只能按各脚本明确覆盖的范围判定。

### Android 与临时诊断

| 入口 | 定位 | 限制 |
|---|---|---|
| [`check-android-managed-host.py`](../tools/check-android-managed-host.py) | PAL3/PAL3A 文件命令回归；GC、场景、存档与偏好恢复 | 当前循环只含两款游戏，不覆盖 PAL4。会 force-stop、清 logcat 并重启，不在用户正测试的现场直接运行 |
| `Saved/Review/AndroidDevice-20261204/phone_cmd.py` | 本机 PAL4 Android 的游戏命令广播探针 | 固定本机设备/包名；广播日志只确认分发，不能取得游戏返回值。不是通用受维护客户端 |
| `Saved/Review/AndroidLiuNight-20261205-010715/verify_apk.py` | 本轮实际 APK 的 PAK/DLL/布局和 IoStore 材质比对 | 已验证的本机样例，尚未参数化并移入通用工具 |
| `Saved/Review/AndroidInstall-20261205-011450/` | 该阶段包安装身份、7 份存档哈希和启动记录 | 一次执行的证据，不是新的安装命令入口 |
| [`ue_remote.py`](../Script/Tools/ue_remote.py) | 通用 RC 手动查询/调用客户端 | 固定默认端口、返回原始响应；成功发出请求不等于业务成功 |
| [`shot_pal4_menu.py`](../Script/Tools/shot_pal4_menu.py)、[`diag_pal4_newgame.py`](../Script/Tools/diag_pal4_newgame.py)、[`diag_pal4_scene_loading.py`](../Script/Tools/diag_pal4_scene_loading.py) | 早期 Mac 现场截图/排障 | 直接 `Popen` 新编辑器，带本机默认路径及 POSIX 清理代码；先视为历史诊断，不作为有用户编辑器时的默认入口 |
| [`step_driver.py`](../Script/Tools/step_driver.py) | 早期开场脚本偏移与截图探针 | 依赖本机临时 `cap_ue.ps1` 和固定里程碑，只适合追溯该次调查 |

`make_*` 材质/地图脚本属于资产生成；`pal4_button_art.py` 属于 UI 素材生成；它们会修改资源，不应混入只读回归。`unity_mcp.py` 属于参考工程连接工具，不能替代 UE 游戏回归。

## 3. 通道、状态与结果如何判定

现有编辑器场景探针继续用 RC。PAL3/PAL3A、GameHost 与 CLI 共用 `FileCommandServer`，沿用原 PAL3 文件协议：根目录 `session.json`，会话子目录 `<GUID>.request.json` / `<GUID>.response.json` 与 `stopped.json`。旧 `pal3-play.ps1` 保持兼容。PAL4 client 通过同一协议发送其专用命令；各游戏的参数和返回状态仍由业务模块定义。已移除 PAL4 最初的固定邮箱及递增序号机制，不保留双协议。Android 更新后的共用实现尚未随新包部署验收。

| 信号 | 能确认什么 |
|---|---|
| HTTP 200 / 广播分发成功 | 传输或路由成功；仍需读取业务返回 |
| 命令返回 ok | 操作已受理；异步加载、移动、读档仍需后续状态 |
| VM fault/abort 为 0 | 未触发这些错误；不保证无 stub、ABI 正确或效果已创建 |
| 实例数、年龄、可见标志 | 对应一层状态；不保证有正确网格、材质或像素 |
| 非零退出码、passed=false | 测试失败；不能因已有截图或部分 Results 就忽略 |
| passed=true | 只表示该脚本已写明的断言通过，不能自动扩大平台与场景范围 |

新增回归除 fault/abort 外，还应检查**非预期 stub、宿主参数消耗和函数退出时的栈异常**。柳府初始化给天气调用传入 9，而当前宿主识别与参数数目有矛盾；此前仅检查零 fault 和强制夜间的效果，未覆盖真正入口。这类问题可能被函数切换时的 operand stack rebase 掩盖，需作为单独的 ABI/语义用例。

## 4. 运行前后必须保护的现场

运行前记录当前编辑器、PIE、构建、设备进程和脚本的归属；明确脚本是 attach 还是 launch。保护用户存档、游戏选择、配置和被热重载测试改写的源码。独立 Saved/UserDir 可以隔离部分文件，但不能自动隔离源文件、生成 glue、Binaries 或 UAT。

运行后分别记录测试结果与清理结果。恢复失败不得覆盖原始异常，也不能把恢复失败写成通过。恢复源码前核对它仍是测试修改的版本，避免覆盖用户期间的新编辑；设备安装使用 `-r` 保留数据，签名冲突时不自动卸载。

用户要求“保留剧情现场”时，关闭自动对话后触发并停止推进，不发送 advance，不停止其 PIE，不运行会改源码/重启编辑器或设备的测试。本轮 Windows 初遇柳梦璃曾按此模式保护；之后用户另行要求退出编辑器，已执行退出，不能再假设该进程仍在运行。

## 5. 完善方向与实施顺序

| 优先级 | 工作 | 当前依据 | 完成标准 |
|---|---|---|---|
| P1 | 统一运行会话与清理保护 | 新旧脚本的 attach/launch、保存现场和退出行为分散；部分脚本无已有编辑器保护 | 显式 attach/launch、归属校验、共享输出锁、备份/恢复上下文；失败和清理失败都能追溯 |
| P1 | 补齐结果与失败诊断 | 部分工具只在成功时写结果；有的 finally 输出部分结果；清理异常可能遮住原异常 | 统一 passed/error/cleanupError、game/platform/scenario、版本、时间、断言、最后状态和产物；进程退出码与记录一致 |
| P1 | Android 共用文件通道部署与验收 | 已沿用 PAL3 协议、提取共用 server 和 UE 文件 API 适配器；手机仍是此前 APK | 新包启用后复验旧 PAL3 客户端与 PAL4 命令、截止时间、请求清理和加载状态；不重启需保留的测试现场 |
| P1 | 正常入口、旧存档与 ABI 回归 | 强制状态能看到效果，不代表初始化/读档能创建 | 同时覆盖正常剧情、剧情点、旧存档与新存档；拒绝非预期 stub/rebase；状态、实例和画面对上 |
| P1 | 把实际包核验固化 | Publisher 验证 staging；APK 内真实内容核验仍在 Saved 临时脚本 | 可参数化核对真实 PAK/IoStore、DLL/布局哈希、依赖、签名、版本和安装身份；有失败注入用例 |
| P2 | 收拢重复客户端与等待/截图逻辑 | 多份 PAL4 脚本复制 call/wait/screenshot，PAL3 和 Host 响应包装不同 | 共享 transport、进程/现场管理；游戏适配器保留各自状态和命令语义，不造一个含大量游戏 switch 的巨型客户端 |
| P2 | 扩展声明式 scenario | PAL4 已固化主线前段独立 client 用例；仍有显式测试捷径，旧 RC 用例未收拢 | 优先以少量人工路点替换空间瞬移；区分真实交互、缺失机关和捷径；沿用正常 C# 移动，不模拟原始输入 |
| P2 | 画面与性能基准 | 单帧截图/年龄变化不足以判定动态外观；没有受维护的设备性能回归入口 | 固定相机与采样条件，记录粒子/顶点/网格重建、帧时间与设备信息；分别判视觉和性能，保存同负载前后记录 |
| P2 | 区分正式工具与一次性探针 | 有依赖本机绝对路径、临时脚本和旧模块清单的工具 | 参数化仍有价值的探针，历史入口标明用途/限制；确认没有引用后再迁移或删除 |
| P3 | 持续集成与覆盖矩阵 | 主仓库当前无 `.github` 工作流；插件 CI 不是项目 CI | 先接不需原版数据的检查，再用有数据和 UE 前置的受控 runner；分别统计游戏、入口、平台、视觉和性能覆盖 |

建议先完成前五项的可靠性基础，再扩展 scenario 和批量地图覆盖。暂不设计分布式调度或在 UnrealSharp 内增加游戏测试框架。

## 6. 后续文档与工具归属

- 本页：维护推荐入口、运行顺序、限制和改进优先级。
- `DIAGNOSTICS.md`：维护 PAL3/PAL3A 命令参数、诊断指标和手动调用方式。
- `PAL4/README.md`：维护 PAL4 命令和地图入口，链接具体用例。
- `MAP_REFINEMENT_WORKFLOW.md` 与逐图模板：维护视觉/剧情精修方法和证据要求。
- `Script/Tools/`：保留编辑器资产工具、RC 场景验证；后续按职责提取共享部分。
- `tools/`：构建、发布、设备、跨游戏会话管理与独立测试。
- `Saved/Review/`：执行产物与原版数据相关证据；不能成为文档中未说明依赖的永久工具来源。

现有脚本不在本轮移动，避免改路径造成额外回归。后续迁移每个入口时，先提供等价参数与结果，再更新文档引用和调用者。

初次梳理时自检：5 项 PAL4 验证器失败路径检查、5 项编辑器清理检查通过；27 份 Python 脚本语法解析和 6 份 PowerShell 脚本语法检查通过。清理测试原有 POSIX mock 缺少 `os.name`，已补足该测试夹具，未修改生产清理逻辑；这些测试不覆盖真实 Windows 强制退出。新方法、模板和流程文档的本地链接/代码围栏及 `git diff --check` 通过。没有为盘点启动另一场编辑器回归或重启手机现场。

## 7. Android Unreal Insights 采集与离线导出

柳府性能记录已验证可从现有 Development APK 动态开启 CPU trace，不需要重新打包或启动编辑器。步骤：

1. 核对实际安装包身份、当前剧情/相机、自动对白及前台 Activity。采集只附加到现有进程，不重启、不推进剧情。
2. 经现有游戏控制台广播执行 `Trace.Status`，确认没有覆盖另一项正在进行的采集；再执行 `Trace.File <Saved绝对路径>/Profiling/<唯一名称>.utrace cpu,frame,bookmark,counters,task`。需分析 idle 时再增加 `ThreadIdleScope`；不默认启用内存全量追踪。
3. 短时录制，记录开始/结束日志和前台检查。CSV 可以辅助核对 `GameThreadTime` 与 CriticalPath，但同采开销要单独说明。不要关闭 VSync 或帧节奏去制造更好读数。
4. 在 finally 中停止自己开启的 CSV/Trace，读取“Tracing stopped”日志并拉取确切文件。广播成功不等于采集成功；还要核对文件非空、时间范围和 Insights 解析结果。
5. 在主机使用匹配版本的 `UnrealInsights -OpenTraceFile=<文件> -NoUI -AutoQuit -ExecOnAnalysisCompleteCmd=@=<response文件>`。response 文件可包含 `TimingInsights.ExportThreads`、`ExportTimers`、`ExportTimingEvents`、`ExportTimerStatistics`，避免依赖 UI 截图读取时间。
6. 导出事件时保留 `ThreadId,ThreadName,TimerId,TimerName,StartTime,EndTime,Duration,Depth`。以实际 Game Frames 选择稳定窗口，去掉连接、停止和前后台切换。session 可能带启动保留事件，不能将 session 总长当作有效采集时长。
7. 标注 inclusive/exclusive、wall time 与 CPU 采样的区别。相同名称的不同 timer 可能重叠，不可直接累加；父子范围也不能相加。Frame Sync 可能处理 task，SwapBuffers 可能等待呈现，不能一概视为业务运算。

本轮临时采集/解析脚本、原始 trace、response 文件和导出 CSV 位于 `Saved/Review/RhiFix-20261205/Insights/`，尚未作为可移植工具收拢进 `tools/`。其 `capture.py` 中的本机路径/序列号与固定 trace 文件名需要参数化，正式工具还应补上命令错误判定、截止时间和只停止本次采集的归属保护。已获得的结论见 [PAL4 Android 性能记录](PAL4/PAL4_ANDROID_RHI_2026-12-05.md)。

### Android Mono 托管调用栈

需要 Android 非 Shipping Mono 包，包含 UnrealSharp 的 `-MonoProfile` 入口与 `libmono-component-diagnostics_tracing.so`。主机安装 Android platform-tools 和 .NET 10 诊断工具。以下示例使用项目私有工具目录。

```powershell
dotnet tool install dotnet-dsrouter --tool-path Saved/MonoTools --version 10.0.750501
dotnet tool install dotnet-trace --tool-path Saved/MonoTools --version 10.0.750501
adb devices -l
python tools/mono-profile.py --serial <设备序列号> --tools Saved/MonoTools --seconds 60 --automation
```

[采集脚本](../tools/mono-profile.py) 从已停止的应用开始，遇到现有游戏进程会退出。采集中可手动操作，或指定 `--automation` 后从另一个终端使用 GameHost 命令。时间到后采集脚本会停止本次启动的进程，移除临时端口文件和本次 adb reverse 映射。先保存游戏，不要在真实游玩过程中运行。基线和复测都要检查 Saved/Paks，记录包版本和同一场景的开始与结束条件。

- 默认输出到 `Saved/MonoProfiles/<时间>`。保留 `mono.nettrace`、`inclusive.txt`、`exclusive.txt`、`mono.speedscope.json` 和 `router.log`。默认采集配置为 `dotnet-sampled-thread-time,dotnet-common`。可用 `dotnet-trace list-profiles` 查看本机可用配置。采样会扰动执行时间，特别是频繁访问文件系统时。性能对比另跑关闭采样的相同路线。
- 先用 inclusive 热点找上层调用链，再看 exclusive 排名和 Speedscope 时间线。采样占比按经过时间估计，包含阻塞，父子占比不能相加。普通方法的精确次数、峰值和耗时需要单独计时或通过 Unreal Insights 事件统计。异常事件计数包含被捕获的异常。
- 标准 [EventPipe](https://learn.microsoft.com/en-us/dotnet/core/diagnostics/eventpipe) 诊断通道只用于可信设备。脚本启动主机回环上的 [dotnet-dsrouter](https://learn.microsoft.com/en-us/dotnet/core/diagnostics/dotnet-dsrouter)，通过 adb reverse 转发给 [dotnet-trace](https://learn.microsoft.com/en-us/dotnet/core/diagnostics/dotnet-trace)。宿主只在启动参数和应用 Saved/Profiling/MonoProfile.port 同时存在时设置 `DOTNET_DiagnosticPorts`，使用 connect、nosuspend。手机不监听端口，不修改系统属性。
- 若拔线或主机被强制终止，确认旧会话已结束后检查对应设备的 `adb reverse --list` 和端口文件，按 `router.log` 中的端口仅清理该次映射及文件。采集文件可能包含路径、方法名和异常信息，分享前检查内容。

## 待办：手机进程的托管远程状态读取

2026-12-05 按用户要求先记录研究，不继续接调试器，优先处理性能。目标是通过托管调试或 C# 运行时查询 API 读取手机进程对象，不使用 native debugger。

- Rider MCP 有托管表达式、变量和对象树读取工具，但其 `xdebug_attach_to_process` 明确只接受 IDE 所在机器的 PID，不能把手机 PID 当成本机 PID 附加。当前未验证远程 Mono 会话的接入。
- 本机 Rider 带 `Mono.Debugger.Soft.dll`，Android Mono SDK 中有 debugger 组件文件；这些文件存在不证明当前 APK 已初始化调试代理。
- `DefaultUnrealSharp.ini` 有旧的 `bEnableMonoDebugger=False`、`MonoDebuggerPort=56000`、`bMonoPerformanceMode=True` 配置及 `-MonoDebug` 说明。本轮当前插件源码搜索未找到对应调试代理初始化路径，后续必须核实实际启动链和监听状态，不能直接把旧注释当成当前能力。
- 非暂停式状态采集可沿已有 C# 游戏命令扩展有返回值的文件通道，游戏线程读取后返回结构化 JSON，adb 只承担传输。PAL4 目前的广播探针只有分发回执，仍无法等价替代对象读取 API。
- 后续查询重点：脚本显隐/当前函数与指令、玩家/队友槽位与坐标、Actor/Component 隐藏状态、模型及动画、网格 section/顶点数、bounds 和相机。分别区分逻辑隐藏、未提交、裁剪和遮挡，避免仅凭截图推断。

关联问题：用户报告云天河仅在部分情况下不显示，是否由优化引入尚未确认。已保存 `Saved/Review/PlayerVisibility-20261205/Current.log`；该记录中存在 `player 0 visible=True` 和后续动作更新，未据此证明实际网格可见。站位不合理另按 PAL4 README 待办保留。未为本次研究启用代理、添加 native 调试代码或改写插件。

## 8. 移动材质兼容性验证

当前桌面取景和画面对照统一用 DX12 + SM6，流程见[跨游戏图形差异排查指南](GRAPHICS_DIFFERENCE_GUIDE.md)。下文的 ES3.1 预览参数仅记录历史实验。移动端用实际设备验证。

Android 抓帧见 [RenderDoc 调试层、同机位回放与清理](ANDROID_RENDERDOC.md)，包括系统找不到外部 Vulkan 图层时的处理。

2026-12-05 的 PAL4 billboard 回归说明，桌面 shader 通过与移动 shader 编译通过都不能替代实际移动路径绘制：

1. 先确认日志中的 RHI、feature level、shader platform。当前引擎可用 `UnrealEditor-Cmd <uproject> -game -vulkan -FeatureLevelES31 -RenderOffscreen` 跑 `VULKAN_PCES3_1`；D3D11 的 ES3.1 只作另一条对照。该 fork 不允许完整编辑器以 Vulkan ES3.1 作为主 RHI，材质编辑器平台预览与 `-game` 实际路径需分别判断。
2. 使用材质编译/统计接口检查错误、sampler 和 interpolator 等限制，再做实际 draw 检查。shader 编译成功、SPIR-V 验证成功或逻辑年龄增加，都不能证明视觉正确。
3. 经游戏命令固定剧情、机位并关闭自动对白。`effects-gpu on|off|stats` 在相同实例上往返，分别采暂停时刻及恢复后的多个时刻；记录适用数量，保留 CPU 参考。
4. 引擎优化开关保持默认。诊断性 A/B 必须单独标识、记录原值并恢复；不能把关闭全局优化当成业务功能的交付方案。此次新方案使用每实例 MID 普通参数，在两个相关开关均为 `1 / LastSetBy: Constructor` 下通过 Windows 和 Android 回归。
5. 仅停止本次启动的编辑器，再发布/替换托管 DLL 和材质；所有构建退出后再启动验证实例。即使 `-game` 跳过托管发布，启动 SDK 校验仍可能申请 UBT 锁，不能据此假设可与 native 构建并发。PowerShell `Start-Process -ArgumentList` 会拼接参数，含空格的 `-ExecCmds` 必须正确引号；优先让 Python `subprocess.Popen` 接受参数列表，并从 UE 日志核对实际命令行，避免参数被当成地图地址。
6. RenderDoc 仅按需要注入，保留 API/RHI 与 capture 身份。本机 1.47 在 D3D11/ES3.1 成功，在 Vulkan 注入时出现设备丢失；抓帧工具的异常不作为游戏异常或性能证据。可改用实际 Vulkan shader 导出、局部探针和手机对照。对 `-game` 使用只读材质统计接口；编辑材质应在编辑器/资产 commandlet 中进行，避免触发编辑器专用缩略图路径。
7. 手机验证要检查实际已安装 APK 哈希、默认 cvar 来源、前台状态和运行时数量，并比较手动存档的前后哈希。广播分发成功只说明命令被调用；仍需结果日志、画面和包内文件证据。

本轮证据及限制见 `PAL4/PAL4_EFFECT_MATERIAL_ANIMATION_2026-12-05.md`。`Saved/Review/AndroidMaterialAcceptance-20261205-100009/` 内脚本仍是本机一次性探针，不能当成已参数化的通用自动化工具。


## 9. 当前成果的提交前审查

2026-12-05 的全部本地变更清单、review 修补、构建/测试结果和平台限制集中在 [PAL4 提交前审查](PAL4/PAL4_LOCAL_REVIEW_2026-12-05.md)。其中保存授权后的读档意图、恢复超时失败退出、列表捕获丢失与命令行启动保护属于正确性修补；性能扩大优化已暂停。本机最近 APK 的验证不能代替这些后续修补的设备验证。
