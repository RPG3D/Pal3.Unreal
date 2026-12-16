# 仙三、仙四、仙五的共享 C# 模块

## 依赖边界

| 模块 | 职责 | 直接依赖 |
|---|---|---|
| [Pal.Rw](../Script/Pal.Rw) | RW 数据块、DFF 材质与帧变换、ANM 采样、DDS 解码及 Vec3f | .NET |
| [Pal.SceneRuntime](../Script/Pal.SceneRuntime) | 空间网格、三角形查询和滑墙计算 | .NET |
| [Pal.UI](../Script/Pal.UI) | 标题与暂停菜单的命令、存档选择与覆盖确认、剧情分页、音量数据、CUR 和 ANI 光标解析 | .NET |
| [Pal3.Core](../Script/Pal3.Core) | GameBox 格式、CPK、SCN、GDB、SCE 指令定义与版本表 | .NET |
| [Pal3.Runtime](../Script/Pal3.Runtime) | 版本会话、脚本调度、对白与选项、队伍、背包、任务、好感度、机关、导航、剧情点和存档回放 | Pal3.Core |
| [Pal3.Frontend](../Script/Pal3.Frontend) | UE 宿主、角色与场景执行、渲染、相机、音视频、存储、JSON UMG | Pal3.Core、Pal3.Runtime、Pal.UI、GameHost.Contracts、UnrealSharp |
| [Pal4.Core](../Script/Pal4.Core) | CPK、BSP 与 EVF、AngelScript、仙四会话和原版 UI 数据 | Pal.Rw、Pal.UI、共享 LZO 源文件 |
| [Pal5.Core](../Script/Pal5.Core) | 仙五和前传的格式、Lua、游戏状态、地图事件、碰撞、存档格式及快照 | Pal.Rw、Pal.SceneRuntime、LuaCSharp、共享 LZO 源文件 |
| [Pal5.Runtime](../Script/Pal5.Runtime) | 玩家交互、自动剧情、对白时序、菜单决策、存档管理和会话切换 | Pal5.Core、Pal.UI |
| Pal4.Frontend、Pal5.Frontend | UE 的输入、场景构建、相机、音视频、文件系统与 JSON UMG | 各自的游戏模块、GameHost、UnrealSharp |
| Pal4.Cli、Pal5.Cli | 主机侧验收和调试工具 | 对应的纯 C# 模块 |

三个系列都按依赖方向划分。Core 内的 Game 是游戏领域代码目录，数据格式层不能反过来调用前端。仙五本传和前传使用相同的控制器，由已加载数据的 Profile 区分。增加新系统时按以下问题决定位置。

- 原版数据如何解释、哪些状态能存盘、Lua 如何改变游戏世界，放在 Core。
- 玩家发出指令后何时执行、是否允许、如何跨帧协调，放在 Runtime。控制器也能由 CLI 实例化。
- 如何得到鼠标或摇杆输入、把三维点投到屏幕、播放声音、显示菜单、读写平台文件，由前端处理。
- 跨游戏共享一种格式或算法时，才抽成公共模块。避免让 Pal.Rw 依赖某个游戏的资源目录、材质资产或 UE 类型。

仙四的 Pal4GameSession 目前已供 UE 和 CLI 共用，保留在 Pal4.Core。若要继续拆分，优先分离会话中的脚本调度、交互和菜单决策，用测试确定边界。仅为对齐工程名新增 Pal4.Runtime 或 Pal5.Game 会增加装载和打包成本。

## 仙三与问情篇

[Pal3GameModule](../Script/Pal3.Frontend/Pal3GameModule.cs) 和 Pal3AGameModule 分别选择 `Pal3Profile.Original` 和 `Pal3Profile.SideStory`。两个入口共用一个前端程序集和 APal3Driver。GameHost 结束旧会话、返回游戏列表后可以再次选择。不要修改运行中会话的版本。

