# SharpDemo · UnrealSharp 移动端移植验证工程

简体中文 | [English](README_EN.md)

**SharpDemo 的核心目标是让 [UnrealSharp](https://github.com/UnrealSharp/UnrealSharp) 在 Android 和 iOS 上运行 C# 游戏逻辑。** 我们用 UE 5.9 验证托管程序集打包、.NET 运行时启动和 C# 与 C++ 互调，并在真机上调试和分析性能。

**Gameplay 主要从 DotNetPal 同步。** 本仓库主要开发 UnrealSharp 移动版，用现有五款仙剑验证启动、渲染、输入、互操作、热重载与真机打包。

## 工程与同步

UE 工程入口是 [PalUnreal.uproject](View/Unreal/PalUnreal.uproject)，共享 C#、CLI 和测试使用 [DotNetPal.sln](DotNetPal.sln)。目录结构与 DotNetPal 对齐，保留 `ModelController`、`View/Shared`、`View/Cli` 和 `View/Unreal`。同步排除 Godot、Unity 前端以及古剑三专属目录。共享层可保留相关通用逻辑，游戏菜单和发布清单只启用五款仙剑。

在仓库根目录使用 Python 3.10+ 和 Git。默认读取同级的 `../DotNetPal`，可用 `--source F:/Code/DotNetPal` 指定其他本地工作区。

```powershell
python Tools/sync-dotnetpal.py          # 预览新增、修改和删除
python Tools/sync-dotnetpal.py --apply  # 应用并更新清单
python Tools/sync-dotnetpal.py --check  # 有待同步变更时返回 1
```

脚本读取上游 Git 已跟踪文件的工作区内容，包含未提交修改，额外纳入移动端还原所需的 `GameHost.Contracts/Directory.Build.props`。它用[文件清单](Tools/dotnetpal-files.txt)记录导入结果。每次 `--apply` 实际更新文件或清单时，会在[同步历史](Tools/dotnetpal-sync-history.txt)末尾追加一行 DotNetPal 的完整 HEAD 哈希。同步范围内有未提交改动时，行尾会标记 `dirty`。上游和本地同时改动同一文件时，脚本会在写入前列出冲突。UnrealSharp 子模块由本仓库独立管理。开发分工与验证命令见 [AGENTS.md](AGENTS.md)。

[UnrealSharp 移动端适配分支](https://github.com/RPG3D/UnrealSharp/tree/Mobile20261231) · [下载 Android APK（UE 版，文件名以 `Pal3.Unreal-` 开头）](https://github.com/RPG3D/Pal3.Unreal/releases)

## 为什么选择 UnrealSharp 和 C#

- **编译时就能发现接口错误。** UnrealSharp 为 UE 的类、属性和方法生成强类型 C# 绑定。比如 C++ 改了方法签名，重新生成绑定后，编译器就能指出需要修改的调用点。使用动态类型的 Lua 或 JavaScript 时，这类错误往往要等到执行相应脚本才会暴露。
- **开发和调试工具成熟。** 使用 .NET SDK 构建，在 Visual Studio、Rider 或装有 C# 扩展的 VS Code 中查找引用、跨项目重构、设断点和检查调用栈。相比之下，在 UE 中嵌入 Lua 或 QuickJS 通常还要为宿主额外接入调试器。
- **高频调用开销低。** UnrealSharp 在构建时生成 UE API 的绑定代码，C# 通过 `delegate* unmanaged` 函数指针直接调用 C++ 导出入口，减少每帧更新角色、镜头和 UI 时的动态查找与分发开销。
- **同一套 C# 代码可以跨平台运行。** Android 上的 Mono JIT 将 C# 编译产生的中间语言（IL） 转为机器码，iOS 上的 Mono 解释器可以直接执行同一份 IL。
- **通过 MVC 解耦玩法与引擎。** 模型（Model）管理游戏数据和状态，控制器（Controller）处理剧情推进、战斗结算和存读档，视图（View）负责对接引擎的渲染、音频、输入和 UI。迁移到同样支持 C# 的 Unity 或 Godot 时，可以复用模型和控制器，集中适配视图层。

## 如何验证移动端适配

| 运行环境 | 默认运行时 | 主要验证内容 |
|---|---|---|
| Android | Mono JIT | 在 ARM64 真机上加载托管程序集，执行 C# 逻辑并调用 UE 原生接口 |
| iOS / iPadOS | Mono 解释器 | 在不使用 JIT 的情况下运行同一套 C# 逻辑 |
| UE 编辑器 | Mono JIT | 调试 C# 代码、验证热重载，复现和定位真机问题 |
| Win64 打包游戏 | CoreCLR | 对照桌面与移动端的运行时行为 |

移动端 CoreCLR 也是适配方向，需要单独构建和验证。运行时选择、打包与热重载流程见[构建与工程说明](Docs/MANAGED_GAME_MODULES.md)。

## 为什么用《仙剑奇侠传》做验证

一次切图就会涉及 C# 读取原版资源、调用 C++ 创建网格和贴图、更新 UI，以及释放上一张地图的对象。通过剧情点反复进入同一场景，可以对比不同平台的画面、加载时间和内存占用。

项目从移植 [Pal3.Unity](https://github.com/0x7c13/Pal3.Unity) 起步。它提供了仙三和问情篇的 C# 玩法代码，以及可运行的 Unity 对照版本。[OpenPAL3](https://github.com/dontpanic92/OpenPAL3) 为资源格式和脚本行为提供了参考。五款游戏在 UE 中共用菜单、对白和提示组件。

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

## DotNetPal 移动端实机画面

点击缩略图查看原图。以下画面来自 DotNetPal 的 Unreal 和 Godot 版本。古剑三仅在此展示，SharpDemo 的运行和打包范围仍为五款仙剑。

| 启动首页 · 月夜<br>Unreal · iPad | 启动首页 · 听雨<br>Godot · iPad |
|:---:|:---:|
| <a href="Docs/images/01-Unreal-Home.png"><img src="Docs/images/01-Unreal-Home-thumb.jpg" width="400" alt="湖面倒映着月光，右侧列出六款游戏"></a> | <a href="Docs/images/02-Godot-Home.png"><img src="Docs/images/02-Godot-Home-thumb.jpg" width="400" alt="雨落湖心，亭中亮着灯"></a> |

| 仙剑奇侠传三 · 渝州<br>Godot · iPad | 仙剑三外传·问情篇 · 里蜀山<br>Godot · iPad |
|:---:|:---:|
| <a href="Docs/images/03-iPad-Godot-PAL3-Yuzhou.png"><img src="Docs/images/03-iPad-Godot-PAL3-Yuzhou-thumb.jpg" width="400" alt="景天站在永安当门口"></a> | <a href="Docs/images/04-iPad-Godot-PAL3A-Lishushan.png"><img src="Docs/images/04-iPad-Godot-PAL3A-Lishushan-thumb.jpg" width="400" alt="南宫煌初入里蜀山"></a> |

| 仙剑奇侠传四 · 青鸾峰<br>Unreal · iPad | 仙剑奇侠传四 · 幻瞑界<br>Godot · iPad |
|:---:|:---:|
| <a href="Docs/images/05-iPad-Unreal-PAL4-Qingluan.png"><img src="Docs/images/05-iPad-Unreal-PAL4-Qingluan-thumb.jpg" width="400" alt="云天河站在青鸾峰的石阶旁"></a> | <a href="Docs/images/06-iPad-Godot-PAL4-Huanming.png"><img src="Docs/images/06-iPad-Godot-PAL4-Huanming-thumb.jpg" width="400" alt="云天河走上紫色晶石环绕的桥"></a> |

| 仙剑奇侠传五 · 苍木山<br>Godot · Android | 仙剑奇侠传五前传 · 司云崖<br>Godot · iPad |
|:---:|:---:|
| <a href="Docs/images/07-Android-Godot-PAL5-Cangmu.png"><img src="Docs/images/07-Android-Godot-PAL5-Cangmu-thumb.jpg" width="400" alt="阳光穿过树冠，姜云凡面前的山路上飞舞着蝴蝶"></a> | <a href="Docs/images/08-iPad-Godot-PAL5Q-Siyun.png"><img src="Docs/images/08-iPad-Godot-PAL5Q-Siyun-thumb.jpg" width="400" alt="夏侯瑾轩一行人在司云崖的山道上"></a> |

| 古剑奇谭三 · 光明野<br>Unreal · iPad | 古剑奇谭三 · 白梦泽<br>Unreal · Android |
|:---:|:---:|
| <a href="Docs/images/09-iPad-Unreal-Gujian3-Guangmingye.png"><img src="Docs/images/09-iPad-Unreal-Gujian3-Guangmingye-thumb.jpg" width="400" alt="玄戈在金色草海中嘱咐战士回城"></a> | <a href="Docs/images/10-Android-Unreal-Gujian3-Baimengze.png"><img src="Docs/images/10-Android-Unreal-Gujian3-Baimengze-thumb.jpg" width="400" alt="云无月在水边与北洛交谈"></a> |

## 运行示例

**请自备正版游戏数据。** APK 和仓库均不包含完整游戏资源，只需准备想体验的那一款。

- **Android / iOS**　打开游戏列表中的「安装帮助」，点击「复制」，把提示词发给电脑上的 AI 助手，按提示传输数据并完成授权。
- **Windows / macOS**　启动器会自动查找 Steam 游戏库。未找到时，仙三、问情篇和仙四可手动选择目录，仙五和前传可分别设置 `PAL5_DATA` 和 `PAL5Q_DATA`，指向包含 `Config/Data/MapInfo.ini` 的游戏目录。

powered by UnrealEngine  UnrealSharp  OpenPAL3  PAL3.Unity
