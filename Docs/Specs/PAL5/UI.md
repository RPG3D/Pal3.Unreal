# PAL5 UI Spec

| 项 | 值 |
| --- | --- |
| 状态 | Active（试点） |
| 适用范围 | PAL5 / PAL5Q |
| 权威实现 | `ModelController/Pal.UI/Layouts/`、`ModelController/Pal.UI/`、`View/Shared/PalUiFramework/`、`View/Shared/Pal5.UI.Frontend/`、各 View UI 适配层 |
| 证据来源 | `[MC]` 共享布局与前端代码；`[Retail]` 标题 SED Flash 组与标题相机抓帧 |
| 最后更新 | 2026-12-23 |

## 1. 布局来源与同步

| ID | 级别 | 要求 | 证据 |
| --- | --- | --- | --- |
| `PAL5.UI.LAYOUT.001` | 必须 | 所有共享界面布局以 `ModelController/Pal.UI/Layouts/` 下的 JSON 为权威文件，并嵌入 `Pal.UI` 程序集；Godot 直接读取程序集资源，Unity/Unreal 使用 `Tools/sync-view-assets.ps1` 同步的副本（Unity：`Assets/StreamingAssets/Data/Layouts/`；Unreal：`Script/Pal5.Frontend/Layouts/`）。禁止在 View 中私自分叉布局。 | `[MC]` |
| `PAL5.UI.SCHEMA.001` | 必须 | 布局使用共享 JSON 节点模型：`canvas`（容器）、`border`（矩形/圆角/纯色）、`text`、`richtext`、`image`、`progressbar`、`button`、`scrollbox`；支持 `anchor`（`top_left`/`top_center`/`top_right`/`center`/`bottom_center`/`bottom_left`/`bottom_right`/`full`）、`position`、`size`、`color`、`outline*`、`shadow*`、`preserveAspect`、`clickQueueSize`、`keyActions`、`styles`。新增字段必须同步 `PalJsonUi` 三端适配。 | `[MC]` `Pal.UI`、`PalJsonUi.cs` |
| `PAL5.UI.INPUT.001` | 必须 | UI 点击与按钮事件进入共享布局定义的点击队列（`clickQueueSize` 默认 16），每帧按顺序消费；触摸抬起/鼠标点击不得被同时当作两次确认。 | `[MC]` `Pal5Battle.json`、各 View `PalJsonUi` |

## 2. 界面契约

