# PAL5（仙剑奇侠传五）移植文档

| 文档 | 内容 |
|---|---|
| [跨游戏图形差异排查指南](../GRAPHICS_DIFFERENCE_GUIDE.md) | 从苍木山截帧定位距离雾与柔光，含对照实验和像素测量示例 |
| [PAL5_RETAIL_REFERENCE](PAL5_RETAIL_REFERENCE.md) | 角色与场景物件材质、地形、植被、烘焙光照和水面的原版数据与截帧对照 |
| [场景网格分块与加载](SCENE_MESH.md) | 地形和物件分组、`loadstats` 指标、角色 GPU 蒙皮与明州 CPU/GPU 同机位对照 |
| [场景运行时与碰撞](SCENE_RUNTIME.md) | 空间索引、CTR 格式、线段查询、回归命令和 ISM 验证计划 |
| [PAL5_PORTING_IMPLEMENTATION_2026-12-11](PAL5_PORTING_IMPLEMENTATION_2026-12-11.md) | 剧情流程 UE5 基线（已自动跑到主线结局 flag177）：工程结构、Lua-CSharp 运行时、已移植格式、剧情链/分支/选图、关键修复、运行/截图命令、缺口 |
| [PAL5_RUNTIME_STRATEGY_2026-11-29](PAL5_RUNTIME_STRATEGY_2026-11-29.md) | Lua VM 路线研究（原生 Lua vs 纯 C#），仍可作为 VM 替换依据 |

## 会话回收检查

`dotnet run --project Script/Pal5.Cli -c Release --no-launch-profile -- --data "<原版游戏目录>" check-disposal` 分别对仙五和前传执行。测试保留已释放的控制器和 Director，检查新游戏协程挂起、三次剧情点切换、退出后，场景、上下文、宿主回调和游戏数据能否被 GC 回收。前传还涵盖标题地图。强制 GC 只用于 CLI 检查。

Director 独占传入的脚本上下文。退出时断开宿主委托、定时器及场景引用，不恢复挂起的 Lua 协程。新存档构造成功后才释放旧会话。释放后再次访问 `Director.Context` 或 `Context.Data` 会抛出 `ObjectDisposedException`。

## 跨地图控制权交接

嵌套剧情切换地图后，子脚本和调用方都可能通过 `func_end` 设置位置并交还控制权。若同一脚本链、同一地图和同一队长的后一个落点被原版行走网格禁止，而前一个落点可行走，则沿用前一次交接位置并重新排布队友。正常脚本定位及两处都合法时的交接顺序保持不变。

前传 `check-saves` 抽查第 168、192、198 个剧情点。分别从前一快照重放交接脚本，核对队伍坐标，再从目标快照尝试八方向移动。第 168 和 198 个内嵌快照已校正，旧存档保留原坐标。如果此前已经卡在路边，请从剧情点重新进入。

## 脚本放置的动态台面

部分室外台面由地图脚本作为建筑 NPC 创建。对 `npc.SetCollisionType(handle, 2)` 指定的建筑，读取原版 DFF 中带 `[^]` 的向上支撑面，在模型局部空间建索引。按当前显隐、位置、朝向与缩放采样，和原有 CTR、地形一起决定脚底高度。角色主动移动仍受行走网格与台阶高度约束。显式三维摆放和悬浮动作继续使用脚本坐标。这条路径只处理支撑面，未模拟会形变的碰撞体或平台载人移动。

存档用 `PlatformHandles` 记录启用的台面。老快照缺少该字段时，复用隔离的地图初始化探测，只把与当前句柄、模型一致的支撑面关联到实际 NPC。司云崖事件 7862 的回归覆盖两座祭坛的显隐切换、移动、销毁和存读档。对白 85173 处，夏侯瑾轩在 (2149, 4674)，地形高 2400，祭坛高约 2430.5。

## 即时战斗

仙五和前传在正常游玩时响应原版剧情的 `battle.Begin`。战斗中控制当前队长，自动朝向目标。自由移动时从游戏菜单进入「战斗演练」，PC 也可按 T。演练结束或暂停后选择「结束切磋」会回到原位置，不推进任务。

| 操作 | 键盘 | 效果 |
|---|---|---|
| 移动 | WASD | 触屏使用左摇杆，沿用当前场景可走区域和滑墙 |
| 普攻 | J | 连按衔接双击，键盘可按住 |
| 战技 | K | 唐雨柔用「御灵旋」原地攻击全体，其他角色暂用「回风斩」近身范围攻击。基础冷却 4 秒 |
| 闪避 | 空格 | 进度到达两点之间时可避开三种招式。每次消耗 20 耐力，无额外冷却。无方向时后撤，成功后 0.8 秒内可接追击 |
| 卸势 | L | 在两点之间卸掉白招或红招，敌人失衡 1.32 秒，期间受到双倍伤害。黄招不可卸势。落空或失败冷却 1 秒，成功立即重置，不消耗耐力 |

敌人每次起手抽取白招 50%、红招 35%、黄招 15%。红招冷却 4 秒，黄招冷却 8 秒，同一敌方编队共享。抽到冷却中的招式改用白招，因此实战中的红、黄招占比通常低于抽取概率。玩家战技与 Boss 的红、黄招每次施放各有 5% 概率立即重置本次冷却。重置保留动作后摇和下一次预警，不强制连发。

短音提示起手，黄招使用另一种声音。预警条颜色表示招式，两枚圆点标出 60% 和 90%。两点之间至少持续 0.35 秒，仅调整攻击者的动画和预警进度。判定取按键时的进度，满条结算。处于攻击范围内时，过早或过晚闪避产生的位移不能补救时机失误。未出招时仍可走出攻击范围。受伤飘字显示实际扣血。