- [Pal3Profile](../Script/Pal3.Core/Pal3Profile.cs) 选择角色、动作、文件路径、音乐、场景、世界地图和特效表。角色 ID 是 0 到 5 的共用槽位，外部显示键用 `profile.Actors.PlayerKey`，不要依赖有别名的枚举名称或枚举项数量。
- [Pal3Readers](../Script/Pal3.Runtime/Pal3Readers.cs) 为当前会话创建读取器，SCN 和 GDB 按版本读取各自的二进制布局。[GameBoxReader](../Script/Pal3.Core/DataReader/GameBoxReader.cs) 在 .NET BinaryReader 上补充定长字节串、向量和颜色读取。文件系统、编码和原始字节由宿主提供。
- [SceCommandTypeResolver](../Script/Pal3.Core/Command/SceCommandTypeResolver.cs) 根据 EditionOnly 过滤指令和属性后再计算变量掩码。例子是 145 号指令的两个或四个整型参数。场景物件类型 2 和 27 也有不同的实现，[SceneObjectFactory](../Script/Pal3.Frontend/Game/Scene/SceneObjectFactory.cs) 按物件编号和版本显式创建。增加版本差异时优先在对应的表、解析器和注册点处理。
- [Pal3Session](../Script/Pal3.Runtime/Pal3Session.cs) 持有版本、输入、SCE 布局、剧情目录和存档编解码器。调用 `StartStory` 创建唯一的 [Pal3StoryController](../Script/Pal3.Runtime/Pal3StoryController.cs)。在重新装配前先释放原控制器。旧的 `Pal3.Game.*` 命名空间不要求同名程序集。
- [剧情点和迷宫路线](../Script/Pal3.Runtime/Resources) 按版本存放，作为 Runtime 资源嵌入。剧情点按 JSON 里的顺序进入菜单和 RC 编号。每次使用路线时重新解析命令，避免上一次解析的主角 ID 残留。SCE 定义按功能分组，构造参数和属性顺序必须与二进制布局一致。
- [Pal3Input](../Script/Pal3.Runtime/Pal3Input.cs) 将宿主输入转换为 C# 事件。UE 侧的 JSON UMG 和自动化都读 `story.Dialogue`。头像的纹理和 UV 由前端解析，选项索引、翻页、自动对白和限时反应由 Runtime 决定。

仙三和问情篇共用这一套代码。小型数据结构与读取器放在同一个格式文件，脚本指令和机关按玩法分组。新增机关时先看 [SceneObjects](../Script/Pal3.Frontend/Game/Scene/SceneObjects) 里有没有同类行为，独立的复杂交互可以保留单文件。小游戏和交易尚未实装的部分由 [ScriptFallbacks](../Script/Pal3.Frontend/Game/Script/ScriptFallbacks.cs) 维持脚本推进。

[GameSettings](../Script/Pal3.Frontend/Game/Settings/GameSettings.cs) 只存在于 UE 前端。原版数据目录由启动流程传入，音量按当前会话生效。其他宿主可直接使用自己的设置。旧的 `Pal3Session.Settings` 和二进制读取接口已移除。

### UE 前端的装配与释放

[Pal3Boot](../Script/Pal3.Frontend/Pal3Boot.cs) 在游戏线程确定候选目录和版本，再交给后台任务挂载 CPK。退出或重试时取消旧任务，当前驱动只接收本次任务的结果。[Pal3Game](../Script/Pal3.Frontend/Game/Pal3Game.cs) 直接构造剧情、场景、相机和输入对象，按创建次序的逆序释放。剧情控制器负责释放自己创建的脚本和状态，前端不用重复释放。

[GameScene](../Script/Pal3.Frontend/Game/Scene/GameScene.cs) 按角色 ID 保存控制器。交互、寻路避让和存档从这里取得动作与移动状态。机关持有所属场景，避免切图后引用新场景的状态。新增逻辑优先直接传入所需的控制器或资源，避免按类型全局查询。

[GameEntity](../Script/Pal3.Frontend/Host/GameEntityFactory.cs) 管理一个 UE Actor 和附属对象。需要逐帧更新的表现脚本使用 `TickableGameEntityScript`，随场景树停止更新和释放。UE 原生组件直接调用 Actor API。HUD、RC 和场景操作仍共用当前会话，前端同时只运行一个游戏。

