# PAL5 Input Spec

| 项 | 值 |
| --- | --- |
| 状态 | Active（试点） |
| 适用范围 | PAL5 / PAL5Q |
| 权威实现 | `ModelController/Pal5.Runtime/`（战斗动作语义）、各 View 输入适配层 |
| 证据来源 | `[MC]` 三端实际键位/触摸处理、共享战斗规则；`[Approx]` 待真机对比项 |
| 最后更新 | 2026-12-23 |

## 探索帧

仙剑五和前传在 Godot、Unity、Unreal 共用 `Pal5StoryController.TickExploration`。场景就绪且菜单关闭后，先推进导演，再检查自动存档并提交一帧 `Pal5ExplorationInput`，最后同步相机和角色。没有按键、摇杆已经松开时仍要提交零输入，保证队友跟随、野怪巡逻和遇敌时钟继续更新。自动剧情由控制器推进，不接受手动移动。

- 前端读取按键、摇杆、拖动位移和指针，负责投影及屏蔽 UI 点击。MC 处理点选范围、最近目标、移动归一化、镜头死区和轨道限制。
- 同帧优先级为演练、NPC 交互、地图触发、野外遭遇。成功交互或切入战斗后不继续移动。地图切换时先等待新场景就绪。
- 队长与队员按碰撞处理后的实际位移切换走、跑和待机。没有位移时只停止移动动画，保留 Lua 指定的动作。
- `Pal5BattlePresentation` 统一预警、音效、顿帧、战斗菜单与标记锚点。各端负责声音播放、屏幕投影和绘制。

## 1. 桌面输入

| ID | 级别 | 要求 | 证据 |
| --- | --- | --- | --- |
| `PAL5.INPUT.EXPLORE.001` | 必须 | 探索模式：`W/A/S/D` 或方向键移动；`Q/E` 旋转相机/转向；`F` 与最近 NPC/对象交互；`T` 进入战斗演练。UI 可见时方向/交互输入不得穿透到场景移动。 | `[MC]` Godot `Pal5StorySession.Combat.cs`/Unity `Pal5StoryScreen.cs`/Unreal `APal5Driver.cs` |
| `PAL5.INPUT.DIALOG.001` | 必须 | 对话推进：`Space`、`Enter` 或小键盘 `Enter`；鼠标左键/触屏点击也可推进；`Esc` 关闭/打开菜单（取决于当前是否有可关闭菜单）。 | `[MC]` |
| `PAL5.INPUT.BATTLE.001` | 必须 | 实时战斗：`W/A/S/D`/方向键或左摇杆移动；按住 `J` 普攻；`K` 战技；`L` 卸势；`Space` 闪避；`Esc` 暂停；`Enter` 继续/重试；触屏使用 `Pal5Battle.json` 中的按钮。动作优先级与冷却/耐力判定由共享 `Pal5Battle` / `BattleAbilitySystem` 决定。 | `[MC]` `Pal5BattleRules.cs`（三端键位一致） |
| `PAL5.INPUT.MENU.001` | 必须 | `Esc` 作为返回/暂停/关闭菜单的统一取消键；`Tab` 用于恢复/关闭当前菜单（见 `GameMenuTheme.json` 的 `keyActions`）；`Enter`/`Space` 确认当前焦点按钮；标题画面 `Enter`/`Space`/小键盘 `Enter` 确认，鼠标/触屏点击同样有效。 | `[MC]` |
| `PAL5.INPUT.CAMERA.001` | 建议 | 探索相机旋转与俯仰按各平台现有鼠标/右摇杆/触摸拖动处理；战斗镜头必须使用共享 `Pal5Battle.CameraPose()` 并经 View 遮挡处理，不允许 View 另算战斗镜头参数。 | `[MC]` |

## 2. 触屏与手势