蓝条每格可闪避一次。耐力上限 100，战斗中每秒恢复 10，闪避动作期间也恢复，暂停时冻结。闪避成功后按普攻可在翻滚位移结束时追击，第一击加快近身速度，沿用原伤害和场景碰撞。回风斩也可接近身追击，御灵旋仍在原地释放。

闪避和卸势优先于普攻、战技。每个模拟步先处理输入，再推进命中判定。前摇被打断时放弃本次伤害，后摇被打断时保留已结算的伤害。战技冷却和重置在施放时结算，打断不返还冷却。耐力不足或卸势尚在冷却时，原动作继续。有效闪避保护到当前招式命中，即使从攻击范围外翻滚进来也能规避伤害。

战斗布局将 JSON UMG 的 `clickQueueSize` 设为 16。C# 每帧取完点击，使用 `BattleInput.Prefer` 合并触屏、键盘和远程指令。若同时收到两种防御动作，采用后收到的动作。菜单操作单独处理。

当前角色倒下后，按队伍槽位从小到大自动接战，保留敌人血量。全队倒下才可重试或走原版失败脚本。战斗结束恢复剧情队长，演练不消耗队员。Esc 或触屏按钮暂停。自动剧情和 CLI 快进仍跳过战斗。暂未接入战利品成长。

野外遭遇按 `mstteam.xml` 的「逃跑成功率」判断能否撤退。原版标记「挑战」或逃跑成功率为零的编队无法撤退。Lua 直接调用 `battle.Begin` 的一次性事件还要检查胜利和失败脚本，有后续脚本时必须完成结算。战斗中小怪追击半径为 280。持续半秒没有存活敌人正在起手、且每个敌人都距玩家超过 220 或追到边界也够不到玩家时，自动脱战。实际遭遇从撤离位置恢复探索，演练仍返回原位。

原版标记「挑战」的编队始终禁止跑离。强制剧情战也遵守原版禁逃配置，如苍木山 501。场地以入战落点为圆心，半径 640，保留地形和建筑碰撞。演练可用 `combat start 1`（本传）或 `combat start 101`（前传）测试普通脱战，用 `combat start 502` 测试 Boss 边界。`combat status` 的 `distance` 表示距开战点的水平距离。

### 野外巡逻和遇敌

- 原版地图 Lua 用 `npc.CreateMonster` 指定模板、句柄和出生坐标。共享 Core 从 `msdata.xml` 读取模型、缩放和候选怪物组。保留重复项，从有效项中等概率抽取一个 `mstteam.xml` 编队。没有编队的任务演员只接受脚本控制。
- 路线沿用 `AddPatrolPoint`、`SetPatrolType`、`SetSpeed` 和现有 NPC 动画。没有路线时按活动半径游荡，发现玩家后追击，失去目标后返回。自由探索时先处理地图事件，再检查野怪接触。战斗后有 3 秒保护期，附近追击者返回各自路线。
- 野外开战优先在接触处选择有移动空间、双方视线清晰的朝向。如果最佳朝向的主角镜头仍被压缩到一半以下，再沿可行走地面探测附近 85 单位内的临时站位。战斗模拟使用独立演员，胜利后恢复探索队伍的位置，剧情战仍按原版脚本布置。
- 参数解释仍待原版逐项核对。`SetFightSpace` 的第一个和第三个数值暂用作接触距离和游荡半径，第二个原值保留。`SetViewSpace` 暂按视距、视野角处理，`SetRefreshTime` 暂按秒处理。未设置刷新时间的怪在本次地图内保持消灭，重新进入地图时由 Lua 创建。
- 存档中的 `Monsters` 记录当前地图的野怪、路线、位置和刷新倒计时。空数组表示已清场。仅在旧档或内嵌剧情点缺少这项时，用独立 Lua 上下文重放含刷怪调用的地图脚本，只取野怪。苍木山首次进图时剧情标记为 1，交还控制时为 2，旧档恢复按入场分支生成一只草妖。
- 用 `combat roam` 或 `combat roam 6` 查看句柄、模板、位置、巡逻点数、动作和刷新时间。`combat status` 的 `field` 指向引发遭遇的句柄。CLI `check-combat` 抽查猿啼峰（14 只，句柄 6 有三点路线）、凝翠甸（白天 31 只，夜间 0 只）、撤离、胜利、刷新和存档恢复。

### 实现与回归

- `Pal5.Core` 读取 `msdata.xml` 和 `mstteam.xml`。Lua 先完成发起脚本末尾的武器清理，再交接战斗。胜负确定前不启动后续脚本。
- 本传雨柔按 `cdata.xml`、`weapon.xml` 取初始伞，挂到 `[@1]`。御灵旋参考 `skill.xml` 71 的全体目标和 2.2 倍威力。原版 543 演出长 9 秒，即时版取 542 起手和 550 命中，压到 1 秒。动作 29 只有 174 条轨道，和当前 183 骨模型不匹配，改用兼容的旋身动作 33。
- `Pal5.Runtime` 的 `Pal5Battle` 以 60 Hz 固定步长处理动作、伤害、冷却、敌方出手顺序和碰撞。战斗角色独立于剧情演员，`Pal5StoryController` 负责存档限制、演练和剧情交接。宿主显式开启 `InteractiveBattles`，旧宿主默认保持原行为。
- 剧情隐藏队长时，若同模型的可见剧情演员唯一，且附近有与敌方编队模型匹配的对手，就按双方对峙的位置和朝向进战。冲刺越出可走区域时沿来路回退，留出交战空间。猿啼峰 7007 的触发区在山坡，实际对峙在山顶，战斗重试也沿用山顶落点。演练仍从当前队长位置开始。
- `Pal5.Frontend` 负责输入、镜头、原版 DFF/ANM、音效、刀光和 JSON UMG。Android 和桌面 GameHost 共用 `combat` 命令。自由移动时用 `combat start 501` 演练群战，`combat start 502` 演练单体战。参数还可用 `status`、`move 0 1 0.5`、`attack`、`skill`、`dodge`、`parry`、`pause`、`resume`、`retry` 和 `leave`。
- `dotnet run --project Script/Pal5.Cli -c Release --no-launch-profile -- check-combat --data "<原版游戏目录>"` 在内存中抽查。本传覆盖不同帧率下的防御判定、反击易伤、御灵旋群伤、苍木山 501 和猿啼峰 502，前传覆盖多人接战和夏侯府的两波脚本交接。