移动使用 NAV 格子、摇杆和交互指令。旧的点地射线和箱体扫掠没有 UE 命中实现，已移除。推箱子仍按原有方向、机关状态和 NAV 判定，动态箱体间的阻挡尚未实现。其他宿主若支持点击移动，可先把屏幕位置转换成 NAV 目标格，再调用 `TryMoveTo`。

### 跨引擎接入

Core 和 Runtime 只需 .NET 10。JSON 使用 `System.Text.Json`，INI 仅按游戏实际用到的节、键值和数字注释解析。宿主读取 GBK 或 Big5 前注册 `CodePagesEncodingProvider.Instance`。优先直接引用 csproj。若改用源码链接，需保留 [Runtime 工程](../Script/Pal3.Runtime/Pal3.Runtime.csproj) 中四份 JSON 的 EmbeddedResource 和 LogicalName 配置。

1. 创建版本会话，传入 [IPal3ScriptHost](../Script/Pal3.Runtime/Script/IPal3ScriptHost.cs)、系统和大地图 SCE、GDB 物品表、问情篇任务定义。由控制器统一执行命令预处理、分发和阶段切换。宿主只处理未被共享规则消费的命令，或通过 session.Executors 注册需要同步接收的表现处理器。
2. 通过 `StartNewGame()` 或 `StartCheckpoint(label)` 进入游戏。在游戏线程调用 `Update(dt)`。宿主收到 SceneLoad 后读取地图，发出 ScenePreLoadingNotification，装配场景并调用 `Scripts.TryAddSceneScript`。异步加载期间设置 IsSceneLoading，在完成或失败时回调。回调可以同步或异步触发，脚本只在更新阶段继续。重置和销毁会废弃旧回调。
3. 通过 [Tilemap](../Script/Pal3.Runtime/Navigation/Tilemap.cs) 和 [SceneTrigger](../Script/Pal3.Runtime/Navigation/SceneTrigger.cs) 处理 NAV 路径及进出判定。用 `TryMoveTo` 校验控制权与目标，宿主负责执行行进、更新位置及通知触发器。世界坐标为米，Y 轴向上。UE 侧由 [SceneCoordinates](../Script/Pal3.Frontend/Host/Core/Implementation/SceneCoordinates.cs) 处理轴置换和厘米换算。
4. 调用 [CaptureSave 和 Restore](../Script/Pal3.Runtime/Pal3StoryController.Restore.cs) 获取和回放 v1 命令。宿主提供主角位置、图层、朝向、可选镜头、音频和 NPC 变更信息。读取时先检查目标资源，再等待地图和进入脚本，最后恢复角色精确位置与控制权。UE 保留 `Saved/Saves` 和 `Saved/PAL3A/Saves` 两个目录，每版有自动槽 0 和手动槽 1–99。
5. 仙三和问情篇复用 Pal.UI 的存档选择、覆盖确认及剧情分页。UE 前端仍处理具体物件表现、部分交互、相机、音视频、JSON UMG、存储和平台设置。现有 UE 显式启用宽松剧情物品与余额查询，其他宿主默认采用实际库存和余额。战斗及小游戏尚有宿主占位行为。

### 仙三回归

在项目根目录执行。后两个命令需要本机原始资源，目录替换为各自游戏根目录。

```powershell
dotnet run --project tools/Pal3Runtime.Tests -c Release
dotnet run --project tools/Pal3Runtime.Tests -c Release -- --pal3 "D:/Games/PAL3"
dotnet run --project tools/Pal3Runtime.Tests -c Release -- --pal3a "D:/Games/PAL3A"
```

无资源用例覆盖会话隔离、等待、失败、重置、格子边界、任务、存档和全部配置命令。原版数据用例见 [竹筏往返](../tools/Pal3Runtime.Tests/RaftTest.cs) 与 [三相开关](../tools/Pal3Runtime.Tests/SwitchTest.cs)。前者按 NAV 路径点推进，跳过实际动画，检查剧本 287 和 288、选择分支和回放。后者读取 M13 的开关并验证状态循环和存档。UE 对照使用 `tools/pal3-check-opening-animation.ps1`、`tools/pal3-check-dialogue-choice.ps1` 和 `tools/pal3-check-save-roundtrip.ps1`。当前尚未用 Godot 或 Unity 前端验证完整流程。

