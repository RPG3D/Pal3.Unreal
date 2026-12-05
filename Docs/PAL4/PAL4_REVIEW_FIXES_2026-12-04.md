# PAL4 本地 review 修补与柳府特效（2026-12-04）

这是 2026-12-04 起各阶段的历史验证记录；当前提交范围与修补结论见[2026-12-05 审查](PAL4_LOCAL_REVIEW_2026-12-05.md)。当时未提交、未推送。原始问题清单和复现探针保存在 `Saved/Review/LocalDiff-20261204/Review.md`、`probe/Program.cs`；本页说明修补后的实现、验证和剩余边界。

## 七项修补

| 项目 | 当前实现 | 验证方式 |
|---|---|---|
| 新游戏首帧 HUD | 进度 0 返回空字符串；HUD 与存档共用章节/剧情/地图格式化，序章不继承后续章节标题 | 核心测试；PIE 新游戏已进入第一个视频请求 |
| 存档遗漏队友 | 保存按 playerId 索引的队伍、主角显隐、NPC 和 DataBlock；在 init 结束后恢复角色覆盖 | JSON 往返测试；旧版 version-1 文件的可选字段兼容测试 |
| 特效 host 参数 | `giEffectPlayWithPlayer` 按 effectId、playerId 取参；`giEffectAttachToNpc` 按 NPC 名、特效名取参 | 原版字节码/字符串表对照；不同 ID、不同名字的回归 |
| 切图重复加载 | 模拟 Tick 改变 Population 后立即进入加载阶段；实体视图不再整批同步兜底；同一块的数据变体也按 Population 刷新 | PIE 地图切换日志；BSP/GOB/NPC 分帧阶段检查 |
| 相机穿墙 | 碰撞距离作为本帧硬上限；立即缩入，只对伸出缓动 | 核心边界测试；保留跟随镜头行为 |
| 列表滚动 DPI | 起点和当前点经 scrollbox geometry 转为本地坐标，再更新 Slate 滚动量 | RuntimeWidgetLayout 完整 native 编译；PIE UI 检查。手机手势仍待设备验收 |
| 验证脚本假通过 | 检查命令返回值、双向位移、VM fault/abort、加载结束、夜间和解锁/摇杆状态；异常导致非零退出并写 Result.json | 5 项失败路径测试；3 套 RC 场景验证 |

存档文件读写改用已有的 UE `UProjectFileLibrary`，目录来自 UE Saved API，原子替换沿用通用 API。没有增加游戏专用 native 接口；当时 UnrealSharp 子模块仅有两处不可达 return 删除；后续数组封送优化与该删除所需的 C4702 编译依据，见 2026-12-05 审查。

## 柳府夜晚迷宫

旧 EFT 读取器按 ASCII 查找属性名，并把一个 `OxnList` 的全部物件混为同一组属性。这同时产生两个错误：后面的物件覆盖前面的尺寸/颜色；数值第一个字节如果恰好是 ASCII 字母（如 alpha=100 的 `d`），还会被吞进属性名。H_121 的两个不同圆柱因此合并，柳府光门的颜色和嵌套层也失真。统一截断为八个渲染物件又丢掉了一部分层。

当前按文件中的类型、长度、属性数和子节点数读取，并验证边界。每个物件保留自己的颜色、缩放、旋转、位置和基础任务轨道；嵌套 EffectObject 保留父变换。H_121/H_122 的传送爆发按各自轨道旋转、变形、淡出和隐藏，取消长期固定放大及人工轨道绕圈。粒子保留寿命颜色/透明度变化。专用材质 `/Game/PAL4/Materials/M_Pal4Effect` 用顶点颜色承载各层颜色和渐隐，不修改 PAL3 材质。

本机全部 499 份原版 EFT 完成解析边界检查。H_121 保留五个渲染物件（含两个独立圆柱），H_M04_B 按实例表展开为十四个渲染实例并保留嵌套变换。PIE 截图确认蓝色光门纹样；`func7001` / `func7003` 运行后夜间状态、传送、解锁和触屏摇杆恢复正常，fault/abort 均为 0。


### 蓝色法阵的叠圈与脉冲（后续修正）

