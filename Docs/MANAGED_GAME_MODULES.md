# 普通 UnrealSharp 工程的多游戏加载与验证

SharpDemo 为 UnrealSharp 移动端移植提供真实负载。游戏组合、命名和会话选择由项目承担；插件沿用普通程序集装载、原生类型注册和 C# 热重载流程。

下文的 UE 命令均在 View/Unreal 目录执行。首次生成绑定请先编译 PalUnrealEditor。移动端打包流程见[Android 构建说明](ANDROID_BUILD.md)。

## 工程组成

[Games.json](../View/Unreal/Script/GameHost/Resources/Games.json) 定义游戏 ID、入口类型及启动依赖。GameHost 通过 `IGameModule` 创建会话。已加载程序集可提供多个游戏入口，版本选择按会话生效。

| 游戏 | 前端程序集 | 入口 | UE 驱动 |
|---|---|---|---|
| 仙三 | Pal3.Frontend | Pal3GameModule | APal3Driver |
| 问情篇 | Pal3.Frontend | Pal3AGameModule | APal3Driver |
| 仙四 | Pal4.Frontend | Pal4GameModule | APal4Driver |
| 仙五 | Pal5.Frontend | Pal5GameModule | APal5Driver |
| 前传 | Pal5.Frontend | Pal5QGameModule | APal5Driver |

