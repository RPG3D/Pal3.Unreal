# PAL4 独立命令 server 与自动化 client

游戏客户端（包括 CLI 模拟器）作为 server，独立 Python/PowerShell 进程作为 client。游戏不读取 scenario，客户端不加载游戏 DLL；命令在游戏线程执行，流程编排和断言留在客户端。

## 共用 PAL3 文件协议

沿用已经用于 PAL3/PAL3A 的格式，提取为 `GameHost.Contracts/FileCommandServer.cs`。PAL3、GameHost 与 CLI 都使用这份实现，旧 `tools/pal3-play.ps1` 不变。PAL4 初版的固定邮箱、递增序号、恢复序号和响应缓存已经删除，不保留双协议。

```text
<root>/session.json                         {session, pid, capabilities}
<root>/<session>/<GUID>.request.json        {command, argument, deadlineUtc, game?}
<root>/<session>/<GUID>.response.json       {ok, result} 或 {ok:false, error}
<root>/<session>/stopped.json
```

`capabilities`、可选的 `game` 是额外信息，原 PAL3 客户端会忽略。`argument` 仍是字符串；PAL3 继续使用原来的字符串参数，PAL4 将结构化参数放在该字符串里，经既有 `automation` 命令进入自己的 adapter。

每次请求使用新 GUID。server 先读取并删除请求，再调用业务逻辑；响应写入失败不会导致下一帧再次执行。client 按同 GUID 的文件取回结果，并清理自己的请求、响应和临时文件。截止时间、原子发布和停止标记保留；超时不自动重发变更命令。响应丢失属于结果不确定，先检查游戏状态，不能把协议理解为持久化消息队列或事务系统。异常退出后遗留的 metadata 也不是存活证明。

## 实现边界

| 部分 | 职责 |
|---|---|
| `FileCommandServer` | 纯 C# 的会话目录、GUID 文件、截止时间与结果封装；文件访问由调用者注入 |
| `UeFileCommands` | UE 文件 API 的共用适配器；用于 PAL3/PAL3A 与 GameHost |
| `Pal3Automation` | 保留 PAL3/PAL3A 命令、移动和镜头逻辑，只移出原文件收发代码 |
| `AGameHostDriver.Automation` | opt-in server、游戏选择、将命令交给已有 `IGameSession.ExecuteCommand` |
| `Pal4AutomationController` | CLI/UE 共用的 PAL4 移动、交互、选择与诊断，不接触文件或 scenario |
| `pal4_client.py` | 独立 client，本地或 adb 传输；adb 子进程与等待共享命令超时预算 |
| `pal4_scenario.py` | 一份流程、等待、断言与记录，不建立通用任务调度器 |
| `pal4_checkpoints.py` | 独立的离线目录生成/验证工具，拒绝批量替换真实 UE/设备会话 |

UE 调用现有读写接口和新增的 `CreateDirectory/FindFiles/DeleteFile` 三个通用 API，C++ 不包含游戏或自动化规则。CLI 编译同一份纯 C# server 源码，不依赖 UE 宿主程序集。UnrealSharp 源码未修改。

PAL3/PAL3A 继续通过 `PAL3_AUTOMATION_DIR` 或 `-Pal3AutomationDir=<root>` 启用其原有入口；GameHost 使用 `-GameAutomation`（默认 UE Saved/Automation）或 `-GameAutomationDir=<root>`。两种入口共用协议和实现，生命周期分别属于原游戏 driver 和 GameHost。通常按所需入口启用即可，不需要同时启用。未启用时不轮询文件。

## 使用方式

在终端 A 启动独立 CLI server：

```powershell
dotnet build Script/Pal4.Cli/Pal4.Cli.csproj -c Release
dotnet Script/Pal4.Cli/bin/Release/net10.0/Pal4.Cli.dll serve <gamedata>/script.cpk <gamedata>/scenedata.cpk --directory D:/Temp/PAL4-Commands
```

在终端 B 发命令或执行现有前段用例：

