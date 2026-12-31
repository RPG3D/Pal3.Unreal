# MyGUI 跨引擎客户端 UI 接入研究

**主线采用 [PalUiFramework](PAL_UI_FRAMEWORK.md) 和三端原生控件。** MyGUI 的 Win64 实验已保存在本地 `mygui` 分支的 `8a0a71d`。该分支的 `Docs/MYGUI_BACKEND.md` 记录构建和多页面验证。以下保留实验前的静态研究，供将来评估跨引擎自绘需求时参考。

最初的验证计划是先用 Godot .NET 做一个可切回现有界面的启动器原型。把 UI 行为和控件树放在共享层，每个引擎只接收绘制批次、管理本地纹理和转发输入。Godot 首选 C# Addon，Unity 使用 C# 和原生插件，Unreal 使用项目级 UMG/Slate 模块配合 UnrealSharp。三条路线都可以从公开接口起步，应用开发者不需要编写 GDScript，也不需要修改 UE、Unity 或 Godot 的引擎源码。

本文是**静态可行性研究**。范围是打包客户端的屏幕空间 UI，编辑器换肤、世界空间面板和完整可视化设计器不在首期范围。下文的类型、目录和调用流程属于原始提案，实施情况以实验分支为准。现行约束见 [共享约定](Specs/Shared/CONVENTIONS.md)、[PAL5 UI 规范](Specs/PAL5/UI.md) 与 [输入规范](Specs/PAL5/INPUT.md)。

| 需要做的判断 | 建议 | 何时重新评估 |
| --- | --- | --- |
| 只是改善某个客户端的外观 | 先用现有控件和新皮肤做对照样张 | 三端仍需分别维护排版、行为和视觉修正时，再评估统一运行时 |
| 三端共用完整的 UI 实现 | 共享 C# 界面代码、MyGUI 原生运行时和绘制数据格式 | 多点触控、中文排版或移动端部署达不到现有体验时暂停扩大迁移 |
| Godot 是否需要内建模块 | 先验证 C# Addon，保留原生提交路径 | 实测表明耗时集中在顶点转换和提交，或缺少必要的公开接口时再下沉 |
| 是否改用 NoesisGUI | 借鉴其宿主设计，单独评估 XAML 工作流 | 团队决定采用 XAML、设计工具和相应 SDK，并验证 Godot 移动端支持后再选型 |

## 1. 当前已经共享了什么

研究基线为 DotNetPal `eaba995`、UnrealSharp `c0e84c6e`、UE 5.9、Godot 4.9-dev 本地源码 `7bd9851873`，Unity 项目基线见 [ProjectVersion.txt](../View/Unity/ProjectSettings/ProjectVersion.txt)。下文引用的第三方源码固定到调研时的提交，方便后续重查。

[Pal.UI](../ModelController/Pal.UI/Pal.UI.csproj) 已经包含布局资源、菜单控制器、富文本处理和部分输入状态。它从同一份 C# 源码构建 `net10.0` 与 `netstandard2.1`。三端还分别实现了从布局到控件树的转换。

| 前端 | 当前入口 | 迁移时需要隔离的细节 |
| --- | --- | --- |
| PalGodot | [PalLayouts](../View/Godot/Scripts/PalLayouts.cs)、[PalJsonUi](../View/Godot/Scripts/PalJsonUi.cs) | 从程序集读资源，创建 `Control`、`Label`、`TextureRect` 等，使用 `Clicked` 事件 |
| PalUnity | [PalJsonUi](../View/Unity/Assets/Scripts/View/PalJsonUi.cs) | uGUI、TMP、`RectTransform`、`ScrollRect` 和 EventSystem，使用 `Clicked` 事件 |
| PalUnreal | [JsonWidget.h](../View/Unreal/Source/RuntimeWidgetLayout/Public/JsonWidget.h)、[JsonWidget.cpp](../View/Unreal/Source/RuntimeWidgetLayout/Private/JsonWidget.cpp) | C++ 构建 UMG 控件树，C# 通过 UnrealSharp 调用 `SetElement*`、`ConsumeClickedButton` 等接口 |

[共享布局目录](../ModelController/Pal.UI/Layouts/) 继续作为权威来源。Godot 保持读取嵌入资源，Unity 和 UE 保持使用 [同步脚本](../Tools/sync-view-assets.ps1) 分发的副本。把布局交给 MyGUI 时，复用现有 [CEGUI 转换器](../ModelController/Pal.UI/CeguiLayoutTranslator.cs)、[布局调整](../ModelController/Pal.UI/PresentationLayout.cs) 和 [存档菜单生成器](../ModelController/Pal.UI/SaveMenuLayout.cs)。首期不要求将现有文件改写为 MyGUI XML。

### 1.1 布局规模和映射