| ID | 级别 | 要求 | 证据 |
| --- | --- | --- | --- |
| `PAL5.INPUT.TOUCH.001` | 必须 | 移动/镜头使用共享 `Layouts/Shared/TouchStick.json` 的浮动摇杆与触摸拖动；界面按钮命中区域来自当前共享布局；触摸按下只触发一次动作，结束时清理触摸状态，避免切后台/失焦后残留按住。 | `[MC]` `PalTouchStick` / `PalFloatingTouchControls.cs` |
| `PAL5.INPUT.TOUCH.002` | 必须 | 触屏点击推进对话/选择时必须先消费 UI 点击队列再决定是否交互或移动，防止点击按钮同时触发世界交互。 | `[MC]` `Pal5StorySession`、`Pal5StoryScreen`、`APal5Driver` |
| `PAL5.INPUT.PERF.001` | 必须 | 性能 HUD 切换：桌面 `F3`；移动端三指轻触；或暂停/菜单的统计入口。循环顺序 `隐藏 → 基础 → 完整 → 隐藏`；环境变量 `DOTNETPAL_PROFILE=1|detail|full` 可覆盖初始模式（Godot 兼容 `PAL5_GODOT_STATS`）。统一使用三指，避免与 Unreal 四指控制台手势冲突。 | `[MC]` `StatsHud.cs`、`PalPerformanceHud.cs`、`PerformanceOverlay.cs`、`Docs/PERFORMANCE_PROFILE.md` |
| `PAL5.INPUT.PERF.002` | 建议 | 三指轻触只在一次手势中触发一次，直到所有手指抬起后重置 `_threeFingerFired`；HUD 可见期间渲染侧测时开关按各端文档打开/关闭。 | `[MC]` |

## 3. 引擎映射

| 能力 | Godot | Unity | Unreal |
| --- | --- | --- | --- |
| 桌面键盘 | `InputEventKey`/`Input.IsKeyPressed`（`Pal5StorySession*.cs`、`Pal5BattleHud.cs`） | Unity Input System（`Keyboard.current`，`Pal5StoryScreen.cs`、`Pal5BattleHud.cs`） | PlayController `WasInputKeyJustPressed` / `IsInputKeyDown`（`APal5Driver*.cs`、`Pal5BattleHud.cs`） |
| 触屏/虚拟摇杆 | `PalFloatingTouchControls.cs`、`PalTouchStick` | `PalTouchStick.cs`、`PalTouchButtonsView.cs` | `PalTouchStick.cs`（`View/Unreal/Script/Shared` 或前端） |
| 性能 HUD 手势 | `StatsHud.cs` | `PalPerformanceHud.cs` | `PerformanceOverlay.cs` |
| 战斗状态语义 | 共享 `Pal5.Runtime.Pal5Battle` | 同左 | 同左 |

## 4. 验证方法

- 桌面：打开 PAL5 读档，验证 WASD/方向键、Q/E、F 交互、T 演练、Space/Enter 对话、Esc 菜单。
- 战斗：验证 J 长按普攻、K 战技冷却、L 卸势、Space 闪避、Esc 暂停/Enter 继续；三端各打一场同一队伍的战斗并核对伤害/冷却/耐力。
- 触屏：验证左右摇杆、按钮点击不重复触发、三指轻触循环性能 HUD（并确认四指不会触发任何 DOTNETPAL 手势）。
- 状态清理：切后台/暂停/退出战斗后触摸与按键状态清零。

## 5. 开放问题

| ID | 问题 | 当前处理 | 下一步 |
| --- | --- | --- | --- |
| `PAL5.INPUT.GAMEPAD.O01` | 手柄实体按键映射与键位提示图标尚未统一规范 | `[Open]`，仅保证 `BattleInput` 语义一致 | 补共享手柄动作表与三端适配测试 |
| `PAL5.INPUT.TITLE.O01` | 标题/过场跳过键在 PAL5 与 PAL5Q 上是否完全一致 | `[Approx]` | 按原版标题流程补一项对照表 |
