# Shared Conventions

跨游戏、跨 View 必须遵守的公共契约。

## 分层与命名

| ID | 级别 | 要求 | 证据 |
| --- | --- | --- | --- |
| `SHARED.ARCH.LAYER.001` | 必须 | `ModelController/` 是纯 .NET C# 单一源码树，多目标 `net10.0;netstandard2.1`；不得引用 `Godot`、`UnityEngine`、引擎绑定程序集或引擎原生程序集，不得使用引擎条件编译分支。 | `[MC]` |
| `SHARED.ARCH.NAMES.001` | 必须 | 保持既有程序集/命名空间名称（`Pal3.Core`、`Pal4.Core`、`Pal5.Core`、`Pal5.Runtime`、`Pal.UI`、`GameHost.Contracts` 等）；View 标识为 `PalUnreal`、`PalGodot`、`PalUnity`；Unreal C++ 模块为 `PalUnreal`，托管绑定为 `PalUnreal.dll`。 | `[MC]` |
| `SHARED.ARCH.UNITY.001` | 必须 | `View/Unity/Assets/**/*.cs` 必须保持 C# 9 兼容（块作用域命名空间、无 `global using`/`required`/原始字符串/主构造函数/`record struct`/集合表达式/结构体 `with`/列表模式）。MC 与其它 .NET SDK 项目可使用新语法，但必须同时编译 `net10.0` 与 `netstandard2.1`，缺失 BCL API 放到 `ModelController/Shared/Polyfills.cs`。 | `[MC]` |
| `SHARED.ARCH.REFS.001` | 必须 | `View/Godot`、`View/Unity`、`View/Unreal`、`View/Cli` 只通过相对引用或 DLL 消费 `ModelController/`；禁止盘符绝对路径和 `SharpDemoDir` 链接。 | `[MC]` |

## 坐标与单位

| ID | 级别 | 要求 | 证据 |
| --- | --- | --- | --- |
| `SHARED.COORD.001` | 必须 | Core 解析器保留原版文件坐标/格式语义；MC Runtime 统一转换到规范 `SceneUnits` 坐标（Y 向上、单位米，见 `ModelController/Pal3.Runtime/Navigation/SceneUnits.GameBox.cs` 及 `MovementPath.cs` 中的 `partial class SceneUnits`）；View 只在渲染/输入边界做展示换算，不得在 View 内复制一套独立轴/偏航规则。 | `[MC]` |
| `SHARED.COORD.002` | 必须 | Unity 为左手系，直接使用 MC `SceneUnits`，不镜像 X；Godot 为右手系，在边界镜像 X。相机、角色 yaw、GameBox、CVD/MV3 的换算集中在 MC，不允许各 View 自行加轴翻转。 | `[MC]` |
| `SHARED.COORD.003` | 建议 | 涉及原版三角/扇区绕序时，在 View 导入阶段按引擎坐标系统一处理，不改写 MC 解析出的源数据。 | `[MC]` |

## 数据发现与资源

| ID | 级别 | 要求 | 证据 |
| --- | --- | --- | --- |
| `SHARED.DATA.001` | 必须 | 原版游戏数据只在本机提供（环境变量或平台候选目录），不提交进仓库、不打包进 APK、不写入日志。数据发现逻辑统一放在 MC，View 不自建搜索顺序。 | `[MC]` |
| `SHARED.DATA.002` | 必须 | 游戏目录以 `ModelController/Shared/Data/Games.json` 为权威目录（当前含 pal3/pal3a/pal4/pal5/pal5q；项目阶段内 Gujian3 仅作本地分支扩展，不改变公共目录契约）。View 启动器列表与入口程序集/启动程序集从该目录读取。 | `[MC]` |
| `SHARED.DATA.003` | 必须 | 各游戏 Core 通过 VFS/解析器读取原版文件，包含大小写回退与必要容错；损坏的可选地图块不得导致整张地图不可加载。 | `[MC]` |
| `SHARED.ENCODING.001` | 必须 | 旧代码页（GBK/CP936、Big5 等）统一走 `Pal.Compat.TextEncodingCompat.GetEncoding`；`netstandard2.1`（Unity）下必须显式注册基于 Mono `I18N.CJK` / `I18N.West` 的 `EncodingProvider`——Unity 7 / IL2CPP 不再自动注册代码页，直接 `Encoding.GetEncoding(936)` 会抛 `NotSupportedException`。修改 `Polyfills.cs` 后必须重跑 `View/Unity/Tools/build-core.ps1` 并重新生成 Unity APK。 | `[MC]` `ModelController/Shared/Polyfills.cs` |

## UI 布局与字体