目录内有 27 个 JSON 文件。其中 24 个带 `root`，另有两份主题和一份语言表。递归统计全部 JSON 得到 279 个带字符串 `type` 的对象，其中 7 个是主题中的 `border` 样式。只统计 `root` 子树得到 **272 个节点、9 种类型**。另有两份 XML，运行时生成的行、菜单、XML 转换结果和手写控件均未计入。

| 节点 | 数量 | 初步映射 | 首先验证 |
| --- | ---: | --- | --- |
| `button` | 80 | Button + Skin | 普通、悬停、按下、禁用、焦点和单次触发 |
| `text` | 63 | TextBox | 字号、字距、对齐、换行、描边与阴影 |
| `canvas` | 56 | 容器 Widget | 锚点、设计尺寸、嵌套坐标和绘制顺序 |
| `border` | 32 | 纯色或九宫格皮肤 | 圆角、透明混合、装饰层输入穿透 |
| `image` | 19 | ImageBox | 图集区域、保持比例、动态头像 |
| `progressbar` | 10 | ProgressBar 或裁剪填充图 | 极值、填充方向、动态更新 |
| `scrollbox` | 6 | ScrollView | 子树裁剪、滚轮、拖动取消点击、位置重置 |
| `richtext` | 4 | 分段文字渲染适配 | 复用 [RichTextMarkup](../ModelController/Pal.UI/RichTextMarkup.cs) 语义，校验色标、换行和测量 |
| `switcher` | 2 | 互斥显示的页面容器 | 隐藏页释放焦点和指针捕获，不参与命中 |

在仓库根目录可用以下只读脚本复核统计。数量反映静态布局规模，不能用于推算运行时批次或迁移完成度。

```python
from collections import Counter
import json
from pathlib import Path

def types(value):
    if isinstance(value, dict):
        if isinstance(value.get("type"), str):
            yield value["type"]
        for child in value.values():
            yield from types(child)
    elif isinstance(value, list):
        for child in value:
            yield from types(child)

files = Path("ModelController/Pal.UI/Layouts").rglob("*.json")
docs = [json.loads(p.read_text(encoding="utf-8-sig")) for p in files]
roots = [doc["root"] for doc in docs if "root" in doc]
print(len(docs), len(roots), Counter(types(docs)), Counter(types(roots)))
```

### 1.2 接口相似，行为仍有差异

- **启动器**。三端都有 `host_selected`、`host_error` 和 `host_start`。但 [Godot](../View/Godot/Data/GameLauncher.json) 与 [Unity](../View/Unity/Assets/StreamingAssets/Data/GameLauncher.json) 使用 `host_data_folder`，[UE](../View/Unreal/Script/GameHost/Resources/GameLauncher.json) 使用 `host_data`，还有帮助、语言切换等按钮。保留各 View 的布局和平台能力，将控件 ID 映射到共享动作。游戏目录仍以 [Games.json](../ModelController/Shared/Data/Games.json) 为准。
- **事件顺序**。[PAL5.UI.INPUT.001](Specs/PAL5/UI.md) 约定默认队列长度 16，[战斗布局](../ModelController/Pal.UI/Layouts/Pal5/Pal5Battle.json) 也显式写了 16。UE 的 `BuildFromJson` 读取缺省值 1，并限制在 1 到 64，队满时移除最旧项。Godot 和 Unity 的按钮直接发 C# 事件。原型要分别测试显式容量、缺省容量和连续点击。PAL5 按规范验收，其他界面的兼容差异单独记录。
- **控件对象外泄**。[Godot 对话框](../View/Godot/Scripts/PalDialogView.cs) 和 [Unity 对话框](../View/Unity/Assets/Scripts/View/PalDialogView.cs) 直接取得引擎控件。应提取“取得可见范围”“命中推进区域”等语义接口，避免把引擎对象传进共享逻辑。
- **资源可见性**。当前 `Pal.UI.csproj` 对 XML 只嵌入 `Layouts/Shared/*.xml`。[UE 的 PAL4 入口](../View/Unreal/Script/Pal4.Frontend/APal4Driver.cs) 还使用 [Pal4TitleMenu.xml](../ModelController/Pal.UI/Layouts/Pal4/Pal4TitleMenu.xml)。迁移这一页前要分别验证三端能读到 XML 及其主题，避免把资源缺失误判为控件解析失败。
- **绕过 JSON 的界面**。[Godot 标题菜单](../View/Godot/Scripts/TitleMenu.cs) 和 [Unity 标题菜单](../View/Unity/Assets/Scripts/View/TitleMenu.cs) 还有手工建树、图片和命中区域逻辑。UE 还有材质、动画、本地化等扩展。支持 9 类节点只能覆盖一部分工作。

## 2. 参考实现与选型依据

### 2.1 MyGUI 提供哪些能力

