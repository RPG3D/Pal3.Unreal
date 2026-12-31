# Android 构建与打包

当前 Android 目标均为 **arm64-v8a**。仓库不包含游戏数据与签名密钥；导出产物写入 `build/`（Git 忽略）。

## Godot（PalGodot）

前置：`.NET SDK 10.0.302`、按 [View/Godot/Docs/ENGINE_BUILD.md](../View/Godot/Docs/ENGINE_BUILD.md) 构建的 Godot 4.9 .NET 编辑器与 Android 导出模板。

```bash
dotnet build View/Godot/DotNetPal.csproj -c Debug

# 必须保留 View/Godot/DotNetPal.sln：Godot 导出插件依赖同名 sln 才发布托管 DLL
# 将 <godot> 替换为编辑器目录，<repo> 替换为仓库根目录
"<godot>/bin/godot.windows.editor.x86_64.mono.console.exe" --headless   --path View/Godot --export-debug Android "<repo>/build/DotNetPal.apk"
```

- 包名 `com.github.rpg3d.dotnetpal.godot`，应用名 `PalGodot`；`export_presets.cfg` 仅启用 `arm64-v8a`。
- 当前未配置 release keystore，因此使用 Android Debug 证书导出 debug 包；正式发布前需在导出预设中配置 release keystore 后使用 `--export-release`。
- 校验：

```bash
aapt2 dump badging build/DotNetPal.apk | grep -E '^(package:|application-label:|native-code:)'
apksigner verify --print-certs build/DotNetPal.apk
```

Android 设备数据目录（保留原版目录结构，自备正版数据）：

| 游戏 | 目录 |
|---|---|
| 仙剑三 / 三外传 | `Download/PAL3` / `Download/PAL3A` |
| 仙剑四 | `Download/PAL4/gamedata` |
| 仙剑五 / 前传 | `Download/PAL5` / `Download/PAL5Q` |

首次启动按系统提示授予文件访问权限（Android 11+ 使用「所有文件访问」）；应用内提供重试入口。

## Unreal（PalUnreal）

> 本机 Unreal 引擎已从源码版切换为 **官方安装版**：`C:\Users\imxql\Epic Games\UE_5.9`，编辑器位于 `C:\Users\imxql\Epic Games\UE_5.9\Engine\Binaries\Win64\UnrealEditor.exe`。`View/Unreal/PalUnreal.uproject` 的 `EngineAssociation` 为 `5.9`；打包时 `-EngineRoot` 或 `UE_EDITOR` 请指向该目录。

```powershell
git submodule update --init --recursive

powershell -NoProfile -ExecutionPolicy Bypass -File View/Unreal/Tools/PackageGame.ps1 `
  -EngineRoot "C:/Users/imxql/Epic Games/UE_5.9" -Platform Android -Configuration Development -Architecture arm64 `
  -ArchiveDirectory "<repo>/build/Unreal/Android"
```

- 输出：`build/Unreal/Android/PalUnreal-Android-Development-arm64.apk`（包名 `com.github.rpg3d.dotnetpal.unreal`，应用名 `PalUnreal`，仅 `arm64-v8a`，Android Debug 证书）。脚本会在打包后把 UAT 生成的 `PalUnreal-<arch>.apk` 复制为该规范文件名。
- 官方安装版引擎只提供 `Development` / `DebugGame` / `Shipping` 的 Android 预编译引擎库，UBT 会拒绝 `Test` 配置（`Targets cannot be built in the Test configuration with this engine distribution.`）；Android 调试包请使用 `Development`。
- 官方安装版可能缺少 `Engine/Source/ThirdParty/dr_libs/dr_libs/lib/Android/arm64-v8a/libdr_libs_mp3-Android-Shipping.a`，导致链接时 `FMP3Decoder` 未定义。可用 NDK 27.2 为 arm64 编译该静态库并放入上述目录；补齐后需移走/删除 `View/Unreal/Intermediate/Build/Android/a/PalUnreal/<Config>/Makefile.bin` 让 UBT 重新解析库路径。静态库属于本机引擎补齐物，不提交仓库。
- 版本来自 `View/Unreal/Config/DefaultEngine.ini` 的 `StoreVersion` / `VersionDisplayName` 与 `DefaultGame.ini` 的 `ProjectVersion`；当前为 `0.0.6` / `6`。
- 打包脚本会自动补齐 UAT 脚本模块记录、托管绑定 DLL 与用户程序集加载顺序；增量构建约 1 分钟级，首次包含原生目标与 Cook 时更久。
- 校验与 Godot 相同，使用 `aapt2 dump badging` 与 `apksigner verify --print-certs`。