| ID | 级别 | 要求 | 证据 |
| --- | --- | --- | --- |
| `PAL5.UI.TITLE.001` | 必须 | 标题场景使用共享 `Pal5TitleCamera.json` / `Pal5QTitleCamera.json`；标题入场遮罩来自原版 SED Flash 组：PAL5 使用 group 943 的 cues `21,20,22,23` 与 group 944 的 cue `28`，遮罩时长 1.6s；PAL5Q 使用 group 943 的 cues `271..283` 与 group 944 的 cue `284`，遮罩时长 3.2s。若找不到任何可用入场 sprite，必须直接销毁黑底板而不是留下黑屏。 | `[Retail]` + `[MC]`（`TitleScreen` / Unity `Pal5QTitleScreen` / Unreal `Pal5TitleMenu`） |
| `PAL5.UI.LOADING.001` | 建议 | 标题到游戏的加载过渡使用共享 `Pal5Fade.json` / 引擎加载遮罩；Godot 与 Unity 使用分阶段标题加载遮罩，避免加载期间直接露出黑屏或未初始化场景。 | `[MC]` |
| `PAL5.UI.DIALOG.001` | 必须 | 对话使用共享 `Layouts/Shared/Dialog.json`：左右头像槽（`portrait_left`/`portrait_right`，`preserveAspect`）、说话人、行内/宽版正文（`inline`/`inline_wide`/`body`/`body_wide` + 滚动区）；点击/确认键推进对话，提交后推进到下一条或关闭。 | `[MC]` `Dialog.json`、`Pal5StoryHud.cs` |
| `PAL5.UI.BATTLE.001` | 必须 | 战斗 HUD 使用共享 `Layouts/Pal5/Pal5Battle.json`：我方名称/HP/耐力、目标名称/HP、Boss 提示、预警条（白/红/黄）、技能冷却、伤害数字、暂停/重试/继续按钮、键盘提示与触屏按钮。Godot/Unity/Unreal 只提供节点创建/输入映射，不复制布局结构。 | `[MC]` `Pal5Battle.json`、`Pal5BattleHud.cs`（三端） |
| `PAL5.UI.PRACTICE.001` | 必须 | 暂停菜单的“战斗演练”按钮使用共享 `Pal5Practice.json`（按钮 id `battle_practice`，文本“战斗演练”）；探索中按 `T` 进入演练，演练不写回剧情、不移动原队伍，Boss 演练禁止逃跑。 | `[MC]` |
| `PAL5.UI.MENU.001` | 必须 | 暂停/菜单/剧情选择/表现设置使用共享 `StoryMenu.json`、`PresentationMenu.json`、`GameMenuTheme.json` 与 `HudTip.json`、`InteractionHint.json`；`GameMenuTheme.json` 的 `keyActions`（`Tab`）等行为需三端一致。 | `[MC]` |
| `PAL5.UI.SCREENFX.001` | 必须 | 全屏淡入淡出/滤镜使用 `Pal5Fade.json`（`fade`/`fade_white`）与 `Pal5Filter.json`（`filter`）；原版 SED `Flash` 轨道由 `Pal5Flash.cs` 解析，叠加顺序与深度按共享布局层。屏幕效果不得吞掉战斗/菜单输入。 | `[MC]` `Pal5Flash.cs` |
| `PAL5.UI.PERF.001` | 必须 | 性能 HUD 的字段、历史和采样窗口来自共享 `Pal.UI.PerformanceProfile` / `PerformanceHudLayout`，布局与手势见 `SHARED.PERF.001` / `PAL5.INPUT.PERF.001`。三个 View 通过 `PerformancePresenter` 绑定可见行，共用 `PerformanceGraph` 生成帧时间曲线。 | `[MC]` `Docs/PERFORMANCE_PROFILE.md` |

## 3. 字体与文本