## 仙五 Godot 对接

此轮只改 SharpDemo。原来直接链接旧路径的 Godot 工程需要同步修改。迁移期间应固定双方使用的源码版本。

1. 先检查 DotNetPal 的 `Core/Pal5Core/Pal5Core.csproj`。如果已经逐文件链接了 `Script/Pal.Rw` 下的读取器，改为引用单独的 `Pal.Rw` 项目，移除重复的 Compile 和仙四专用的 `EvfFile.cs`。保留 MiniLzo、Pal.SceneRuntime、两个 gzip 资源和 Godot 自有的 Pal5MaterialPart.cs。旧命名空间 `Pal4.Core.Formats` 和类型名 `Pal4Animation` 保持不变。
2. 同一构建只能存在一份 Pal5.Core。若继续使用只读源码链接，为 Pal.Rw、Pal.UI 和 Pal5.Runtime 各建一个本地 net10.0 项目，链接对应目录顶层的 `*.cs`，AssemblyName 与 UE 侧一致。让 Pal5.Runtime 引用 Pal.UI 和 Godot 现有的 Pal5Core 项目，DotNetPal 引用 Pal5.Runtime。避免直接引用 SharpDemo 的 Pal5.Runtime.csproj 时又间接引入另一份 Pal5.Core。
3. 为每个游戏目录实现 [IPal5SaveFiles](../Script/Pal5.Runtime/Pal5SaveSlots.cs)。只需实现 Exists、Read、WriteAtomic。传入的名字是 slot_N.json。UE 使用 Saved 下的 PAL5Saves 或 PAL5QSaves，Godot 可继续使用 user://。槽位 0 为自动存档，1 到 20 为手动存档。
4. 创建 [Pal5StoryController](../Script/Pal5.Runtime/Pal5StoryController.cs)。主循环在可模拟时调用 Director.Update(dt)。手动移动使用 Move，自动播放使用 AdvanceStory，两条路径每帧只走一条。菜单、资源加载、暂停由宿主阻断模拟。可存档帧调用 AutoSave，写入失败由宿主显示或记录。
5. 用 NearestInteractable 选择附近目标，或用 PickNpc 传入指针、视口高度和投影函数。投影与指针必须在同一坐标系，镜头背后返回 null。Interact 成功后由宿主停止循环音。WantsVoiceState 为真时才查询音频，向 UpdateDialogue 传入真实的语音占用状态和手动推进信号。
6. 每次打开菜单创建 [Pal5MenuController](../Script/Pal5.Runtime/Pal5MenuController.cs)。存档页调用 OpenSaves。向 Dispatch 传入当前已显示的 main、settings、saves 或 story 和原始控件 ID。根据结果更新界面。Load 或 StartStory 时把 Save 或 Point.Snapshot 交给 Restore。成功后清空旧提示，重新绑定新 Context 的音视频和 MessageRequested 事件并走正常场景加载。失败时保留原会话。原来的滚动列表或分页都是视图选择。
7. 主线批跑仍使用 CLI 的快速执行和分支选择策略。实时控制器回归使用 check-saves，测试存储只写内存。接入后移除宿主重复的规则，避免两套计时、两次存档或重复启动 Lua。

## 游戏内图标与对白

[WindowsCursor](../Script/Pal.UI/WindowsCursor.cs) 读取 CUR 以及 RIFF ACON 中的 CUR 帧，支持原版使用的 8 位调色板、24 位 BGR、32 位 BGRA、AND 遮罩、热点、帧序和 1/60 秒时长。范围限于这批未压缩的 DIB。多帧 ANI 使用文件的 `rate` 和 `seq `，缺省时使用 `anih` 的时长和自然帧序。当前红剑只有一帧。

[HudArtwork](../Script/Shared/UI/HudArtwork.cs) 负责把帧和图集切片绑定到 JSON UMG，随 HUD 释放所持纹理。图像按原比例显示，透明按钮单独定义点击范围。资源缺失时保留文字入口。