```powershell
python tools/pal4_client.py --directory D:/Temp/PAL4-Commands status
python tools/pal4_scenario.py --directory D:/Temp/PAL4-Commands tools/Scenarios/PAL4/newgame-to-liu-first-meeting.json --output Saved/Review/MyStoryRun
python tools/pal4_client.py --directory D:/Temp/PAL4-Commands quit
```

含空格的数据路径需自行加引号。使用 `dotnet run` 时加 `--no-launch-profile`，避免 IDE profile 意外启动编辑器；停止 CLI server 后再覆盖其 DLL。

UE 仍使用同一个 client。GameHost 列表上先选择、启动游戏，scenario runner 会在尚未运行游戏时执行这两步，不主动停止其他游戏。PAL3 原客户端照常使用 `pal3-play.ps1 status -Directory <root>`。Python client 可通过 `--game pal3` 等明确指定目标；GameHost 命令路由不包含游戏版本分支。

Android 使用带更新代码的 Development 包，从 UE API/日志确认 Saved 的真实绝对路径，以 `--adb adb --serial <device> --directory <device-root>` 使用同样协议。adb 必须能访问该目录；2026-12-05 已生成、核对并在新设备全新安装 APK，用户确认选择 PAL4 后能打开存储授权界面。已启动至 PAL4 剧情点列表；新共用文件协议的 Android 端到端验证仍待后续。

## PAL4 命令与验证范围

- `status/inspect/script-events`：状态、运行时 NPC 位置、物件和触发体，以及只读脚本线索。
- `new/checkpoint`：入口；连续 scenario 只允许在第一步使用。无效元数据先拒绝再替换会话；UE 后续原生资源创建失败仍沿用已有返回标题页的行为。
- `walk/walk-trigger`：提交少量路点，server 逐帧走正常碰撞与 EVF；进入未声明的事件返回失败。没有自动绕障或全图导航。
- `interact/jump/choose/advance/auto`：复用正常逻辑；选择携带当前 prompt ID，不自动替玩家做决定。
- `snapshot/checkpoints/item-count/cancel`：已有存档状态、入口列表、只读物品检查和取消移动。
- `teleport/fire`：有 reason 的显式捷径，结果报告单独列出，不能算作正常导航。
- `tick/source-saves/diagnostics/quit`：CLI 模拟时钟、原存档元数据、桩清单和停止服务。

保留原 [93 步前段用例](../../tools/Scenarios/PAL4/newgame-to-liu-first-meeting.json)，并新增 [981 步完整主线用例](../../tools/Scenarios/PAL4/newgame-to-qionghua-ending.json)：

```powershell
python tools/pal4_scenario.py --directory D:/Temp/PAL4-Commands tools/Scenarios/PAL4/newgame-to-qionghua-ending.json --output Saved/Review/FullStory
```

完整用例只有第一步 NewGame，中途不使用 checkpoint、新游戏或写全局变量。按原脚本推进青鸾峰、太平村、女萝岩、淮南王陵、陈州、播仙镇、琼华入门试炼、月牙河谷、三寒器、居巢国、不周山、鬼界、封神陵、幻瞑界与最后的琼华剧情。最终断言 M19/2、进度 170000、前台和并行脚本结束，而不是仅看到结束进度就提前通过。

实测 981 步、6904 句对白，零 fault/abort。结局 END1/End2 也完成转换后，原脚本才继续到 giGotoLogo。CLI 不运行战斗，giGetMoney 是明确记录的余额查询测试桩（不验收战斗奖励/经济）；14 次视频调用转换或命中 Saved/Movies/PAL4 中的 MP4，全部不播放。使用项目内置 ffmpeg 或 RUNTIME_BINK_FFMPEG；转码工作异步执行，等待时不虚增模拟帧，退出服务会取消未完成任务。

结果记录 365 个显式快进动作：195 个原事件触发、143 个地图内瞬移、15 个原 worldMap 目的地调用、12 个按机关配置触发的脚本任务。酒和九眼石仍经触碰原物件、原拾取脚本及真实库存条件获得，未直接设置任务计数。机关任务只复用现有并行 VM 快进脚本回调，自动定时器/移动机关仍待实现。原版视频、战斗与完整输入、渲染验收不能由此替代。导航范围仍见 [复杂度评估](PAL4_NAVIGATION_ASSESSMENT_2026-12-05.md)。