- UnrealSharp 使用 `Mobile20261231`。UE 适配项目导入 `UnrealSharp.Shared.props`，显式列出实际使用的 Glue。移动发布通过本次 `GlueCode.LoadOrder.json` 和发布目录解析绑定，编辑器绑定单独为 Cook 构建。若验证冷构建，不要预先把编辑器 DLL 复制到移动发布目录。
- `GameHost.Contracts.dll` 来自纯 .NET 共享层，`GameHost.Contracts.Unreal.dll` 来自 UE 适配层。两者的项目文件同名，UE 侧通过局部 `Directory.Build.props` 隔离还原目录。打包脚本让生成的 UE 解决方案之外的共享项目继承当前配置，Shipping 发布日志中的两份契约应均来自 Release。

## Unity（PalUnity）

工程基线版本：`View/Unity/ProjectSettings/ProjectVersion.txt` 保持 **6000.7.0b11**（`6000.7` 基线，兼容 Unity 7.0 打开升级）。本机当前用 **7000.0.0b2** 构建，Unity 7 打开工程会自动升级 `Packages/`、`ProjectSettings/` 与 `Assets/Settings/` 部分文件，构建后需还原这些非目标改动。导出 Android 需安装 **Android Build Support** 模块，并在 External Tools 指向本机 Android SDK / NDK（Unity 7 推荐 NDK r27c / 27.2.12479018）与 JDK 17；当前使用 IL2CPP、仅 ARM64。首次构建前若缺少 TMP Essential Resources，可用 `unity assets import` 预导入 `com.unity.ugui` 包中的 `TMP Essential Resources.unitypackage`（该生成目录不提交）。

- Unity 7 / IL2CPP 不会自动注册 Mono `I18N` 代码页；共享 `ModelController/Shared/Polyfills.cs` 的 `TextEncodingCompat` 会显式注册基于 `I18N.CJK` / `I18N.West` 的 `EncodingProvider`（缺少它时游戏加载会报 `No data is available for encoding 936`，而启动器/音乐仍正常）。修改 `Polyfills.cs` 或升级 Unity 后必须重新运行 `build-core.ps1` 并重新打包 APK。`build-core.ps1` 会自动搜索 Hub、标准安装目录与 `C:\Program Files\Unity *` 安装目录；非标准路径可通过 `UNITY_MONO_I18N_DIR` 指定包含 `I18N.CJK.dll` 的 `unityaot-*` 目录。

```powershell
# 先在仓库根生成 MC DLL 到 Assets/Plugins/DotNetPal.Core
powershell -NoProfile -ExecutionPolicy Bypass -File View/Unity/Tools/build-core.ps1 -Configuration Release

# 构建 Android APK（PalAndroidBuild.Build 会显式设置 ARM64）
unity build View/Unity --editor-version 7000.0.0b2 --target Android `
  --execute-method PalAndroidBuild.Build `
  --output "<repo>/build/Unity/PalUnity-Android.apk" `
  --android-export-type apk --allow-dirty-build
```

- 输出：`build/Unity/PalUnity-Android.apk`（包名 `com.github.rpg3d.dotnetpal.unity`，应用名 `PalUnity`，versionName `0.1.0` / versionCode `1`，仅 `arm64-v8a`，IL2CPP Release，未配置 release keystore 时使用 Android Debug 证书签名）。
- 首次从其他 Unity 版本切换后是 IL2CPP 全量冷构建（数分钟）；之后保留 `Library/` 走增量构建。正式签名可通过 Unity CLI 的 `--android-keystore-*` 参数注入。
- 构建脚本：`View/Unity/Assets/Editor/PalAndroidBuild.cs`。