`OxnList` 是物件定义池，实际创建顺序来自 `ObjectList`，`TaskId` 索引实例表而不是按标签唯一索引。H_M04_B 中同一圈纹 `tdt` 引用了两次，分别执行 +10/-10 的旋转；嵌套的光晕还有八份同名定义的错时实例。此前按标签合并轨道，丢掉了一层反向圈和多份光晕，同时绘制了未被实例表引用的旧模板。

当前保留每一份引用及独立轨道，并排除未启用模板。`Result=0` 的缩放按增量累计，+0.5/-0.5 脉冲回到初始尺寸，避免缩到负尺寸后翻面。显式颜色起点、以特效起点计时的并行延时，以及嵌套光晕的共同循环周期也按数据保留。原版圆环宽高比例没有人为归一化；斜视时正常的透视压缩仍然存在。

补充回归覆盖重复引用、相反旋转、八份错时实例、循环重播和增量缩放；无游戏数据时也有独立的合成格式测试。画面对照与输出在 `Saved/Review/RoundGate-20261204`。本次没有新增 native 或 UnrealSharp 修改。

### 光门方向的补充核对

方向线索在中央气旋，而非两层相向旋转的外圈。原版 EFT 的 `H_M04_A` / `H_M04_B` 中央 Strip `tdt.1` 的 Z 旋转参数分别为 -300 / +200；`H_M04_C` 无该中央层。Strip 是场景中的平面，Billboard 是另行朝向镜头的光晕；不能把中央方向问题归因于所有层都朝向镜头。

真实遗漏是 GOB 实例只保留 Y 旋转：8 个 `effDir` 中有 4 个使用 X=Z=180 的配置。`effDir05` 的 `(180, 4.0458694, 180)` 被简化成 yaw 后，平面法线几乎反向，可能让从进门方向观察到的中央旋转与原版相反。

当前环境特效以及 `giEffectPlayWithOBJ` 都保留完整旋转。`Pal4EffectTransforms` 按 GOB 的局部 Z/Y/X 组合，转成 System.Numerics 行向量的 X×Y×Z；EFT 对象自身轨道、父变换和实例变换按层组合，然后交给统一的 PAL4→UE 轴转换。玩家/NPC 仅有 yaw 的效果保持兼容，没有按门名硬编码翻转，也没有改 A/B 的旋转参数。

新增 15 项检查后，带原版数据共 107 项通过。PIE 读取原始配置与实际渲染状态，逐门比对 8 个方向门及任意三轴角度的 A/C 样本，验证中央 A/B 相反、C 无中央层、网格指纹随动画变化，原版 `func7001` / `func7003` 后可操作且 fault/abort 为 0。结果在 `Saved/Review/Pal4GateDirections-20261204-224619`，格式探针与构建记录在 `Saved/Review/LiuGateDirections-20261204`。本组没有新增 native 或 UnrealSharp 修改。

Android 新包完成签名和包内 Core/Frontend DLL 比对后覆盖安装；通过现有游戏命令执行原版夜间和传送脚本，真机诊断确认 `canWalk=True`、`faults=0`、`aborts=0`，并采样 `effDir05` 画面。手机上本次是代表性场景检查，8 门逐一比对在 PIE 中完成。测试仅改写自动槽 0，结束后已恢复；7 份原存档逐字节一致。结果、截图和备份在上述 `LiuGateDirections-20261204` 目录，手机最后回到存档列表。

## UI

- 游戏菜单宽高增加约 10%，按钮字号 28 → 32；剧情选择约增加 15%。
- 对话框 1180×220 → 1280×252，正文字号 23 → 26；头像显示框相应增大并保持比例。
- 存档面板采用 1480×820 设计尺寸，并按实际逻辑视口约束尺寸、直接生成对应字号，不做模糊的 render scale。条目字号 24 → 30，连续显示「槽位 · 章节/剧情 · 地图 · 保存时间」，只按宽度自然换行；左侧条目宽度 1000、行高 128，避免窄列表和强制换行叠加导致日期出界。
- 诊断面板通过 Tab/Menu 内按钮或 RC 开关，移除与 UE 编辑器渲染模式冲突的 F1 入口。

