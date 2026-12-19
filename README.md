# SharpDemo = UE5 + UnrealSharp + OpenPAL3 + Pal3.Unity

简体中文 | [English](README_EN.md)

[下载 Android APK](https://github.com/RPG3D/Pal3.Unreal/releases)

SharpDemo 是 [UnrealSharp](https://github.com/UnrealSharp/UnrealSharp) 移动端移植的验证工程。我们在 UE 5.9 中用 C# 重现五款《仙剑奇侠传》的场景和剧情，借此验证 C# 与 C++ 的互调、托管程序集打包，以及 Mono 和 CoreCLR 在不同平台上的运行表现。

**需要自备原版游戏数据。** APK 和仓库均不包含完整游戏资源。只需准备想玩的那一款，启动后从游戏列表选择即可。

## Android 实机画面（Mono JIT）

| 仙剑奇侠传三 | 仙剑奇侠传三外传·问情篇 |
|:---:|:---:|
| <a href="Docs/images/pal3-android-2x.png"><img src="Docs/images/pal3-android-2x-thumb.jpg" width="400" alt="仙剑奇侠传三 Android 实机画面"></a> | <a href="Docs/images/pal3a-android-2x.png"><img src="Docs/images/pal3a-android-2x-thumb.jpg" width="400" alt="问情篇 Android 实机画面"></a> |

| 仙剑奇侠传五 · 猿啼峰 | 仙剑奇侠传五前传 · 明州 |
|:---:|:---:|
| <a href="Docs/images/pal5-yuanti-android.png"><img src="Docs/images/pal5-yuanti-android-thumb.jpg" width="400" alt="唐雨柔在猿啼峰吹笛，姜云凡在一旁聆听"></a> | <a href="Docs/images/pal5q-mingzhou-android.png"><img src="Docs/images/pal5q-mingzhou-android-thumb.jpg" width="400" alt="明州庙会上，瑕向谢沧行喊话：“快把名号报上来！”"></a> |

## iPad 实机画面（Mono 解释执行）

| 仙剑奇侠传四 · 陈州城 | 仙剑奇侠传四 · 琼华派后山禁地 |
|:---:|:---:|
| <a href="Docs/images/pal4-chenzhou-ipad.png"><img src="Docs/images/pal4-chenzhou-ipad-thumb.jpg" width="400" alt="仙剑奇侠传四在 iPad 上的陈州城剧情画面"></a> | <a href="Docs/images/pal4-ice-sanctum-ipad.png"><img src="Docs/images/pal4-ice-sanctum-ipad-thumb.jpg" width="400" alt="仙剑奇侠传四在 iPad 上的琼华派后山禁地与冰中的玄霄"></a> |

## 准备游戏数据

### Android

安装 APK，将原版数据复制到系统下载目录 `/sdcard/Download/`，保留原有目录结构。首次启动游戏时，按提示在系统设置中授予“所有文件访问”权限，然后返回游戏。

| 游戏 | 目标目录 | 可用来核对路径的文件 |
|---|---|---|
| 仙剑三 | `PAL3/` | `basedata/basedata.cpk` |
| 问情篇 | `PAL3A/` | `basedata/basedata.cpk` |
| 仙剑四 | `PAL4/gamedata/` | `script.cpk` |
| 仙剑五 | `PAL5/` | `Config/Data/MapInfo.ini` |
| 仙剑五前传 | `PAL5Q/` | `Config/Data/MapInfo.ini` |

仙五和前传请分别复制原版安装目录中的数据，保留 `flash/` 下的动画文件。例如，前传的地图配置应位于 `/sdcard/Download/PAL5Q/Config/Data/MapInfo.ini`。

### Windows 与 macOS

启动器会搜索 Steam 主库和其他游戏库。若未找到数据，仙三、问情篇和仙四可在游戏中选择安装目录。仙五和前传可分别设置环境变量 `PAL5_DATA`、`PAL5Q_DATA`，指向包含 `Config` 的安装目录。

### iOS 与 iPadOS

原版数据统一保存在「文件 > 我的 iPad」里的一个共享文件夹（例如 `Downloads`），每款游戏一个子文件夹，目录结构与 Android 的 `/sdcard/Download/` 相同（见上表）。首次使用时打开 SharpDemo 启动器的「数据文件夹」选择该共享文件夹（授权以书签保存）。共享文件夹不属于 SharpDemo，卸载应用不会删除数据，也可以授权给 Godot 版等其他应用共用。

从电脑复制时先传到 SharpDemo 的 `Documents/<游戏>`（仙五和前传分别为 `Documents/PAL5`、`Documents/PAL5Q`），再在启动器的「数据文件夹」中点击「导入 App 内数据」移入共享文件夹；导入完成前请勿卸载应用。已有单游戏书签授权和 `Documents/` 下的数据仍作为兼容回退。

### 从电脑复制到移动设备

仓库中的复制脚本支持 `pal3`、`pal3a` 和 `pal4`，`all` 仅指这三款。脚本会查找 Steam 安装目录，跳过目标端已有的同大小文件。Android 需要 ADB，iOS 需要 Python 和 pymobiledevice3。

| 目标 | Windows | macOS |
|---|---|---|
| Android · 仙剑三 | `CopyGameDataToMobile.bat android pal3` | `./CopyGameDataToMobile.sh android pal3` |
| iOS · 仙剑四 | `CopyGameDataToMobile.bat ios pal4` | `./CopyGameDataToMobile.sh ios pal4` |

## 开发

[Pal3.Unity](https://github.com/0x7c13/Pal3.Unity) 为仙三和问情篇提供了 C# 玩法代码与可运行的对照版本。OpenPAL3 为原版资源格式和脚本行为提供了参考。项目将剧情、存档等逻辑与 UE 渲染和输入分开，五款游戏共用菜单、对白和提示组件。

C# 的静态检查可以在编译时发现类型和接口错误，Visual Studio、Rider 和 VS Code 均可用于调试。UnrealSharp 在构建时生成绑定，通过 `delegate* unmanaged` 调用原生函数，降低跨语言调用开销。

1. 在仓库根目录运行 `git submodule update --init --recursive`。
2. 安装 .NET 10 SDK，使用 UE 5.9 源码构建版打开 `SharpDemo.uproject`。
3. 在 Windows 上打包前，确认项目已关联本机引擎，并将 `BuildAndroid.bat` 中的 `ANDROID_HOME` 和 `NDKROOT` 改为本机路径。运行 `BuildAndroid.bat Test` 后，安装包位于 `ArchivedBuilds/Android/SharpDemo-Android-Test-arm64.apk`。

编辑器和移动端默认使用 Mono，Win64 打包版本默认使用 CoreCLR。详见[构建与工程说明](Docs/MANAGED_GAME_MODULES.md)。

powered by UnrealEngine  UnrealSharp  OpenPAL3  PAL3.Unity