调研版本为 [MyGUI `7d51cc8c`](https://github.com/MyGUI/mygui/tree/7d51cc8c00e7b3bc47cd0270ae65868b70572409)。这里指保留模式的 MyGUI，控件树跨帧保存。可复用其控件、布局、皮肤和字形管理。我们需要实现平台接口，让它使用宿主的资源、输入和 GPU。

| 上游接口 | 可复用的边界 | 对 DotNetPal 的含义 |
| --- | --- | --- |
| [RenderManager](https://github.com/MyGUI/mygui/blob/7d51cc8c00e7b3bc47cd0270ae65868b70572409/MyGUIEngine/include/MyGUI_RenderManager.h) | 视图大小、帧事件、创建纹理与顶点缓冲、触发绘制 | 由一个共享原生层驱动，按视图尺寸更新 |
| [IRenderTarget](https://github.com/MyGUI/mygui/blob/7d51cc8c00e7b3bc47cd0270ae65868b70572409/MyGUIEngine/include/MyGUI_IRenderTarget.h#L28)、[VertexData](https://github.com/MyGUI/mygui/blob/7d51cc8c00e7b3bc47cd0270ae65868b70572409/MyGUIEngine/include/MyGUI_VertexData.h) | `doRender(buffer, texture, count)` 提供三角形顶点、纹理和数量，每个普通四边形有 6 个顶点 | 可以收集批次。索引、裁剪矩形和资源 ID 需要适配层自己定义 |
| [ITexture](https://github.com/MyGUI/mygui/blob/7d51cc8c00e7b3bc47cd0270ae65868b70572409/MyGUIEngine/include/MyGUI_ITexture.h)、[DataManager](https://github.com/MyGUI/mygui/blob/7d51cc8c00e7b3bc47cd0270ae65868b70572409/MyGUIEngine/include/MyGUI_DataManager.h) | 纹理创建和锁定、数据流读取 | 对接打包资源和动态字体图集，不能假定存在桌面文件路径 |
| [InputManager](https://github.com/MyGUI/mygui/blob/7d51cc8c00e7b3bc47cd0270ae65868b70572409/MyGUIEngine/include/MyGUI_InputManager.h)、[Gui](https://github.com/MyGUI/mygui/blob/7d51cc8c00e7b3bc47cd0270ae65868b70572409/MyGUIEngine/include/MyGUI_Gui.h) | 鼠标、键盘注入与单例管理 | 独立手指、多窗口、多实例和热重载需专门设计 |

官方 [Wrapper 构建选项](https://github.com/MyGUI/mygui/blob/7d51cc8c00e7b3bc47cd0270ae65868b70572409/CMakeLists.txt#L85) 限定 Windows，[MyGUI_Sharp 项目](https://github.com/MyGUI/mygui/blob/7d51cc8c00e7b3bc47cd0270ae65868b70572409/Wrappers/MyGUI_Sharp/MyGUI_Sharp.csproj#L13) 目标是 .NET Framework 3.5。可以借鉴其 P/Invoke 和生成绑定思路。对于 .NET 10、Unity IL2CPP 和 iOS NativeAOT，建议围绕实际需要的控件和批次重新定义小型 C ABI，先证明启动器链路，再决定是否扩展为通用绑定。

### 2.2 NoesisGUI 的参考价值

NoesisGUI 使用自己的运行时、XAML 和渲染设备。下列源码说明了引擎可以承载外部 UI 的方式。MyGUI 需要自己的实现，两者的控件和渲染设备接口不能直接互换。

**Unreal 官方插件**（[Noesis/UnrealPlugin `396f17d`](https://github.com/Noesis/UnrealPlugin/tree/396f17d54f644404b65cc2b58c2660225ec89fb5)）

1. [UNoesisInstance](https://github.com/Noesis/UnrealPlugin/blob/396f17d54f644404b65cc2b58c2660225ec89fb5/Source/NoesisRuntime/Classes/NoesisInstance.h#L127) 继承 `UUserWidget`。UMG 接管视口、生命周期、焦点和输入，内部控件由 Noesis 管理。`SetDataContext` 接收 `UObject*`，直接采用这个插件仍需为 UnrealSharp 的普通 CLR 对象设计数据桥接。
2. [NativePaint](https://github.com/Noesis/UnrealPlugin/blob/396f17d54f644404b65cc2b58c2660225ec89fb5/Source/NoesisRuntime/Private/NoesisInstance.cpp#L1550) 用渲染命令更新渲染树，调用 `MakeCustom` 插入 Slate 绘制序列。[RenderDevice](https://github.com/Noesis/UnrealPlugin/blob/396f17d54f644404b65cc2b58c2660225ec89fb5/Source/NoesisRuntime/Private/Render/NoesisRenderDevice.cpp#L1697) 将批次提交给 RHI。它的 [Build.cs](https://github.com/Noesis/UnrealPlugin/blob/396f17d54f644404b65cc2b58c2660225ec89fb5/Source/NoesisRuntime/NoesisRuntime.Build.cs#L48) 依赖部分引擎私有头文件，跟随 UE 升级需要维护。MyGUI 首期优先使用公开 Slate 接口。
3. [原生库集成](https://github.com/Noesis/UnrealPlugin/blob/396f17d54f644404b65cc2b58c2660225ec89fb5/Source/Noesis/Noesis.Build.cs#L72) 分开处理桌面动态库、Android APL 和 iOS 静态链接。这是三端打包设计的参考，不能直接替代 MyGUI 的构建与依赖验证。

**Unity 官方插件**将 XAML 视图交给挂在 GameObject 上的 `NoesisView`，支持相机叠加或渲染到纹理。可借鉴“一个界面一个宿主”的做法。详见 [Noesis Unity 集成指南](https://www.noesisengine.com/docs/Gui.Core.Unity3DTutorial.html)。

**Godot 社区插件** [NoesisGodotNet `b3eb5c24`](https://github.com/Huntk23/NoesisGodotNet/tree/b3eb5c24169a5da0058dbfde49bafa22829dc7e9) 是随项目编译的 C# Addon。[项目文件](https://github.com/Huntk23/NoesisGodotNet/blob/b3eb5c24169a5da0058dbfde49bafa22829dc7e9/NoesisGodot.csproj) 引用带原生运行时的 Noesis.GUI。它无需把 C++ 模块编进 Godot，也不等于纯托管实现。

- [NoesisView](https://github.com/Huntk23/NoesisGodotNet/blob/b3eb5c24169a5da0058dbfde49bafa22829dc7e9/addons/noesisgui/Runtime/NoesisView.cs#L16) 继承 `TextureRect`，由 [NoesisViewHost](https://github.com/Huntk23/NoesisGodotNet/blob/b3eb5c24169a5da0058dbfde49bafa22829dc7e9/addons/noesisgui/Runtime/NoesisViewHost.cs) 管理视图和输入、更新与后端选择。
- [GodotRenderDevice](https://github.com/Huntk23/NoesisGodotNet/blob/b3eb5c24169a5da0058dbfde49bafa22829dc7e9/addons/noesisgui/Runtime/Rendering/GodotRenderDevice.cs#L21) 用 C# 实现 `Noesis.RenderDevice`，可让 Godot 直接显示 GPU 目标纹理。这里的“零拷贝”指避免把最后的画面读回 CPU 再上传，不能推出顶点转换、纹理更新和整个 .NET 调用链都无复制。
- [后端选择](https://github.com/Huntk23/NoesisGodotNet/blob/b3eb5c24169a5da0058dbfde49bafa22829dc7e9/addons/noesisgui/Runtime/Rendering/NoesisRenderBackendFactory.cs) 区分原生设备、共享 OpenGL 和回读路径，快速路径有线程模型限制。[支持表](https://github.com/Huntk23/NoesisGodotNet/blob/b3eb5c24169a5da0058dbfde49bafa22829dc7e9/README.md#L24) 中的 Mobile 是 Godot 渲染器名称。表中列出了 Windows、Linux 和未实机验证的 macOS，无法据此推断 Android、iOS 已经可用。

## 3. 建议的共享边界

让 C# 负责页面行为和游戏状态映射，MyGUI 负责控件布局、皮肤、字形和绘制批次。宿主负责屏幕、设备、输入采集和平台服务。三个客户端分别部署一份适配目标平台的运行时，共用实现和接口。下面的目录和 API 仅用来说明依赖方向。

```text
ModelController/Pal.UI     菜单状态、动作语义、共享布局和纯托管转换
           ↑
View/Shared/Pal.UI.Frontend        页面绑定、更新与事件消费
           ↓
View/Shared/MyGUI.NET             句柄、UTF-8、批量命令、帧租约
           ↓ C ABI
View/Shared/MyGUI.Native          MyGUI 引擎和公共平台实现
           ↓ 只读绘制批次、纹理更新、事件
           ├── PalGodot    C# Control → RenderingServer
           ├── PalUnity    C# 宿主 → Mesh / CanvasRenderer
           └── PalUnreal   UUserWidget → Slate
```

- **MC** 继续保持纯 .NET。不得引用 MyGUI 原生库、引擎绑定或平台宏。共用的游戏规则留在现有控制器。共享布局语义若要扩展，按 [Specs 流程](Specs/README.md) 先明确契约。
- **共享 View** 只解析一次界面结构，按元素 ID 绑定游戏数据。加载时把字符串 ID 解析为控件句柄，后续只提交变化项。布局和皮肤可独立迭代。旧的 `ManagedSharpDemo` 命名空间和项目身份无需变更。
- **引擎 View** 创建宿主，提供视口、资源读取、纹理注册、事件采集和绘制提交。权限请求、文件夹选择、平台输入法、窗口焦点仍由宿主处理。跨端接口不暴露 `Godot.Control`、`RectTransform`、`UObject` 或 GPU 指针。
- **框架版本**。共享托管封装建议同源构建 `net10.0` 和 `netstandard2.1`。Godot 和 UnrealSharp 用前者，Unity 用后者的 DLL。Unity 的 `Assets/**/*.cs` 保持 C# 9 兼容。现有 [Unity 构建脚本](../View/Unity/Tools/build-core.ps1) 面向 MC，新增 View 程序集需要独立接入构建和分发，防止重复编译共享类型。

### 3.1 以启动器为例

保留 [Godot GameLauncher](../View/Godot/Scripts/GameLauncher.cs)、[Unity GameLauncher](../View/Unity/Assets/Scripts/View/GameLauncher.cs) 和 [UE GameHost](../View/Unreal/Script/GameHost/AGameHostDriver.cs) 的引擎入口。可共用的流程如下。

1. 宿主提供本端布局、目录数据、语言、可用平台操作及可视区域。共享代码生成游戏列表，建立 `host_game:<id>` 到选择动作的映射。
2. 共享层更新 `host_selected`、`host_error` 和选中状态。按下开始按钮产生一次 `StartRequested(gameId)`，宿主切换游戏。文件夹选择只产生请求，由宿主异步返回结果。
3. 页面关闭后使旧句柄失效。迟到的文件选择结果按会话 ID 丢弃或交回仍有效的业务状态，不能写入下一次打开的界面。
4. 先用同一份测试布局比较三端，再接回各自的正式启动器布局。这样能分清视觉差异究竟来自绘制适配还是输入布局不同。

### 3.2 C ABI 与帧生命周期

建议把边界压缩到以下几组操作。名称为示意，首个原型只暴露需要的能力。

| 操作 | 传递内容 | 生命周期和错误处理 |
| --- | --- | --- |
| `GetAbiInfo / Create / Destroy` | 版本号、结构尺寸、能力位、会话句柄 | 启动时校验版本、元素步长、指针宽度和对齐。失败时保留原 UI |
| `LoadLayout / ResolveElement` | 已规范化的节点、资源 ID、UTF-8 字节与长度 | 明确复制还是借用。缺失 ID、错类型和未知字段返回可定位的错误 |
| `SubmitChanges / SubmitInput` | 文本、进度、可见性、纹理、按键及指针事件 | 按帧批量传输，保留事件次序和指针 ID，不让托管临时地址跨调用留存 |
| `Update / DrainEvents` | 时间、视口变化、点击、焦点与滚动结果 | 单线程推进。先完成布局和命中计算，再由 C# 消费事件，避免重入销毁当前控件 |
| `AcquireFrame / ReleaseFrame` | 帧序号、只读数组、纹理更新和批次 | 宿主复制完成或确认不再读取后释放。不能在渲染线程使用已归还的缓冲 |

跨边界使用固定宽度整数、显式字节长度和不透明句柄。约定调用约定、结构对齐、颜色顺序与错误码。禁止让 C++ 异常、STL 对象、托管对象引用跨越 C ABI。优先使用可在两套 TFM 上验证的 P/Invoke 子集，避免运行时生成封送代码。将高频反向回调收敛为事件队列，减少移动端 AOT、委托存活和热重载问题。

一帧的建议时序如下。输入回调有些需要同步决定是否拦截，可用上次已提交的命中区域和当前捕获状态作判断。布局失效或模态窗口刚打开时，先更新命中信息或保守拦截，防止穿透。

```text
宿主收集输入、尺寸和安全区变化
  → C# 提交状态差量与有序输入
  → 原生层推进动画、布局和命中，产出事件、纹理变更、绘制帧
  → C# 派发动作，下一轮提交由动作产生的界面变化
  → 宿主先更新纹理，再按顺序消费批次
  → 归还 CPU 帧，待在途绘制结束再回收 GPU 资源
```

静止时可复用上一帧，动画、滚动、光标闪烁、字体图集变化和视口变化都能使帧失效。若渲染线程落后，允许合并过期的视觉帧，不能丢失按键抬起、资源销毁或图集更新。原型优先让宿主复制到自有缓冲，验证正确后再研究共享内存或多缓冲。

### 3.3 公共绘制数据

| 数据 | 建议字段 | 实现注意点 |
| --- | --- | --- |
| 视图 | 设计尺寸、可用像素矩形、变换、帧序号 | 规定左上原点、Y 向下，输入用同一变换的逆变换。每端只做一次 DPI 和安全区换算 |
| 顶点与索引 | `x, y, u, v, rgba8`，索引统一为 32 位 | 从 MyGUI 的坐标、深度、颜色和三角形顺序转换。首版可用顺序索引，测量后再压缩。按后端索引上限分批 |
| 批次 | 顶点和索引范围、纹理 ID、裁剪矩形、材质和混合模式 | 保持透明绘制顺序，只有相邻且状态相同的批次才可合并。不能按纹理全局重排 |
| 纹理操作 | 建立、更新区域、像素格式、行跨度、版本号、释放 | 区分原生层生成的字形图集和宿主已有纹理。使用带代次的 ID 防止旧帧引用复用槽位 |

MyGUI 的 `doRender` 没有独立的裁剪矩形参数。需验证源几何是否已被裁剪，以及 UV 是否已经同步调整。几何已裁好时允许整视图裁剪。仍需额外裁剪时，用明确的裁剪栈或在公共层裁剪三角形。第一版只覆盖基础纹理与矩形裁剪，遇到自定义着色器、离屏特效、非矩形遮罩等能力时应显式报告或回退。

统一约定颜色空间、直通或预乘 Alpha、纹理采样、像素对齐和图集边缘策略。可用半透明白字、彩色描边和相邻图块测试暗边、溢色、翻转与缩放误差。共用布局仍然可能因色彩转换和采样差异而产生不同画面。

## 4. 三个引擎如何接入

### 4.1 Godot 先用 C# Addon

当前 [Godot 项目](../View/Godot/DotNetPal.csproj) 使用 .NET 10，[项目设置](../View/Godot/project.godot) 采用 Mobile 渲染器。建议在 `CanvasLayer` 下挂一个继承 `Control` 的 C# 宿主，用 `_GuiInput` 收集事件，按需 `AcceptEvent`，在 `_Process` 推进界面，内容变化时 `QueueRedraw`。由 `_Draw` 提交有序批次，避免让旧命令在同一个 CanvasItem 里累积。

| 方案 | 优点 | 成本与适用条件 |
| --- | --- | --- |
| C# Addon + [RenderingServer](https://docs.godotengine.org/en/stable/classes/class_renderingserver.html) | 可直接调用 `CanvasItemAddTriangleArray`，无需额外渲染设备或 GDScript，适合先验证布局和输入 | 要拆成坐标、UV、颜色和索引数组。按批次跨边界，裁剪和材质状态要处理 |
| C# + RenderingDevice | 可参考 NoesisGodotNet，实现 GPU 缓冲、管线和纹理合成 | 需要处理同步、线程、设备恢复、着色器和离屏带宽。维护成本和简单菜单不一定匹配 |
| [GDExtension](https://docs.godotengine.org/en/stable/engine_details/engine_api/gdextension/what_is_gdextension.html) | 把热路径留在原生侧，仍可使用官方引擎模板 | 按平台构建扩展，处理 ABI 与符号。C# 强类型外观由共享绑定提供 |
| 内建 Native Module | 可注册 ClassDB 类型并重新生成 GodotSharp，直接操作引擎容器 | 需要维护引擎分支、各平台导出模板和绑定生成。已有[自编流程](../View/Godot/Docs/ENGINE_BUILD.md)可复用 |

在调研的 Godot 4.9-dev 生成代码中，`RenderingServer.CanvasItemAddTriangleArray` 的 `ReadOnlySpan` 重载经 `NativeCalls.godot_icall_9_1264` 调用 `Marshaling.ConvertSystemArrayToNativePackedVector2Array`，后者使用 `godotsharp_packed_vector2_array_new_mem_copy`。编号随生成版本变化。即使原生帧通过指针借给 C#，提交阶段仍有复制。先复用数组和静态绘制命令，再用测量结果决定是否将转换和提交下沉。

### 4.2 Unity 用 C# 宿主和原生插件

以 `MonoBehaviour` 维护画布和输入，把批次交给可复用的 Mesh 和 [CanvasRenderer.SetMesh](https://docs.unity3d.com/6000.0/Documentation/ScriptReference/CanvasRenderer.SetMesh.html)，通过 [SetTexture](https://docs.unity3d.com/6000.0/Documentation/ScriptReference/CanvasRenderer.SetTexture.html) 或材质绑定纹理。按有序批次复用渲染节点，避免按每个 Widget 创建 GameObject。测试画布缩放、Y 轴、遮罩、射线命中和批次顺序，尤其要验证同一纹理在不同裁剪区域的显示。

原生库按 [Unity 原生插件机制](https://docs.unity3d.com/6000.0/Documentation/Manual/plug-ins-native.html) 分平台导入。保留现有 uGUI、TMP 和 I18N 路径，直到旧界面可安全退出。验证 IL2CPP 链接、代码裁剪、重复进入 Play Mode 以及关闭 Domain Reload 后的静态状态清理。

### 4.3 UnrealSharp 使用项目级 UMG/Slate 宿主

可参考已有的 [RuntimeWidgetLayout 模块](../View/Unreal/Source/RuntimeWidgetLayout/RuntimeWidgetLayout.Build.cs)。单独的项目级插件或 Runtime 模块提供 `UUserWidget` 子类，负责 `NativeTick`、输入及 `NativePaint`。用 UnrealSharp 已有的 UHT 机制暴露宿主接口。首期通过 UE 5.9 公共头 `SlateCore/Public/Rendering/DrawElementTypes.h` 的 `FSlateDrawElement::MakeCustomVerts` 提交几何。转换为 `FSlateVertex` 和目标平台的 `SlateIndex`，处理局部到窗口坐标、纹理资源句柄、裁剪和层级。

若以后需要特殊混合、多通道效果或直接上传 GPU 缓冲，再评估 `ICustomSlateElement` 和 RHI。渲染线程不能持有已失效的托管指针。C# 和 C++ 宿主必须访问同一份运行时实例，防止分别链接或加载两份 MyGUI 而产生两套单例。无需在 DotNetPal 内修改 UnrealSharp 子模块。

## 5. 先验证可能阻止迁移的问题

### 5.1 输入所有权

MyGUI 的鼠标注入接口没有独立的手指 ID。单纯把每个触点转成鼠标事件，会出现摇杆抢焦点、滑动列表误点或松开一个手指导致另一个失效。建议由共享输入路由按指针 ID 记录归属，复用 [TouchStickState](../ModelController/Pal.UI/TouchStickState.cs) 的单指捕获与取消语义。

| 时机 | 规则 | 检查场景 |
| --- | --- | --- |
| 按下 | 先判断最上层模态窗口，再判断界面控件、摇杆和场景。记录本次按下的归属 | 点透明装饰层可以操作底层，点对话框不能触发场景移动 |
| 拖动 | 同一指针沿用原归属。滚动超过阈值后取消候选点击 | 左手移动，右手旋转镜头，滚动列表滑出边缘再松手 |
| 抬起 | 只有归属方能提交动作，过滤系统合成的重复鼠标事件 | 单次触摸只推进一句对话，连续的真实点击仍按序保留 |
| 取消 | 失焦、切后台、页面销毁和方向变化时释放捕获并清理按下状态 | 恢复后摇杆归零、按钮弹起、输入不穿透 |

首版可让普通 MyGUI 控件只接收一个活动鼠标指针，其他触点按归属走共享摇杆、镜头和动作映射。若两个按钮必须各自保持按下状态，需要独立的触点状态机或扩展 MyGUI 输入层。此项应在迁移战斗 HUD 前验证。键盘和手柄统一转换为导航、确认、取消等动作，IME 的组合文本与最终提交分开处理。

### 5.2 字体、资源和热重载

- **中文排版**。固定字体版本、字号含义、回退顺序和测量方式。用长中文、标点、数字、英文混排、缺字和带色标文本对比三端断行。验证动态补字、图集扩容和内存峰值，特别是首次显示长对话时的卡顿。字形可显示并不保证富文本断行和输入法正确。
- **资源分发**。优先由宿主通过各自的资源系统读取布局、皮肤、字体和图片，再交给共享层。显式登记导出资源，分别检查 Godot PCK、Unity 打包资源和 UE Cook 产物。对现有游戏纹理只注册引用与元数据，资源销毁前解除绑定。原始游戏数据、资源密钥、本机生成库和安装包不进入 Git。
- **单例与生命周期**。起步假设为每进程一个运行时，多页面用层区分。UE 多 PIE、Unity 反复进入 Play Mode、Godot 多 Viewport 需验证相互隔离。若不支持并发实例，明确拒绝第二个宿主或回退旧 UI，不能静默复用另一个游戏的输入状态。
- **退出与恢复**。先停输入与更新，再清空会话事件、等待在途帧、解绑纹理，最后销毁原生对象。热重载时避免原生全局状态引用旧程序集的委托。GPU 资源失效后按代次重建并请求重绘，不能继续使用旧句柄。

### 5.3 打包验证矩阵

| 平台 | 首次联调方式 | 需要从最终产物验证的内容 |
| --- | --- | --- |
| Windows x64 | 原生 DLL + 三端宿主 | 从干净目录启动，无开发机 PATH 依赖。检查 ABI 版本、加载路径、符号和退出后重新进入 |
| Android ARM64 | 各引擎随包携带目标 ABI 的原生库和依赖，参考 [Android 构建文档](ANDROID_BUILD.md) | 核对 APK 的 `lib/arm64-v8a/`、动态依赖、资源完整性和真机加载。验证多指操作、软键盘、前后台切换和 GPU 资源恢复 |
| iOS ARM64 | 用各引擎支持的静态链接或嵌入框架路径，明确 C ABI 的符号解析方式 | 分别验证 Godot NativeAOT、Unity IL2CPP 和 UE 所选运行时。检查裁剪后入口、原生依赖、签名、实际设备冷启动和中文输入。模拟器与设备产物分开 |

本次未构建这些产物。桌面动态库成功、编辑器可见控件、Android 运行时库存在和真机可交互，分别是不同的证据。

## 6. 分阶段验证与退出条件

### 第一阶段　Godot .NET 启动器

1. 以 [GameLauncher](../View/Godot/Scripts/GameLauncher.cs) 的现有实现作为对照，保留原后端。用本地合成目录数据即可验证，不依赖原始游戏资源。
2. 第一屏只做背景、标题、可滚动列表、选中状态、错误提示和开始按钮。对同一组输入记录动作 ID 和顺序，检查鼠标、键盘、触摸、滚动取消点击、窗口缩放和宽屏安全区。
3. 分开评估皮肤和运行时收益。用同一视觉目标比较改良后的原生控件与 MyGUI，观察文本清晰度、层级、留白、按压反馈和适配。若只需改善外观，原控件达到目标即可结束。
4. 桌面验证后尽早导出 Android ARM64。若 ABI、中文、多点输入或资源加载存在阻塞，先修复再扩大控件集。保留按页面选择后端的能力，切换时只允许一个宿主接收输入。

### 第二阶段　证明跨引擎共享

用同一份测试布局、C# 页面代码、皮肤、字体和事件序列跑通 Unity 与 UnrealSharp。比较相同逻辑分辨率下的元素边界、文字换行、图片 UV、滚动范围和事件轨迹。允许各端有独立窗口与图形资源实现。若页面代码需要按引擎分支或重复实现命中逻辑，先修订边界。

随后依次挑战这些真实页面。

| 试点 | 覆盖的难点 | 通过条件 |
| --- | --- | --- |
| [Dialog.json](../ModelController/Pal.UI/Layouts/Shared/Dialog.json) | 左右头像、带色正文、长文本、滚动、切换说话人 | 字体与头像正确，一次确认只推进一次，关闭后触摸不穿透 |
| [GameMenu.xml](../ModelController/Pal.UI/Layouts/Shared/GameMenu.xml) 与 [主题](../ModelController/Pal.UI/Layouts/Shared/GameMenuTheme.json) | 既有转换链、按键、页面互斥、动态存档行 | 不新增分叉布局，隐藏页面不抢输入，列表能重置与返回 |
| [Pal5Battle.json](../ModelController/Pal.UI/Layouts/Pal5/Pal5Battle.json) 与 [TouchStick.json](../ModelController/Pal.UI/Layouts/Shared/TouchStick.json) | 高频数值更新、多指、覆盖层、暂停恢复 | 摇杆与技能并行，抬起可追踪，战斗规则留在 MC，队列次序可重放 |

### 第三阶段　用性能证据选择渲染路径

复用 [性能采样约定](PERFORMANCE_PROFILE.md)，在同一设备、分辨率、字体、发布配置和输入回放下比较原 UI 与 MyGUI。分开记录首次加载、静态菜单、持续滚动、战斗 HUD、反复开关页面和切后台恢复。保存设备、引擎版本、帧数、预热方式和采样区间，至少比较中位数与高分位耗时。

| 观测项 | 如何解释 | 决策 |
| --- | --- | --- |
| 布局与字形生成 CPU 时间、图集峰值 | 首次补字慢、重复排版或图集频繁重建 | 优先处理字形缓存、布局失效范围和分段加载 |
| C ABI 调用次数、批次、顶点数、每帧复制字节、托管分配 | C# 转换或跨边界提交成为热点 | 先合批和复用缓冲。仍超出项目预算时验证 GDExtension，再考虑内建模块 |
| 渲染线程和 GPU 时间、离屏目标占用、透明覆盖 | 场景主要受填充或额外合成开销限制 | 减少覆盖和离屏绘制。单独更换绑定方式未必有效 |
| 事件延迟、漏点、重复动作、关闭后残留句柄 | 路由或生命周期错误 | 阻止继续迁移，保留旧后端并先修复正确性 |

### 粗略投入估计

按一名熟悉三端工具链的开发者估计，基础版本约 **30～57 人日**。这是工作分解，尚无原型实测依据。仅做 Godot 启动器可按需裁剪，不能把三端总量当作首个原型的前置投入。

| 工作 | 人日 |
| --- | ---: |
| 公共原生运行时与绘制批次 | 4～7 |
| C ABI、C# 绑定与生命周期 | 4～7 |
| Godot / Unity / UE 宿主 | 2～5 / 3～5 / 3～6 |
| 共享 JSON 适配 | 4～7 |
| 字体、输入、触摸 | 5～10 |
| 三端移动平台打包和基础验证 | 5～10 |

估计不包含全部界面迁移、美术生产、完整编辑器工具、复杂特效、深度修改 MyGUI 多指或多实例实现。原型结束后以实际缺口重估。最终采用的依据是三端共享的页面行为、可接受的性能与维护成本，以及打包客户端上可重现的交互结果。