### 战斗规则边界

- `Pal5BattleRules.cs` 的 `BattleSkill` 只描述招式、前摇、时长、基础伤害、范围和能否卸势。`Pal5Battle` 负责动作、目标、移动与剧情战结果。
- 迷你 GAS 在 `BattleAbilitySystem.cs` 中实现。每名角色有独立属性与限时效果，敌方另有一组共享冷却。施放时统一检查并支付消耗、应用冷却、触发被动。5% 重置每次施放只判一次，群攻不会按目标数多次判定。卸势失败惩罚、易伤、追击、连击都由限时效果管理，同类刷新时长，重试清除。
- `BossBalance` 读取原版「挑战」编队中最高的怪物 HP。低于 4000 的开场杂兵波沿用普通数值。其余按最高 HP 每翻倍增加 425 点计算，基准 3200，上限 5600。同组达到最高 HP 一半的主敌按相对血量分配，并按权重和的平方根折算群攻收益。其余随从沿用旧数值。
- Boss 首阶段每两次出手后留出反击空档，半血进入「强攻」，每三次出手后留空档。没有强制转场或无敌锁血。每位队员至少 100 点生命，小队按 Boss 基础血量的 1/18 分摊保底生命，向上取整到十位。开战时确定，接战和重试不重新缩放。尚未接入原版等级、攻防或装备加成。
- 群战优先让已经进入攻击距离的敌人轮流出手。追击者每 0.75 秒检查自身向目标接近的距离，进展不足时让出机会，已经出现的预警不会转交。胜利结算期间角色动作和特效继续播放，不再移动或结算伤害。
- HUD、音效和特效只消费战斗状态。`combat status` 返回 `actor`、`reserves`、`ability`、`progress`、`window`、`stamina`、`parryCd`、`pursuit` 和 `defeated`。自动化按 `window=True` 出手，判负看 `defeated`，队员倒下时的 `hero=0` 可能还在换人。

## 本传手动剧情

默认按原版 Lua 交还控制权。抓鸟后沿苍木山路去找马成。雨柔醒来、众人交谈结束后，右上角提示寻找凤鸣草，此时已经可以操作姜云凡。

1. 从狂风寨演武场走向大厅，沿大厅前的横路向西，到寨子西侧山路出口进入猿啼峰。
2. 走到山路上与雨柔会合。入队后两人一起上山。在山顶击败魔魈王后，由原版剧情发放凤鸣草。
3. 往下走触发吹笛剧情。回寨后去大厅，再去山门触发唐家对峙。
4. 任务 513 回到苍木山后，沿山路下到青荷镇。去唐府还笛、到酒坊买酒，然后回唐府入口选择是否进入。
5. 进入酒窖后先在酒坛附近触发盗酒剧情，任务 518 再到密道尽头的梯子。走进出口范围即可去灌木原野。

左摇杆或 WASD 移动，自由移动时用右摇杆或 Q/E 转镜头；靠近可交互 NPC/恢复点时按 F、点击/触摸目标或点右下角「交互」按钮。对白直接点击对话框区域推进（无独立「继续」按钮，保留角色头像表情和文字描边）；休息点交互会弹出选项后进入原版休息脚本。苍木山首段沿原版 `PathFile.pth` 的 `path1` 前进，狂风寨与猿啼峰使用自由移动和场景碰撞。路径控制点用于镜头和首段路线引导，当前没有自动寻路。

- `map.Change` 根据 `MapInfo.ini` 运行地图初始化脚本。`map.AddEvent` 保存每个区域的中心、半径、脚本编号和可选参数，进入范围后由原版 Lua 判断剧情条件。换图和读档时，出生点已在范围内的事件需要先离开再进入。地图事件无需逐图登记。由玩家主动调查的物件、野怪及支线仍未完整支持。
- `player.Control` 记录控制权。Lua 执行、切图、对话期间暂停移动。出口脚本未再次调用 `Control` 时沿用之前的控制权。战斗沿用原版编队和胜负后续脚本，手动游玩时在当前地图进行即时战斗。当前物品数量随移植版存档保存。
- 暂停菜单的两个开关含义不同：**自动对话**按语句自动翻页，有语音的句子等语音播完再留 0.4 秒，无语音的句子约 3 秒；**自动剧情（调试）**在一段剧情结束后自动接下一段主线脚本（含分支 gate、切图和地图出口），不需要玩家走到触发点，用于整链验证。
- 调试命令 `auto-story on/off` 与悬浮窗开关控制同一个自动剧情状态；环境变量 `PAL5_AUTO_STORY=1` 开启自动剧情，显式设为 `0` 保留跳过标题的自动化入口。`auto on/off` 只让对白**立即跳过**（自动化用），与「自动对话」分开；`auto-dialogue on/off` 可远程切换自动对话。
- `status` 中 `control` 表示当前能否移动，`events` 表示地图注册的事件数。`trigger` 和 `exit` 是自动剧情使用的首选主线和出口，值为零不代表无法移动或没有其他可触发事件。任务号看 `quest`，队伍人数看 `party`。`item-count 304` 可检查凤鸣草。用 `move <右轴> <前轴> <秒>` 走与摇杆一致的移动逻辑。