| 游戏 | 菜单 | 交互 |
|---|---|---|
| 仙三、问情篇触屏 | 使用本版标题图集的 Logo 切片 | 从 `basedata.cpk` 读取 `ui/cursor/jt.tga`，缺失时显示无底色的“交互”文字 |
| 仙四触屏 | `ui.cpk` 中 `biaoti30` 的竖版 LOGO | 右下角交互按钮使用 `cursor/default.cur`，缺失时尝试 `default.curx`。NPC 头顶播放 `cursor/talk.ani`，物件提示复用按钮光标 |
| 仙五、前传 | 当前版本标题页的 `EXJ` 或 `EXW` Logo | `Mouse/SB_gongji.ani` 红剑，缺失时尝试 `SB_putong.ani` |

游戏默认开启自动对话。普通无语音对白每页显示 3 秒，脚本动作和过场另计。有语音时等待实际播放结束，选项由玩家决定。点击透明热区 `dialog_advance_area` 或按空格、回车可手动继续。仙四和仙五共用 [DialogInput](../Script/Shared/UI/DialogInput.cs)，仙三由 HUD 将点击交给当前会话。CLI 和自动化的快速推进仍单独控制。

五款游戏共用 [游戏菜单](../Script/Pal4.Frontend/Layouts/Pal4GameMenu.xml) 和 [表现设置](../Script/Pal4.Frontend/Layouts/Pal4PresentationMenu.json)。[PresentationLayout](../Script/Pal.UI/PresentationLayout.cs) 根据 UMG 可用宽高重排设置组，窄窗口可单列滚动。仙三和问情篇的音量项是音乐、音效，其他三款为音乐与音效、语音。触屏摇杆默认隐藏，关闭“隐藏摇杆”后按住触屏才会显示。开关只调整透明度，保留移动和镜头输入。

### 临时提示

[HudTips](../Script/Shared/UI/HudTips.cs) 配合 [HudTip.json](../Script/Pal4.Frontend/Layouts/HudTip.json) 显示仙四拾取奖励、仙五和前传的脚本消息。使用现有共享布局目录，按先后顺序每条显示 2.5 秒。窗口不接收点击，加载和菜单期间暂停显示计时，读档或切换游戏时清空。游戏保存各自的格式解析，[RichTextMarkup](../Script/Pal.UI/RichTextMarkup.cs) 共用换行、颜色标签闭合和特殊字符转义。

跨引擎宿主可订阅 `Pal5ScriptContext.MessageRequested`，参数为 [Pal5TextRun](../Script/Pal5.Core/Game/Pal5TextRun.cs) 列表。每段有 `Text` 和可空的 24 位 `Rgb`，空值恢复默认颜色。恢复存档会替换 Context，宿主需重新订阅。消息不再写入 Dialog，轮询 Dialog 的宿主需要单独接入通知事件。

## 共享菜单 MVC

[Pal.UI](../Script/Pal.UI) 不引用游戏、UnrealSharp 或 Godot。两端共享菜单规则和展示数据。UE 的 [Shared/UI](../Script/Shared/UI) 由三个 Frontend 按需链接，封装 JSON UMG 的创建、滚动、局部刷新、CEGUI 转换、表现设置与触屏摇杆。原有 XML、JSON、图集和按键 ID 保持原有路径。

| 用户操作 | 共享部分 | 版本适配 |
|---|---|---|
| 新游戏、读档、离开、关于 | TitleMenuController 识别两种命名并调用宿主动作 | 仙四新建会话，仙五结束标题演出进入已准备好的会话。离开均回 GameHost，关于在各版标题显示游戏名和运行环境。 |
| 暂停 | PauseMenuController 解析继续、自动对白、存档、剧情点、设置、回标题 | 仙四的诊断和迷宫出口按钮在仙五分别对应自动剧情和返回游戏列表。 |
| 存读档 | SaveMenuController 管理选中行、自动档只读、覆盖确认和滚动指令。SaveMenuView 只负责绘制 | 仙四的 Pal4SaveMenuController 保留章节、游玩时间、场景块和原版存档入口。仙五使用 Pal5MenuController 与剧情点入口。 |
| 剧情点 | StoryMenuController 管理页码、行号校验和边界。StoryMenuView 渲染当前页 | 仙四支持把出口放到列表前面，仙五和前传读取各自的内嵌快照。 |