| ID | 级别 | 要求 | 证据 |
| --- | --- | --- | --- |
| `SHARED.UI.LAYOUT.001` | 必须 | 共享 UI 布局的权威文件在 `ModelController/Pal.UI/Layouts/`，并作为嵌入资源编入 `Pal.UI`。Godot 直接从程序集读取；Unity/Unreal 通过 `Tools/sync-view-assets.ps1` 同步副本。不得在 View 中另建一份长期分叉的布局 JSON。 | `[MC]` |
| `SHARED.UI.LAYOUT.002` | 必须 | 三端用 `PalUiFramework.UiLayout` 解析节点、ID、按键与时间轴。新增控件或字段先更新共享契约和测试，再改各端适配器。 | [解析器](../../../View/Shared/PalUiFramework/UiLayout.cs) |
| `SHARED.UI.STYLE.001` | 必须 | 顶层 `styles` 定义命名样式。节点的 `style` 引入默认值，节点显式值优先。样式不能提供 `id`、`child`、`children` 或嵌套 `style`。同级画布元素按 `zorder` 排序，同层保持文件顺序。 | [示例](../../../ModelController/Pal.UI/Layouts/Shared/ClientMessage.json) |
| `SHARED.UI.SURFACE.001` | 约定 | `image.externalSurface` 表示宿主提供逐帧画面。Godot 绑定着色器，Unity 用 RawImage 显示外部纹理。解码和纹理释放由提供者负责。普通图集使用标准 `image`。 | [视频布局](../../../ModelController/Pal.UI/Layouts/Shared/MovieOverlay.json) |
| `SHARED.UI.ANIM.001` | 必须 | 同一个文档只由一个时钟推进。共享轨道通过 `UiPlayer` 取样，特定宿主可整段回退。页面退出释放文档和本地资源。 | [动画契约](../../PAL_UI_FRAMEWORK.md) |
| `SHARED.UI.FONT.001` | 建议 | 中文字体资源按 View 目录存放并在同步/构建阶段校验；不要在规范或代码中假设系统字体可用。 | `[MC]` |

## 输入

| ID | 级别 | 要求 | 证据 |
| --- | --- | --- | --- |
| `SHARED.INPUT.001` | 必须 | 共享层只定义动作/状态语义（如移动、交互、确认、取消、菜单、战斗动作、点击队列）；具体键盘/手柄/触屏映射由各 View 实现，但同一语义在三端保持一致。 | `[MC]` |
| `SHARED.INPUT.002` | 必须 | 性能 HUD 切换统一为 `F3`、三指轻触或暂停/菜单统计入口；三端都使用三指而不是四指，避免与 Unreal 四指控制台弹窗冲突。 | `[MC]` `Docs/PERFORMANCE_PROFILE.md` |
| `SHARED.INPUT.003` | 必须 | 触屏 UI 点击与虚拟摇杆使用共享布局中的按钮/摇杆区域；处理触摸与鼠标事件时不得重复触发同一动作。 | `[MC]` |

## 音频与视频

| ID | 级别 | 要求 | 证据 |
| --- | --- | --- | --- |
| `SHARED.AV.001` | 必须 | 音视频资源 ID、路径解析、音乐/音效/语音表由 MC 解析和调度；View 只负责解码和输出。原版音频/视频文件不提交、不打包。 | `[MC]` |
| `SHARED.AV.002` | 必须 | 各 View 可使用平台解码路径：Godot 侧 MP3 走 `AudioStreamMP3` 内存字节；Unity 侧需要落盘临时文件并使用 MPEG 音源；Unreal 侧使用引擎 `FMP3Decoder`（`dr_libs`）或等价桥接。同一资源在各端的采样率/声道/循环/音量行为需一致。 | `[MC]` |
| `SHARED.AV.003` | 建议 | 新增原生编解码依赖时通过 View 本地二进制/模块接入，不引入 MC 引擎依赖；跨端视频/音频能力差异记录在对应游戏 `AUDIO_VIDEO.md` 与 `CONFORMANCE.md`。 | `[MC]` |

## 性能 HUD

| ID | 级别 | 要求 | 证据 |
| --- | --- | --- | --- |
| `SHARED.PERF.001` | 必须 | 性能 HUD 使用 `ModelController/Pal.UI/PerformanceProfile.cs`（150 帧历史、250 ms 墙钟窗口、`Off/Basic/Detail/Full`）与 `PerformanceHudLayout.cs`；环境变量 `DOTNETPAL_PROFILE=1|detail|full`（Godot 兼容 `PAL5_GODOT_STATS`）。 | `[MC]` `Docs/PERFORMANCE_PROFILE.md` |
| `SHARED.PERF.002` | 必须 | 各端数据源按 `Docs/PERFORMANCE_PROFILE.md` 的表格实现；`Process max`/`Physics max` 为 250 ms 窗口内最大值；Unity Release 的 VRAM 使用引擎跟踪的纹理/RT 内存，不调用返回 0 的驱动 API。 | `[MC]` `Docs/PERFORMANCE_PROFILE.md` |

## 验证门禁

| ID | 级别 | 要求 | 证据 |
| --- | --- | --- | --- |
| `SHARED.TEST.001` | 必须 | 修改共享代码/资源或 View 资产映射后至少通过：`Tools/verify-boundaries.ps1`、`Tools/sync-view-assets.ps1`、`dotnet build DotNetPal.sln -c Debug`；涉及 netstandard2.1 时通过 `View/Unity/Tools/build-core.ps1`。 | `[MC]` |
| `SHARED.TEST.002` | 必须 | 涉及渲染/光影改动时，除构建外还要用固定的地图/相机/标题场景对比图或抓帧记录验证，并在对应游戏 `VERIFICATION.md` 记录复现命令与结果。 | `[MC]` |
| `SHARED.TEST.003` | 建议 | 涉及移动端渲染/性能改动时，按 `View/Godot/Docs/ANDROID_RENDER_PERF.md` 与 `Docs/PERFORMANCE_PROFILE.md` 在真机采集 FPS/帧时间/内存，区分引擎基线和游戏逻辑开销。 | `[MC]` |
