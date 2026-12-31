# PalUiFramework 跨引擎 C# UI 设计与迁移

**普通页面按一份布局、一份 C# 行为、三端验证来开发。** 业务使用 [IPalUi 和 UiPage](../View/Shared/PalUiFramework/PalUi.cs)，底层继续用 Godot Control、Unity uGUI/TMP 和 Unreal UMG。当前优先满足同一页面在三端产生相同业务结果。字体度量、原生焦点、手势细节和 GPU 资源仍由各引擎负责。

下文的方案比较、原始规模和工时以 DotNetPal `50dfe55`、UnrealSharp `c0e84c6e` 为基线。分期表描述验收目标。当前接入状态见下表，平台和游戏规范见 [共享约定](Specs/Shared/CONVENTIONS.md)、[PAL5 UI](Specs/PAL5/UI.md) 和 [PAL5 输入](Specs/PAL5/INPUT.md)。

## 目前的运行路径

启动器、安装帮助和三代游戏客户端均以 PalUiFramework 驱动原生 UI。原有的 MyGUI 实验留在 `mygui` 分支，当前不需要它的 DLL、Android 动态库、字体插件或构建脚本。

```mermaid
flowchart TB
    Game["共享业务与 Presenter"] --> Doc["UiDocument · 页面状态、事件、动画"]
    Layout["JSON · 布局、样式、动作"] --> Tree["UiLayout · 节点与控件 ID"]
    Tree --> Doc
    Doc --> Port["IUiBackend / IUiSurface"]
    Port --> G["Godot Control"]
    Port --> Y["Unity uGUI / TMP"]
    Port --> U["Unreal UMG / RuntimeWidgetLayout"]
    Port --> N["NullUI · 记录属性和逻辑输入"]
```

- **页面结构**。共享 JSON 仍在 [Pal.UI/Layouts](../ModelController/Pal.UI/Layouts/)。[UiLayout](../View/Shared/PalUiFramework/UiLayout.cs) 解析节点、样式、锚点和轨道。宿主绑定原生控件。UE 继续通过项目内的 RuntimeWidgetLayout 生成 UMG 树。
- **交互**。启动器和安装帮助共用 [LauncherPresenter](../View/Shared/Pal.UI.Frontend/LauncherPresenter.cs)。[InkLauncher](../View/Shared/Pal.UI.Frontend/InkLauncher.cs) 组合启动器按钮并为安装帮助注入主题，使用 [Ink.json](../View/Shared/Pal.UI.Frontend/Ink.json) 的原生控件配色和共享背景。旧 XML 皮肤中的像素切片没有逐项复刻。
- **游戏界面**。仙三与外传共用场景选择、存档和菜单规则。仙四共用存档页、剧情点和世界地图逻辑。仙五和前传共用暂停菜单与战斗 HUD。游戏专用入口仍由各宿主接入。原生滚动、焦点、字体测量、手势、视频显示和材质实例分别由后端负责。
- **生命周期**。已有入口可直接持有 `IUiPage` 或 `IUiMenuPage`。共用行为操作 `UiDocument`，按钮通过监听器或点击队列消费。UMG 的轮询页面由输入所有者泵入事件。动画只由一个时钟推进。页面退出调用 `Dispose`，调用方负责释放借给控件的外部资源。
- **边界**。现有游戏布局使用九类节点。单行编辑缓冲和 `UiEditBox` 仍在，三个原生后端尚未统一挂接编辑控件和 IME。暂时不要在正式布局中加入 `editbox`。

### 容器布局与样式继承

[启动器](../ModelController/Pal.UI/Layouts/Shared/InkLauncher.json)、[安装帮助](../ModelController/Pal.UI/Layouts/Shared/InstallHelp.json) 和 [三代共用的剧情点选择](../ModelController/Pal.UI/Layouts/Shared/StoryMenu.json) 使用 [UiFlow](../View/Shared/PalUiFramework/UiFlow.cs)。将页面的 `root.type` 设为 `row`、`column` 或 `stack` 即可启用。已有 `canvas` 页面仍使用原来的锚点和坐标。

```json
{
  "designSize": [640, 96],
  "maxScale": 1.5,
  "styles": {
    "action": { "type": "button", "fontSize": 22 },
    "confirm": { "extends": "action", "minSize": [140, 56] }
  },
  "root": {
    "type": "row", "padding": [20, 20, 20, 20], "gap": 12,
    "children": [
      { "type": "text", "id": "prompt", "minSize": [200, 56], "grow": 1, "text": "继续游戏？" },
      { "style": "confirm", "id": "continue", "text": "继续" }
    ]
  }
}
```

- `UiLayout.Parse(json, viewport)` 接收逻辑视口。样式按控件、当前样式、祖先样式的优先顺序逐字段取值。`extends` 可跨多层，循环或缺少父样式会抛出 `JsonException`。
- 横排和竖排沿主轴加总子项最小尺寸及间距，交叉轴取最大值。叠放的两轴均取最大值。内边距 `padding` 按左、上、右、下计算。空组可以充当弹性间隔。
- `minSize` 和 `maxSize` 使用设计单位。横排和竖排先满足声明的最小尺寸，再为需要适应文字的控件分配空间，最后将余量按 `grow` 权重分配，默认权重为 0。达到上限的子项让出余量。叠放与交叉轴默认填充空间，达到上限后居中。组内通过这些约束定位，固定的 `size`、`anchor`、`position` 只用于旧画布。
- `MinimumSize` 是自底向上测量的结果。按视口与 `designSize` 和测量值中各轴的较大值计算等比缩放，再受 `maxScale` 限制。缺省视口取设计尺寸。布局组只参与排版，不设 ID。生成的 `Source` 已是普通画布，原生后端、NullUI 和动画继续使用叶控件的原 ID。
- 最小尺寸由布局声明。文字换行和滚动内容高度由宿主测量。可见性变化保留控件原来的空间，例如首尾页隐藏翻页键时返回键不会移位。

### 运行时重排

挂载时，框架保留已测量的容器树，并把首次生成的画布交给宿主。每个 `UiDocument` 持有独立视口和布局缓冲。在同一个模板上打开两个页面，改变一个页面的尺寸不会移动另一个。没有显式 ID 的装饰控件会获得内部 ID，业务应始终使用自己声明的 ID。

1. 以逻辑坐标调用 `RequestLayout(viewport)`。同帧多次请求保留最后一个有效值。最小化窗口的零尺寸和非有限值会被忽略。
2. 在显示前调用 `FlushLayout()`。框架从原始设计尺寸重新计算位置、大小与字号，只把变化的项交给 `IUiLayoutBackend.ApplyLayout`。连续缩放不会叠加取整误差。没有待处理的视口或内容变化时返回 0。`FlushChanges()` 也会提交待处理的布局。
3. 在共享层用 `TryGetPlacement(id, out var placement)` 查询当前顶层控件的逻辑矩形。静态的 `Layout.Source` 和 `UiNode.Slot` 仍表示首次挂载快照。实际文字度量、裁剪、动画偏移与像素命中由宿主负责。

Godot 监听根控件的尺寸变化，Unity 监听 Canvas 尺寸并在 LateUpdate 提交，UE 的宿主只在有活动布局页面时采样视口及 DPI。三端均直接更新原生控件。已选游戏、滚动位置、剧情页码、点击队列和动画时钟沿用原有页面状态。内容变短时滚动偏移受原生控件的范围约束。

水墨启动器从共享模板生成一至六个等高游戏按钮。超过六款保留原宿主的滚动列表模板。启动器和帮助页使用同一主题作用域。视口变化和启用内容测量的文案更新都可以触发重排。

[布局回归](../Tests/PalUiFramework.Tests/FlowChecks.cs) 覆盖尺寸上下限、权重再分配、样式覆盖、视口独立性、重复请求合并、中断重试和剧情翻页。

### 内容测量

[安装帮助](../ModelController/Pal.UI/Layouts/Shared/InstallHelp.json) 的切换按钮随文案变宽，底部提示在需要换行时向上申请额外空间。控件声明示例见下方。

```json
{ "type": "button", "id": "switch", "fontSize": 20, "fitText": "width",
  "textInset": 48, "minSize": [156, 62], "maxSize": [255, 62] }
```

- `fitText: "width"` 支持普通文本和按钮。`fitText: "height"` 适用于带 `wrap: true` 的普通文本。两种方式都需要正的 `fontSize`。`textInset` 是沿测量轴额外保留的总长度，使用设计单位。
- [UiFlow](../View/Shared/PalUiFramework/UiFlow.cs) 先计算不换行文字的宽度，再按已分配的行宽测量换行高度。尺寸请求由子项向父容器传递。多个子项同时申请额外空间且余量不足时，按各自增量占比分配，保留兄弟控件的最小尺寸。明显长于可用区域的正文应放进滚动框。
- [UiDocument](../View/Shared/PalUiFramework/UiDocument.cs) 在文字实际写入后标记对应测量项。同帧多次改文案只测最终值，换行宽度改变时才需重测未改文字的高度。原生本地化或字体替换绕过文档时调用 `InvalidateText(id)`。自定义后端实现 `IUiTextMetrics`，返回设计单位尺寸。Godot 使用字体测量，Unity 使用 TMP，UE 使用 Slate。未提供测量服务的后端仍按声明尺寸布局。