## 游戏菜单、存档与剧情点

[跨引擎模块与 Godot 接入](../SHARED_RUNTIME.md)说明了 Pal.Rw、Pal.UI、Pal5.Core、Pal5.Runtime 和前端的依赖关系。实时交互、对白时序、自动剧情、菜单动作与存档策略由 Pal5.Runtime 管理。`check-saves` 同时运行无引擎控制器测试，使用内存文件，不修改玩家存档。

标题「续」打开读档面板，右侧可进入剧情点。在游戏中点击「菜单」或按 Esc，可切换自动对话和自动剧情、管理存档、选择剧情点、调整表现设置、返回标题或游戏列表。菜单复用仙四的 XML、JSON、存档布局和表现设置逻辑，运行时无需安装仙四。音量按游戏保存。图形设置只对本次运行生效，移动端专用项在桌面端不可调。

- 本传与前传分别写入 UE 的 `Saved/PAL5Saves` 和 `Saved/PAL5QSaves`。槽位 0 是自动档，槽位 1 到 20 是手动档。自由移动时可以写入，覆盖前需再次确认。通过原版剧情或出口到达新的地图或剧情阶段时自动存档。读档和选择剧情点本身不会立即覆盖自动档。
- 这是移植版 JSON 存档。保存任务、旗标、物品、队伍、角色位置、相机、地图事件和已执行脚本等。恢复时重新加载 Lua 的 `global.Include` 公共定义。v2 保留每个事件的参数。旧版 v1 在没有注册任何事件时，会用地图脚本补一次初始化。未实现原版存档导入、剧情中途保存或完整战斗状态。
- 游戏内「剧情点」只使用 CLI 录制并嵌入 [Pal5.Core/Resources/StorySnapshots](../../Script/Pal5.Core/Resources/StorySnapshots) 的采集快照（本传 139 条、前传 198 条，gzip JSON，加载时由 `Pal5Save.Parse` 校验），不再包含手写剧情点数据。点击任意条目立即显示目标地图 loading，用 `Pal5LuaDirector.FromSave` 直接恢复完整存档（地图、旗标、任务、物品、队伍、NPC、事件、已执行脚本），不重放剧情、不按默认选项重建；快照资源缺失或损坏时菜单无法打开并写入错误日志，不回退旧数据。同任务多次更新（本传任务 538/568、前传 694）保留多条；保留个人选择请用手动存档。
- 自动化通过 `game-menu open` 打开菜单，随后给 `game-menu` 传控件 ID，例如 `pal4_menu_saves`、`slot_1`、`save_selected`、`load_selected` 或 `pal4_menu_story`、`story_7`。在标题用 `title-click title_load`、`game-menu saves_original` 打开剧情点。用 `status` 检查 `menu`、`loading` 和 `control`。
- 存档列表由 JSON UMG 处理行命中、拖动和行间间隙。`exec Slate.JsonWidget.LogTouch 1` 输出列表行判定和按钮 ID，排查完成后设回 0。
- CLI 用 `check-saves --data <游戏目录>` 校验嵌入的采集剧情点快照：逐条用与菜单相同的 `Pal5Save.Parse` + `Pal5LuaDirector.FromSave` 恢复并比对状态（`--start <index>` 可跳过前 N 条）；`story --snapshots <file>` 在每个任务更新后的下一个可存档段末抓取 `Pal5Save` 快照；路径以 `.gz` 结尾时直接写 gzip 资源格式（如直接重建 `Script/Pal5.Core/Resources/StorySnapshots/pal5q.json.gz`），否则写原始 JSON。`check-snapshots <file>` 同时接受原始 JSON 与 `.gz`，并用 `Pal5Save.Parse` + `FromSave` 校验；当前录制文件为 `Saved/Review/Pal5Snapshots/pal5.json`（139 条）与 `pal5q.json`（198 条），仅在内存中往返，不改玩家存档。

### 主线全链回放（CLI）

`Pal5.Cli story` 默认从 NewGame 连续跑完整条主线，不再只跑第一幕。用已编译 DLL，避免 `dotnet run` 误把参数当成 uproject：

```powershell
dotnet Script/Pal5.Cli/bin/Release/net10.0/Pal5.Cli.dll --data "<游戏目录>" story --report Saved/Review/Pal5StoryChain/story.json
```