剧情点菜单与默认 `checkpoints` 命令只列出扫描 83 份原存档得到的 77 个常规入口，6 个开发者入口隐藏。扫描结果独立保留 `save-NNN` 标识、原存档位置、数据块和标签，不再与手动点合并。嵌入的 Pal4.Core/Resources/StoryPoints.json 同时保留 62 个手动/流程点供内部诊断（含 35 份 snapshot），总计 145 个候选；它们只供旧 ID 与显式 includeUnavailable 查询使用，不出现在游戏菜单。生成器拒绝重复 ID/别名。元数据入口不是完整原版读档；snapshot 不含 VM 栈、战斗与周期脚本续行位置。

## 推进中修复的共享逻辑

- JMPP 从操作数栈弹出 switch 索引；旧实现误读了下一条指令，触发了财试炼的 VM fault。新增三分支栈平衡检查。
- 全量核查了 Steam 的 136 个宿主槽 90 调用点，以统一的无参数计数桩替换按地图维护的白名单；原副作用仍未恢复。
- NPC 交互使用当前 pose、显隐和邻近条件，CLI/UE 共用，触屏入口和头顶对话提示接入同一方法。
- 新增住宿选择，价格仍由原脚本确认；真实陈州取消分支证实 Common 的 No=0，修正此前 No=2 的推断与对应测试。
- 类型 10 的奖励触碰、库存数量/条件/扣除、土灵珠 EarthBall 与原 worldMap 入口都调用原脚本，保留已有变量和背包。类型 10 也包含 Q06 的持续火焰/击退区域，因此目前只自动触发直接调用 giAddProperty 的无参奖励脚本；危险区域保留可见性，不按一次性拾取处理，完整障碍运行时仍待实现。
- GOB 嵌套任务不再丢弃；诊断快进只允许配置里已存在的无参脚本任务，不提供任意函数 eval。

探索时的断点续跑、静态资源目录与临时路线分析在 Saved 中；最终结论只依据从 NewGame 的完整回放。未把这些探索脚本移入维护工具，也未引入新的规划/调度框架。

## 文件协议收敛阶段验收

记录在 `Saved/Review/Pal3Protocol-20261205/`：

- 139 项 Core、23 项协议/入口/移动检查、15 项 Python 检查通过；35 项普通加载/项目检查通过。
- Win64 原生与绑定、GameHost、PAL3、PAL3A、PAL4 托管发布通过；通用文件 API 的原生测试通过。
- 未修改的 `pal3-play.ps1` 在 PAL3、PAL3A 的独立 Win64 游戏进程中验证 status/wait/auto；GameHost 入口读取一致。各测试使用独立 UserDir，未改用户存档。
- PAL4 独立 Win64 进程验证 checkpoint、无效点保留旧现场、97 条入口数组返回、正常步行、快照、原版选择；测试后恢复 Saved。
- CLI 的 93 步前段和 103 条剧情点目录复验通过；真实 server 与 client 的 PID 分离。
- 仅放置 Pal4.Cli/Pal4.Core 两个 DLL 及运行配置的目录能独立启动，原 PAL3 PowerShell 与 Python client 均可查询，不需要 UE DLL。
- adb 的截止时间和断连仅做故障注入验证；未做新包真机验收。

移除了未使用的 EntryFunction 回放分支。维护范围只保留一套文件协议、各游戏自己的命令 adapter、前段与完整主线两个用例和离线剧情点生成器；不加入自动导航、恢复状态机或调度框架。

## 完整主线验收（2026-12-05）

本机记录：Saved/Review/Mainline-20261205/FullReplay/Result.json（首次完整通过）、FinalReplay/Result.json（收尾串行复验）、CatalogFixed/Validation.json，以及 CoreTests/AutomationTests/ClientTests、FrontendBuild 日志。该阶段 161 项 Core、23 项协议/入口、19 项 Python 客户端/目录检查通过，新增共享逻辑的 UE Frontend 编译通过。后续 Android 打包与 review 见下一节；UE/Android 全主线验收仍未进行。

