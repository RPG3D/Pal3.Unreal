# Android 快速更新 DLL 和 JSON

适用于本项目 UE 5.9 源码版、Android ARM64、UnrealSharp Mono、IoStore 开启的本地测试。已安装匹配的 APK 后，改托管业务代码或已有 UFS 布局时，可以跳过原生编译、Cook、Gradle 和重装。补丁在**下次冷启动**挂载，切后台或重新选择游戏不会替换已加载的程序集。

## 日常操作

在 Windows 项目根目录运行 [android-ufs-patch.py](../tools/android-ufs-patch.py)，使用 Python 3.10+、匹配的 UnrealPak、已完成的 Android Cook（含 `Saved/Cooked/Android/ue.projectstore` 和可用的 Zen 数据）。引擎默认 `D:/Code/UE5`，可通过 `--engine` 或 `UE_ROOT` 指定。命令默认只生成，带 `--push` 才写入手机。脚本不关闭游戏。

先看设备和已有补丁。以下命令用 PowerShell，单设备时可省略 `--serial`。

```powershell
adb devices -l
$saved = '/sdcard/Android/data/com.YourCompany.SharpDemo/files/UnrealGame/SharpDemo/SharpDemo/Saved'
adb shell "ls -l $saved/Paks"
```

### 只改外部布局

不需要编译。选一个高于设备上已有补丁的版本号。这里以第 2 号补丁为例。

```powershell
python tools/android-ufs-patch.py --version 2 --json Script/Shared/Layouts/Dialog.json --push
```

路径按 APK 的挂载位置原样保留，大小写也要一致。允许的目录与 [DefaultGame.ini](../Config/DefaultGame.ini) 的 UFS 配置对应，包括 Shared/Layouts、Pal3、Pal4、Pal5 的 Frontend/Layouts 和 GameHost/Resources。JSON 和 XML 都可用 `--layout`，原有 `--json` 参数兼容。首次从分散布局升级时须一起交付新程序集和整个共享布局目录，包含菜单 XML。五款游戏共用 `Script/Shared/Layouts/TouchStick.json`。嵌在 C# 的布局和 EmbeddedResource（如 `Pal5TitleCamera.json`）要重发所属 DLL。原版游戏的 XML、Flash 时间轴等从 Download 读取，不经过 Pak。

### 只改 C# 或同时修改 JSON

已有新鲜的 Android 发布产物就直接打补丁。否则先按基包配置发布。不要与 UE 启动、UAT 或其他托管发布并行。

```powershell
$env:UE_USE_SYSTEM_DOTNET = '1'
$env:NDKROOT = "$env:ANDROID_HOME/ndk/28.0.13004108"
$env:ANDROID_NDK_ROOT = $env:NDKROOT
$project = Join-Path $PWD 'SharpDemo.uproject'
& D:/Code/UE5/Engine/Build/BatchFiles/RunUAT.bat PackageProjectMobile "-ScriptsForProject=$project" "-Project=$project" "-ScriptDir=$PWD" -NoCompile -TargetPlatform=Android -TargetArchitecture=arm64 -UETargetType=Game -UEBuildConfig=Test
if ($LASTEXITCODE) { throw 'Android publish failed' }
python tools/android-ufs-patch.py --version 3 --dll Pal5.Core.dll --dll Pal5.Frontend.dll --symbols --push
```

`--dll`、`--json` 可重复也可混用，`--symbols` 同步配套 PDB。只取 `Content/Managed/Android` 的已发布 DLL，不使用 Editor 或普通 bin 下的 DLL。修改了共享接口要同时更新调用方。新增模块、改变加载清单、修改 C++、UHT 绑定、运行时、原生依赖、Android 清单或需要重新 Cook 的材质时，走完整构建。脚本不会检查 DLL 与已安装基包的二进制兼容性。

## 生成与验证

- 输出在 `Saved/AndroidPatches/SharpDemo-Managed_<版本>_P-<随机目录>/Paks/`。只分发同名的 `.pak`、`.utoc`、`.ucas`。父目录保留 response、命令和日志，**不要部署 global.utoc 或 global.ucas**。
- Pak 用 `../../../SharpDemo/Content/Managed/Android/文件名` 或 `../../../SharpDemo/Script/...`。UnrealPak 列表会自动提取共同挂载前缀。核对时要拼回前缀。Mono 宿主通过 UE 文件 API 读取程序集，见 [CSDotNetRuntimeHost_Mono.cpp](../Plugins/UnrealSharp/Source/UnrealSharpCore/Private/DotNet/CSDotNetRuntimeHost_Mono.cpp)。
- UE 5.9 的 `IPlatformFilePak.cpp` 默认要求同名 IoStore 容器。脚本给 IoStore 命令传入唯一的 `-ContainerName` 和 `-Output`，省略 ResponseFile，生成只有头部的空容器。无需改 `pak.AllowMissingUToc` 或引擎。首轮实测 utoc 240 字节、ucas 64 字节，具体大小可能随引擎变化。
- UE 按 `_<正整数>_P.pak` 提高优先级。一个补丁只覆盖其中的文件，旧包中其他文件仍生效。跨游戏共用同一版本序列，避免同版本冲突。脚本检查包内路径，传输后核对 SHA-256，最后才把临时文件改成 .pak。
- 默认部署至上述 `$saved/Paks`，包名可传 `--package`。新目录不存在时先启动基包一次。版本冲突会拒绝覆盖。需要验证时，确认当前剧情现场可以丢弃后再彻底退出并重启。

```powershell
adb shell "ls -l $saved/Paks"
adb shell pidof com.YourCompany.SharpDemo
adb logcat -d | Select-String 'Mounted.*Managed_|Failed to mount|utoc not found|Mono runtime files'
```

Test 包可能缺少详细日志。若设备允许 run-as，可用主进程 PID 检查 `adb shell "run-as com.YourCompany.SharpDemo ls -l /proc/<PID>/fd | grep /Paks/"`。打开容器只证明已访问补丁。必须再从界面、脚本行为或构建标识确认新 DLL / JSON 生效。凤凰动画恢复也可能来自补齐本地 flash 文件，不能单独用来验证 DLL。

## 回滚与更换基包

退出应用后，将对应三件套移出 Paks 搜索树，保留备份。命令中的名称替换为实际文件名，不带扩展名。

```powershell
$name = 'SharpDemo-Managed_3_P'
adb shell "mkdir -p $saved/PatchBackup && cd $saved/Paks && mv $name.pak $name.utoc $name.ucas ../PatchBackup/"
```

重新启动后验证已回退。覆盖安装通常保留 Saved，换完整 APK 时检查旧补丁，避免旧 DLL 继续压过新基包。不要清空整个 Saved 目录或删除存档。