### 组合式控件

[UiComponents](../View/Shared/PalUiFramework/UiComponents.cs) 在解析样式和测量前展开当前页面的模板。[剧情列表](../ModelController/Pal.UI/Layouts/Shared/StoryMenu.json) 的页头和页脚复用 `split`，左右两端的内容由各自的插槽提供。后端只接收展开后的普通控件。

```json
{
  "designSize": [360, 64],
  "components": {
    "item": { "type": "row", "gap": 12, "children": [
      { "type": "text", "id": "label", "grow": 1 },
      { "slot": "action" }
    ] }
  },
  "root": { "component": "item", "prefix": "herb.", "slots": {
    "action": { "type": "button", "id": "buy", "minSize": [96, 44], "text": "购买" }
  } }
}
```

Presenter 使用 `herb.label` 和 `herb.buy`。同一模板可实例化多次，`prefix` 直接加在模板内部和插槽内容的 ID 前，分隔符由调用者提供。已有动画和快捷键使用展开后的 ID。模板可以嵌套。循环引用、未提供的插槽、重复插槽、未使用的插槽和重复 ID 会导致挂载失败。

### 四季启动页

游戏选择与安装帮助共用西湖「曲院风荷」的四季底图。前身是 MyGUI 独立预览生成的山水图（见提交 `8a0a71d` 的 `Docs/MYGUI_BACKEND.md`）。2026-12-30 通过内置图像工具绘制[夏荷](../View/Shared/Pal.UI.Frontend/Hills.png)，再以同一构图绘制[春桃](../View/Shared/Pal.UI.Frontend/QuyuanSpring.png)、[秋枫](../View/Shared/Pal.UI.Frontend/QuyuanAutumn.png)和[冬梅](../View/Shared/Pal.UI.Frontend/QuyuanWinter.png)。四幅原画嵌入 `Pal.UI.Frontend`。左上留白，右侧水雾留给文字。换图时需要复查亭灯、远岸与水面的坐标。

- [QuyuanSky](../View/Shared/Pal.UI.Frontend/QuyuanSky.cs) 随机选择初始季节、时间与天气。一个昼夜约 96 秒，首季停留 50–75 秒，后续每季停留 54–86 秒，换季叠化 5 秒，晴雨渐变 4 秒。点击当前季节切至下一季，点击天气或昼夜标签可提前过渡，随后继续自动播放。快速点击换季会排队，打开帮助时暂停。
- [QuyuanEffects](../View/Shared/Pal.UI.Frontend/QuyuanEffects.cs) 在独立的 768×432 RGBA8 表面上计算水光、雨丝、椭圆水纹、雾、花瓣、萤火、落叶、雪和灯影。时钟按宿主帧推进，动效层更新上限 24 Hz。静态原画不做逐帧重采样。淡化时同时持有两张季节贴图，平时只保留一张。每次完整动效上传约 1.27 MiB，24 Hz 时原始数据约 30.4 MiB/s，未包含驱动开销。
- [LauncherPresenter](../View/Shared/Pal.UI.Frontend/LauncherPresenter.cs) 控制主题、提示和选中项的渐显。紧凑布局不显示左上标题或计数，保留六行点击范围。前端复用动态纹理，Godot 用 ImageTexture，Unity 用 Texture2D，UE 用 RuntimeAssets。进入游戏时释放这些资源。
- [无界面测试](../Tests/PalUiFramework.Tests/Program.cs) 用固定种子推进场景，检查四季轮换、夜色、晴雨中间值、主题下的选中项、帮助页暂停及纹理释放。测试命令为 `dotnet run --project Tests/PalUiFramework.Tests -c Release`。

### 共享字体

