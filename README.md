# SharpDemo = UE5 + UnrealSharp + OpenPAL3 + Pal3.Unity

简体中文 | [English](README_EN.md)

[下载 Android APK](https://github.com/RPG3D/Pal3.Unreal/releases)

SharpDemo 是 UnrealSharp 移动端移植的配套工程，通过实际游戏验证 C# 与 UE5 的绑定、托管程序集打包，以及 Mono 和移动端 CoreCLR 运行时。游戏菜单收录《仙剑奇侠传三》《仙剑奇侠传三外传·问情篇》《仙剑奇侠传四》《仙剑奇侠传五》和《仙剑奇侠传五前传》，可选游戏因平台而异。[UnrealSharp 上游](https://github.com/UnrealSharp/UnrealSharp)

## Android 实机画面（Mono JIT）

| 仙剑奇侠传三 | 问情篇 |
|:---:|:---:|
| <a href="Docs/images/pal3-android-2x.png"><img src="Docs/images/pal3-android-2x-thumb.jpg" width="400" alt="仙剑奇侠传三 Android 实机画面"></a> | <a href="Docs/images/pal3a-android-2x.png"><img src="Docs/images/pal3a-android-2x-thumb.jpg" width="400" alt="问情篇 Android 实机画面"></a> |

## iPad 实机画面（Mono interp）

| 仙剑奇侠传四 · 陈州城 | 仙剑奇侠传四 · 后山禁地 |
|:---:|:---:|
| <a href="Docs/images/pal4-chenzhou-ipad.png"><img src="Docs/images/pal4-chenzhou-ipad-thumb.jpg" width="400" alt="仙剑奇侠传四在 iPad 上的陈州城剧情画面"></a> | <a href="Docs/images/pal4-ice-sanctum-ipad.png"><img src="Docs/images/pal4-ice-sanctum-ipad-thumb.jpg" width="400" alt="仙剑奇侠传四在 iPad 上的琼华派后山禁地与冰中的玄霄"></a> |

## Windows 实机画面

| 仙剑奇侠传五 · 狂风寨 | 仙剑奇侠传五前传 · 明州 |
|:---:|:---:|
| <a href="Docs/images/pal5-kuangfengzhai-win64.png"><img src="Docs/images/pal5-kuangfengzhai-win64.png" width="400" alt="仙剑奇侠传五开场的狂风寨水车和瀑布"></a> | <a href="Docs/images/pal5q-mingzhou-win64.png"><img src="Docs/images/pal5q-mingzhou-win64.png" width="400" alt="仙剑奇侠传五前传的明州街道与庙会人群"></a> |

## 为什么选择 UnrealSharp 和 Pal3.Unity

C# 的强类型和编译检查能提前发现调用错误，Visual Studio、Rider 和 VS Code 提供成熟的调试工具。.NET JIT 将 IL 编译为机器码。UnrealSharp 静态生成绑定，通过 `delegate* unmanaged` 直接调用原生入口，减少跨语言调用的开销。

Pal3.Unity 有完整的 Unity 版本可作对照，代码分层清晰，便于复用 C# 玩法。RPG 流程能覆盖场景、剧情、动画、音视频、UI 和存读档。[Pal3.Unity 上游](https://github.com/0x7c13/Pal3.Unity)

## 运行游戏

游戏需要自备原版数据。选中游戏后，按平台准备数据：

- **Windows、macOS** 会自动查找 Steam 主库和其他游戏库。找不到有效数据时，在游戏中选择原版游戏目录。
- **Android** 从下载目录读取 `PAL3`、`PAL3A`、`PAL4/gamedata`、`PAL5` 和 `PAL5Q`。
- **iOS** 从应用的 Documents 目录读取 `PAL3`、`PAL3A` 和 `PAL4/gamedata`，也可使用游戏内目录选择器。《仙剑奇侠传五前传》暂未开放 iOS 入口。

复制数据（目标文件大小一致时自动跳过）：

Windows：

```bat
CopyGameDataToMobile.bat
CopyGameDataToMobile.bat android all
CopyGameDataToMobile.bat ios pal4
```

macOS：

```bash
./CopyGameDataToMobile.sh
./CopyGameDataToMobile.sh android all
./CopyGameDataToMobile.sh ios pal4
```

Windows 复制到 iOS 需要 Python + pymobiledevice3；PAL4 可选 MP4 放在 `Saved/Movies/PAL4-movies`。旧的 `CopyGameDataToAndroid.bat` / `CopyGameDataToIOS.*` 仍然可用。

## 开发

初始化 Git 子模块，使用与项目匹配的 UE 源码构建(UE 5.9)和 .NET 10 打开 `SharpDemo.uproject`。编辑器和移动端打包游戏默认使用 Mono，Win64 打包游戏默认使用 CoreCLR。Windows 上可运行 `BuildAndroid.bat` 打包 Android APK。[构建与工程说明](Docs/MANAGED_GAME_MODULES.md)

powered by UnrealEngine  UnrealSharp  OpenPAL3  PAL3.Unity