## 验证记录

- 56 项核心检查全部通过，包含真实脚本、JSON 存档和原版 EFT 数据。
- 5 项 Python 验证器失败路径检查通过。
- SharpDemoEditor 完整 native 构建成功；普通 UnrealSharp Editor glue/托管解决方案发布验证成功。
- RC 双向跳跃、石沉溪洞/柳府特效、夜间传送三套验证通过，各有独立 Result.json。
- UI 实拍、新游戏首个视频请求状态、光门状态和构建日志位于 `Saved/Review/LocalDiff-20261204`。
- PIE 实际写入/读取临时槽 20，坐标 `(916,-0.7,850)` 与夜间状态恢复正确；临时文件已清理，原有手动存档哈希未变化。真实脚本触发 `Q01 → N02`，日志确认 staged/completed 各一次，结果见 `SaveTransitionResult.json`。
- 早期 UI 检查使用 `SceneCaptureToolset.CaptureGameViewport`，目标为 PIE 世界，返回 1477×732、无 warning；确认当时的条目信息完整显示。辅助 `SHOT SHOWUI` 包含整个编辑器窗口，不作为精确文字缺失的判定依据。后续真机检查发现窄列表会把剧情标题额外折行，已按用户要求取消地图/日期前的强制换行并加宽列表。
- 编辑器按顺序关闭、构建、重开，始终没有并行运行两个编辑器或两个 UAT。
- 构建期间暂时关闭自动 C# 热重载，最后已确认恢复 `OnScriptSave`。
- 存档条目后续改为连续元数据后，Android Development APK 构建、签名与包内 DLL 比对通过，并已覆盖安装至本机连接的手机。真机确认长条目按宽度自然分为两行、短条目可一行显示，地图和日期不再各占固定一行，也没有日期越出条目底边；安装前后的 7 份 PAL4 存档哈希一致。结果、截图和日志在 `Saved/Review/AndroidSaveUi-20261204`。本项只验收存档界面，不代表全部移动端玩法回归已完成。

复测命令：

```powershell
$env:PAL4_DATA_PATH = 'E:/Program Files (x86)/Steam/steamapps/common/Chinese Paladin 4'
dotnet run --no-launch-profile --project tools/Pal4Tests/Pal4Tests.csproj
python -m unittest discover -s Script/Tools -p test_pal4_verify.py -v

# 复用已有编辑器；端口不同则修改此处。自定义日志可设 PAL4_EDITOR_LOG。
$env:PAL4_RC_URL = 'http://127.0.0.1:30010'
python Script/Tools/verify_pal4_jump.py
python Script/Tools/verify_pal4_effects.py
python Script/Tools/verify_pal4_night_gate.py
```

验证器优先复用已有 RC；发现编辑器已运行但无法连接时拒绝另开一个。摇杆检查需要启动编辑器前设置 `PAL4_TOUCH_STICK=1`，或使用移动端。没有设置 PAL4_RC_URL、且 Windows 上没有已有编辑器时，才允许脚本启动自己的实例。

## 剧情选择与物件状态

按 OpenPAL3 对照后的实施顺序，先补直接影响剧情分支的宿主，不扩展到完整 RPG 或机关系统。本组只修改 PAL4 托管核心、前端、静态布局和验证工具，没有增加 native 或 UnrealSharp 修改。