三端的菜单、对白和字幕共用两套字形。汉字使用[霞鹜臻楷 Slab GB 0.828](https://github.com/lxgw/LxgwZhenKai/releases/tag/v0.828)，英文和数字使用 [Lora SemiBold](https://github.com/cyrealtype/Lora-Cyrillic/tree/main/fonts/ttf)。原始字体、[臻楷许可](../View/Shared/Fonts/ZhenKai-OFL.txt)和 [Lora 许可](../View/Shared/Fonts/Lora-OFL.txt)保存在 `View/Shared/Fonts/`。原游戏贴图文字不变。

- Godot 的 [PalText.tres](../View/Godot/Fonts/PalText.tres) 和 Unity 的 [PalTmpFont](../View/Unity/Assets/Scripts/View/PalTmpFont.cs) 优先解析 Lora，中文回退至臻楷，缺字再用 Noto Sans SC。Unity 的主要中文图集为 4096×4096。
- UE 的 [复合字体](../View/Unreal/Source/RuntimeWidgetLayout/Private/JsonWidgetLibrary.cpp) 默认用臻楷，U+0020–007E 和 U+00A0–024F 显式指定 Lora，缺字由 Droid Sans Fallback 补齐。臻楷本身含拉丁字符，单纯把 Lora 放在其后不会改变英文字形。
- 更换资源后运行 `Tools/sync-view-assets.ps1`。用 `A1北洛` 检查中英混排，检查英文菜单、长对白、路径与数字。已导出的 APK 需要重新打包才能包含新资源。

### 安装帮助

[LauncherPresenter](../View/Shared/Pal.UI.Frontend/LauncherPresenter.cs) 按当前游戏和目标设备生成安装清单。选中项排在首位，提示词与界面正文一致。桌面端可切换 Android 与 iOS 目标，切换后滚动位置归零。iOS 的导入说明取决于应用能力。Unity 当前的古剑三入口仅在 Unity 7 CoreCLR 或 Android 下启用。

### 运行时换肤

启动器右上角的“夜色”和“日间”在当前启动器会话中切换。默认配色来自布局与 [Ink.json](../View/Shared/Pal.UI.Frontend/Ink.json)。[Night.json](../View/Shared/Pal.UI.Frontend/Night.json) 按 `themeRole` 设置覆盖值。当前覆盖文本、图片、边框和按钮的颜色，按钮还支持常规、悬停、按下和禁用状态。每个颜色为 0 到 1 的 RGB 或 RGBA 数组。

```csharp
var theme = new UiThemeScope();
launcher.BindTheme(theme);
theme.SetTheme(InkLauncher.NightTheme);
help.BindTheme(theme);
help.SetLocalTheme(UiTheme.Parse("""{"accent":{"color":[1,0.85,0.55]}}"""));
help.SetLocalTheme(null);
theme.SetTheme(null);
```

`launcher` 和 `help` 均为 `UiDocument`。按字段依次采用布局、作用域和页面局部颜色，清除覆盖会露出下层值。作用域覆盖已绑定的页面以及后来绑定的弹窗。释放文档时自动解绑。换肤只更新颜色发生变化的控件，保留实例、输入和滚动状态。字号、纹理和几何结构沿用布局定义。

### 数据绑定与列表虚拟化

[UiBinding](../View/Shared/PalUiFramework/UiBinding.cs) 把 C# 数据投影到现有控件。数据源可以是显式提交的值，或实现 `INotifyPropertyChanged` 的对象。通知在 UI 线程处理，文档按控件和属性去重。切换观察对象会解除上一次订阅，关闭页面会自动解绑。交互仍通过按钮动作进入控制器，绑定本身只从数据写向界面。

```csharp
var details = document.Bind<SaveSlotInfo>()
    .Text("selected_slot_title", row => row.Title)
    .Text("selected_slot_status", row => row.Details)
    .Visible("load_selected", row => row.CanLoad);
details.Update(selected);
```

[存读档布局](../ModelController/Pal.UI/SaveMenuLayout.cs) 在根对象的 `lists` 表中为滚动框指定行模板。以下示例使用固定高度按钮，`size` 与 `stride` 均为页面逻辑单位。

```json
{
  "lists": {
    "items": {
      "stride": 52, "overscan": 1,
      "row": { "type": "button", "size": [400, 48], "fontSize": 22 }
    }
  },
  "root": { "type": "canvas", "children": [
    { "type": "scrollbox", "id": "items", "size": [420, 260] }
  ] }
}
```

```csharp
var list = document.BindList("items", inventory,
    item => $"choose_{item.Id}",
    (control, item) => document.SetText(control, item.Name));
list.EnsureVisible(selectedIndex);
```

- `inventory` 实现 `IReadOnlyList<T>`。若同时实现 `INotifyCollectionChanged`，插入、删除、替换、移动和清空会同步到窗口。实现 `INotifyPropertyChanged` 的行对象只在占用行控件时被观察。普通集合可调用 `Refresh(index)` 或 `Reset(count)`。大型或按需读取的数据源也可传入总数和索引读取函数。
- [UiVirtualList](../View/Shared/PalUiFramework/UiVirtualList.cs) 的控件数为 `ceil(滚动框高度 / 行距) + 1 + 2 × overscan`。额外一行覆盖边缘露出的部分行。行号对控件数取余，窗口每移动一行只重绑新进入的行。当前适用固定尺寸滚动框和等高按钮，不处理可变行高。
- 控件 ID 会复用。业务应提供稳定的动作 ID，收到动作时按业务键查询当前模型。Godot 和 Unity 在事件进入文档时转换，UE 在 Slate 点击入队时转换，触屏按当前滚动偏移和实际行带做命中测试。行间空隙不选择存档。
- [SaveListPresenter](../View/Shared/Pal.UI.Frontend/SaveListPresenter.cs) 负责滚动、选择、写入和详情。仙三 UE 继续用本地化 FText 格式化槽位，同时复用同一行池。自动槽、确认覆盖和各代的存档文件规则保持原样。这里减少的是 UI 对槽位的读取和原生控件数，存档管理器自身的目录扫描另行计量。

[列表回归](../Tests/PalUiFramework.Tests/ListChecks.cs) 检查窗口边缘、缩短和清空数据、复用前已入队的点击、增量写入和解绑。使用下方命令可在没有游戏数据的情况下以虚拟槽位测试读数。结果不代表原生帧时间或显存占用。

```powershell
dotnet run --project View/Cli/DotNetPal.Cli -c Release -- nullui --list 10000
```

默认存档页首屏绑定 8 行，跳到末尾再读 8 行，返回首屏共读 24 行。点击末行后先回收控件，再出队，得到 `slot_9999`。

### 无窗口验证

```powershell
dotnet run --project Tests/PalUiFramework.Tests -c Release
dotnet run --project View/Cli/DotNetPal.Cli -c Release -- nullui
dotnet run --project View/Cli/DotNetPal.Cli -c Release -- nullui View/Godot/Data/GameLauncher.json
dotnet run --project View/Cli/DotNetPal.Cli -c Release -- nullui View/Unity/Assets/StreamingAssets/Data/GameLauncher.json
dotnet run --project View/Cli/DotNetPal.Cli -c Release -- nullui View/Unreal/Script/GameHost/Resources/GameLauncher.json
```

[NullUI](../View/Cli/PalUiFramework.Null/NullUi.cs) 每个视口独立持有页面栈，按控件 ID 注入逻辑点击，记录属性更新、显隐、切页和滚动请求。默认命令挂载和释放所有带 `root` 的嵌入布局。提供启动器模板后，命令按三种视口尺寸检查主题切换与恢复、安装帮助、模态阻断、切换提示、复制回调、运行时重排和页面释放。测试剪贴板只写入内存。NullUI 按字符估算文字占用，[控件测试](../Tests/PalUiFramework.Tests/WidgetChecks.cs) 验证尺寸约束、缓存失效、模板和配色作用域。字体换行、逐像素命中、设备输入法、渲染和原生资源回收仍需在宿主实测。

[菜单回归](../Tests/PalUiFramework.Tests/GameMenuChecks.cs) 在没有游戏资源时检查仙三与外传、存档增量刷新和表现设置。提供 `PAL4_DATA_PATH`、`PAL5_DATA`、`PAL5Q_DATA` 后额外运行仙四世界地图和两版仙五菜单测试。

## 新页面的开发约定

判断共享是否成立，有一个直接的办法。增加一页只用已有控件、输入动作和材质的界面，在已有宿主中打开它，三个引擎适配目录的业务改动应当为零。入口尚未接入公共页面流时，仍需要逐端接线。真机验证、布局资源同步和平台发布按端执行。

### 依赖关系

```text
游戏状态与规则  ModelController
         ↑
共享页面与 Presenter  Pal.UI.Frontend / Pal5.UI.Frontend
         ↓
页面契约 IPalUi → UiPage → UiDocument / UiActions / UiPlayer
         ↑
宿主适配 GodotPalUi / UnityPalUi / UnrealPalUi
         ↓
原生控件、命中、焦点、输入采集和资源绑定
```

- **MC** 决定能否读档、使用技能、退出战斗。它只读写游戏状态，不引用页面或宿主。
- **共享页面** 根据状态选择页面，定义布局、动作、动效和呈现规则。可跨游戏复用的页面放在 `Pal.UI.Frontend`，依赖特定游戏运行时的 Presenter 放在对应的共享前端程序集。
- **PalUiFramework** 定义页面生命周期、输入动作、控件句柄、差量写入、动画和逻辑材质实例。使用调用方注入的 `IPalUi`。页面不查找引擎单例，不把原生节点暴露给业务。
- **引擎适配器** 将逻辑层级换算成实际 Z 序，创建原生控件，管理输入源、滚动、焦点、字体、视口及纹理。入口分别是 [GodotPalUi](../View/Godot/Scripts/GodotPalUi.cs)、[UnityPalUi](../View/Unity/Assets/Scripts/View/UnityPalUi.cs) 和 [UnrealPalUi](../View/Unreal/Script/Shared/UI/UnrealPalUi.cs)。游戏场景仍负责将世界坐标投影到逻辑视口、解码资源和创建宿主。

### 一页的完整生命周期

1. 共享代码调用 `ui.LoadLayout(group, name)` 读取布局，或用已有布局生成器构建 JSON。新增静态布局只在 `ModelController/Pal.UI/Layouts` 维护。Unity 的同步目录是平铺的，文件名需跨组唯一。
2. 用 `UiPageSpec` 声明名称、逻辑层级、交互方式、可选快捷键、图片和初始动画。`Open` 在资源绑定和首帧采样完成后返回。绑定失败时释放已经创建的页面。
3. 在页面创建时取得强类型句柄，订阅按钮或使用文档的点击队列。按钮监听器优先于页面监听器和队列，同一个动作只有一条消费路径。`UiSwitcher.Show` 和 `UiScrollBox.ScrollBy/Reset` 直接调用原生容器。
4. 输入所有者每帧调用一次 `PollInput()`。Godot 送入按键事件，Unity 和 Unreal 轮询键盘，UE 还在这里排空 UMG 点击。`UiActions` 合并本次采样中的相同快捷动作，支持按下和持续按住。点击 FIFO 和快捷键保持独立，优先级由共享 Presenter 处理。
5. 有动画或排队写入的页面由调用方每帧执行一次 `Tick(delta)`。它推进时间轴并提交强类型属性的变化。新入口关闭了旧宿主自动播放，剧情时钟和真实时间不会重复推进同一动画。
6. 页面退出时调用 `Dispose()`。文档清理监听器、快捷动作和动画，解绑动态材质，宿主释放原生控件。由调用方借出的游戏纹理最后释放。业务不缓存跨页面的控件句柄。

最小示例见 [PortablePage.cs](../Tests/PalUiFramework.Tests/PortablePage.cs)。同一个文件在三个本机隔离测试中原样编译。点击按钮或发送回车动作都会切页、更新文本、设置进度和滚动列表。示例将 JSON 放在测试文件内，方便独立运行。

```csharp
var spec = new UiPageSpec("Inventory", ui.LoadLayout("Shared", "Inventory"),
    UiLayer.Menu, UiInteraction.Modal, new[] { new UiShortcut(UiKey.Escape, "close") });
var page = ui.Open(spec);
var count = page.Document.Get<UiText>("count");
page.Document.Get<UiButton>("close").Clicked += RequestClose;

// Run once per active frame. RequestClose queues navigation for the owning screen.
if (page.PollInput().IsActive("close")) RequestClose();
count.Text = itemCount.ToString();
page.Tick(delta);
```

该背包片段用于说明接口，需要对应布局和调用方定义的关闭逻辑。`Passive` 用于场景特效，`Overlay` 用于保留游戏输入的 HUD，`Modal` 用于接管页面交互的菜单。当前页面所有者仍须决定哪个页面读取键盘及何时暂停游戏，尚未引入全局导航栈。世界移动、相机和摇杆方向不进入 UI 快捷键系统。

### 早期原生方案的迁移顺序

| 范围 | 统一部分 | 宿主保留部分 |
| --- | --- | --- |
| [仙五战斗 HUD](../View/Shared/Pal5.UI.Frontend/BattleHudPresenter.cs) | 布局入口、触屏按钮、按键映射、按住攻击、菜单与战斗动作优先级 | 设备检测、坐标投影和安全边距 |
| [仙五与前传 SED](../View/Shared/Pal5.UI.Frontend/ScreenEffectPlayer.cs) | 标题、地图名、镜头特效的挂载、首帧、跳过、时钟与清理 | 各引擎的图片解码和纹理所有权 |
| [逻辑材质](../View/Shared/PalUiFramework/UiMaterial.cs) | 标量、四分量向量、纹理键、独立实例和 `Material.*` 动画 | [映射表](../View/Shared/Pal.UI.Frontend/Materials.json) 对应的各端资源、原生材质创建和参数提交 |

[UiMaterialBindings](../View/Shared/Pal.UI.Frontend/UiMaterialBindings.cs) 按主纹理和材质实例隔离参数。阈值变化只更新标量，不重新绑定遮罩。轨道的分量数必须与已声明的材质参数一致，类型错误的片段在接管现有动画之前就会被拒绝。新增普通材质需要对应的宿主 Shader 资源和参数映射。新增渲染能力才扩展宿主接口。

后续按业务价值逐步迁移，每步用同一页在三端验收。

1. **菜单与弹窗**。以暂停、剧情选项和存读档页收敛打开、返回、焦点恢复与输入穿透。增加公共导航前先列出实际的阻断和返回规则，覆盖打开弹窗时仍按住按钮、回到上层后旧点击不能生效。
2. **资源与皮肤**。从现有样式和图集接口提取统一的图标键、按钮状态、字体样式与九宫格边距。以同一页切换两套主题且无需修改 Presenter 为验收条件。
3. **复杂交互**。逐步统一虚拟列表、对话富文本、多点触摸和手柄导航。跨端只抽象可观察的行为。测量、IME 组合与候选窗、设备取消事件和原生辅助功能由宿主实现。
4. **新增能力的判断**。只涉及页面数据和已有操作时只改共享布局、Presenter 与测试。需要新控件时先定义行为和失败语义，随后分别实现三个后端，再允许业务依赖它。旧入口按页面退出，避免长期维护两份业务实现。

### MyGUI 实验结论

本地 `mygui` 分支保留提交 `8a0a71d`，基于 `91b8253`。实验已验证多页面共享上下文、字形图集、异步中文、单行编辑、材质以及三端原生绘制入口。维护范围也随之扩大到字形栅格化、控件命中、指针捕获、IME 对接、原生 ABI 与平台部署。尚未证明这些成本能由减少的业务代码或移动性能收益抵消。主线保留引擎原生控件，并吸收与具体渲染器无关的材质绑定。

[NoesisGodotNet](https://github.com/Huntk23/NoesisGodotNet) 的公共资源初始化和逐视图生命周期有参考价值。对于现有屏幕空间菜单，继续交给原生 UI 合成。只有出现世界空间面板等必须获取整张 UI 纹理的需求，才单独评估离屏渲染。

## 早期实现与验证记录

| 范围 | 已接入 | 仍由宿主或原业务负责 |
| --- | --- | --- |
| 框架 | [UiLayout](../View/Shared/PalUiFramework/UiLayout.cs) 解析 9 类节点、样式、按键、锚点和时间轴。[UiDocument](../View/Shared/PalUiFramework/UiDocument.cs) 按页面绑定控件，合并属性变化，管理点击与销毁 | [Godot](../View/Godot/Scripts/PalJsonUi.cs) 和 [Unity](../View/Unity/Assets/Scripts/View/PalJsonUi.cs) 按同一节点树建控件。[Unreal](../View/Unreal/Script/Shared/UI/PalWidget.cs) 将展开样式后的 JSON 交给项目级 RuntimeWidgetLayout 建 UMG 树，保留本地化、输入与原生材质能力 |
| 公共页面 | [启动器行模板](../View/Shared/Pal.UI.Frontend/LauncherLayout.cs)、[对话、存档、剧情、提示](../View/Shared/Pal.UI.Frontend/PagePresenters.cs)、[性能面板](../View/Shared/Pal.UI.Frontend/PerformancePresenter.cs)、触控与遮罩 | 三端启动器资源和平台入口各自保留。原生图集、滚动、命中、视口投影、触摸捕获、媒体解码、性能采样及纹理生命周期留在后端 |
| PAL3 / PAL3A | 开始、暂停、选项、读写档、旅行、互动与加载界面沿用现有入口。[菜单布局](../View/Shared/Pal.UI.Frontend/MenuLayouts.cs) 供已有功能调用。UE 用 ID 绑定加载条、滚动行和扫描指示器。Godot / Unity 共用视频容器 | Godot 暂停页原来未接通的存读档和场景切换仍保留提示。各版本业务能力以实际入口为准 |
| PAL4 | 动态标题、载入菜单、原版存档浏览、加载、地图、诗词、HUD、触控和存档动画。Godot 和 Unity 共用[备用标题菜单](../ModelController/Pal.UI/Layouts/Pal4/Pal4TitleFallback.json)与[触控动作分发](../View/Shared/Pal.UI.Frontend/Pal4TouchPresenter.cs) | UE 保留带权限提示和插图的备用标题页。Unity 与 UE 有独立罗盘和跳跃提示，Godot 沿用交互文字和跳跃按钮。图集解码、电影与后处理由宿主负责 |
| PAL5 / PAL5Q | [战斗展示与动作仲裁](../View/Shared/Pal5.UI.Frontend/BattleHudPresenter.cs)、[剧情 HUD](../View/Shared/Pal5.UI.Frontend/StoryHudLayout.cs)、[标题](../View/Shared/Pal5.UI.Frontend/TitleLayout.cs)、[加载](../View/Shared/Pal5.UI.Frontend/LoadingPresenter.cs)、[SED 轨道](../View/Shared/Pal5.UI.Frontend/ScreenEffectLayout.cs)、暂停、对话、选择、淡入淡出与滤镜 | 三端按脚本请求播放地图名与镜头特效。Godot 只让标题动画接收跳过操作，地图名缺图时保留文字提示。独立的 Godot 通用战斗调试画布仍用原生绘图，PAL5 的战斗界面使用共享展示逻辑 |

[UiPlayer](../View/Shared/PalUiFramework/UiPlayer.cs) 接管现有 `AutoSave` 和 `Enter`。三个宿主共用透明度、位移、缩放、角度、轴心、可见性、进度、填充色与标题 `Material.Threshold` 的曲线。Godot 和 Unity 目前将可见性状态映射为显示或隐藏，无法完整复现 Slate 的占位和命中语义。材质参数需要提前声明类型和宿主映射。剪切、蓝图事件和 MovieScene 资产不承诺跨端等价。UE 遇到共享后端无法绑定的动画，可整段交给原生播放器。强类型句柄写入通过 `FlushChanges()` 提交，旧的 `SetElement*` 入口继续支持即时写入和去重。

### 可复核的检查

```powershell
dotnet build DotNetPal.sln -c Debug
dotnet run --project Tests/PalUiFramework.Tests -c Release
powershell -ExecutionPolicy Bypass -File Tools/verify-boundaries.ps1
dotnet build View/Godot/DotNetPal.csproj -c Debug
powershell -ExecutionPolicy Bypass -File View/Unity/Tools/build-core.ps1 -Configuration Release
```

- [共享测试](../Tests/PalUiFramework.Tests/Program.cs) 默认检查 31 份含 `root` 的静态布局、动态菜单、三份启动器模板、动画采样与恢复、事件仲裁、控件释放和性能面板。设置 `PAL4_DATA_PATH`、`PAL5_DATA`、`PAL5Q_DATA` 可分别启用本机数据检查。前者指向含 `ui.cpk` 的目录，后两者指向各版游戏目录。检查不复制原版资源。
- 默认通过 161 项断言，启用本机数据后通过 792 项断言，包括两版标题、战斗演练状态和 585 组其他 SED 效果。战斗测试从内置剧情快照进入演练，拒绝读写玩家存档，检查血条、静止帧、暂停、伤害和资源失败后的界面清理。585 组效果在记录属性的测试后端验证了解析、启动和结束，仍需在引擎中逐帧检查画面。
- [PalUI 契约测试](../Tests/PalUiFramework.Tests/PalUiChecks.cs) 使用内存宿主检查快捷动作、点击优先级、控件更新、材质隔离和挂载失败清理。Win64 隔离验证另将同一份 `PortablePage.cs` 编入 Godot、Unity 7 与 Unreal 5.9。Godot 和 Unity 通过原生按钮触发，UE 从文档注入动作，然后读取 UMG 进度条数值并检查切页后无残留点击。Godot 与 Unity 还检查了图片着色、透明度和外部纹理绑定。该验证覆盖行为和绑定，不代表物理触摸或手柄测试。
- Godot 与 Unity 7 的隔离工程用原生控件挂载全部 31 份布局，抽查了对话、加载、标题、滤镜、自动存档动画、切页输入和重新布局后的位移。Godot 另验证了两版地图名和镜头特效的触发、清除、重播和输入穿透。Unity 验证只用了本机内置包和预编译 DLL。Unreal 5.9 在 Win64 验证了程序集加载、启动器、五个游戏入口和两版标题动画。`PalUnreal.Widget.ClickQueue` 与 `PalUnreal.Widget.JsonAnimation` 覆盖原生路径。NullRHI 不验证 GPU 输出。
- 尚需对照三端完整游玩过程、中文换行和焦点、多指输入、Unity 6.7、IL2CPP、移动端打包与真机表现。文末的部署与性能目标保留为后续验收项。

## 1. 为什么优先做 PalUiFramework

以下比较、历史规模和迁移工时保留原始研究口径。当前接口及后续验收顺序以上文为准。

三端已经共用布局、控件 ID 和一部分控制器。以战斗界面为例，同一份数据在三个前端分别判断目标切换、血条变化、技能冷却、伤害数字和菜单状态。无论底层采用哪种控件，这些判断都可以共用。为了解决这一问题，先提取 C# 页面逻辑就能验证收益。

### 1.1 三条路线的取舍

| 决策项 | 维持三套页面实现 | PalUiFramework + 原生控件 | MyGUI 统一运行时 |
| --- | --- | --- | --- |
| 近期投入 | 局部美化最省事 | 先包住已有 API，可按页面交付 | 先解决原生库、绑定、宿主和绘制链路 |
| 跨端共享 | 共享布局和部分状态 | 再共享解析、样式、动作、页面逻辑与属性更新 | 还可共享控件树、字形图集、布局执行和批次生成 |
| 视觉一致性 | 分别调校 | 统一设计尺寸、皮肤、状态和排版意图，仍有字体测量与采样差异 | 更容易统一字形和几何，仍需校正裁剪、颜色空间及采样 |
| 输入与平台 | 沿用各端现状 | 宿主保留输入采集、焦点、输入法和滚动，公共层规定动作语义 | 自行接入多指捕获、组合输入、软键盘和宿主焦点 |
| 性能风险 | 维护多套缓存策略 | 关注跨语言调用和原生布局重算，可测量后批量提交 | 关注顶点复制、图集、批次、原生资源生存期和 GPU 合成 |
| 发布与维护 | 无新增依赖 | 新增托管程序集和加载顺序，UE 可能需要少量项目级 C++ 接口 | 另需跨平台 C ABI、原生构建、部署、热重载和单例隔离 |
| 第四个引擎 | 重新实现页面和控件 | 实现后端并校准原生控件行为 | 实现渲染、输入、纹理和部署适配 |

**选择依据**。如果问题只有“启动器不够美观”，应先用同一套字体、九宫格和按钮状态做原生对照样张。如果目标是减少 PAL3、PAL4、PAL5 页面维护的重复工作，优先推进本文路线。只有当统一到控件实现本身能解决已测量的问题，才值得承担另一套原生运行时的成本。

**何时重新评估 MyGUI**。如果相同字体、字号和宽度下的关键对话仍有不可接受的断行或命中差异，或性能采样确认原生控件树在差量更新和批量提交后仍超出预算，就用本文的界面输入、动作与验收样例做并行原型。后续引擎缺乏可用 UI 系统时也值得重新评估。详见 [MyGUI 接入研究](MYGUI_INTEGRATION.md)，其中包含 NoesisGUI 参考实现、原生接口与打包风险。

### 1.2 迁移前的影响面

统计只覆盖 Git 跟踪的源文件。行数含空行和注释，便于估计阅读和回归范围。大型 Driver、StorySession 等文件包含非 UI 逻辑，不能将其总行数当作预计改写量。

| 现有部分 | 文件数 | 行数 | 已承担的工作 |
| --- | ---: | ---: | --- |
| [ModelController/Pal.UI](../ModelController/Pal.UI/) | 16 | 1,568 | 菜单控制器、布局构造、标记、提示队列、摇杆、性能状态等 |
| Godot [PalJsonUi](../View/Godot/Scripts/PalJsonUi.cs) 与 [Pal5JsonUi](../View/Godot/Scripts/Pal5JsonUi.cs) | 2 | 768 | JSON 解析、Control 建树、输入、更新与兼容入口 |
| Unity [PalJsonUi](../View/Unity/Assets/Scripts/View/PalJsonUi.cs) | 1 | 737 | JSON 解析、Canvas、RectTransform、TMP、滚动和 Sprite 管理 |
| UE [RuntimeWidgetLayout](../View/Unreal/Source/RuntimeWidgetLayout/) | 17 | 2,662 | UMG 建树、点击队列、触摸滚动、动画、属性绑定、本地化，含测试与构建文件 |
| 合计 | 36 | 5,735 | 包含应当保留的引擎实现和已有共享代码 |

另有 **83 个 C# 文件**直接引用现有界面类型。下表也列出三个前端所有业务脚本中按方法名统计的调用点。

| 前端 | 直接引用文件 | 文件总行数 | SetElementText | SetElementVisible | SetElementProgress | SetElementImage | 其他 SetElement* | 调用合计 |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| Godot | 18 | 6,296 | 59 | 48 | 7 | 12 | 11 | 137 |
| Unity | 24 | 8,487 | 94 | 76 | 7 | 15 | 28 | 220 |
| UnrealSharp | 41 | 13,512 | 125 | 104 | 11 | 30 | 51 | 321 |
| 合计 | 83 | 28,295 | 278 | 228 | 25 | 57 | 90 | 678 |

复核口径如下。

- 在 `View/Godot/Scripts`、`View/Unity/Assets/Scripts`、`View/Unreal/Script` 中扫描已跟踪的 `.cs`，排除 `PalJsonUi.cs` 和 `Pal5JsonUi.cs` 自身。去掉块注释和整行注释，按 `PalJsonUi`、`Pal5JsonUi`、`URuntimeJsonWidget`、`URuntimeJsonWidgetLibrary` 完整标识符统计文件，排除仅字体常量和日志标签的引用。
- 方法计数在上述脚本范围内匹配 `\.SetElement\w+\s*\(`，包含仅通过推断类型或分部类字段调用的文件。例如 [APal5Driver.Battle.cs](../View/Unreal/Script/Pal5.Frontend/APal5Driver.Battle.cs) 也更新过滤层。按源码位置计数，同一个 UE 共享文件只算一次。它是词法统计，无法衡量实际执行次数或 CPU 时间。
- 文本、可见性和进度三项占 **531 / 678，约 78.3%**。先提供这三个操作，再补图片、位置、透明度和滚动。这里的比例不能外推为代码复用率或性能收益。

### 1.3 优先迁移哪些页面

| 功能 | Godot 行数 | Unity 行数 | UE 行数 | 共用部分与保留差异 |
| --- | ---: | ---: | ---: | --- |
| HUD 提示 | 87 | 87 | 51 | 共用计时、文本和淡出，后端控制是否拦截输入 |
| 对话框 | 144 | 164 | 88 | 共用左右头像、说话人和正文模式，宿主提供纹理与命中区域 |
| PAL5 暂停菜单 | 164 | 158 | 118 | 共用动作和页面切换，业务控制器处理游戏状态 |
| PAL5 战斗 HUD | 262 | 256 | 221 | 共用按钮动作、数值与反馈更新，宿主保留投影和物理输入 |
| 通用菜单布局 | 167 | 169 | 198 | 共用转换、插入行和布局规则，宿主读取资源 |
| 画面设置 | 315 | 177 | 230 | 共用选项和当前值映射，各引擎声明可用能力并应用设置 |
| PAL4 诗词界面 | 74 | 71 | 119 | 共用显示顺序和状态，宿主处理图像 |

这七组共 3,320 行，是上表影响面中的样本。尤其是 [Godot](../View/Godot/Scripts/Combat/Pal5BattleHud.cs)、[Unity](../View/Unity/Assets/Scripts/View/Pal5BattleHud.cs) 和 [UE](../View/Unreal/Script/Pal5.Frontend/Pal5BattleHud.cs) 的战斗 HUD 都引用了 [Pal5Battle.json](../ModelController/Pal.UI/Layouts/Pal5/Pal5Battle.json) 中全部 27 个元素 ID。三端已有相同的标识符，可以先提取状态和动作处理，保留原控件树验证。

## 2. 架构与依赖方向

### 2.1 保留现有 MC，增加两层共享 View

```text
PalGodot / PalUnity / PalUnreal
    ├── 创建宿主，读取资源，采集输入，实现 IUiBackend
    ├── View/Shared/Pal.UI.Frontend  → Pal.UI + PalUiFramework
    ├── View/Shared/Pal5.UI.Frontend → Pal5.Runtime + PalUiFramework
    └── View/Shared/PalUiFramework
           ├── 布局描述、样式、控件句柄、事件、属性差量和动画采样
           └── IUiBackend（记录属性的测试后端位于 Tests）
```

| 层 | 职责 | 边界 |
| --- | --- | --- |
| [Pal.UI](../ModelController/Pal.UI/Pal.UI.csproj) 与各游戏 MC | 状态与动作规则、菜单控制器、布局资源、跨平台的纯数据转换 | 保持现有程序集、命名空间、双 TFM 与纯 .NET 约束。不得反向引用 View |
| `PalUiFramework` | 与具体游戏无关的 UI 模型、解析、样式、输入队列、更新协议和后端接口 | 不引用引擎、具体游戏 Runtime 或原生 GUI 库。能在普通 .NET 测试中运行 |
| `Pal.UI.Frontend` | 页面展示逻辑，按状态更新控件并将动作交回控制器 | 不持有引擎对象。通用页面只依赖必需的共享状态，游戏专用展示代码按依赖隔离 |
| 各引擎宿主和后端 | 控件创建、实际布局测量、字形排版、纹理、输入法、投影、滚动、焦点和资源销毁 | 平台条件、设备差异和专有特效留在对应 View 内 |

这个边界避免了一个实际的循环引用。[Pal4.Core](../ModelController/Pal4.Core/Pal4.Core.csproj) 和 [Pal5.Runtime](../ModelController/Pal5.Runtime/Pal5.Runtime.csproj) 已依赖 `Pal.UI`。直接读取 `Pal5Battle` 的代码应放在共享 View 的 PAL5 展示层。通用控件框架只接收文本、进度和布局值。若公共前端程序集会迫使启动器加载全部游戏 Runtime，就让各游戏前端构造轻量状态快照，或将该游戏的展示层拆成独立程序集。

现有 [TitleMenuController / PauseMenuController](../ModelController/Pal.UI/MainMenuController.cs)、[SaveMenuController](../ModelController/Pal.UI/SaveMenuController.cs)、[StoryMenuController](../ModelController/Pal.UI/StoryMenuController.cs)、[TipQueue](../ModelController/Pal.UI/TipQueue.cs) 和 [TouchStickState](../ModelController/Pal.UI/TouchStickState.cs) 继续作为状态与规则来源。共享 View 只补充“把哪个值显示到哪个元素”和“哪个输入对应哪个动作”。

### 2.2 构建与分发

- 三个跨引擎项目同源构建 `net10.0;netstandard2.1`。Godot 与 UnrealSharp 使用相对项目引用，Unity 6.7 / 7.0 使用预编译 DLL，`Assets/**/*.cs` 保持 C# 9。解析所需的 `System.Text.Json` 依赖沿用仓库双目标策略，核对输出中只有一份兼容版本。
- [Unity 的 build-core.ps1](../View/Unity/Tools/build-core.ps1) 已构建 MC 和共享 View，并将其 DLL 复制到忽略目录。仍需验证 IL2CPP 裁剪、TMP、I18N 和现有构建保护。不能同时把同一套源码和 DLL 放入 Assets。
- UE 的 [Pal.UI.Unreal](../View/Unreal/Script/Shared/UI/Pal.UI.Unreal.csproj) 只构建 `net10.0`，集中编译 UMG 后端、对话输入、公共菜单和性能面板。GameHost 和三个游戏前端按项目引用它，避免重复编译 `Script/Shared/UI/*.cs`。宿主契约不依赖页面实现。项目侧的 [加载顺序脚本](../View/Unreal/Tools/ScriptTools/ManagedUiLoadOrder.ps1) 由编辑器发布和游戏打包入口共用。[启动验证](../View/Unreal/Tools/ManagedModules/Tests/ManagedPackage.cs) 同时验证依赖顺序、程序集身份和缺失文件。
- [边界检查脚本](../Tools/verify-boundaries.ps1) 同时检查 MC 和共享 View 的项目引用、引擎命名空间与条件编译。既有 `ManagedSharpDemo` 命名空间和所有现有项目身份不变。

## 3. 从 JSON 到原生控件

### 3.1 输入来源与解析

1. 各宿主继续从现有渠道读取资源。共享布局权威目录为 [Pal.UI/Layouts](../ModelController/Pal.UI/Layouts/)。Godot 读嵌入资源，Unity 和 UE 读 [同步脚本](../Tools/sync-view-assets.ps1) 输出的副本。启动器维持各 View 自己的 JSON，游戏目录共用 [Games.json](../ModelController/Shared/Data/Games.json)。
2. 复用已有 [CEGUI 转换](../ModelController/Pal.UI/CeguiLayoutTranslator.cs)、[设置页排列](../ModelController/Pal.UI/PresentationLayout.cs)、[选项布局](../ModelController/Pal.UI/ChoiceLayouts.cs) 与 [存档列表生成](../ModelController/Pal.UI/SaveMenuLayout.cs)。对转换后的最终布局做解析。动态列表、分辨率和语言不同的结果不可仅按文件名缓存。
3. 共享解析器生成不可变的布局描述，包含树、控件类型、可选 ID、样式、锚点、键位和页面信息。复制所需字段，避免保留已释放的 `JsonDocument` 内部引用。诊断信息包含文件、节点路径、ID 和字段。重复 ID、未知类型、类型错误和缺少必需元素应在挂载前暴露。
4. 每次打开生成独立的 `UiDocument` 实例，维护句柄、运行时状态、事件和变更记录。允许多个页面共享只读布局描述，禁止共享可变控件、输入队列和动画时间。

迁移前的 27 个 JSON 中有 24 个带 `root`，这部分共 272 个节点。另有主题、语言表和 XML。统计脚本及范围见 [MyGUI 研究](MYGUI_INTEGRATION.md)。已有 UE 解析器允许直接以节点为根，Godot 与 Unity 的入口读取 `root`。建议先用测试锁定两类输入的调用场景，统一解析时将裸根明确规范化。

| 节点 | 数量 | 共享语义 | 后端实现重点 |
| --- | ---: | --- | --- |
| `button` | 80 | 动作 ID、状态样式、可用性 | 点击、焦点、触摸取消、图片状态 |
| `text` | 63 | 文案或本地化键、字号、对齐、换行 | 实际字形测量、字体回退和描边 |
| `canvas` | 56 | 子树、锚点、绘制顺序 | 原生容器、剪裁及实际尺寸 |
| `border` | 32 | 色彩、圆角、边距、九宫格 | StyleBox、Image 或 Slate Brush |
| `image` | 19 | 资源句柄、图集区域、保持比例 | 纹理解析、UV 和采样 |
| `progressbar` | 10 | 归一化进度、方向和状态 | 原生进度或裁剪填充 |
| `scrollbox` | 6 | 内容范围意图、重置、滚至可见 | 实测尺寸、惯性、手势仲裁、裁剪 |
| `richtext` | 4 | 色标语义与文本片段 | 转义、字体、BBCode、TMP 或 UMG 装饰器 |
| `switcher` | 2 | 页 ID、选中页和切换规则 | 隐藏页退出命中测试并释放焦点 |

### 3.2 布局、样式和动画

共享逻辑用左上角原点、X 向右、Y 向下的设计坐标。宿主负责把窗口尺寸、DPI、拉伸和安全区转换为逻辑视口，并提供逆变换。固定尺寸控件可用 `父级原点 + 锚点比例 × 父级尺寸 + 位置偏移 − 对齐比例 × 自身尺寸` 求左上角。`full` 单独处理为填充。需要动态测量时，以后端完成布局后的结果更新命中区域。

- **位置与动画分离**。区分布局位置、相对位移和最终可见矩形。目标指示器使用投影点加布局偏移，不能既在共享层扣除半宽，又在引擎层按 Pivot 再扣一次。屏幕旋转或 DPI 改变后重新求值。
- **样式合并**。建议按控件默认值、主题、命名样式、节点显式值、交互状态的顺序求值。先把现有颜色、字号、边距、图片状态映射进内部模型。若需新增 JSON 字段，先更新共享契约和样例，旧后端能兼容后再发布。以同一套按钮九宫格、字重、行距、禁用态和焦点态作跨端对照。
- **文本与测量**。保留本地化键及回退文本，语言切换时重新测量。富文本先复用 [RichTextMarkup](../ModelController/Pal.UI/RichTextMarkup.cs) 的语义，普通文本中的尖括号等按目标后端转义。记录字体补偿策略，防止共享字号与旧 `FontSizeBump` 重复相加。
- **动画**。先验证 [AutoSaveLogo.json](../ModelController/Pal.UI/Layouts/Shared/AutoSaveLogo.json) 的透明度和缩放轨道，共享时间和插值规则。标题揭幕曲线由三端共用。UE 专有轨道可继续由 [原生动画实现](../View/Unreal/Source/RuntimeWidgetLayout/Private/JsonWidgetAnimation.cpp) 执行。每条属性只允许一个动画执行者，切页、暂停、跳过、重播时明确恢复值。

### 3.3 页面 API 和属性提交

采用“先绑定、后更新”的接口。页面只知道文档、元素和动作。后端持有 `Control`、`RectTransform`、`UWidget` 等实际对象。以下为接口意图示例。

```csharp
var health = document.Get<UiProgress>("hp");
var name = document.Get<UiText>("hero");
var panel = document.Get<UiElement>("actions");

health.Value = state.HealthRatio;
name.Text = state.HeroName;
panel.Visible = state.CanAct;
document.FlushChanges();
```

| 操作 | 共享层 | 后端 |
| --- | --- | --- |
| 挂载 | 校验必需 ID 和类型，绑定句柄，保存初始样式 | 建树或绑定已由宿主创建的控件树 |
| 更新 | 先比较值，相同值跳过，同帧同属性保留最终值 | 在主线程应用有序差量。初版允许逐项调用，按测量结果增加批量入口 |
| 几何查询 | 区分设计矩形、动画位移和裁剪后的实际命中区 | 返回已完成布局的可见矩形。布局未就绪时标明不可用 |
| 资源 | 使用有生命周期的纹理句柄、可选图集区域、颜色和目标尺寸 | 解析为本地纹理、Sprite 或 Brush，负责释放自建资源，借用外部图像时不接管所有权 |
| 关闭 | 使文档代次失效，清理事件、动画和缓存 | 解绑回调、释放本地对象。迟到的异步加载结果不能写入新页面 |

兼容层继续接受 `SetElementText`、`SetElementVisible`、`SetElementProgress` 等现有调用。首批页面不必一起改成强类型 API。后端提交失败时保留待更新项或重建文档，避免缓存记录了实际没有写入的结果。点击、滚动、动画播放和完成等有顺序的操作不能与普通属性一起去重。

### 3.4 输入和事件

原生输入先转换成带来源、指针 ID、逻辑坐标、阶段和页面代次的动作。先让模态框与有捕获的控件处理，再轮到普通 UI、摇杆和场景。拖动超过阈值取消候选点击，按下与抬起由同一归属方处理。过滤触摸合成鼠标的重复事件，但保留两个真实连续点击。切后台、切页、失焦和销毁时清理捕获。

当前 [Godot](../View/Godot/Scripts/PalJsonUi.cs) 和 [Unity](../View/Unity/Assets/Scripts/View/PalJsonUi.cs) 直接发事件，UE 的 [QueueClick](../View/Unreal/Source/RuntimeWidgetLayout/Private/JsonWidget.cpp) 走有界队列。[PAL5.UI.INPUT.001](Specs/PAL5/UI.md) 规定缺省容量 16，UE 历史缺省为 1，战斗布局显式为 16。兼容模式保留旧页面行为。PAL5 战斗显式配置 16，UE 普通页面沿用单击去重。仙四 Godot / Unity 的触摸输入按上一帧显示的动作与当前动作核对。打开菜单优先于世界地图和交互，切换目标类型后丢弃失效点击。队满、切换页面和重新建树的处理要有测试，避免上一个页面的确认触发下一个页面。

引擎按键映射、输入法、焦点和原生滚动留在后端。共享层处理 `keyActions`、页面调度和动作优先级。对话暂停时参考 [DialogInput](../View/Unreal/Script/Shared/UI/DialogInput.cs) 排空旧点击。战斗中按帧消费操作，沿用 [Pal5Battle](../ModelController/Pal5.Runtime/Pal5Battle.cs) 的动作语义和控制器优先级。摇杆和相机分别保留自己的触点。

## 4. 统一 UMG 风格动画

**可以共享现有 JSON 动画的时间轴、采样、冲突处理和播放 API。** 当前项目的 [PlayJsonAnimation](../View/Unreal/Source/RuntimeWidgetLayout/Public/JsonWidget.h) 由自研 [FJsonWidgetAnimationPlayer](../View/Unreal/Source/RuntimeWidgetLayout/Private/JsonWidgetAnimation.cpp) 和 [FBinding](../View/Unreal/Source/RuntimeWidgetLayout/Private/JsonWidgetPropertyBinding.cpp) 驱动。它们与 UE 编辑器创建的 [UWidgetAnimation](https://dev.epicgames.com/documentation/en-us/unreal-engine/API/Runtime/UMG/UWidgetAnimation) 有不同的输入格式。后者继承 `UMovieSceneSequence`。跨端直接读取任意 `.uasset`、复刻 MovieScene 轨道和蓝图事件不在本方案内。将来若需要设计师编辑器工作流，可以增加 UE 侧离线导出器，将支持的轨道转换为同一份 JSON，无法等价转换的内容生成报告。

### 4.1 播放器契约

1. 加载时解析 `animations → clip → tracks → keys`。持续时间必须为正且有限，关键帧时间在片段范围内并严格递增。绑定目标 ID 与已知属性，检查维度、枚举、重复轨道和不存在的控件。失败时提供片段名、轨道号和属性路径。以属性表预绑定，避免每帧按字符串反射。
2. 共享时钟由宿主传入秒数推进一次。支持 `Linear`、`Step`、`InCubic`、`OutCubic`、`InOutCubic`、`InOutSine`。区间外保持首末帧，布尔、枚举和可见性使用阶跃。颜色按约定的线性分量采样。倍率要求有限且大于零，循环跨多个周期时保留余数。
3. `Play` 从零开始并立即应用首帧，`Pause` 保持活动，`Resume` 继续。`Seek` 钳制到合法时间，未开始的片段以暂停状态预览。`IsActive` 含暂停和预览，`IsPlaying` 仅包含正在推进的片段。
4. 以“文档代次、元素、属性”为通道。先验证所有绑定并捕获初值，再让新片段接管重叠通道。旧片段继续播放剩余轨道。若失去全部通道，取消旧片段。重播同一活动片段保留仍持有通道的初值。
5. `Stop(restore)` 只恢复仍归本片段所有的属性，停止不发完成事件。`Finish` 和自然结束保持末帧，提交后只发一次完成通知。回调允许切页、重播或销毁，遍历期间先收集通知，提交完成后再派发。重建文档后丢弃旧代次的绑定。

### 4.2 三端属性映射目标

| 轨道 | Godot | Unity | UE / UnrealSharp | 可移植性 |
| --- | --- | --- | --- | --- |
| `RenderOpacity` | 容器 Modulate 的 Alpha | CanvasGroup 或局部图形 Alpha | SetRenderOpacity | 明确自身和子树范围，保留原始颜色，避免每帧累乘 |
| `RenderTransform.Translation` | 基准位置叠加渲染偏移 | 基准位置加换轴后的偏移 | SetRenderTranslation | 使用独立动画层，防止布局系统覆盖 |
| `Scale`、`Angle`、`RenderTransformPivot` | Scale、RotationDegrees、PivotOffset | localScale、局部旋转、pivot | FWidgetTransform、SetRenderTransformPivot | 统一角度正方向和归一化轴心，后端做坐标转换与位置补偿 |
| `Visibility` | 显示、鼠标过滤、容器占位 | 激活、透明度、射线与布局参与 | ESlateVisibility | 分开描述可见、占位和自身/子树命中，单一布尔值不够 |
| `Percent`、文字与填充颜色 | Range、主题或图形属性 | Image、TMP 或进度控件 | UProgressBar、UTextBlock | 由控件类型和白名单确定允许的属性 |
| `RenderTransform.Shear` | 需验证额外变换或自绘 | 需顶点变形或材质 | SetRenderShear | 能力协商，必要时回退整段原生动画 |
| `Material.*` | ShaderMaterial 参数 | 独立材质参数 | 动态材质实例 | 共享参数曲线，各端负责着色器实现和参数映射 |

UE 的通用反射属性绑定只保留在 UE 后端。其他端用显式属性适配，遇到未支持的必要轨道不能静默跳过。位移、缩放、旋转同帧合并后一次提交。播放前确定整段由共享播放器还是旧后端执行。共享播放时避免 UE 的 `NativeTick`、Unity 的 `Update` 或 Godot 的 `_Process` 再次推进旧播放器。

### 4.3 先用已有动画做可复核验证

- **最小样例**。共享目录内 [PAL3](../ModelController/Pal.UI/Layouts/Pal3/Pal3TouchButtons.json)、[PAL4](../ModelController/Pal.UI/Layouts/Pal4/Pal4TouchButtons.json) 的 `AutoSave` 都是 1.45 秒，[共享图标](../ModelController/Pal.UI/Layouts/Shared/AutoSaveLogo.json) 是 1.8 秒，三者均驱动 `touch_menu_art` 的透明度和缩放。对共享图标在 0、0.22、0.35、0.8、1.1、1.8 秒取样，核对透明度和缩放，不能把三个片段硬编码为同一时长。
- **播放器对照**。复用 [UE 自动化样例](../View/Unreal/Source/RuntimeWidgetLayout/Private/JsonWidgetAnimationTests.cpp) 的输入和期望值。两秒片段跳到一秒时，进度为 0.5，缩放为 1.5，Y 从 80 以 OutCubic 变为 10。新片段接管透明度后停止旧片段，透明度应保留 0.8，原进度恢复为 0.25。两倍速循环推进 2.25 秒后，片段时间应为 0.5 秒。
- **实际页面**。PAL5 标题揭幕已分别实现 [Godot threshold](../View/Godot/Scripts/Pal5ScreenEffect.cs)、[Unity _Threshold](../View/Unity/Assets/Scripts/View/Pal5ScreenEffect.cs) 和 [UE Material.Threshold](../View/Unreal/Script/Pal5.Frontend/Pal5ScreenEffect.cs)。共享层产生同一条阈值曲线，各后端把它写入对应的材质实例。先对齐时间和数值，再对比遮罩结果。验证缺图回退、跳过、退出时清理和不残留黑屏。

## 5. 引擎接入策略

| 后端 | 首步 | 保留的能力与后续决策 |
| --- | --- | --- |
| PalGodot | 保留 `PalJsonUi.Create` 和 `Pal5JsonUi` 入口，先接公共动作与属性更新，再让建树接收预解析描述 | Control 的延迟测量、滚动、字体、TextureRect 和鼠标过滤由 C# 后端维护。无需引入 GDScript |
| PalUnity | 保留 CanvasScaler、GraphicRaycaster、EventSystem 和 TMP，接收与 Godot 一致的描述 | 处理 Y 轴、锚点、图集、Sprite 释放和遮罩。滚动和布局组件可能重写 RectTransform，动画用独立节点或提交时补偿 |
| PalUnreal | 先将 [RuntimeWidgetLayout](../View/Unreal/Source/RuntimeWidgetLayout/Public/JsonWidget.h) 封装为粗粒度后端，仍由 C++ 一次建树，C# 通过 ID 更新 | 复用本地化、富文本、触摸和材质。现有 [PAL3 菜单](../View/Unreal/Script/Pal3.Frontend/Pal3StartMenu.cs) 已用 C# 创建和挂载 UMG 控件，可单独试验更多直接绑定。缺少导出的模板方法等能力用项目级 C++ 补齐，不修改引擎或 UnrealSharp 子模块 |

UE 过渡期把已有 JSON 直接交给旧建树入口，允许 C# 只做校验及绑定所需的解析。不要每帧序列化整棵树。若后续确需消除双重解析，比较“批量传入控件描述”和“C# 直接调用 UMG”两条路径的页面创建成本、对象生存期与跨语言调用次数，再决定是否移除 C++ 解析器。

## 6. 分阶段迁移

每个页面保留独立的旧入口和后端选择。先在同一份输入下对比状态与命令，再切换可见实现。任一时刻只有一个可交互控件树和一个输入消费者。旧路径无需同时产生第二份存档、音效、启动或战斗动作。

| 阶段 | 交付内容 | 验收与回退 |
| --- | --- | --- |
| 1　契约与测试 | 双 TFM 的共享框架、布局描述、ID 绑定、基础样式、差量、事件队列、动画采样和记录命令的测试后端 | 24 份静态根布局、XML 转换、动态存档列表和错误样例可重放。先接离线测试，保留三端旧入口 |
| 2　Godot 与 Unity | 让两个 `PalJsonUi` 逐步委托公共层，接入 HudTip、Dialog、启动器和 AutoSave。首批验证文本、显隐、进度、图片和动作 | 一份页面代码驱动两个宿主，中文断行、点击顺序、滚动和关闭一致。保留本端启动器的目录、权限、语言等能力。本阶段任一页面可单独切回 |
| 3　UnrealSharp | 通过 UMG 桥接同样的页面和动画，核对程序集加载、更新合并和控件销毁 | 同一输入产生三端一致的逻辑值。UE 插件无需改动。复杂轨道可整段回退到现有播放器 |
| 4　PAL5 / PAL5Q | 战斗 HUD、暂停与设置、剧情选择、存读档、提示和加载。再处理标题、闪白、揭幕及滤镜 | 27 个战斗 ID 全部绑定，战斗动作、暂停、重试和返回分支可重放。分别测试练习、遭遇和剧情战斗。标题特效按素材和平台单独回归 |
| 5　PAL3 / PAL3A、PAL4 | 迁移手写页面和动态布局，收回对原生树结构的依赖 | 分游戏验收开局、读档、切场景、返回标题与触控。尚未覆盖的专有页面保留清单、负责人和回退入口 |
| 6　样式与收尾 | 集中皮肤、通用动画、字号和状态样式，清理无调用的实现与旧类型 | 同一批页面通过三端打包回归后，才移除对应兼容代码。保留必要的原生控件能力 |

### 6.1 各游戏迁移清单

| 范围 | 页面和行为 | 重点检查 |
| --- | --- | --- |
| 共享 | [启动器](../View/Godot/Scripts/GameLauncher.cs)、[对话](../ModelController/Pal.UI/Layouts/Shared/Dialog.json)、[提示](../ModelController/Pal.UI/Layouts/Shared/HudTip.json)、暂停、设置、故事、存读档、摇杆、性能 HUD | 三端启动器有独立 JSON。Godot/Unity 的 `host_data_folder` 与 UE 的 `host_data` 映射为同一平台请求，帮助和语言按钮按能力保留 |
| PAL3 / PAL3A | [开始菜单](../ModelController/Pal.UI/Layouts/Pal3/Pal3StartMenu.json)、开机恢复、字幕、任务提示、选项、互动提示、世界地图、加载、触屏按钮和存档动效 | 重点移除按 UMG 子节点下标取控件的逻辑，保留 PAL3A 数据与动作差异。摇杆隐藏与释放输入分别验证 |
| PAL4 | [标题 XML](../ModelController/Pal.UI/Layouts/Pal4/Pal4TitleMenu.xml)、主菜单、对话选项、罗盘、跳跃提示、地图、诗词、过场加载与诊断 | 先验证标题 XML 在各端可读。检查图集切片、投影点、翻页、长文本、返回和触摸捕获 |
| PAL5 / PAL5Q | [战斗](../ModelController/Pal.UI/Layouts/Pal5/Pal5Battle.json)、演练、故事 HUD、选项、暂停、触控、标题、加载、[淡入淡出](../ModelController/Pal.UI/Layouts/Pal5/Pal5Fade.json) 和滤镜 | 标题与游戏内覆盖层分开。确认目标切换、伤害数字、不同离场文案、焦点、技能与摇杆同时操作 |

上表记录最初的迁移范围，实际差异见文首。Godot 仙三的存读档、场景切换等原有占位入口仍缺业务接线。专用视频控件、着色器和原生绘制仍需按宿主分别验收。

### 6.2 退出条件与验证

- **逻辑**。为相同状态、视口和输入记录规范化的元素变化与动作序列。首帧全量、静止帧无冗余属性写入、重建后重新绑定。覆盖双击、滑动取消、切页时清空旧事件、对话连续确认、异步回调迟到和重复打开。复用 [Pal4DecisionChecks](../Tests/Pal4Tests/Pal4DecisionChecks.cs) 中已有的菜单、提示和触控测试。
- **视觉**。相同语言、皮肤、逻辑尺寸和数据下比对三端。检查 16:9、超宽、安全区和缩放变化，记录文字换行、头像、滚动边界、焦点、遮罩及动画关键帧。几何、可见性和动作优先自动核对，字形与采样差异保留截图评审。
- **性能**。用 [性能采样约定](PERFORMANCE_PROFILE.md) 在同一设备比较原实现和迁移页。记录加载、静止、滚动、战斗 HUD 和反复进出的主线程耗时、跨语言调用、属性提交量、分配、布局重算和纹理驻留。既不把静态调用点比例作帧耗时估算，也不在无测量的情况下引入 Native 批处理。
- **部署**。改实现时验证两套 TFM、Unity 6.7 / 7.0 项目与 IL2CPP、Godot .NET 导出和 UnrealSharp 加载顺序。按 [Android 构建文档](ANDROID_BUILD.md) 验证 ARM64 真机。iOS 单独验证 AOT、裁剪、软键盘、后台恢复。未测平台保持待验证状态。
- **回退**。按页面停用新实现，注销事件、释放本地控件与纹理、清空动画，再用同一份 MC 状态恢复旧入口。输入错误、动作重复、关键文本不可读、无法退出、黑屏或持续资源增长均阻止该页替换。通过后更新对应游戏的规范、符合性矩阵和验证记录。

## 7. 迁移前的投入估算与决策点

按一名熟悉三个引擎的开发者估算。文件数含新增文件，三个档位均为累计范围。优先用前两个小页面校准成本。此前 MyGUI 的 30～57 人日估算覆盖公共原生库、绑定和三端基础接入，口径与这里的页面迁移不同，不能直接相减。

| 目标 | 预计涉及文件 | 预计人日 |
| --- | ---: | ---: |
| 基础描述、控件、解析和后端接口 | 15～25 | 5～9 |
| 加上通用页面及高重复展示逻辑 | 35～55 | 12～20 |
| 覆盖 PAL3、PAL4、PAL5 系列主要现有页面 | 75～110 | 25～40 |

基础框架的粗估为 2,500～4,400 行，包含控件与属性 400～700、解析 250～400、布局 200～350、输入与焦点 200～400、样式与基础动画 300～600，以及 Godot 350～550、Unity 350～600、UE 450～800 行。保留的原生实现、具体游戏页面、全量美术重制、所有机型验证及完整 MovieScene 导出不在该数字内。若要求覆盖全部手写页面和特殊轨道，需在清点后追加估算。

第一个决策点是 HudTip、Dialog 和启动器是否能共享行为且保留各端输入与视觉体验。第二个决策点是战斗 HUD 和标题动画能否以可接受的成本运行。若差异集中在字体、复杂控件或原生树开销，再让候选 MyGUI 后端处理同一组布局和事件。只有经对照验证，才决定是否承担额外原生依赖。