- 每行一段：脚本 id/名字、章节、地图、flag 5001 前后、任务、对白数、耗时。`--single`（或 `--once`）回到只跑第一幕。
- `--from <scriptId>` 从指定脚本开始；`--until <flag>` 到达指定主线旗标停止；`--limit <n>` 限制段数（默认本传 400、前传 2000）；`--real-time` 按 Lua 等待真实播放。
- 被父脚本 `global.CallScript`/`Include` 调用的脚本记为 nested，不参与顺序推进。章节末尾的辅助脚本如果在章节中途被执行（m038_1 由 m037_6 调用、m038_plus 由地图脚本调用），不能让它们充当"本章最后一段"，否则链会提前停在 flag 175。
- `--snapshots <path>` 在每个任务更新（`ui.AddQuest`）后的下一个可存档段末记录一条快照；每条包含标号、地图、进度、任务名、地图显示名和完整 `Pal5Save`，`SavedUtc` 归一化为 Unix epoch 以便重复生成。`check-snapshots <file>` 逐条恢复并核对 `CanSave`、地图、进度、主控槽位、角色/NPC/事件数量、旗标、物品与已执行脚本。
- `--explain` 在停止时打印顺序尾部、每个候选是否已执行及最高已执行段；`--trace-loads` 打印每次脚本加载（含嵌套）。
- Steam 版本传 `scriptlist.ini` 里的 7097（`m026_back.lua`）和前传的 12001（`Map_lvcuntoqingbipo.lua`）文件缺失，链会跳过并记入报告 notices；不会中断。
- `--report` 输出 JSON 大纲：`segments`（脚本、章节、地图、flag、任务、对白、gate 覆盖、换图、触发区、可存档、事件数、选项数）、`chapters`、`nested`、`skipped`、`notices`、`storyPoints`（采集快照是否在链中可达）、`checkpoints`（可存档且有地图事件可继续的段末候选）、`choices`（`FlagId/Prompt/Options/Picked/Value/MapId/Progress`）。
- 自动化运行会立即回答 `ui.DialogChoose` / `ui.PopoChoose`（默认选第一项，记录进 `choices`，仍写结果旗标并执行回调脚本）；`ui.PopoChoose` 按原版签名 `(questionStringId, resultFlag, callbackScript, optionCount, optionId...)` 解析。`check-saves` 的旧档转换回归同样开启自动选择，避免选择界面卡住。
- 前传没有“章节 id 顺序”，链依次尝试：地图触发事件（主线 `m*` 或调用 `CallScript(7xxx)` 的辅助事件，要求源码 guard 匹配当前 flag；匹配前会剥离 Lua 注释，已注释的旧 guard/调用不算数）→ NPC 配置 `脚本id` 对应的 `touch_*` 脚本（把玩家移到 NPC 身边并传入 handle，如 `touch_01` 在 flag 432 调用 `m043_3`）→ 休息点（handle 1001–1007，派发 `sleep_touch(handle)` 脚本 8011）→ 地图注册的 `Map_*` 门（按 id 分支是否含选项、当前 flag 和主线旗标评分）→ 带选择的触发事件 → 直接主线兜底（只接受自身 guard 匹配或 guardless 的目标，拒绝未来章节）。侧旗标变化后（如 `6013` 从 1 变 2）主触发事件允许在同一 flag 重试（`FlagRevision` 版本键）；门事件不重试以免跨图往返。NPC 巡逻脚本 `npc.AddPatrolPoint` / `SetPatrolType` / `StopPatrol` / `ContinuePatrol` 已实现（type 10 单程、1 往返、0/2 循环，支持点等待）。
- `player.SetMainPlayer` / `GetMainPlayer` 使用队伍槽位（`p_id(n)=2^(n-1)`）。`MainPlayerId` 驱动位置、移动、镜头、存档和 `CanExplore`。建队、读档和战斗按 `cdata.xml` 的编号读取角色名与模型。本传槽位 4 是龙幽（模型 8），槽位 8 是小蛮（模型 4）。前传使用自己的角色表。地图 `MapInfo.ini` 的脚本键兼容 `scriptID` 和 `ScriptID`。
- 2026-12-14 全链实测：本传 204 段/38 章/6530 句/flag 5001=177、`choices=6`；前传 **1317 段/10196 句/124 个自动选择/flag 6001=451（m045_1 结局）**、跳过 1 个缺失脚本（12001）。结局判定按 `Pal5Profile.EndingFlag`（本传 177、前传 451）。m038_2 一段内嵌 105 句、把 175 直接推到 177，与原版一致。
- 顺序推进以章节顺序为准；`flag 5001 → 7000+flag` 的快捷映射只用于当前/下一章。章节 id 从 25 章起进入 9xxx 区间，flag 82 会错误指向 m025_1，曾导致 m019_3–m024 整段被跳过。
- 2026-12-14 实测：204 段（199 主线 + 1 续接 + 1 new-game + 3 地图出口；另跳过 1 个缺失脚本）、6530 句对白、38 章全覆盖、flag 5001=177（结局）。

### 队友跟随和旧档回归

- 自由移动期间，主角停步后可见队友仍会追赶。相距超过 200 个地图单位时立即尝试回位，持续受阻且超出队形余量约一秒也会尝试。以主角脚下为起点，从队形方向向周围试走，复用通行网格、墙体和楼梯采高，避开其他队员。没有空位时延迟重试。Lua 控制、隐藏角色和脚本走位不参与。
- `check-saves` 使用狂风寨任务 511 槽位 02 的坐标复现脱队，验证超距回位、多人间距、近距离追赶和剧情接管。实机存档副本经编辑器回读，水平间距从 371.0 降到 47.2，主角位置保持不变。
- v1 已记录区域却缺少参数时，在独立 Lua 会话读取同地图的原版注册结果，按脚本号、圆心和半径补回缺失参数。保留旧档的旗标、物品、角色和事件顺序。前传回归覆盖明州共用 12037 的入口，(3091, 3745) 对应参数 1 和室内地图 112。旧文件读入时不写盘，再次保存使用 v2。
- `Pal5Save.Actor.Id` 保存槽位键，`Model` 保存渲染模型。旧档和内嵌剧情快照若使用了旧版 NPC 序号映射的默认模型，读取时按角色表修正，保留其他自定义模型。旧档缺少 `MainPlayer` 时回退到最小槽位。`check-saves` 校验槽位键集合、主控位置、旧档 v1 事件参数迁移与队伍回位。

## 五前传开场试验

桌面启动器选择「仙剑奇侠传五前传」进入明州码头标题画面。优先读取 `PAL5Q_DATA`，其次是 `Saved/GameHost/GamePaths.ini` 的 `[pal5q]` 下的 `DataPath`，最后查找 Steam 安装目录。使用带有解包目录的 Steam 版数据，保留 `flash` 下的动画时间轴。本传仍使用 `PAL5_DATA` 和 `[pal5]`。