共享展示类型为 Pal.UI.SaveSlotInfo 和 Pal.UI.StoryPageInfo。宿主按当前游戏注入读写能力。自动档、手动档和原版存档仍使用各自原有的格式及目录。游戏版本的实体、VM、剧情条件、地图切换时机不进入 Pal.UI。

UE 中可通过 GameHost 发送 title-action，参数为 title_new、title_load、title_quit 或 title_about，也兼容 BtnNewGame、BtnLoadGame、BtnExit、BtnAboutPal。仙四在游戏内用 menu-action、save-menu-action 和 story-menu-action，仙五用 game-menu。它们和控件点击走同一套处理函数。测试写盘时请使用独立的 UserDir。

## UI 局部刷新

视图在创建或重新打开时完整绘制一次，之后根据动作结果或展示数据的变化更新。控件 ID、控件实例和纹理对象保留在前端，Controller 只返回普通 C# 数据。以下约定也适用于 Godot 前端。

| 页面 | 读取入口 | 刷新时机 |
|---|---|---|
| 存档 | `Pal5MenuController.GetSlotInfo(slot)` | `OpenSaves()` 后绘制列表。Selection 只更新前后两行和右侧详情。Saved 更新当前行和详情。重复选中也要清掉覆盖确认提示。 |
| 剧情点 | `CurrentPage`、`GetStoryRow(row)` | 页码改变时刷新行和翻页按钮，末页空行隐藏。重建控件时清除已显示页码。 |
| 对白 | `Pal5StoryController.GetDialogInfo()` | 每个控件实例首次同步或 Revision 改变时更新。Text 为 null 时隐藏。说话人被替换也会更新。头像纹理加载和无头像布局由前端决定。 |
| HUD | `GetHudInfo()` | 任务文本、交互入口的可见性、地名和透明度各自比较。保持每帧判定交互目标，允许 NPC 自行走入范围。 |

对白 Revision 只影响绘制。继续每帧处理输入、语音、自动推进、淡入淡出与动画。更换会话或创建新控件后不要沿用旧视图的 Revision。无需属性订阅、反射或 JSON 表达式。

UE 的 `ui-status` 返回当前会话的对白刷新次数 dialogRefreshes、淡出遮罩写入次数 fadeWrites、地名写入次数 mapWrites，以及本次菜单的槽位写入次数 slotWrites 和剧情页刷新次数 pageRefreshes。仙四可使用 `save-menu-status`。计数用于核对 C# 侧提交，不能换算为渲染耗时。

## 验证

```powershell
$env:PAL4_DATA_PATH = "<仙四目录>"
dotnet run --no-launch-profile -c Release --project tools/Pal4Tests
dotnet run --no-launch-profile -c Release --project Script/Pal5.Cli -- check-actors --data "<仙五目录>"
dotnet run --no-launch-profile -c Release --project Script/Pal5.Cli -- check-prequel --data "<前传目录>"
dotnet run --no-launch-profile -c Release --project Script/Pal5.Cli -- check-saves --data "<仙五目录>"
dotnet run --no-launch-profile -c Release --project Script/Pal5.Cli -- check-saves --data "<前传目录>"
```

- 编辑器使用单进程 DX12。通过 GameHost 从仙五标题进入剧情点、选择手动槽位、覆盖确认、重读、返回列表。前传重复这组操作，再进入仙四寿阳检查 meshcheck。测试写盘时使用独立 UserDir。
- 检查 Games.json、UserCode.LoadOrder.json 和包内程序集。移动端应包含 Pal.Rw、Pal.UI、Pal5.Runtime 和两款游戏的 Core。CLI 工程仅供开发工具使用。新增程序集时需要更新启动清单和完整部署，单独替换旧的 Frontend DLL 不足以运行。