扫描列表收敛前的 127 个入口另行串行验证：121 个普通可用、6 个开发者入口、0 个不可用。一次中途并行启动目录检查打断的复跑已标记失败，不作为通过证据；后续流程与目录检查严格串行执行。

## APK 打包与本地 review（2026-12-05）

Review 覆盖本地的共享协议、CLI/UE adapter、移动/交互、VM/存档、剧情点数据、客户端脚本和文档。发现并修正三项问题：

- Editor 发布共用 Binaries/Managed 输出时，MSBuild 的增量清理会删掉后续工程还要引用的 Glue DLL，导致 MSB3030。项目侧 ModulePublisher 改为独立 Intermediate 目录发布，验证用户清单后复制程序集及运行依赖，按 GlueCode.LoadOrder 保留 SDK 管理的 Glue。回归检查确保依赖副本不会覆盖 Glue，也不会漏掉未列为启动模块的第三方库。
- Pal4.Cli 原先进入 Android 启动清单。使用 SDK 既有 IsEditorOnly 项目标记排除，保留独立 CLI 使用方式；不修改插件或按文件名删 DLL。
- 类型 10 的通用触碰处理会误隐藏持续火焰区域。收紧为已支持的奖励脚本，并补 Q06 burning01 的否定回归；移动时先检查接触范围，再做脚本判别。

修正后 162 项 Core、23 项协议/入口/移动、19 项 Python、37 项加载/发布检查通过。独立 CLI 重新从 NewGame 串行跑完全部 981 步，到 M19/2、进度 170000、6904 句对白、零 fault/abort，前台和并行脚本结束、无待处理视频。BuildAndroid.bat Development 的完整构建、cook、pak、stage、Gradle 和 archive 成功；实际解包 APK 验证全部启动程序集哈希、127 条嵌入剧情点、JSON 布局与特效材质，确认不含 CLI。产物为 Binaries/Android/SharpDemo-arm64.apk（257399948 bytes）。补齐第三方依赖交付后，Editor 全量发布另行复验通过；这项工具修正不改变已打包的 Android 运行代码。

本机证据位于 Saved/Review/ApkReview-20261205-184741：首次失败与修正后成功的构建日志、各测试日志、FullReplay/Result.json、EditorPublish-Final.log、ApkVerification.json 和解包核验文件。该阶段 Review 未发现剩余阻断交付的问题；已有的战斗、经济、机关自动调度和设备验收边界见上文。UnrealSharp 子仓库无本轮修改。后续在新设备完成全新安装、授权界面确认及标题/剧情点列表启动，未验收 Android 全主线。

### 剧情点菜单收敛

按用户要求，列表只保留原版存档扫描点；生成器不再按坐标将扫描结果并入手动点。重新扫描/串行验证 145 个内部候选：139 个常规可初始化、6 个开发者入口、0 个不可用，其中菜单恰好显示 77 个 original-save 常规入口。旧诊断 ID 与流程回归仍可用。24 项协议/入口、162 项 Core、20 项 Python、37 项加载/发布检查通过，Editor 全量托管发布通过。生成器回归防止扫描点再次合并到手动条目。

本机记录：Saved/Review/ScannedStoryPoints-20261205-201739。此前已安装的 APK 内仍是 127 条混合目录，菜单筛选改动尚未重新打入 Android 包。

### 数据复制与收尾 review

CopyGameDataToMobile.bat android 扫描固定 Steam 库目录，按相对路径和大小增量复制；大量小文件使用临时归档批量传输，完成后发布并复查大小。新设备已补齐三款游戏数据，重复同步 8118 个文件全部跳过。额外测试确认：缺失文件会复制、同大小但内容不同会跳过、大小变化会替换、空格/单引号文件名可用、额外文件保留。Windows PowerShell 5.1 的 ADB 正常 stderr 进度已转为文本，成功与否以退出码为准。

记录：Saved/Review/CopyGameData-20261205-200157/ProbeResult.json。收尾 review 未发现新的阻断问题；不把 CLI 主线通过扩大为完整战斗/经济或真机通关验收。Native 新增部分仅为通用文件 API；未修改 UnrealSharp，也未开始存档点特效改造。