- 补齐 `giSelectDialogAddItem`、`giSelectDialogSetDefaultSelect`、`giShowSelectDialog`、`giSelectDialogGetLastSelect`、`giShowCommonDialog`、`giShowCommonDialogInSelectMode`、`giCommonDialogGetLastSelect`。选择框结果从 0 开始，通用框结果从 1 开始，读取一次即消费；默认项只控制高亮，自动对白和普通 advance 不会回答选择/确认。
- 决策状态保存在核心 `Pal4ScriptDialogs`，前台或周期 VM 均可等待玩家。请求 ID 在换场景后继续递增，旧界面/RC 请求不能误答下一次选择。答复恢复原 VM，等待期间阻止移动、新事件和其他脚本覆盖请求。
- `Pal4Prompt.json` 使用静态 WidgetSwitcher，C# 绑定问题文本、四个大行高选项和分页按钮。支持鼠标/触屏、上下选择、左右翻页、Enter/Space 确认；Escape 对确认框选择「否」，不会替普通选择框选分支。视口适配调整布局尺寸与字号，不使用 render scale。原脚本文本已有序号时不再额外编号；布局创建失败只记录/尝试一次该请求，保留 RC 答复能力。
- `giGetVisibleObject` 查询当前 GOB 的初始状态及覆盖，名称不区分大小写，未知物件返回 false。`giOBJBlendIn/Out` 同步更新画面显隐与查询状态，可按 sync 参数等待指定秒数；**当前为立即显隐，未实现材质透明度渐变**。它不等于完整的 GOM 旋转、平移、定时机关或平台载人。
- `prompt-state` 返回请求 ID、种类、文本、选项与控制状态；`dialog-choose` 接收 `id,index`，UI/RC 的 index 统一从 0 开始；`prompt-action` 接收 `id,action`，复用真实按钮/键盘处理方法；`prompt-preview` 用同一状态构造布局诊断；`object-visible` 查询指定 GOB。自动化不模拟原始游戏按键。

新增验证：

- 带本机原版数据共 **92 项核心检查通过**，涵盖索引 ABI、默认项、自动对白隔离、过期请求、周期 VM 提示恢复、静态布局边界和物件显隐/等待。
- 寿阳 `Q03.func2099` 到达「是否要休息一下」选择，保持默认「否」等待玩家；选否后正常解锁，fault/abort 均为 0。Win64 PIE 通过同一 `prompt-action` 和直接 `dialog-choose` 两条路径验证。
- 女萝岩 `M06/1A`、剧情进度 31100：`cover02` 可见时 `func1007` 不放行；通过真实 Blend host 隐藏后，同一函数按原脚本切到 `M06/3`、数据块 `3B`。这是核心 VM 回归，尚未把本组机关流程做手机视觉验收。
- `verify_pal4_decisions.py` 验证七项长中文选项分页、默认高亮、过期请求拒绝、确认取消、普通提示和恢复可操作状态；每次写独立 Result.json，异常返回非零，结束后停止自己启动的 PIE。它只复用已有编辑器，不会新开第二个编辑器。
- Editor 托管发布成功；本组未改 native，无需额外 native 编译。测试与 UI 截图位于 `Saved/Review/Pal4Decisions-*`。

复测：

```powershell
$env:PAL4_DATA_PATH = 'E:/Program Files (x86)/Steam/steamapps/common/Chinese Paladin 4'
dotnet run --no-launch-profile --project tools/Pal4Tests/Pal4Tests.csproj
$env:PAL4_RC_URL = 'http://127.0.0.1:30010'
python Script/Tools/verify_pal4_decisions.py
```

## 待办

- iOS 尚需验证 UI、真实触摸拖动、Saved 写入与渲染。Android 的代表性安装/界面记录见后文和 2026-12-05 文档；不能推广为全地图通过。最新捕获丢失和授权后重试修补仍需针对性设备验收。
- EFT 仍不是完整的原版任务引擎：需要继续覆盖未支持的模型、路径和特殊任务，以及嵌套父物件的动态任务传递。不能把格式遍历通过等同于所有原版特效已经逐像素一致。
- 当前仍使用 CPU 粒子和 CPU 蒙皮；应以设备上的性能数据决定后续优化范围。
- 下一组优先建立角色属性、装备、金钱和队伍的可存储状态，再连接对应脚本查询与存档；之后按真实地图补存储式机关/平台。完整商店与战斗另行验收。物件 Blend 的视觉渐变仍待补齐。

## 原版抓帧后的补充

原版 D3D9 对照进一步修正门圈的旋转/非均匀缩放顺序，补齐四主角显示、真正的 EFT 灯笼模型和动态紫雾。此组最终核心检查为 135 项；新的实景证据、天气选择的有限回退策略及尚未支持的类型，集中记录在 [D3D9 对照记录](PAL4_D3D9_REFERENCE_2026-12-05.md)，避免把前文各阶段的累计数字误作最终计数。
