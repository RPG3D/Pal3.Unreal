# PAL4 开发入口

更新于 2026-11-29。当前基线为 `pal4` 分支的工作树，已使用本机 Steam 正版数据验证托管 CLI 和 Win64 UE 游戏模式。

## 当前进展

- **启动与界面**。GameHost 三款游戏同屏。选 PAL4 进入标题页，再由原版 `NewGame` 脚本按顺序播放两段 CG。标题和暂停菜单在打开时将项目的 CEGUI XML 转为 JSON UMG。
- **序章玩法**。Win64 UE 已从 CG 后跑到屋外，通过门口事件走进房间，靠近装备按 E 拿到剑和弓，回到屋外恢复移动，剧情进度 `10300`。从 `M01/1` 起跑的后续路线在 CLI 共推进 188 句对白，往返石沉溪洞后到 `11100`。
- **对白与声音**。语音、对白头像、自动或手动推进和场景 BGM 已接通。CG 使用现有 Bink 播放接口。`gi2DSoundPlay` 等音效入口仍需继续接入。
- **场景与镜头**。地图、物件和角色走 PAL4 独立的 RenderWare 材质。UE 适配统一使用 `(z, -x, y)`，`.cam` 控制剧情机位，PAL4 相机使用固定手动曝光。序章室内已与 Rust 做同帧比对。
- **人物与路段实体**。云天河模型、133 根骨骼和站立、走跑及多个开场动作已接入，当前使用 CPU 蒙皮。GOB 和 NPC 跟随剧情指令显隐、移动和播放动作，覆盖青鸾峰追逐与洞口选定路段。

## 运行和复测