点击或按回车、空格跳过入场。选择「初」运行原版 `NewGame`，「曲」切换标题音乐，「离」返回游戏列表。「续」读取独立的前传存档，「现、源、讯」沿用本传的提示页。设置 `PAL5_TITLE_INTRO=0` 可直接查看菜单，`PAL5_AUTO_STORY=0` 用于跳过菜单进行自动化。

前传使用独立标题地图 `9999 / jiemian`。地图脚本 10861 在单独的 Lua 会话内运行，采用一周目的第一组人物配置。船和海浪使用脚本定时器，镜头根据原版截图与码头位置估算，见 [Pal5QTitleCamera.json](../../Script/Pal5.Frontend/Data/Pal5QTitleCamera.json)。标题动画复用特效组 943、944，光效混合为近似实现。GameHost 命令 `title-click` 接收按钮 ID，如 `title_new`、`title_music` 和 `title_quit`。入场播放中首次点击仅跳过动画。

两作共用 `Pal5.Core` 和 `Pal5.Frontend`。[Pal5Profile](../../Script/Pal5.Core/Game/Pal5Profile.cs) 保存版本差异、首段引导路线和前传调试跳转提示。地图脚本编号来自 `MapInfo.ini`，触发区来自地图 Lua 的 `map.AddEvent`。前传不按旗标推算剧情编号。增加路线时先核对地图脚本、事件条件和目标脚本，再扩展回归。

在工程根目录运行以下命令，用本机游戏数据验证明州室内、明州街道、瑕卖艺、夏侯府门口，以及夏侯府夜袭收尾（m001_5→m001_8）和次日出发诗词（m001_9，SED 3890）。测试以移动输入进入两个剧情区域，检查任务 501 至 507/flag 21。

```powershell
dotnet run --project Script/Pal5.Cli -c Release --no-launch-profile -- --data "E:\Program Files (x86)\Steam\steamapps\common\Chinese Paladin 5 Prequel" check-prequel
dotnet run --project Script/Pal5.Cli -c Release --no-launch-profile -- check-actors
```

CLI 链现在可从前传 NewGame 连续跑到结局：flag 6001=451、`m045_1` 执行完毕，1317 段、10196 句对白、124 个自动选择；途经休息点（`sleep_touch`）、NPC 触发脚本、门事件、地图触发点与必要的直接主线兜底。自动链覆盖 `ui.DialogChoose` / `ui.PopoChoose` 默认选项、前传队伍槽位/模型映射和 NPC 巡逻脚本；`MapInfo.ini` 的 `ScriptID` 大小写兼容避免 1070 萍山阴丢失地图脚本与 7862 事件。手动移动已接入[建筑阻挡、滑墙和楼梯采高](SCENE_RUNTIME.md)。前传对白头像按原版脚本指定的图集区域显示。前传已接入 iOS 入口，数据放在启动器「数据文件夹」共享目录的 `PAL5Q/` 下（兼容回退：`Documents/PAL5Q` 或 `GamePaths.ini` 的 `[pal5q]`）。

## 运行时资源

