# 普通 UnrealSharp 工程的多游戏加载与验证

SharpDemo 为 UnrealSharp 移动端移植提供真实负载。游戏组合、命名和会话选择由项目承担；插件沿用普通程序集装载、原生类型注册和 C# 热重载流程。

本页的移动端和共享源码热重载回归覆盖 PAL3 与 PAL3A。`pal4` 开发分支新增了 `Pal4.Frontend`，通过同一个 `IGameModule` 入口启动。PAL4 目前有 Win64 序章、Mac 编辑器/PIE 的标题页/CG 转换/loading/木屋房间剧情，以及音视频、镜头、交互和材质的实测记录；Android APK 打包已通过，设备性能仍待验收。[PAL4 开发入口](PAL4/README.md)

## 工程组成

同一源码目录有两个普通 csproj：

| 源码目录 | PAL3 | PAL3A |
|---|---|---|
| Script/Pal3.Core | Pal3.Core | Pal3A.Core |
| Script/UnityEngine | Pal3.UnityEngine | Pal3A.UnityEngine |
| Script/Engine | Pal3.Engine | Pal3A.Engine |
| Script/Pal3.Game | Pal3.Game | Pal3A.Game |
| Script/Pal3.Frontend | Pal3.Frontend | Pal3A.Frontend |

每个文件名与 AssemblyName 一致。项目分别声明 PAL3/PAL3A 编译符号和对应项目引用；Directory.Build.props 只隔离每个工程的 obj，防止并行 NuGet/编译冲突。源码与布局资源保持原位。

UE 反射类型也必须区分：驱动分别为 APal3Driver/APal3ADriver，测试 Actor 也分别命名。普通 CLR 类型可以保留同样的命名空间，类型身份包含其程序集。

`GameHost.Contracts` 定义会话接口。GameHost 在普通 `PluginLoader` 已加载的程序集中找到所选入口，再创建会话并读取该游戏的数据。PAL3/PAL3A 复用同目录源码，PAL4 使用独立的 `Pal4.Core` 与 `Pal4.Frontend`。各游戏都参与普通启动 LoadOrder。

## 运行和热重载

`pal4` 分支在桌面和移动端默认都显示仙剑三、问情篇和仙剑四。GameHost 和发布校验按同一份 `Games.json` 筛选目标平台，校验要求可选游戏的入口和必需程序集列在启动清单中。在 1280×720 的 Win64 验收中，三个条目同屏直接可选。选择记录写入 `Saved/GameHost/SelectedGame.txt`。若已保存的游戏在当前平台不可用，默认选中列表首项。桌面数据路径依次取 `PAL3_DATA_PATH`/`PAL3A_DATA_PATH`/`PAL4_DATA_PATH`、`Saved/GameHost/GamePaths.ini` 中对应游戏的 `DataPath`、PAL3 旧的选择记录和平台默认目录；在编辑器里选择过的目录会写回该 ini。PAL4 的标题页可通过会话接口请求返回 GameHost。文件访问由项目的 `UProjectFileLibrary` 提供。[同屏验收记录](../Saved/Review/GameHostThreeGames-20261129-204244/Result.json)

编辑器使用插件上游的源文件监听、脏工程编译、程序集卸载/重载和 Blueprint 更新。不增加“活动集合”、全局禁止重载或精确宿主映像锁。上游原本在 PIE 期间推迟热重载的行为保留。

修改同目录共享源码时两个工程都需要响应监听。Script/PluginRegression 的两个普通小工程提供不依赖游戏的回归：同一源文件返回 revision-1，修改后两种 UE 类型都应返回 revision-2。修复按工程登记监听，避免只监听同目录中的第一个项目。

托管程序集的加载边界：`ModulePublisher`/`BuildUserSolution` 发布到 `Binaries/Managed/net10.0` 的 DLL 不会替换运行中编辑器已经加载的程序集。C# 改动在结束 PIE 后由 UnrealSharp 热重载应用；如果改的是 `Pal4.Core`、新增类型或热重载没有触发，重启编辑器。C++ 模块（例如 `RuntimeBinkVideo`）必须用 `Build.sh` 重建编辑器并重启，和托管发布是两条路径。

## 构建和交付

先用 UE 正常构建生成所需目标的绑定，再调用既有 UAT：

```powershell
# 编辑器：构建当前项目登记的托管工程
RunUAT BuildUserSolution -Project=SharpDemo.uproject -OutputPath=Binaries/Managed/net10.0 -TargetConfiguration=Development
RunUAT GenerateUserSolution -Project=SharpDemo.uproject -TargetConfiguration=Development

# 移动端：正常 PackageProjectMobile，输出平铺的 AssemblyName.dll
RunUAT PackageProjectMobile -Project=SharpDemo.uproject -TargetPlatform=Android -TargetArchitecture=arm64 -UETargetType=Game -UEBuildConfig=Development
```

实际调用须带本机引擎路径及插件 ScriptDir。项目工具保留便利包装和交付核验，没有替换插件发布算法：

```powershell
dotnet run --project tools/ManagedModules/ModulePublisher.csproj -- Editor all --engine-root D:/Code/UE5
dotnet run --project tools/ManagedModules/ModulePublisher.csproj -- Android all --publish-host --engine-root D:/Code/UE5
dotnet run --project tools/ManagedModules/ModulePublisher.csproj -- Editor all --verify
```