仙三和问情篇共用 `Pal3.Core`、`Pal3.Runtime` 和 `Pal3.Frontend`。游戏列表中的两个入口加载同一前端，启动清单包含 Core、Runtime 和共用菜单模块 `Pal.UI`。剧情点和迷宫路线已嵌入 Runtime，无需额外配置 UFS 路径。详见[仙三的分层与迁移状态](SHARED_RUNTIME.md#仙三与问情篇)。

## 运行和热重载

启动列表和发布校验读取同一份清单，按目标平台过滤。选择记录写入 `Saved/GameHost/SelectedGame.txt`。切换版本时先返回列表并结束当前会话，再由目标入口创建新会话。同一进程中的 UE 旧服务一次只绑定一个仙三会话。桌面可设 `PAL3_DATA_PATH`、`PAL3A_DATA_PATH` 或 `PAL4_DATA_PATH`，也可使用保存的游戏路径、Steam 检测和目录选择。

Mono 编辑器默认使用 JIT 和完整重载。启动编辑器时传入 `-DotNetInterp` 可切换到解释执行，允许上游对方法体做原位更新。参数当前只接入 Mono 编辑器，打包游戏和 CoreCLR 路径不受影响。性能对比使用默认 JIT。

首次修改需要完整重载来建立基线。之后适合原位更新的方法会打印 `C# hot patch done`。需要完整重载的修改在 PIE 结束后应用，日志为 `C# Hot Reload completed`。用实际函数返回值确认变更生效。

仙三和问情篇仅需重编同一个 Pal3.Frontend。针对其他确实共用源码目录的多个工程，仍须分别响应监听。Script/PluginRegression 的两个普通小工程提供不依赖游戏的回归：同一源文件返回 revision-1，修改后两种 UE 类型都应返回 revision-2。修复按工程登记监听，避免只监听同目录中的第一个项目。

`BuildUserSolution` 发布到 `Binaries/Managed/net10.0` 的 DLL 不会替换运行中编辑器已经加载的程序集。如果改的是 `Pal4.Core`、新增类型或热重载没有触发，重启编辑器。C++ 模块（例如 `RuntimeBinkVideo`）必须用 `Build.sh` 重建编辑器并重启，和托管发布是两条路径。

## 构建和交付

完整打包使用 [BuildAndroid.bat](../View/Unreal/BuildAndroid.bat)、[PackageGame.ps1](../View/Unreal/Tools/PackageGame.ps1) 或 Mac 上的 [Android](../View/Unreal/build-android-mac.sh) 和 [iOS](../View/Unreal/build-ios-mac.sh) 脚本。它们直接调用插件的 UAT 命令。桌面用 `PackageProject`，移动端用 `PackageProjectMobile`。无需另编项目发布工具。

1. UBT 按游戏的目标平台、架构和配置生成原生二进制和 `.target` 收据。各平台共用 `Intermediate/UnrealSharp/UHT/Game`。打包脚本在这个目录用 `LastBuildTarget.txt` 记录上次目标，首次运行、切换目标或缺少绑定工程时才强制执行 UHT。同一目标的增量构建由 UBT 检查头文件变化。`-SkipDeploy` 将封包留给最后一步。
2. 用同一目标配置发布托管程序集。Cook 使用宿主机的 `PalUnrealEditor Development` 和独立的 Editor Glue，随后校验两套托管输出。
3. `BuildCookRun -SkipBuild` 复用第一步的原生产物，执行 Cook、Stage、打包和归档。Mac 运行时矩阵在第一步前清理旧组合的产物，发布和打包之间须保留目标平台的 `Binaries`。

已有对应目标的 UHT 绑定时，可在仓库根目录单独更新托管产物。以下为 Windows 示例，按需选用。

```powershell
# 编辑器共用程序集
& ./Tools/ScriptTools/PublishEditorVariant.ps1 -EngineRoot D:/Code/UE5

# Android Test 托管产物
$project = Join-Path $PWD 'PalUnreal.uproject'
& D:/Code/UE5/Engine/Build/BatchFiles/RunUAT.bat PackageProjectMobile "-ScriptsForProject=$project" "-Project=$project" "-ScriptDir=$PWD" -NoCompile -TargetPlatform=Android -TargetArchitecture=arm64 -UETargetType=Game -UEBuildConfig=Test
```

编辑器先运行 `BuildUserGlue`，再调用 `BuildUserSolution`，目标均为 `Binaries/Managed/net10.0`。插件的 `BuildEmitLoadOrder` 在存在 Glue 清单时隔离用户程序集发布，复制运行依赖并最后更新用户清单。项目不再单独复制 DLL 或写入发布标记。

打包脚本在 Cook 前自动核对编辑器和目标平台的游戏入口、DLL 身份、依赖顺序、程序集生命周期以及 Actor 和 ActorComponent 的网络子对象接口。下面的命令也可单独检查已有目录。配置、CPU 架构、运行时和最终 APK 内容需另行验证。

```powershell
dotnet run --project Tools/ManagedModules/Tests/ManagedModules.Tests.csproj -c Release -- --verify Editor
dotnet run --project Tools/ManagedModules/Tests/ManagedModules.Tests.csproj -c Release -- --verify Android
```

项目在 `DefaultEngine.ini` 中设置 `bAutoAddGlueReferences=False`，由前端显式声明对 UE 绑定的依赖，避免为跨引擎模块自动写入引用。Glue 工程变更检测沿用上游逻辑。

Mac 的运行时组合脚本只临时更新 [UnrealSharp] 下的运行时选项，正常结束、失败或收到 INT、TERM、HUP 时恢复原配置。若文件在构建中被手动修改，脚本保留改动和备份并报错。此时或进程被强制终止时，可从 `Intermediate/runtime-ini.*` 核对备份。

打包脚本使用 `-ScriptsForProject` 和项目根目录的 `-ScriptDir`，与 Cook 子进程共享一份 UAT 构建记录。不要同时传入插件脚本目录，避免重复发现同一个 Automation 工程。

独立 Cook 与 UAT 托管 Cook 都保留 automation 模块的正常发现和编译。托管上下文按 UAT 自带的继承环境识别，仅跳过运行中 UAT 主程序的自编译，用户 C# 仍照常构建；空缓存与错误退出验证见 [Cook 兼容性修复记录](PAL3A_COOK_COMPATIBILITY_2026-11-25.md)。

## C# 发布与原生增量编译

UE 5.9 的 UAT 在 Stage 时读取目标平台的 Game.ini，扫描当次发布目录。项目 DLL、PDB、启动清单和文件列表不进入 UBT 的依赖图。

| 目标 | 发布位置 | 收录方式 |
|---|---|---|
| Editor | `Binaries/Managed/net10.0` | 编辑器直接加载 |
| Android | `Content/Managed/Android` | UnrealSharp 的 AndroidGame.ini，以 UFS 入包 |
| iOS 设备和模拟器 | `Content/Managed/IOS` | UnrealSharp 的 IOSGame.ini，以 UFS 入包 |
| Win64、Mac | `Content/Managed/<平台>/Binaries/Managed/net10.0` | 项目的 WindowsGame.ini、MacGame.ini，以 NonUFS 映射到 `PalUnreal/Binaries/Managed/net10.0` |

移动端 `PackageProjectMobile` 选择与目标引擎配置匹配的 Mono 或 CoreCLR，在临时目录中合入 SDK 的 BCL，再整体替换发布目录。iOS 模拟器使用 IOSSimulator/arm64 的 SDK。每次切换后端、架构或设备类型都要重新发布。桌面 Mono 的 SDK 运行时文件、原生链接和移动端签名仍由原生构建负责。

有可用的原生目标和绑定后，只改业务 C# 就重新发布并执行 Stage 和打包。首次构建、修改 C++、反射接口、编译规则或运行时后端时仍需构建对应的原生目标。回归时先将同一目标构建到 0 action，再发布、增删测试程序集并复跑 UBT，核查原生动作数和 Stage 文件清单。不同平台的输出可共存，Game 和 Editor 的 Glue 构建仍应串行。

## 回归

普通加载结构下的完整 APK/IPA 及双游戏真机回归，见 [移动端验证记录（2026-11-25）](PAL3A_ORDINARY_MOBILE_VALIDATION_2026-11-25.md)。

下面的编辑器脚本核对桌面游戏列表、当前版本的房间和队伍、100 个存档位及切图读档。热重载分别验证两个插件测试工程和仙三的单一共享前端。

```powershell
dotnet run --project Tools/ManagedModules/Tests/ManagedModules.Tests.csproj -c Release
python Tools/check-editor-game-host.py --editor PATH_TO_EDITOR --game pal3 --data-path PATH_TO_PAL3 --check-hot-reload
# Mono 解释器回归，要求两个探针均在原程序集内更新且返回值正确
python Tools/check-editor-game-host.py --editor PATH_TO_EDITOR --game pal3 --data-path PATH_TO_PAL3 --require-hot-patch
python Tools/check-editor-game-host.py --editor PATH_TO_EDITOR --game pal3a --data-path PATH_TO_PAL3A
```

CLI 用生产 PluginLoader 测普通装载、物理位置、卸载/重载、失败缓存及项目包完整性；只有 UE 日志回调由测试提供。编辑器回归使用隔离 UserDir、内存保护、普通共享源码热重载、两款游戏选择/启动、主动 GC 和测试槽存读档。它不启动模拟器。

SDK 的 Android crypto JAR/JNI 修复仍属于运行时移植。移动 CoreCLR、Shipping/R8 等需要各自实机证明，不能由 Mono 通过推定。

2026-11-22 的 fixed-bundle、ownership 和 assembly-set 文档记录历史方案；当前实现以本页及后续普通加载恢复记录为准。