在 SharpDemo 根目录执行。`$data` 指向本机正版安装下的 `gamedata`。CLI 只依赖托管核心。在 UE 里运行前，先准备对应目标的原生绑定和托管程序集。[Windows 开发启动流程](../../README.md#windows-开发启动)

```powershell
$data = 'E:\Program Files (x86)\Steam\steamapps\common\Chinese Paladin 4\gamedata'
$env:PAL4_DATA_PATH = $data
dotnet build Script/Pal4.Cli/Pal4.Cli.csproj -c Release
$cli = 'Script/Pal4.Cli/bin/Release/net10.0/Pal4.Cli.dll'

dotnet $cli verify "$data\script.cpk"
dotnet $cli smoke "$data\script.cpk" 120
dotnet $cli smoke "$data\script.cpk" 40 --all-init
dotnet $cli play "$data\script.cpk" "$data\scenedata.cpk" --walk
dotnet $cli evf "$data\scenedata.cpk" M01 1
dotnet $cli rwbs "$data\scenedata.cpk" M01/1/1_wall.dff 3
dotnet $cli dff "$data\scenedata.cpk" M01/1/1_wall.dff
dotnet $cli bsp "$data\PALWorld\q01.cpk" N01/N01.bsp --textures
dotnet $cli bsp "$data\PALWorld\m01.cpk" 1/1.bsp --textures
```

`PAL4_DATA_PATH` 接受原版安装根目录或 `gamedata`。在 GameHost 选择 PAL4，点「开始游戏」进入 PAL4 标题页。进入标题页时会播放 `p01-1`。选「开始新游戏」或按 Enter 执行 `script.csb` 的 `NewGame`，依次播放 `1A.bik`、`Pal4A.bik` 后进入 `Q01/N01`。首次播放生成 `Saved/Movies/PAL4` 下的本地缓存。标题页的读档入口暂未开放。

| 操作 | 按键与行为 |
|---|---|
| 返回游戏列表 | 标题页按 Esc 或点击「返回游戏列表」 |
| 跳过 CG | 空格逐段跳过 |
| 移动和转镜头 | WASD 按镜头方向移动，Q/R 转镜头 |
| 交互 | 靠近出现头顶提示的物件后按 E。序章的剑和弓共用一次拾取交互 |
| 游戏内菜单 | Tab 打开或关闭，在本次会话内开关自动对话 |
| 继续对白 | 默认等语音播完，缺语音文件时按字幕计时推进。关闭自动对话后等待空格，空格也可以结束当前语音并继续 |

GameHost 的游戏调试入口支持 `status`、`advance`、`fire <事件名>`、`scene <场景>/<块>`、`skip-movie`、`item-count <道具编号>` 和 `global <槽>=<值>`。查询 `status` 可读取对白、镜头、交互目标、BGM 及 VM 状态。自动化可通过 `title-action` 和 `menu-action` 调用标题页与游戏内菜单的同一套操作。`play --walk` 从 `M01/1` 的测试进度开始，用来复测青鸾峰和石沉溪洞路线。

## 验收记录

### 本次重跑的 CLI

| 验证 | 结果 |
|---|---|
| CSB 解析 | 37/37 个模块，1,802 函数，21,621 字符串 |
| 场景入口 smoke | 34 个入口，120 帧上限，22 次桩调用，零 fault/abort |
| 全 `*_init` smoke | 125 个入口，40 帧上限，66 次桩调用，零 fault/abort |
| `play --walk` | 按 60 Hz 模拟输入，走 161 步跨过 `ev_M01_1_6`，再走 836 步跨过 `ev_M01_1_7`。路线为 `M01/1 → Q01/Q01 → M01/1`。共 188 句对白、`global[0]=11100`、150 次桩调用，零 fault/abort，回场后可移动 |
| `Q01/N01` BSP 与纹理 | 16 个绘制分区、6,332 个三角形。12 张漫反射、2 张光照贴图，其中一张为 PNG，零缺失 |

### 已留档的 Win64 UE 验收

| 验收 | 结论与本机记录 |
|---|---|
| GameHost 与标题页 | 1280×720 下三款游戏同屏可选。PAL4 的 XML 标题页验证了显示、返回和新游戏。[列表验收](../../Saved/Review/GameHostThreeGames-20261129-204244/Result.json) · [标题页验收](../../Saved/Review/Pal4CeguiTitle-20261129-205533/Result.json) |
| 开场 CG | `1A.bik` 自然播完后打开 `Pal4A.bik`。跳过第二段后进入 `Q01/N01` 并继续到 `Q01/Q01`。[CG 验收](../../Saved/Review/Pal4OpeningCG-20261129-205248/Result.json) |
| 对白、菜单与 BGM | 已验证原生 MP3 播放、无语音时按字幕计时、关闭自动后保留字幕、手动继续和恢复自动。BGM 验证了标题 `p01-1`、序章 `p23`、`M02/1` 默认 `p04` 和切换时释放旧曲目。[语音](../../Saved/Review/Pal4DialogueVoice-20261129-222613/Result.json) · [自动对话菜单](../../Saved/Review/Pal4InGameMenu-20261129-223237/Result.json) · [BGM](../../Saved/Review/Pal4Bgm-20261129-223947/Result.json) |
| 镜头、移动与拾取 | 修复左右镜像后复测了镜头相对移动的 WASD 四键，以及走过门口 EVF、进房按 E 获得装备 `3103`、`3241` 各一件。回到屋外时进度 `10300`，恢复控制，零 fault/abort。[路线与输入](../../Saved/Review/Pal4HandednessVerify-20261129-231825/Result.json) |
| RenderWare 同帧对照 | `Q01/N01` 的 `MC005/002` 终点实测偏航 `146.99°`、俯仰 `−24.50°`。Rust / UE 的终点墙面样本亮度为 `93.9 / 94.1`，桌布为 `132.3 / 132.5`。[同帧测量](../../Saved/Review/Pal4RenderWareManualExposure-20261129-233640/Result.json) · [UE 截图](../../Saved/Review/Pal4RenderWareManualExposure-20261129-233640/Voice-40014.png) |
| 绑定恢复与 Rider MCP（历史） | 当时验证了缺失 `RuntimeBinkVideo.dll` 后的自动重发、Rider 启动及通过 MCP 读取原生 GameThread 调用栈。自动重发补丁现已撤回，当前通过标准 UAT 命令显式重发 Glue。[当前恢复流程](../MANAGED_GAME_MODULES.md#构建和交付) · [当时的恢复日志](../../Saved/Logs/unrealsharp-editor-glue-recovery-2026-11-29.log) |

这些 `Saved/` 链接指向本机验收文件。较早的 UE 连续玩法验证覆盖青鸾峰追逐、石沉溪洞往返和回场移动，188 句对白结束于 `11100`。较早的 1600×900 截图可用于查看当时的资产覆盖。[青鸾峰](../../Saved/Screenshots/Pal4-Qingluan-YunTianhe-UE.png) · [追逐段](../../Saved/Screenshots/Pal4-M01-Chase-GobNpc-UE.png) · [M02/1 背景](../../Saved/Screenshots/Pal4-M02-1-Outdoor-UE.png)

早期角色采样验证了云天河的 5 个绘制分区和 56 个 type-1 ANM。同期 BSP 验证覆盖青鸾峰、`M01/2` 和石沉溪洞昼夜版。原生构建当时在 Mono 宿主的两条 `Fatal` 日志之后报过 MSVC `C4702`。临时编译补丁已撤回，当前 UnrealSharp 子模块使用主仓库记录的版本。[当时的构建日志](../../Saved/Logs/build_update_editor.log)

## 代码分层

| 模块 | 职责 |
|---|---|
| [Pal4GameSession](../../Script/Pal4.Core/Game/Pal4GameSession.cs) | CLI 与 UE 的共享会话，负责 VM、场景块、EVF、碰撞、交互、对白等待、BGM 选曲、`.cam` 时序和周期脚本 |
| [Pal4WorldAssets](../../Script/Pal4.Core/Game/Pal4WorldAssets.cs) | 按材质拆分 BSP，定位当前块的 DDS 或 PNG 纹理、`_ltMap.cfg` 和背景 DFF |
| [Pal4ActorAssets](../../Script/Pal4.Core/Game/Pal4ActorAssets.cs) | 读取云天河 `101` 的 DFF、贴图和 ANM，映射 HAnim 骨架与 inverse bind，采样并变形网格 |
| [PAL4 场景实体](../../Script/Pal4.Core/Formats/ScenePopulation.cs) | 读取 GOB、NPC、交互范围和绑定脚本。UE 视图处理角色和物件的显示、姿态和头顶提示位置。[UE 场景视图](../../Script/Pal4.Frontend/Pal4SceneEntitiesView.cs) |
| [Pal4.Frontend](../../Script/Pal4.Frontend) | 通过 GameHost 会话接入 UE，负责输入、相机、坐标转换、显示、音视频和对白头像 |
| [CeguiLayoutTranslator](../../Script/Pal4.Frontend/CeguiLayoutTranslator.cs) | 将项目的标题页和游戏内菜单 XML 转为内存 JSON，覆盖容器、文本、图像、按钮和统一尺寸。主题和按键映射由同目录 JSON 提供，布局随 UFS 暂存 |
| [Pal4SurfaceMaterial](../../Script/Pal4.Frontend/Pal4SurfaceMaterial.cs) | PAL4 专用不透明和遮罩材质，按 UV0 读漫反射、UV1 读烘焙光照。UE 网格与纹理上传继续使用通用接口。[材质资产](../../Content/PAL4/Materials) · [生成脚本](../../Script/Tools/make_pal4_materials.py) |

`AsVm` 按 ABI 槽调用宿主并检查弹栈字节数。`giArenaLoad` 保留数据子块，切换前解析目标入口，换块时清理旧周期任务、移动、对白和可见性状态。`giTimeScript(180, ...)` 按 60 Hz 换算为 3 秒，周期任务在前台空闲时执行，并使用独立的 VM 执行栈，允许玩家在 `func9001` 持续让出时移动和触发事件。两套 VM 共享宿主表与全局变量。`giUnknown` 的原始语义仍待确认。序章 `Q01.func2002` 的无参数调用已通过字节码核实，作为计数桩放行；其他脚本仍保持中止保护。`giCheckMagicMastered` 仍通过计数桩跳过魔法教程。

玩家锁定由锁定和解锁直接设置控制状态，跨块初始化重复锁定后可用一次解锁恢复输入。脚本指定角色的移动、位置、朝向、动作与可见性分别保存。当前由云天河承担玩家操作，韩菱纱和 NPC 会按剧情指令显示和移动。

## 下一验收点

1. **连续 UE 路线**。从序章拾取后的 `10300` 开始，用当前镜头、输入和材质完整走一遍青鸾峰与石沉溪洞往返。复核室外进场、手动移动、EVF 触发和回场控制。
2. **渲染与时序**。用 PAL4 独立材质复核石沉溪洞昼夜、室外天空和透明裁切。随后覆盖水面、UVA、其余相机指令、物件动画与 AMF 动作事件。
3. **玩法与音效**。扩展机关和通用拾取，补 GOB 音效、特效及 NPC 淡出表现。战斗、商店和存读档分别验收。
4. **移动端性能**。测场景加载时间、首层 RGBA 上传、分区数量与同屏角色成本。当前稳定播放时 CPU 蒙皮以 30 Hz 为上限，每次更新提交完整顶点位置和法线。分别测 ANM 与骨骼姿态采样、CPU 顶点变形、UE 网格上传。如果变形或上传成为帧率瓶颈，再评估迁移至 UE GPU 顶点变形路径。C# 继续负责 ANM 解码、姿态采样和脚本动作时序。

## 技术研究归档

- [移植设计与研究（2026-11-29，归档）](PAL4_PORTING_PLAN_2026-11-29.md) 记录 VM 选型、宿主普查、RenderWare 样本和当时的阶段快照。
- [序章镜头与拾取验证（2026-11-29）](PAL4_CAMERA_INTERACTION_2026-11-29.md) 记录 `.cam` 解析、左右轴修正和序章拾取脚本的证据。
- [PAL4 RenderWare 材质与镜头终点（2026-11-29）](PAL4_RENDERWARE_VISUALS_2026-11-29.md) 记录独立材质、曝光和终点取景的同帧测量。

后续技术研究按主题另立文档，文件名使用 `PAL4_<TOPIC>_YYYY-MM-DD.md`。