`--verify` 只检查普通启动布局、程序集身份、入口和依赖顺序，不证明产物的构建配置、架构或后端。该模式拒绝 `--configuration`、`--architecture`、`--target-type`、`--framework`、`--backend` 等构建参数；需要指定构建时执行实际发布。项目没有为此向插件添加新的清单协议。

四个项目打包入口在 Game→Editor 切换后统一调用 `Editor all`，先准备现有绑定再编译用户代码；不能仅依赖原生增量构建重发已清理的 DLL。

如果编辑器输出缺少 `RuntimeBinkVideo.dll` 等 Glue DLL，可单独执行 `BuildUserGlue -TargetType=Editor -OutputDirectory=Binaries/Managed/net10.0` 重发绑定。若用户代码发布的增量清理移除了绑定，可将 `BuildUserSolution` 输出到独立目录，再同步用户程序集及其启动清单。2026-11-29 曾验证过 `BuildUserSolution` 自动重发缺失 DLL 的补丁。该补丁重建后仍校验旧清单，可能在 Glue 模块移除后误报，现已撤回。[当时的恢复日志](../Saved/Logs/unrealsharp-editor-glue-recovery-2026-11-29.log)

发布工具使用 `-ScriptsForProject` 和项目根目录的 `-ScriptDir`，与 Cook 子进程共享一份 UAT 构建记录。不要同时传入插件脚本目录，避免重复发现同一个 Automation 工程。

独立 Cook 与 UAT 托管 Cook 都保留 automation 模块的正常发现和编译。托管上下文按 UAT 自带的继承环境识别，仅跳过运行中 UAT 主程序的自编译，用户 C# 仍照常构建；空缓存与错误退出验证见 [Cook 兼容性修复记录](PAL3A_COOK_COMPATIBILITY_2026-11-25.md)。

## C# 发布与原生增量编译

UE 5.9 的 UAT 在 Stage 时读取目标平台的 Game.ini，扫描当次发布目录。项目 DLL、PDB、启动清单和文件列表不进入 UBT 的依赖图。`Intermediate/UnrealSharp/Publish/*.publish` 仅记录相对文件名列表的哈希，UBT 不读取它。

| 目标 | 发布位置 | 收录方式 |
|---|---|---|
| Editor | `Binaries/Managed/net10.0` | 编辑器直接加载 |
| Android | `Content/Managed/Android` | UnrealSharp 的 AndroidGame.ini，以 UFS 入包 |
| iOS 设备和模拟器 | `Content/Managed/IOS` | UnrealSharp 的 IOSGame.ini，以 UFS 入包 |
| Win64、Mac | `Content/Managed/<平台>/Binaries/Managed/net10.0` | 项目的 WindowsGame.ini、MacGame.ini，以 NonUFS 映射到 `SharpDemo/Binaries/Managed/net10.0` |

移动端 `PackageProjectMobile` 选择与目标引擎配置匹配的 Mono 或 CoreCLR，在临时目录中合入 SDK 的 BCL，再整体替换发布目录。iOS 模拟器使用 IOSSimulator/arm64 的 SDK。每次切换后端、架构或设备类型都要重新发布。桌面 Mono 的 SDK 运行时文件、原生链接和移动端签名仍由原生构建负责。

有可用的原生目标和绑定后，只改业务 C# 就重新发布并执行 Stage 和打包。首次构建、修改 C++、反射接口、编译规则或运行时后端时仍需构建对应的原生目标。回归时先将同一目标构建到 0 action，再发布、增删测试程序集并复跑 UBT，核查原生动作数和 Stage 文件清单。不同平台的输出可共存，Game 和 Editor 的 Glue 构建仍应串行。

## 回归

普通加载结构下的完整 APK/IPA 及双游戏真机回归，见 [移动端验证记录（2026-11-25）](PAL3A_ORDINARY_MOBILE_VALIDATION_2026-11-25.md)。

下面的 `check-editor-game-host.py` 命令验证 PAL3 和 PAL3A 的启动、场景和读档，并要求桌面编辑器的默认列表包含三款游戏。Win64 三游戏同屏结果见[验收记录](../Saved/Review/GameHostThreeGames-20261129-204244/Result.json)。

```powershell
dotnet run --project tools/ManagedModules/Tests/ManagedModules.Tests.csproj -c Release
python tools/check-editor-game-host.py --editor PATH_TO_EDITOR --game pal3 --data-path PATH_TO_PAL3 --check-hot-reload
python tools/check-editor-game-host.py --editor PATH_TO_EDITOR --game pal3a --data-path PATH_TO_PAL3A
```

CLI 用生产 PluginLoader 测普通装载、物理位置、卸载/重载、失败缓存及项目包完整性；只有 UE 日志回调由测试提供。编辑器回归使用隔离 UserDir、内存保护、普通共享源码热重载、两款游戏选择/启动、主动 GC 和测试槽存读档。它不启动模拟器。

SDK 的 Android crypto JAR/JNI 修复仍属于运行时移植。移动 CoreCLR、Shipping/R8 等需要各自实机证明，不能由 Mono 通过推定。

2026-11-22 的 fixed-bundle、ownership 和 assembly-set 文档记录历史方案；当前实现以本页及后续普通加载恢复记录为准。