[场景静态网格](SCENE_MESH.md#运行时静态网格)从用户安装目录读取 DFF，构建 UE 原生静态网格和实例。GameHost 提供 `meshcheck` 和 `ctr-probe` 两个验证命令。

### 对白语音与卡顿定位

[Pal5GameData.SpeechPath](../../Script/Pal5.Core/Game/Pal5GameData.cs) 按台词编号生成原版相对目录下的完整文件路径。本传读取 `Sound/speech/<编号>.wav`，前传读取 `Sound/speech/<编号>.mp3`。[Pal5AudioPlayback](../../Script/Pal5.Frontend/Pal5AudioPlayback.cs) 用 UE 文件接口直接读取并交给对应的解码器。找不到配音时保留文字，不枚举语音目录。手动继续会停止上一句，定时播放模式等待混音器播放结束。GameHost 的 `skip` 快进期间跳过语音加载。

- 先用 [Mono 采样](../AUTOMATION_WORKFLOW.md#android-mono-托管调用栈) 查看调用链。另起一轮关闭采样，录制 Unreal Insights 的 cpu 和 frame 通道。`Pal5.Vfs.ResolveFallback` 只标记游戏线程上的大小写回退，命中已有路径时没有该事件。`Pal5.Voice.Read` 包含读文件和绑定层返回字节，`Pal5.Voice.Play` 包含传参、解码和启动播放。GameHost 的 `voice-stats` 返回最近一次请求的编号、音频句柄、当前播放状态及上述两段耗时。短台词可能在查询前已经播完。
- 2026-12-13，Android Test，明州室内 112，从加载完成到逐句推进 75365–75376。旧代码对每条 MP3 查找 WAV，触发约 1.2 万个文件的目录遍历。修复后 12 句均取得播放句柄并观察到 playing=True，语音栈中未再采到 ReadDir。Insights 完整帧中超过 100 ms 的次数由 12 降至 0，最长帧从 924.18 ms 降至 50.76 ms。读取平均 8.02 ms，解码和启动平均 7.20 ms，均仍为同步调用。本传 51413–51416 四句 WAV 另做回归。
- TODO：评估 `Vfs.Resolve` 在其他资源缺失或大小写不匹配时的目录扫描开销。先用 `Pal5.Vfs.ResolveFallback` 和 Mono 栈确认热点，再考虑按需建立目录索引或缓存未命中结果，限定到当前数据目录的生命周期。

### 贴图

本传和前传共用 [RuntimeAssets 的贴图接口](../../Source/RuntimeAssets/Public/RuntimeTextureLibrary.h)。C# 负责解析 VFS 路径、选择材质和控制资源生命周期。UE 原生模块负责读文件、解码 DDS/TGA、裁切图集、分析透明度、生成 mip 和上传纹理。CLI 保留独立的托管读取器。

- 在游戏线程调用 `URuntimeTextureLibrary.LoadDDS(path, options, out info)` 获取 `UTexture2D`。用 `UsesAlphaCutout` 和 `UsesAlphaBlend` 选材质，`VisibleWidth` 用于检查地名图像是否为空。法线和线性数据可设 `EncodeLinear`，遮罩可设 `BlackMask`。
- [Pal5DdsBatch](../../Script/Pal5.Frontend/Pal5NativeTexture.cs) 为场景和角色分别保留至多两个待处理请求。工作线程读取并准备图像，游戏线程轮询 `FinishLoadDDS`。返回 `ready=true` 时句柄失效，包括读取失败。切图时取消未完成请求，解绑后释放每张成功加载的纹理一次。
- 允许压缩直传时检查当前 RHI 的格式能力、尺寸和 mip 范围。带透明像素的 DXT1、需要改写颜色或裁切的贴图、缺少可用 mip 链的文件会走原生解码。驱动报告支持 BC 并不代表 UE 设备配置启用了 BC。使用 GameHost 的 `memory` 命令查看当前 `bc` 计数，设 `RuntimeTexture.AllowBC 0` 后重新加载场景可对照回退路径。
- Android 在 [DefaultDeviceProfiles.ini](../../Config/DefaultDeviceProfiles.ini) 的 `Android_Adreno8xx_Vulkan` 档开启 `r.Vulkan.SupportsBCTextureFormats`，冷启动后生效。其他设备档沿用引擎设置。Adreno 830 实测前传标题地图 `jiemian` 的 `bc=95`、`actorTextures=14`、`weightsReused=841`，可用于回归对照。
- 同一地图内，角色按 VFS 路径借用场景已加载的同参数表面贴图，纹理由场景统一释放。法线、遮罩和图集裁切独立处理。地形构建期间，逐字节相同的 64×64 权重图只上传一次，各地块仍独立绑定图层。地形构建结束即丢弃去重用的像素键。`memory` 的 `actorTextures` 只统计角色独占的纹理，`weightsReused` 统计省下的权重图上传次数。
- 地形的 `.alp` 权重和天气等程序生成的数据仍由 C# 提供。关闭 `PAL5_TERRAIN_SPLAT` 时，CPU 混合器在原生侧采样源图。UnrealSharp 对内置字节写入器使用整块复制，自定义转换保留逐元素调用。
- 原版脚本会引用角色动画表里没有的动作 id（例：`m001_4` 给唐雨柔设 206，而 `role_00.bin` 她的表从 204 直接跳到 207）。原版引擎保持上一个姿势；移植版同样忽略该请求。若把它记成"无 clip 的当前动作"，渲染会退回 bind pose（T-pose）。`npcs` 输出的 `clip=bind` 表示当前动作没有可用片段，`anim-log on` 可打开每次动作切换的日志。

原生测试名为 `SharpDemo.RuntimeTexture.Decode`。更新基包时请先备份并移出覆盖同名 DLL 的旧补丁，尤其是未引用新模块的 `Pal5.Frontend.dll`。

## Android 数据

只改托管代码或外部布局时，参见 [Android 快速更新](../ANDROID_UFS_PATCH.md)。

Android 启动器分别从 `/sdcard/Download/PAL5/` 和 `/sdcard/Download/PAL5Q/` 读取本传和前传的原版数据。首次启动按提示授予文件访问权限。如果已在环境变量或 `GamePaths.ini` 中指定目录，优先使用指定值。

保留 `Config`、`Map`、`Model`、`Texture`、`Sound`、`Music`、`Movie`、`script`、`UI` 和 `flash` 目录。菜单和地名动画依赖 `flash` 下的 `.log` 时间轴，包括本传的 `EXJ_BTJM_*`、前传的 `EXW_BTJM_*`。复制和清理时请保留完整的 `flash` 目录。

相关实现：

- `Script/Pal5.Core`：数据层 + Lua 主机层 + 角色蒙皮
- `Script/Pal5.Frontend`：UE 场景/角色/对白/镜头
- `Script/Pal5.Cli`：headless 探针
- `Script/Tools/make_pal5_materials.py`：`/Game/PAL5/Materials` 材质生成
- 2026-12-15 前传主角 `b` 材质修复：`Pal5DffSurface` 区分底图 alpha 的光泽遮罩语义（`AlphaIsSpecularOnly`），前传夏侯瑾轩等主角恢复完整外袍与袖子；详见 [PAL5_RETAIL_REFERENCE](PAL5_RETAIL_REFERENCE.md#角色与场景物件材质--2026-12-14) 与 `check-prequel` / `check-actors`。
- 2026-12-15 前传夏侯府除妖收尾与章节诗词：`Pal5LuaDirector` 延迟地图初始化脚本到剧情脚本结束执行，修复 `m001_6` 销毁临时 NPC 后 `m001_7/m001_8` 缺少地图预创建的姜承/夏侯/夏侯韬（模型不显示、说话人名为空）；接入 `global.CreateCameraSE` / `WaitForCameraSE` / `ClearCameraSE`（SED 组 Flash 效果、`wait=1` 同步等待、`FastForward` 即时完成、超时长关键帧裁剪、Flash 颜色变换与 JSON image `color`），`m001_9` 出府前的第 1 章诗词 SED 3890（`EXW_Chapter01_shi01..10` + 烟墨底）正常显示；`Pal5.Cli check-prequel` 扩展覆盖 `m001_5`→`m001_9`（flag 21）与诗词层/着色校验。
- 2026-12-15 剧情点改为纯采集快照（旧手写 48/4 剧情点与回放入口已删除，调试出口提示迁到 `Pal5Profile.ExitHints`）：全链回归本传 204 段/139-139 采集点、前传 1310 段/198-198 采集点均到结局（本传 flag 5001=177，前传 flag 6001=451）；`check-saves` 139/139、198/198，`check-prequel` 通过。
- 2026-12-15 任务更新快照与剧情点直读：`Pal5.Cli story --snapshots` 用固定种子完整跑本传/前传主线，在每个任务更新后的可存档交接点记录完整 `Pal5Save`（本传 139 条、前传 198 条，`check-snapshots` 139/139 与 198/198 全部通过）；地图标签统一取 `Config.MapName ?? Scene.Info.DisplayName`，无英文场景名残留。快照以 gzip 嵌入 `Pal5.Core`，游戏内剧情点菜单只列采集快照并直接 `FromSave` 恢复（立即 loading → 场景构建），旧剧情点数据与回放式入口已移除。UE `-game` 实测前传 `story_2`（夏侯府，flag14/quest503）0.26s 进入 loading、5.57s 场景就绪；本传 `story_2`（猿啼峰，flag7/quest507）0.30s 进入 loading、2.47s 就绪，队伍/NPC 数与快照一致且目标地图 loading 只创建一次（`Saved/Review/Pal5Snapshots/snapdirect_pal5q_*.png`、`snapdirect_pal5_*.png` 与 `verify_*_stdout.log`）。同时修复 `battle.GetRndNumber` 在故事会话中落到未知 API 兜底返回 0 的问题（前传 1063 地图光壁因此创建了 handle/model 0 的占位 NPC，导致任务 601 快照无法解析）；现故事会话按 `[low, high]` 闭区间返回固定种子随机数，标题仍固定取首个编排。
- 各平台 C# 发布与 UBT 解耦，参考[托管发布与原生增量编译](../MANAGED_GAME_MODULES.md#c-发布与原生增量编译)。移动端 BCL 随托管发布目录更新，避免在脚本中二次复制其他后端的 BCL。
- 2026-12-15 剧情点纯采集快照 Test APK：`Saved/package_pal5_snapshot_test.bat` 四步打包成功，产物 `ArchivedBuilds/Android-Pal5Snapshot-Test/SharpDemo-Android-Test-arm64.apk`（230,248,380 B，SHA-256 `f62d9b89830d62a7803d1f42dfe9301fcda1a76cc5511fc125747c8b1bbad9bd`），并同步到 `Binaries/Android/SharpDemo-Android-Test-arm64.apk`；Step2 UBT `Target is up to date`、`Android.stamp` 保持 `13:21:03 / 36 B`，`Content/Managed/Android/Pal5.Core.dll` 已含两个嵌入快照资源并进入 UFS manifest；Review 修复后再次打包并回归（`check-saves` 含续播冒烟、`check-prequel`、UE 前传直读 `verify_pal5q_fixreview_stdout.log` 0.27s 进入 loading / 5.59s 完成）。
- 2026-12-15 手机端明州加载卡死根因修复 Test APK：K80 Pro（Adreno 830）从夏侯府到明州时，旧代码在延迟地图初始化脚本尚未执行（`npcs=0, finished=False`）时就撤掉加载界面，之后 143 个 NPC 才创建并在无遮罩下构建，跟随相机也仍停在夏侯府坐标，于是长时间显示明州海面像卡死。现 `Pal5LuaDirector.MapScriptRunning` 标记延迟地图脚本，前端保持 loading 直到脚本完成、全部角色构建完，再 `SnapFollowCamera()` 同步相机后揭示场景；CPU 模式完全跳过 `RuntimeSkin` 任务/渲染代理（`skinning gpu|cpu|stats`），新增 `diag on|off` 输出 `[PAL5DIAG]` 帧状态。新包 `ArchivedBuilds/Android-Pal5DeviceFix-Test/SharpDemo-Android-Test-arm64.apk`（Review 修复后重打：230,249,380 B，SHA-256 `405088eb5efece79289187355c77a5900e97146670da42f656b3ace71d358236`，已同步 `Binaries/Android/SharpDemo-Android-Test-arm64.apk`；含标题页剧情点读取失败恢复菜单、CPU→GPU 热切重载当前地图、`check-saves` 严格往返校验/空快照拒绝、随机范围溢出修复）；K80 Pro 实测前传 `story_6`（夏侯府）→出府到明州：地图加载约 12s，弃用旧遮罩时序后首帧即为明州街景（143 NPC、相机 `2201,1052,4903`），GPU 蒙皮模式 143 人中 140 GPU/3 CPU、`rawDt≈0.017s`，CPU 模式同样正常（约 0.05–0.08s/帧）；日志 `Saved/Review/DeviceK80/device_mingzhou_fix_{cpu,gpu}_t0.png`、`fix_{cpu,gpu}-applogcat.txt`。Adreno 830 上仍有若干非致命 `AdrenoVK-0 Shader compilation failed`（shaderType 0/4，CPU/GPU 均出现且不影响 Xiahou/明州渲染与响应，后续再单独收敛着色器）。
- 2026-12-16 手机存档槽位使用统一的小写菜单 ID。K80 Pro 上确认了 `Slot_2` 与 `slot_2` 的大小写差异。队伍折返、旧存档重叠修复、NPC 禁用状态和交互点击坐标见[场景与存档](SCENE_RUNTIME.md)。