| ID | 级别 | 要求 | 证据 |
| --- | --- | --- | --- |
| `PAL5.UI.FONT.001` | 必须 | 中文用霞鹜臻楷（`LXGWZhenKaiSlabGB-Regular.ttf`），英文与数字用 `Lora-SemiBold.ttf`。缺字回退与各端许可见[共享字体](../../PAL_UI_FRAMEWORK.md#共享字体)。 | `[MC]` `View/Godot/Fonts/`、`View/Unity/Assets/Resources/Fonts/`、`View/Shared/Fonts/` |
| `PAL5.UI.FONT.002` | 必须 | Unity 使用 TextMeshPro 动态 SDF，由 `PalTmpFont` 在运行时从上述 TTF 构建字体资产并缓存描边/阴影材质变体；`Assets/TextMesh Pro/` 为生成目录，不提交。`PalTmpResources` 在首次加载时从 `com.unity.ugui` 导入 TMP Essential Resources，`PalBuildGuard` 在打包前校验 `Assets/TextMesh Pro/Resources/TMP Settings.asset` 存在。 | `[MC]` `PalTmpFont.cs`、`PalTmpResources.cs`、`PalBuildGuard.cs` |
| `PAL5.UI.FONT.003` | 必须 | Unity 保留 `Assets/Plugins/I18N`（Mono `I18N.dll`/`I18N.CJK.dll`/`I18N.West.dll`）与 `link.xml` 保留规则以支持 GBK 解码；`build-core.ps1` 负责从 Unity 安装目录复制这些 DLL 到被忽略的 Plugins 目录，`PalBuildGuard` 校验其存在。 | `[MC]` `View/Unity/Tools/build-core.ps1` |
| `PAL5.UI.FONT.004` | 建议 | 文本使用共享布局中的 `fontSize` 与各端统一缩放规则；Unity 的 `fontSizeBump` 只用于平台可读性补偿，不应导致布局溢出或与 Godot/Unreal 出现明显字号差异。 | `[MC]` |

## 4. 引擎映射

三端共用 [BattleHudPresenter](../../../View/Shared/Pal5.UI.Frontend/BattleHudPresenter.cs)、[StoryHudLayout](../../../View/Shared/Pal5.UI.Frontend/StoryHudLayout.cs)、[TitleLayout](../../../View/Shared/Pal5.UI.Frontend/TitleLayout.cs)、[ScreenEffectLayout](../../../View/Shared/Pal5.UI.Frontend/ScreenEffectLayout.cs) 和 [LoadingPresenter](../../../View/Shared/Pal5.UI.Frontend/LoadingPresenter.cs)。宿主负责原生控件、纹理、输入和生命周期。动画采样和宿主支持范围见 [PalUiFramework](../../PAL_UI_FRAMEWORK.md)。

### Godot

- `PalJsonUi.cs`、`PalDialogView.cs`、`TitleScreen.cs`、`Pal5StoryHud.cs`、`Combat/Pal5BattleHud.cs`、`Pal5TitleLoadMenu.cs`（如存在）、`PalUiFont.cs`。
- [Pal5ScreenEffect](../../../View/Godot/Scripts/Pal5ScreenEffect.cs) 绑定标题、地图名和镜头动画。故事层特效不捕获鼠标，脚本取消后释放材质与裁图。
- 字体常量 `PalUiFont.ResourcePath = "res://Fonts/PalText.tres"`。

### Unity

- `PalJsonUi.cs`、`PalDialogView.cs`、`Pal5TitleScreen.cs`、`Pal5QTitleScreen.cs`、`Pal5StoryScreen.cs`、`Pal5BattleHud.cs`、`Pal5PauseMenu.cs`、`PalMenuLayouts.cs`、`PalTmpFont.cs`、`PalTmpResources.cs`、`PalBuildGuard.cs`。
- Unity 脚本必须保持 C# 9 兼容。

### Unreal

- [Pal.UI.Unreal](../../../View/Unreal/Script/Shared/UI/Pal.UI.Unreal.csproj) 由启动器与三个游戏前端共同引用。
- `View/Unreal/Script/Shared/UI/`（`DialogView`、`MenuViews`、`PerformanceOverlay` 等）、`View/Unreal/Script/Pal5.Frontend/Pal5Hud.cs`、`Pal5BattleHud.cs`、`Pal5PauseMenu.cs`、`Pal5TitleMenu.cs`、`APal5Driver*.cs`。
- 布局目录常量 `LayoutFolder = "Script/Pal5.Frontend/Layouts/"`，由同步脚本从共享布局生成。

## 5. 验证方法

- 运行 `Tools/sync-view-assets.ps1` 后检查共享布局副本与 `ModelController/Pal.UI/Layouts/` 一致。
- 三端分别打开启动器 → PAL5 标题 → 读档/新游戏 → 对话 → 暂停菜单 → 战斗演练/战斗，检查文字显示、字体回退、按钮点击与 Esc/Enter 行为。
- Unity 打包前由 `PalBuildGuard` 自动校验 TMP Settings 与 I18N；若 `com.unity.ugui` 7.0 包缓存缺少 `TMP Essential Resources.unitypackage`，使用 `unity assets import <unitypackage> --project-path View/Unity` 预导入后重试。
- 标题入场黑屏、PAL5Q 标题遮罩时长、字体缺字是必测回归项。

## 6. 开放问题

| ID | 问题 | 当前处理 | 下一步 |
| --- | --- | --- | --- |
| `PAL5.UI.BATTLE.O01` | `Pal5Battle.json` 与 retail 原版战斗 UI 像素位置/样式是否有逐项偏差 | `[Approx]`，当前以 UE 共享布局为准 | 用原版窗口截图对照，补布局校准记录 |
| `PAL5.UI.FONT.O01` | 霞鹜臻楷与备用字体的生僻字覆盖差异 | 主字体 + 回退字体 | 汇总缺字清单并在 `PalTmpFont` 缓存回退 |
