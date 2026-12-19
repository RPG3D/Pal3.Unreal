# PAL4 开发入口

[跨游戏图形差异排查指南](../GRAPHICS_DIFFERENCE_GUIDE.md)涵盖同机位截帧、固定管线状态核对和清风涧水面排查。

更新于 2026-12-06。当前基线为 `pal4` 分支的工作树。使用本机 Steam 正版数据验证托管 CLI、Win64 PIE，以及 Android 代表性地图、存档界面和特效；Mac 为此前记录，iOS 尚未完成设备验收。当前 review 修补及精确验证边界见[提交前审查](PAL4_LOCAL_REVIEW_2026-12-05.md)。

## 当前进展

- **启动与界面**。GameHost 三款游戏同屏，启动页左下角显示 `powered by UnrealEngine  UnrealSharp  OpenPAL3  PAL3.Unity`。选 PAL4 进入标题页：标题页直接渲染原版 `MainWindow.xml`（统一比例 + 四边锚点，剧情点按钮复用去字后的旧的回忆椭圆三态贴图），背后是原版 `ZJM.bsp` 3D 场景；暂停/项目菜单仍由 CEGUI XML 转 JSON UMG。再由原版 `NewGame` 脚本按顺序播放两段 CG。
- **序章玩法**。Win64 UE 已从 CG 后跑到屋外，通过门口事件走进房间，靠近装备按 E 拿到剑和弓，回到屋外恢复移动，剧情进度 `10300`。从 `M01/1` 起跑的后续路线在 CLI 共推进 188 句对白，往返石沉溪洞后到 `11100`；墓室段已越过 `giUnknown` 解锁点，木屋 Q01/N02、N03 房间入口回退到 `Q01_N01_init`，分别推进到 `11500` 和 `M02/1` 20200。
- **对白与声音**。语音、对白头像、自动或手动推进和场景 BGM 已接通。CG 在 Mac 上没有引擎内 Bink 1 解码器，首次播放把 `.bik` 转成 `Saved/Movies/PAL4/*.mp4` 缓存（优先 ffmpeg，找不到时用 VLC 的 libavcodec 兜底；ffmpeg 可执行 `sudo port install ffmpeg` 安装，或用 `RUNTIME_BINK_FFMPEG` 指定）；缓存命中直接播放，1A/Pal4A 已生成 1.97MB/40.7MB 本地缓存。音效已按原版 `ScriptSound2d` 接入：`gi2DSoundPlay/Stop/StopID` 读取 `gamedata/PALSound/<name>.wav`（532 个 8/16-bit PCM WAV，文件名大小写不敏感），`mode<0` 返回可供 StopID 停止的 ID、`mode>=0` 进入 current 槽由 `gi2DSoundStop` 停止，块切换按原版 `ResetScriptData` 只停 detached 样本。EFT 内的 `Sound3DObject/PlaySound3DTask` 也随特效实例按任务时间和循环标志触发（263 个效果、622 个音效对象、686 个任务；现有资产全部 `Attr_Sound3D_2D=0`，走 2D 路由）。
- **表现设置**。游戏菜单里的「表现设置」可调整音乐与音效、对白语音，分别以 10% 为步进并保存到 `Saved/PAL4Audio.json`。图形选项可实时切换关闭抗锯齿、FXAA 或 TAA、动态阴影，以及 30 / 60 / 90 FPS 目标帧率。移动端会同步设置呈现节奏，还可切换 1×/2× 渲染倍率和移动阴影投影，面板显示当前视口尺寸。图形改动只在本次运行有效，按 Tab 或点「返回游戏」即可回到原机位。RC 沿用 `menu-action pal4_menu_audio` 打开面板。
- **加载与过场**。首次 CG 转换和 `giArenaLoad(loading=True)` 场景切换显示原版 `layouts/loading.xml`：全屏 `heitiao` 暗底、四帧 `juaner` 精灵跟随亮条前沿、`loadinglight`/`loadingblank` 光带与进度缓动；场景切换先挂起约 0.25s 显示 loading，进入块后按帧提交 BSP 分区、GOB 和 NPC，暂停脚本与输入直到加载结束，再停留 0.5s。`giArenaLoad`、标题菜单剧情点/存档直启都会先写入「前往<地图>」和场景/块明细；后两条路径此前只创建 loading 屏、没有 seed 目的地，已补。无 init 的房间只加载数据，由 EVF/GOB 驱动。
- **拾取与天空**。GOB `GET_ITEM` 的 `PropID`/`EquipID`/`num` 参数直接驱动内置拾取：靠近按 E 入包并隐藏对象，石头/草药不再依赖 `ExamineFunction`。`_sky.dff` 的 `yj01`/`yun` 贴图 alpha 全为 255；把它改成双面半透明材质（`M_Pal4Surface_Trans`）后，M02/1 实机天空仍有黑色区域，说明不是（或不只是）背面剔除，已记录为已知问题，按决定本轮不修。
- **场景与镜头**。地图、物件和角色走 PAL4 独立的 RenderWare 材质。UE 适配统一使用 `(z, -x, y)`，`.cam` 控制剧情机位，PAL4 相机使用固定手动曝光。桌面端光标常驻，按住右键拖动转镜头（2.0°/px；Q/R 120°/s，触屏 200°/s）；手动移动用 225 跑速和 C03，剧情 walk/run 用原版 75/150，避免短距离走位瞬移；移动时 locomotion 优先于剧情动作（动作只在站立时播放），避免动作姿势滑步。模拟 tick 的 delta 上限 0.05s。EVF 行走触发器跑在独立的 event VM 车道（队列，最多 8 条），不占用前台 VM；`CanWalk` 只由显式控制状态决定（玩家锁定/脚本移动、对白、电影、场景加载、提示框、剧情相机/镜头运动、跳跃、诗词、大地图），因此跨过 no-op 触发区不会卡移动或把自由镜头转回角色背后（客栈门口、青鸾峰木屋前的反复触发即属此类）。触发器需要接管时通过对话/镜头/加载/`giPlayerLock` 等各自的状态生效；队列在换块时清空，正在执行的换场脚本不重置。序章室内已与 Rust 做同帧比对。
- **人物与路段实体**。云天河模型、133 根骨骼和站立、走跑及多个开场动作已接入。支持的平台默认使用 GPU 蒙皮，平台或动作无法使用时回退到 CPU。GOB 和 NPC 跟随剧情指令显隐、移动和播放动作，覆盖青鸾峰追逐与洞口选定路段。NPC 对话提示使用独立的头顶锚点。


- **存档与诊断**。标题页的「旧的回忆」和游戏菜单的「存档与读档」打开同一份列表：自动槽 0、手动槽 1–20，写入 UE Saved 下的 `PAL4Saves`。条目连续显示「槽位 · 章节/剧情 · 地图 · 保存时间」，只按可用宽度自然换行；只在角色可操作时存档，不保存 VM 执行栈或计时器的指令位置。快照包含玩家队伍、NPC、物件覆盖和数据块。诊断面板在 Tab/Menu 中开关，不占用 UE 的 F1 渲染快捷键。
- **柳府特效**。EFT 按有类型的节点读取，按实例表保留重复引用、独立轨道、嵌套变换和颜色；蓝色法阵的两层外圈分别反向旋转，A/B 的中央气旋保留相反旋转参数，C 无中央气旋。特效实例保留 GOB 的完整三轴旋转，避免丢掉门的正反面；8 个方向门已通过 PIE 配置/绘制朝向比对。柳府蓝色光门、传送爆发的两个圆柱、旋转和淡出已接入，顶点色材质位于 `/Game/PAL4/Materials/`。原版 apitrace 对照还修正了对象「旋转后缩放」顺序，补齐 EFT 灯笼静态模型和柳府夜间动态紫雾；天气选择目前仅恢复该场景，完整天气宿主和其余特效任务类型仍待补齐。
- **迷宫存档点**。以原版八公山 H_065 的 apitrace 对照补齐父级动画/延时播放、公转、残影、alpha-only 渐变和 Billboard 旋转。历史姿态有固定容量，复用网格拓扑；Windows 画面已由用户确认，Android 待新包验证。细节见 [D3D9 对照记录](PAL4_D3D9_REFERENCE_2026-12-05.md#迷宫存档点-h_065后续对照)。
- **剧情选择与物件状态**。选择、确认和提示框由独立的 `Pal4Prompt.json` 静态布局与 C# 逻辑驱动，支持触屏大按钮、键盘选择和分页；自动对白不会替玩家选择。Select 返回 0 起始索引，Common 确认返回 Yes=1/No=0，住宿模式保留原脚本的价格确认。物件可见性查询与 `giOBJBlendIn/Out` 可驱动女萝岩出口；目前 Blend 立即切换显隐并执行同步等待，材质透明度渐变仍待补。
- **CLI 主线与剧情点**。独立 client 从 NewGame 连续推进到原版琼华结局，981 步、6904 句对白、进度 `170000`、零 fault/abort。战斗跳过，14 次视频调用转为 Saved MP4 缓存而不播放；路线/机关快进和 CLI 余额桩单独记录，不能当作完整玩法或 UE/手机通关验收。剧情点菜单只列出扫描原版存档得到的 77 个常规入口，6 个开发者入口隐藏；手动整理的点和 35 份流程快照仅供内部诊断，不混入菜单。[运行方式与边界](PAL4_CLI_AUTOMATION_2026-12-05.md)；[导航复杂度评估](PAL4_NAVIGATION_ASSESSMENT_2026-12-05.md)仍决定暂不开发全图寻路。

## 运行和复测

在 SharpDemo 根目录执行。`$data` 指向本机正版安装下的 `gamedata`。CLI 只依赖托管核心。在 UE 里运行前，先准备对应目标的原生绑定和托管程序集。[构建和交付](../MANAGED_GAME_MODULES.md#构建和交付)

```powershell
$data = 'E:\Program Files (x86)\Steam\steamapps\common\Chinese Paladin 4\gamedata'
$env:PAL4_DATA_PATH = $data
dotnet build Script/Pal4.Cli/Pal4.Cli.csproj -c Release
$cli = 'Script/Pal4.Cli/bin/Release/net10.0/Pal4.Cli.dll'

dotnet $cli verify "$data\script.cpk"
dotnet $cli smoke "$data\script.cpk" 120
dotnet $cli smoke "$data\script.cpk" 40 --all-init
dotnet $cli play "$data\script.cpk" "$data\scenedata.cpk" 60000 --walk
dotnet $cli evf "$data\scenedata.cpk" M01 1
dotnet $cli rwbs "$data\scenedata.cpk" M01/1/1_wall.dff 3
dotnet $cli dff "$data\scenedata.cpk" M01/1/1_wall.dff
dotnet $cli bsp "$data\PALWorld\q01.cpk" N01/N01.bsp --textures
dotnet $cli bsp "$data\PALWorld\m01.cpk" 1/1.bsp --textures
dotnet $cli ddsstats "$data\ui.cpk"
dotnet $cli matstats "$data\PALActor.cpk"
dotnet $cli story "$data\script.cpk" list
dotnet $cli story "$data\script.cpk" qingluan-after-opening --scenedata "$data\scenedata.cpk"
dotnet $cli story "$data\script.cpk" qingluan-after-tomb --scenedata "$data\scenedata.cpk"
dotnet $cli story "$data\script.cpk" qingluan-house --scenedata "$data\scenedata.cpk"
dotnet $cli startmenu "$data\ui.cpk" 1280 720 --json Saved/Review/Pal4Ui/StartMenu.json
dotnet $cli save "$data\ui.cpk" layouts/MainWindow.xml Saved/Review/Pal4Ui/MainWindow.xml
dotnet $cli uva "$data\ui.cpk" uiWorld/zjm/ZJM_trans.uva
dotnet run --no-launch-profile --project tools/Pal4Tests/Pal4Tests.csproj -c Release
```

macOS/Linux 将 `$data` 换成对应 `gamedata` 路径即可；本机为 `/Volumes/Samsung/Program Files (x86)/Steam/steamapps/common/Chinese Paladin 4/gamedata`。

### 数据目录与移动端

`PAL4_DATA_PATH` 接受原版安装根目录或 `gamedata`。桌面编辑器里若找不到数据，点「开始新游戏」会弹出与 PAL3 相同的目录选择框；选择成功后会写入 `Saved/GameHost/GamePaths.ini` 的 `[pal4]` 段，下次启动不再需要环境变量。PAL3/PAL3A 共用同一份 ini（`[pal3]`/`[pal3a]`），环境变量仍优先。Android 默认读取 `/sdcard/Download/PAL4/gamedata`，缺少文件访问权限时会在标题页请求授权；iOS 优先读取启动器「数据文件夹」共享目录下的 `PAL4/gamedata`（授权以 bookmark 持久化），找不到时打开文件夹选择器选择共享文件夹；原有单游戏 `PAL4` 书签与 `Documents/PAL4` 仍作为回退。Android 已在真机验证代表性流程；iOS 的共享目录授权与 PAL4 标题加载已在 iPad 上验证。GameHost 在启动游戏前请求 Android 共享存储权限，PAL4 标题页保留数据访问的补充处理。

### 标题页

在 GameHost 选择 PAL4，点「开始游戏」进入 PAL4 标题页。标题页优先直接渲染原版 `ui/layouts/MainWindow.xml`：核心层解析原版 800×600 布局和 `biaoti0/20/30` 图集，用一个统一比例缩放按钮、logo 和四角装饰并锚定到对应屏幕边，只让四条边框装饰带沿长轴拉伸来补满四边，然后生成 JSON-UMG；图集 PNG 以 UV 切片上传，8 个原版按钮分别使用 normal/hover/pressed 三张切片，悬停和按下与原版一致。菜单背后的 3D 背景使用原版 `ui/uiWorld/zjm/ZJM.bsp`（7 个分区、5,880 个三角形、7 张纹理），相机按 OpenPAL3 的参数放在 `(20,280,550)`、看向 `(20,370,0)`、垂直 FOV 60，色彩变换与游戏内一致（手动 0 EV、无色调曲线和暗角）。`新游戏`、`读取存档`、`离开游戏` 对应原版按钮；读取存档打开移植版存档界面；其余原版按钮（前尘忆梦、游戏信息、仙剑探秘、仙剑问答、丹青绘卷）暂时显示「未开放/尚未接入」。数据缺失或 `ui.cpk` 不可读时退回内置的简单标题页，底部仍有本项目新增的「剧情点」入口。

### 开始新游戏与剧情点

进入标题页时会播放 `p01-1`。选「开始新游戏」或按 Enter 执行 `script.csb` 的 `NewGame`，依次播放 `1A.bik`、`Pal4A.bik` 后进入 `Q01/N01`。首次播放生成 `Saved/Movies/PAL4` 下的本地缓存。标题页新增「剧情点」，放在「旧的回忆」右侧，按钮使用去掉原版文字后的同一组 `旧的回忆` 椭圆三态贴图（`Script/Tools/pal4_button_art.py` 从 `biaoti20` 图集用 Laplace 填充生成），以 `bottom_left` 锚点固定在下边缘同一行；标签仍由 UMG 用项目字体绘制。

剧情点菜单只列出扫描原版 `save/*.dat` 得到并通过初始化验证的 77 个常规入口（`save-000` 至 `save-076`），按剧情进度排序，显示章节、剧情、地图和进度。6 个开发者入口不显示。扫描入口独立保留原存档的进度、数据块和位置，不再合并到旧的手动点；手动整理和流程快照不出现在标题页、游戏菜单或自动化默认列表中。

列表由 [`Pal4StoryPoint.cs`](../../Script/Pal4.Core/Game/Pal4StoryPoint.cs) 从嵌入的 `Resources/StoryPoints.json` 筛选，扫描工具是 `tools/pal4_checkpoints.py`。旧诊断 ID 和流程快照仍可供内部回归使用。原存档扫描入口只恢复用于初始化的元数据，不等于完整原版读档。标题页的「旧的回忆」另行读取移植版存档，并可通过「原版存档」进入只读 Steam 存档浏览器。

游戏内按 Tab（移动端菜单按钮）打开的游戏菜单里也有「剧情点」：复用同一个列表，打开时暂停世界；选择后释放当前会话并从检查点重新开始，不保留当前进度，用于开发和测试。

### 场景入口

木屋 Q01/N02、N03 房间入口回退到 `Q01_N01_init`；无 init 的场景块按 data-only 加载，避免 `giArenaLoad` abort。

EVF 触发体是“底环 + 顶环”的棱柱：前一半顶点是底环，后一半是顶环。除常见的 4/8 顶点外，游戏还使用 6（三角柱）、10（五边柱）和更多边的棱柱；`Pal4BlockCollision.FindCrossedTrigger` 现在按任意偶数顶点数生成端盖和侧面，并跳过没有脚本函数的 wall/leaping_area 辅助体，避免它们抢在真实触发器前面。太平村出口 `ev_Q02_Q02_14`（6 顶点）→ `func1024` → `giArenaLoad(M03/1)` 由此恢复。

入口解析的完整分层顺序见“代码分层”；`giArenaLoad(loading=True)` 的加载屏行为见“Loading 界面”。

| 操作 | 按键与行为 |
|---|---|
| 返回游戏列表 | 标题页按 Esc 或点击「返回游戏列表」 |
| 跳过 CG | 空格逐段跳过；触屏点右下「跳过」 |
| 移动和转镜头 | WASD 按镜头方向移动（225 跑速），Q/R 转镜头（120°/s），按住鼠标右键拖动也可转镜头（2.0°/px）；触屏镜头 200°/s。桌面端光标常驻，右键捕获时锁定但保持可见。Android/iOS 使用左下移动摇杆和右下镜头摇杆；桌面预览设 `PAL4_TOUCH_STICK=1` |
| 光标 | 桌面端常驻显示；右键拖动时锁定光标但保持可见 |
| 交互 | 靠近出现头顶提示的物件后按 E。序章的剑和弓共用一次拾取交互。触屏点右下光标（`cursor/default.cur`），NPC 头顶显示原版对话气泡（`cursor/talk.ani`） |
| 跳跃 | 靠近横倒树干等低矮障碍时，头顶出现「E 跳跃」（触屏「跳跃」）交互提示和原版黄色三帧箭头（`gy0:tiaoyuetishi1..3`）；按 E 或点「跳跃」按钮直接跳过去；桌面也可按住空格蓄力、松开起跳，显示原版跳跃框（`JumpHintWindow.xml` 的红条+黑遮罩） |
| 游戏内菜单 | Tab 打开或关闭，在本次会话内开关自动对话。触屏点右上竖版游戏 Logo |
| 继续对白 | 默认等语音播完，缺语音文件时按字幕计时推进。手动推进可点透明对白区，或按空格、回车、手柄确认键。对白文字使用描边和阴影 |

GameHost 的游戏调试入口支持 `status`、`advance`、`fire <事件名>`、`scene <场景>/<块>`、`skip-movie`、`item-count <道具编号>` 和 `global <槽>=<值>`。查询 `status` 可读取对白、镜头、交互目标、BGM 及 VM 状态；`location` 是 UE 坐标，`pal4` 是 PAL4 坐标，剧情点和 `gi*` 位置使用 PAL4。自动化可通过 `title-action` 和 `menu-action` 调用标题页与游戏内菜单的同一套操作。`play --walk` 从 `M01/1` 的测试进度开始，用来复测青鸾峰和石沉溪洞路线。

### 跳跃

原版跳跃是“按住空格蓄力、松开起跳”，并只在可跳点显示头顶黄色箭头。当前实现用碰撞体判定可跳点：从脚部+20 高度向前 90 单位打一条水平射线，命中的墙顶高出脚面 30..260 单位、且墙后有 180 以内落差的落脚地面，就视为可跳；箭头由 `gy0` 三帧序列循环，蓄力条用 `zhujiemian0` 的 `tiaoyuekuang`/`tiaoyuehongtiao`/`tiaoyueheitiao` 三张图，黑色遮罩随蓄力右移。跳跃是解析式抛物线（水平插值 + `sin(pi*t)` 高度），落点先经过碰撞验证，因此不会跳进墙里。交互提示与 GOB 提示共用 `InteractionHint.json`：可跳时在头顶显示「E 跳跃」/「跳跃」，按 E 或点「跳跃」以满蓄力起跳；桌面仍可用空格从 0 到 1 蓄力。

巢湖 M05/1 的树干是低矮碰撞墙（约 120 高）：在 (1285,-315.7,1153) 面向 +X 可检测到 1.3 单位外的墙，落点 (1311,-315.7,1153)，CLI 蓄力 0.8 起跳后落到墙后，零 fault。

### 迷宫出口或剧情点

游戏内菜单新增「迷宫出口或剧情点」，与 PAL3 的入口对应：打开同一个列表，顶部先列出当前块的场景转移出口，其余是剧情点。出口检测在隔离的会话里逐个试跑候选函数，只在函数确实调用 `giArenaLoad` 且目标场景不同时记录；EVF 触发器和 GOB examine 函数都会扫描（例如巢湖的 `tengman` → `M06/1`），按离玩家的距离排序，标签显示目标场景/块。选择出口会直接执行该事件，由原有 loading/场景切换逻辑进入下一张地图。

`Script/Tools/shot_pal4_menu.py`、`diag_pal4_newgame.py`、`diag_pal4_scene_loading.py` 是早期 Mac 诊断工具，会直接启动新编辑器，带本机默认路径及 POSIX 清理逻辑。有用户编辑器或需保留的 PIE 时不要直接运行，优先使用下文复用已有实例的验证入口；完整分类与限制见[自动化流程](../AUTOMATION_WORKFLOW.md)。运行日志路径以实际平台和 `-abslog` 配置为准。

### C# 性能插桩

Insights 插桩覆盖 driver 总体、特效、场景人物、主角、移动和相机。通过 `ExecuteGameCommand("tick-profile", "trace-on")` / `"trace-off"` 控制，默认关闭；经控制台开启 `Trace.File <Saved绝对路径>.utrace cpu,frame,bookmark,counters,ThreadIdleScope` 采集。`tick-profile on` 单独启用 Stopwatch 和分配统计，`off` 关闭两种收集。范围同步配对。

移动排查可对照站定和走动。`movement` 包含输入和移动，`walk` 覆盖手动走路查询和自动走路步进。`walkFloor`、`walkWall` 分别累计探地与墙面碰撞，次数包含贴边重试；`walkTriggers` 记录 EVF 与触碰物件检查。`jumpProbe` 记录定时跳跃探测，`cameraCollision` 记录跟随相机的避障查询。汇总时，走路的三个子项计入 `walk`，`walk` 计入 `movement`，`cameraCollision` 计入 `camera`。Insights 中的手动和自动走路区间为 `PAL4.Movement.TryWalkPlayer` 和 `PAL4.Movement.AutomatedWalk`。

Android 设备已得到第一批真实事件，随后增加 `PAL4.Effects.Build/Submit`。项目现已改为 Vulkan Mobile 唯一后端；诊断启动参数可接通 GPU timers，但时间戳顺序/校准警告尚未解决，暂不宣称已得到可信的逐 pass 成本。[采样与限制](PAL4_ANDROID_RHI_2026-12-05.md)。

`effects-gpu on|off|stats` 控制第一批固定 additive billboard 材质动画，供同实例对照；不支持的任务和混合类型仍走 CPU。参数和几何一次设置，正常播放由 GPU 更新，C# 只在暂停/恢复等状态变化时校正时钟。[实现与验证](PAL4_EFFECT_MATERIAL_ANIMATION_2026-12-05.md)。

## 验收记录

### CLI 回归

下表保留最近几轮 CLI 回归；标「待实机」的项由 UE/RC 验收。

| 验证 | 结果 |
|---|---|
| CSB 解析 | 37/37 个模块，1,802 函数，21,621 字符串 |
| 场景入口 smoke | 34 个入口，120 帧上限，22 次桩调用，零 fault/abort |
| 全 `*_init` smoke | 125 个入口，40 帧上限，66 次桩调用，零 fault/abort |
| `play --walk` | 按 60 Hz 模拟输入，走 161 步跨过 `ev_M01_1_6`，再走 836 步跨过 `ev_M01_1_7`。路线为 `M01/1 → Q01/Q01 → M01/1`。共 188 句对白、`global[0]=11100`、150 次桩调用，零 fault/abort，回场后可移动；速度改为 75/150 后以 60000 帧预算复测仍为 188 句/11100 |
| `Q01/N01` BSP 与纹理 | 16 个绘制分区、6,332 个三角形。12 张漫反射、2 张光照贴图，其中一张为 PNG，零缺失 |
| VM 与格式回归 | `tools/Pal4Tests` 26 项通过：位运算、除法边界、跳转/操作数越界、UTF-8 字符串长度、fault 恢复、DDS DXT1/DXT3/DXT5/RGB 解码、4/6/8/10/16 顶点 EVF 棱柱与无函数辅助体过滤 |
| 纹理格式普查 | 9 个归档共 1,846 张 DDS 解码零失败：DXT5 为主，DXT3 25 张（UI/特效/物件），未压缩 RGB 2 张（2d） |
| 剧情点 | `Pal4.Cli story` 验证 9 个节点：开场重放 12 句对白并推进到 10400；10400/11100/11400/Q01/Q01/新下山点直接进入可行动状态，零 fault/abort；Q01/N02、Q01/N03 房间入口回退到 `Q01_N01_init`，分别推进到 11500 和 M02/1 20200；`qingluan-descent` 以 global0=20200 进入 M02/1 并落在 (-30,-140,143)；`taiping-entry` 播放 34 句村口对白后到 20300，`taiping-exit` 以 20600 从出口走位到 M03/1 |
| Q01 房间入口 | `Q01/N02` 55 句→11500，`Q01/N03` 76 句→M02/1 20200，零 abort；无 init 的场景块 data-only 加载，不再 abort |
| 输入与光标 | 右键 1.0°/px、Q/R 120°/s、触屏 200°/s、手动 150 跑速 C03、delta 0.05s；桌面 GameAndUI + `LockOnCapture` + 光标常驻；移动时 locomotion 优先于剧情动作，木屋内云天河滑步与最后剧情点浮空已实机通过；光标/右键手感待确认 |
| 内置拾取 | M02/1 `item001`：`PropID=3000`、`num=1`，靠近后 target=item001，E 后背包 0→1、对象隐藏；石头/草药走同一 `GET_ITEM` 路径 |
| 下山路口 | M02/1 现场 PAL4 (-1570.3,-1160.4,-1746.5)：target=`LinkObj01`（XZ 73.3 < 143），E 后 `func1001` → `giArenaLoad(M02/3)`，玩家 (-899.5,119.9,1167.6)；CLI 复现通过，待实机 |
| 太平村出口 | Q02/Q02 `ev_Q02_Q02_14`（6 顶点三角柱）→ `func1024` → `giArenaLoad(M03/1)`。CLI 用真实碰撞从 (-1932.5,-70.7,-2161) 每步 5 单位向 +Z 走入触发，第 46 步切到 M03/1，零 fault/abort；同时验证 `FireTrigger` 直达 M03/1 |
| 跳跃 | M05/1 树干：在 (1285,-315.7,1153) 面向 +X，`FindJumpSpot=True`，落点 (1311.3,-315.7,1153)；蓄力 0.8 起跳后落在墙后，零 fault。判定为低墙（30..260 高）+ 墙后地面 |
| 迷宫出口 | M05/1 探测到 `ev_M05_1_3 → Q03/Q03S`、`ev_M05_1_0 → M07/1`、`tengman → M06/1`；`UseMazeExit` 执行事件并完成 `giArenaLoad`，零 fault |
| 天空盒 | 仍黑（2026-12-01 实机）。M02/1 `1_sky.dff` 的 `yj01`/`yun` alpha 全 255；已排除单面剔除（改用 `M_Pal4Surface_Trans` 双面半透明后黑块仍在）。已记录，暂不修 |
| 原版主菜单 | `startmenu` 解析原版 `MainWindow.xml` 与 `biaoti0/20/30` 图集：11 张静态切片 + 8 个按钮的 normal/hover/pressed 三态切片，1280×720 下统一 scale=1.2；按钮/logo/四角按原比例并锚定到对应边，四条边框带沿长轴拉伸补满四边；JSON-UMG 由 `Pal4StartMenuLayout` 生成，按钮三态由 `SetElementButtonImage` 设置；剧情点按钮逻辑区 `(184,472,132,55)`，`bottom_left` 锚点 |
| 标题背景 | `uiWorld/zjm/ZJM.bsp`：7 个分区、5,880 个三角形、7 张漫反射纹理；相机 `(20,280,550)` → `(20,370,0)`、FOV 60。叠加 `ZJM_water`（1 个面）与 `ZJM_trans`（6 个面）两个半透明 DFF，按 `.uva` 的两关键帧做 `uv*scale+offset` 循环滚动（33.3s / 100s），材质 `M_Pal4Surface_Trans` |

### Loading 界面

过场动画首次转换和 `giArenaLoad(loading=True)` 的场景切换会显示原版 `layouts/loading.xml`：`ditu` 暗底铺满整个视口，`juaner1..4` 四帧卷轴小精灵的中心跟随亮条前沿，`blanklightfull`/`loadingblank` 组成光带和透明边框，`loading_mask` 从右往左缩、点亮区域自左向右增长，并做指数缓动；未知进度（VLC、压缩条目一次性读完）才做往返动画。2026-12-06 起视频 staging 通过 `Pal4CpkArchive.CopyFileTo` 的字节回调映射到 0–10%，转码映射到 10–100%，并显示“正在准备视频/正在转换视频 + 文件名”，避免 NewGame 连放 `1A`/`PAL4A` 时进度条 100→0 来回跳。`ditu` 在原版里是运行时的“地图”槽位，XML 只带 2px `heitiao` 占位条，直接拉满会变成灰/青渐变，所以当前用暗色底代替，地图缩略图以后再接。`Pal4MovieLoading.json` 保留为 `ui.cpk`/`loading.xml` 不可用时的兜底。

场景切换的 `giArenaLoad` 先挂起，前端显示 loading 屏约 0.25s 后再进入块，并在块加载/世界上传后停留 0.5s；`loading=False` 的调用不等待。无 init 的场景块仍加载数据（data-only），不 abort 脚本。

### Mac CG 播放

`新的开始` 会先执行 `NewGame`，再请求 `1A.bik`。Mac 上没有引擎内 Bink 1 解码器，`RuntimeBinkConversion` 的 Mac 分支会优先用 ffmpeg（`RUNTIME_BINK_FFMPEG`、项目内置或 `/opt/local/bin/ffmpeg`；VideoToolbox，失败再 libx264），没有 ffmpeg 时用 VLC 兜底，把 `.bik` 转成 `Saved/Movies/PAL4/1a.mp4` 和 `pal4a.mp4` 后交给现有播放器。缓存命中直接播放；本机已验证 `1A.bik`（28.5s，健康游戏忠告/NVIDIA logo）播放结束后自动切到 `Pal4A.bik`。VLC 的 `--vout=dummy --aout=dummy` 曾导致 1A 只输出音轨，已移除。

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

共享格式与程序集依赖见[跨引擎 C# 模块](../SHARED_RUNTIME.md)。`Pal4.Core` 和 `Pal4.Cli` 不依赖 UE Glue。EVF 事件留在仙四，RW 数据块、DFF、ANM、DDS 和 Vec3f 来自 Pal.Rw。

### 运行时网格

- [Pal4WorldView](../../Script/Pal4.Frontend/Pal4WorldView.cs) 分帧准备 BSP、背景和水体，借用[两款游戏共用的批次构造器](../../Script/Shared/MeshBatch.cs)，通过 RuntimeAssets 一次创建每批 UStaticMesh。分层提交，批次在超过 64,000 个顶点前或达到 128 个材质槽时封口，单个 section 不拆分。暂存材质受强引用保护，提交和切图取消时均释放。沿用烘焙光照与原有碰撞，渲染网格不开物理碰撞。
- [Pal4SceneEntitiesView](../../Script/Pal4.Frontend/Pal4SceneEntitiesView.cs) 按目录、模型、旋转和缩放共享静态网格。脚本可见性、提示范围和浮台位移依赖独立 Actor。动画 GOB 与 CPU 蒙皮回退使用 RuntimeAssets 动态网格，仅更新位置。默认 GPU 蒙皮和可变拓扑的粒子路径保持独立。
- 水体与标题云层由 `M_Pal4Surface_Trans` 的 `UvScale`、`UvOffset` 参数驱动。水体保留 15 Hz UVA 和 20 Hz 翻页。寿阳和 Q08 原始 BSP 的 UV0 分别有 3 和 12 个顶点含非有限分量，仅修复对应分量，避免一次丢弃整批几何。
- 用 GameHost 命令 `meshcheck` 查看静态组件、材质槽、动画物件和无效资源。DX12 复测标题、Q01、Q03S、M04、Q06Q、Q08、返回 Q01。寿阳有 6 个世界网格组件、241 个材质槽、30 个 GOB，CPU/GPU 来回切换后 69 个场景角色恢复 GPU 路径。该检查不衡量帧耗时。

### 主线提示与物品通知

[Pal4GameText](../../Script/Pal4.Core/Game/Pal4GameText.cs) 在后台一次读取 `database.cpk/Pal4db.db` 的物品名、奖励格式和主线说明。主线取 `Mission.TRUNK = 0` 中 `QUEST_ID` 不超过全局变量 0 的最大一项，显示 `DESCRIPTION`。Steam 版有 128 条非空说明和 170000 的清空记录。章节与地图继续使用简短标签，存档列表不附加说明。

[Pal4Hud](../../Script/Pal4.Frontend/Pal4Hud.cs) 在可操作时显示详细目标，缺表时仍可查看章节和地图。GameHost 命令 `quest-hint` 可核对当前目标。寿阳 21700 应指向阳春客栈，柳府 22300 应提示留意光门。拾取奖励使用[共享临时提示](../SHARED_RUNTIME.md#临时提示)。

### DDS 与特效

[Pal4DiffuseTexture](../../Script/Pal4.Frontend/Pal4DiffuseTexture.cs) 将 CPK 解出的 DDS 字节交给 RuntimeAssets 的 `LoadDDSFromBytes`。它和仙五的文件接口共用格式校验、透明分类、BC 能力判断和上传。原先只采样第 0 级时设置 `TopMipOnly`。不支持的 BC 格式或含透明像素的 DXT1 由原生层解码。需要逐像素校色的旧湖面保留 Pal.Rw 路径。

- `texture-stats` 按托管模块累计成功上传的 BC、原生 RGBA 和旧湖面处理次数。切图前后取差值，不能当作当前驻留数。`RuntimeTexture.AllowBC 0` 只影响后续上传，验证时需要重载场景。
- [Pal4EffectView](../../Script/Pal4.Frontend/Pal4EffectView.cs) 沿用 EFT 模拟与既有密度。普通粒子四边形支持保持竖直，纯四边形发射器的透明层同组件提交，独立保留透明材质批次。条带和需要跨类型排序的透明组保留程序化网格。纯实例特效不再创建空 PMC。
- 同剧情点切换前可用 `effects-renderer sprite` 或 `effects-renderer procedural` 选择新建实例的路径。加载完成后执行 `effects-upload-stats reset`、`tick-profile on`，采样后读取 `tick-profile off`、`effects-upload-stats` 和 `effects-renderer stats`。PMC 顶点数和实例数是不同计量，分别除以帧数比较。

### 分层和存档回归

- 使用 `effects-state` 核对青鸾峰的 H_224 和 Q08 的 H_225。按对象顺序，`alphaBlend` 应为 false、true、false，实例路径的 `spriteBatch` 和程序化路径的 `section` 应分别为 0、1、2。加法批次只能在同一透明层间隔内合并。切换路径后重新进入剧情点。
- 在独立 UserDir 中打开 `save-046`，用 `warp -4402.8296,5379.0796,2906.7625` 登上 M15/2 的 trans22。此时 `load-state` 可能同时显示 `canWalk=True`、`canSave=False`。立即打开存档菜单，`save-menu-save` 与 `native-save` 都应返回 `not-controllable` 且不写盘。恢复游戏，待脚本结束后再验证正常存档。

### 核心与前端

| 模块 | 职责 |
|---|---|
| [Pal4GameSession](../../Script/Pal4.Core/Game/Pal4GameSession.cs) | CLI 与 UE 的共享会话，负责 VM、场景入口解析、场景块、EVF、碰撞、交互、对白等待、BGM 选曲、`.cam` 时序、周期脚本和 75/150 移动速度 |
| [Pal4WorldAssets](../../Script/Pal4.Core/Game/Pal4WorldAssets.cs) | 按材质拆分 BSP，定位当前块的 DDS 或 PNG 纹理、`_ltMap.cfg` 和背景 DFF |
| [Pal4ActorAssets](../../Script/Pal4.Core/Game/Pal4ActorAssets.cs) | 读取云天河 `101` 的 DFF、贴图和 ANM，映射 HAnim 骨架与 inverse bind，采样并变形网格 |
| [PAL4 场景实体](../../Script/Pal4.Core/Formats/ScenePopulation.cs) | 读取 GOB、NPC、交互范围、绑定脚本和参数区（拾取 `GET_ITEM`、机关/动作参数）。UE 视图处理角色和物件的显示、姿态和头顶提示位置；NPC 提示取当前网格包围盒顶部 +8（角色高约 65–77），GOB 取包围盒顶部 +16。[UE 场景视图](../../Script/Pal4.Frontend/Pal4SceneEntitiesView.cs) |
| [共享菜单](../SHARED_RUNTIME.md#共享菜单-mvc) | 仙四、仙五、前传共用标题和暂停菜单命令、存读档与剧情点交互。仙四的脚本与原版存档入口由 [APal4Driver.Menu](../../Script/Pal4.Frontend/APal4Driver.Menu.cs) 对接。 |
| [Pal4.Frontend](../../Script/Pal4.Frontend) | 通过 GameHost 会话接入 UE，负责输入、相机、坐标转换、显示、音视频和对白头像 |
| [Pal4StartMenuLayout](../../Script/Pal4.Core/UI/Pal4StartMenuLayout.cs) / [Pal4StartMenu](../../Script/Pal4.Frontend/Pal4StartMenu.cs) | 原版 `MainWindow.xml` + `biaoti` 图集转 JSON-UMG；统一比例、四边锚点、边框带拉伸、剧情点按钮三态 |
| [Pal4LoadingLayout](../../Script/Pal4.Core/UI/Pal4LoadingLayout.cs) / [Pal4LoadingScreen](../../Script/Pal4.Frontend/Pal4LoadingScreen.cs) | 原版 `loading.xml`：全屏 `ditu`、`juaner` 四帧、光带遮罩/缓动；场景切换和 CG 转换共用 |
| [Pal4MoviePlayback](../../Script/Pal4.Frontend/Pal4MoviePlayback.cs) + [RuntimeBinkVideo](../../Source/RuntimeBinkVideo) | `.bik` 运行时转换（ffmpeg/VLC）、`Saved/Movies/PAL4` 缓存、加载/跳过 |
| [CeguiLayoutTranslator](../../Script/Shared/UI/CeguiLayoutTranslator.cs) | 将项目的标题页和游戏内菜单 XML 转为内存 JSON，覆盖容器、文本、图像、按钮和统一尺寸。主题和按键映射由同目录 JSON 提供，布局随 UFS 暂存 |
| [Pal4SurfaceMaterial](../../Script/Pal4.Frontend/Pal4SurfaceMaterial.cs) | PAL4 专用不透明、遮罩和半透明材质，按 UV0 读漫反射、UV1 读烘焙光照。UE 网格与纹理上传继续使用通用接口。[材质资产](../../Content/PAL4/Materials) · [生成脚本](../../Script/Tools/make_pal4_materials.py) |
| [Pal4StoryPoint](../../Script/Pal4.Core/Game/Pal4StoryPoint.cs) | 菜单仅列扫描原版存档得到的 77 个常规入口；开发者、旧手动点和流程快照仅供内部诊断 |
| [GameDataPaths](../../Script/GameHost.Contracts/GameDataPaths.cs) | `Saved/GameHost/GamePaths.ini` 的每游戏数据目录 |
| [Pal4ScriptDialogs](../../Script/Pal4.Core/Game/Pal4ScriptDialogs.cs) / [Pal4PromptScreen](../../Script/Pal4.Frontend/Pal4PromptScreen.cs) | 独立于引擎的决策状态、静态 JSON UMG 与共用 RC 操作入口；提示/确认/选择和防过期请求 |
| [Pal4.Cli](../../Script/Pal4.Cli) + [Pal4Tests](../../tools/Pal4Tests) | 无编辑器验证：CSB、剧情、EVF、格式、独立 server 与仅转码媒体；当前带原版数据共 211 项 Core 检查 |

`AsVm` 按 ABI 槽调用宿主并检查弹栈字节数。`giArenaLoad` 保留数据子块，切换前解析目标入口，换块时清理旧周期任务、移动、对白和可见性状态。场景入口按 `scene_dataBlock_init` → `scene_block_init` → 房间基块约定（N02/N03→N01）→ `scene_1_init` 分层解析；没有 init 的块按 data-only 加载，不再 abort。UE 里 `giArenaLoad` 通过 `PendingArenaLoad` 先给 loading 0.25s，CLI 不等待。

`giTimeScript(180, ...)` 按 60 Hz 换算为 3 秒，周期任务在前台空闲时执行，并使用独立的 VM 执行栈，允许玩家在 `func9001` 持续让出时移动和触发事件。两套 VM 共享宿主表与全局变量。

`giUnknown`（宿主槽 90）没有可恢复的声明字符串；原版 `launch.exe` 只留下说明「设置人物与镜头夹角对齐，同步方式: 不支持」。本轮全量核查 Steam 脚本的 136 处调用，均为独立的无参数调用，统一按计数桩处理，移除逐地图的调用点白名单；副作用仍未恢复。其他未知宿主仍保留 ABI 中止保护。`giCheckMagicMastered` 继续以明确的计数桩跳过未实现的魔法教程。

玩家锁定由锁定和解锁直接设置控制状态，跨块初始化重复锁定后可用一次解锁恢复输入。脚本指定角色的移动、位置、朝向、动作与可见性分别保存。当前由云天河承担玩家操作，韩菱纱、柳梦璃、慕容紫英和 NPC 会按各自剧情槽位显示和移动；三个同伴模型随实体分帧准备，切图隐藏并复用，`party-state` 可查看脚本显隐与实际渲染状态。

## 下一验收点

1. **连续 UE 路线**。从序章拾取后的 `10300` 开始，走完青鸾峰、石沉溪洞、墓室、木屋 Q01/N02/N03 到 `M02/1`；复核 walk/run 75/150、镜头/光标、EVF、loading 和回场控制。
2. **渲染与时序**。用 PAL4 独立材质复核石沉溪洞昼夜、室外天空和透明裁切。随后覆盖水面、UVA、其余相机指令、物件动画与 AMF 动作事件。
3. **玩法与音效**。补存储式机关（旋转/平移/定时激活/平台载人）与 Machine 联动、GOB 音效/特效/NPC 淡出；补 `giPlayerDoAction` 的动作时长 sync 与动作/走跑混合；存读档、商店、战斗分别验收。
4. **场景入口**。恢复权威 scene/block→init 表，替换 N02/N03→N01 命名约定；审计所有 data-only 块。
5. **移动端性能**。测场景加载、分区数量与同屏角色成本。默认使用 GPU 蒙皮，CPU 回退使用动态网格并只更新位置。对照时固定存档、镜头、分辨率和渲染设置。
6. **视频发布**。Mac 包内置 ffmpeg；iOS 的 Bink 转换/播放路径补齐。

## 待办

- **动态特效**。柳府的动态条带、模型与混合透明层仍有 PMC 重建开销。后续先按 `fx.build.*` 和 `fx.submit.*` 分开采样，保持绘制次序和原版轨道。

- **复测剔除粒度**。当前按层与批量限制提交静态网格。若 Android 实测仍受过度绘制影响，再对照寿阳同机位的加载时间、Base Pass 与 RHI 绘制次数，评估按空间分组。

### 已知未修（2026-12-01）

- **初遇柳梦璃的站位逻辑**（2026-12-05 补记，按用户要求后续研究）。`M04.func2002` 一段中几人的站位不合逻辑；当前只记录现象，尚未归因于脚本坐标、槽位、朝向或镜头。当时 Windows 手动对白的状态与队友位置记录在 `Saved/Review/LiuFirstMeeting-20261205/PositionIssue.json`；测试编辑器已经退出，后续按记录重建现场，不得用性能调参或改镜头掩盖此项。

- **M02/1 天空盒黑色区域**。现象：进入 M02/1 后天空出现大片黑块，双面半透明 `M_Pal4Surface_Trans` 未消除。已确认 `yj01`/`yun` 贴图 alpha 全 255，因此不是透明裁切；背面剔除只是最初假设，实机已否定。下一步需要逐 section 打印天空球材质/顶点包围盒，并和 BSP 天空面一起比对，定位是几何缺口、UV 越界还是光照通道。按用户决定本轮不修，只记录。

### 配置存储迁移到 UE `Game.ini`（2026-12-06 决策）

- **决策**：所有用户配置沿用 UE 的 `Game.ini` 配置体系，不再各自维护 JSON/ini；同一份 `Game.ini` 内按游戏分 section（如 `[PAL4]`、`[PAL3]`），互不覆盖。包括：
  - 声音设置（当前过渡实现为 `Saved/PAL4Audio.json`，后续画质/按键/语言等同类配置）
  - 游戏数据目录（当前过渡实现为 `Saved/GameHost/GamePaths.ini` 的 `[pal4]/DataPath`）
- **读写方式**：默认值放 `Config/DefaultGame.ini`（或代码默认；数据目录没有通用默认值，保留现有 Steam/Android 路径探测作为兜底），运行时用户值写 UE 提供的可写配置（`Saved/Config/<Platform>/Game.ini`），通过 `GConfig`/UE 配置 API 读写，不手写 ini 文件。
- **迁移范围**：
  1. `BgmVolume`/`VoiceVolume` → `[PAL4]`；一次性回读 `PAL4Audio.json`，迁移成功后停止写它。
  2. `DataPath` → `[PAL4]`/`[PAL3]`；GameHost 启动时一次性导入现有 `GamePaths.ini`，迁移成功后停止写它。GameHost 与 PAL4 各模块统一通过 UE 配置 API 读取该 section。
- **实现注意**：UnrealSharp 侧未必直接暴露 `GConfig` 读写；优先在 `Source/SharpDemo` 增加一个轻量 `UConfigLibrary`（`GConfig->GetString/SetString` + `Flush`，section/key/value 直传），C# 只调用该封装，避免再次出现手写 ini 的并行体系。
- **明确不改**：游戏进度存档继续使用 `Saved/PAL4Saves/slot_N.json`（自研 JSON + `Pal4SaveSnapshot`），本次不动存档格式、路径和读档流程。
- **验收**：PAL3/PAL4 的 section 相互独立（各自的声音设置与数据目录互不覆盖）；重启后设置/数据目录保留；Windows/Android 都能写到平台可写路径；文件缺失/损坏时回退默认值；迁移后不再产生 `PAL4Audio.json` / `GamePaths.ini`。

### 武器挂接（2026-12-06）

原版队伍角色不把武器烘焙在角色 DFF 里：`PALActor.cpk` 的角色只有 `hook_RHWeapon` / `hook_LHWeapon` 几何 user-data 标记，武器来自 `palweapon.cpk`，由装备表 `Equip.EA_MODEL/EA_TEXTURE` 决定。挂接算法（OpenPAL4 反编译 0x443050/0x4432f0）：武器 DFF 的 `hook_hand` 帧对齐角色手部 hook，右手再绕 X +90°、Z 180°，菱纱左手 -90°；挂接后隐藏 `hook_*` 标记几何。NPC（如 485Z/488z 琼华弟子）的武器是烘焙进蒙皮网格的，不经过此路径。

已实现：`Pal4ActorModel` 解析几何 user-data 并提供 `TryGetHookFrame`，`Pal4WeaponAssets` 把 `palweapon.cpk` 武器焊接到手部帧（`AddWeldedSection`，随骨骼每帧变换）。**默认不显示武器**：`Pal4PlayerView` 只保留 welded section，平时 `SetMeshSectionVisible(false)`；显隐由**剧情脚本的装备事件**控制——`giAddPlayerEquip` 给该角色装上一件装备后显示（`player=-1` 按原版对全队生效），`giRemoveEquipment` 移除同一装备后隐藏（`Pal4GameSession.IsWeaponEquippedForModel`）。不是“进剧情/播动作就显示”。**当前仍按角色使用初始武器**（天河 WTA/木剑左手、菱纱 WL01 双持、紫英 WT05 右手、梦璃 WM01 左手），因为装备表/背包系统尚未移植；等移植后按 `Equip` 的 `EA_MODEL/EA_TEXTURE` 换模型。101/103/105/106 的 hook 与武器落点回归继续保留。

后续待办：

1. **真实装备驱动**：`giAddPlayerEquip`/`giRemoveEquipment` 已用于武器显隐，但仍是“有/无”开关和初始武器模型；剩余：解析 `Pal4db.db` 的 `Equip.EA_MODEL/EA_TEXTURE`、装备槽与原始存档装备段（OpenPAL4 `equipment_inventory` / `PlayerManagerSlotEquipment`），让武器随具体装备和读档变化；换装（衣服/头饰）同理。
2. **架构债**：`Pal4PlayerView` 每个角色实例都各自打开一份 `PALActor.cpk`（现在队伍角色还会再开 `palweapon.cpk`）。角色数量增加后应改为按 CPK 路径共享 `Pal4CpkArchive`/DFF 缓存；NPC 与队伍实例都走同一缓存键（model + clip）。
3. **武器特效**：`palweapon.cpk` 每把武器带 `*_WTxx.eff`（反光/拖尾），尚未接入；等 `Pal4EffectView` 支持挂在手部帧后一并处理。
4. **效果挂点**：`giEffectAttachToPlayer`/`giEffectDetachFromPlayer` 已按原版语义（第三个参数是**左手标志**，不是 attach 开关）挂到 `attach:player:<slot>:L/R`；`giEffectAttachToCurrentPlayer`、`giEffectAttachToNpc/DetachFromNpc` 同理。当前手部位置由角色根节点 + 近似偏移推导，NPC 手部参考 `hook_ef_rhand/lhand` 也尚未取真实骨骼矩阵，待 `Pal4EffectView` 能拿到角色骨骼后再精确化。
5. **DFF user-data 解析健壮性**：`ReadUserDataArrays` 现在对所有 DFF（角色/GOB/武器）严格解析，遇到未知格式、截断或尾随字节会抛错。这些是可选元数据，后续接入新数据源时应改为宽容解析（返回已成功解析的部分），避免一个无关插件导致整个模型加载失败。

### 水体渲染（2026-12-06）

PAL4 一个区块可能同时带两套水体：`<block>_water.dff` 是流动的溪流/瀑布（配套 `<block>_water.uva`），`<block>_shui.dff` 是静水湖面/荷花池。之前只渲染 `_water.dff`，所以清风涧（Q08）的湖、琼华前山（Q06Q/Q06QY）的荷花池整体缺失，只剩溪流细条。现在两者都按 DFF 材质渲染；`_shui` 通常不参与 UVA，使用 `w0001` 自带的 0.43 alpha。

材质与动画对齐 OpenPAL3 的 PAL4 实现（`yaobow/shared/src/openpal4/uv_anim.rs` / `asset_loader.rs`）：

- `_water` 沿用 DDS 的 RGB 和 alpha。`_shui` 及其水纹帧使用旧版显示空间混合近似，保持贴图的原始 alpha。
- 只有 `.uva` 里精确匹配材质 user-data 名的表面才做 `uv * scale + offset` 两关键帧动画。
- 没有 UVA 的 `w0001` 静水改用 **PAL3 的 flipbook 方案兜底**：`Pal3.Unity` 的 `PolyModelRenderer` 以 20 fps 循环 30 帧 `w0001..w0030`（`w0001` 为首帧）；PAL4 的 `_shui.dff` 也带同一套 `w0001..w0030` 序列（Q08/Q06Q/m16 均确认 30 帧齐全，Q08 抽帧确认像素不同），所以 `Pal4WorldView` 每帧切材质 Diffuse 纹理，湖面/荷花池会动。
- 以 30 张 128×128 水纹为例，DXT5 基础层输入约 **0.47 MiB**，解码为 BGRA8 并生成完整 mip 链后的运行时纹理像素约 **2.5 MiB**。纹理在区块加载时上传一次，运行期 `TickFlipbooks` 以 20 Hz 更新共享 MID 的贴图引用。
- 删除自加的 UV 匀速滚动和顶点法线波动：滚动会把 UV 推出纹理范围、把水面压成一条边色，波动会让水面穿出河岸。
- `Q08_shui.dff`、`Q06Q_shui.dff`、`Q06QY_shui.dff`、`m16/1_shui.dff` 都会自动发现；`tools/Pal4Tests` 有 `_shui` 检测和 UVA 材质名匹配回归。
- 水雾使用原版场景的雾参数和 EFT 粒子。原先根据水面包围盒生成的合成雾片已移除。

仍待完善：水面没有反射/折射和泡沫贴图混合，瀑布仍是作者的单层贴图；`w0001` 静水已有 30 帧 flipbook，但非 w0001 且无 UVA 的水面仍是静止的。若后续要做更真实的水面，应在材质层加 UV 扰动/法线而不是再改几何。

### 特效差距（2026-12-06，对照 OpenPAL3 与 IDA 重建）

审计 `Effect.cpk` 的 481 个可解析 `.eft`、7467 个对象：Particle 3216、Strip 1564、Billboard 1082、Cylinder 990、Clump 615。任务出现频率：Show 7461、Hide 4405、ChangeColor 4173、Scale 3106、**Decress 1510**、Rotate 711、RumpShadow 508、Position 379、Message 104、Revolute 57、**Track 19**。

已按原版确认并修正：

- **混合模式**：`Attr_Prt_AlphaBlend_off`/`Attr_Auto_AlphaBlend` 的“alpha blend”在原版里对应目标因子 `ONE`（加色），`Prt_AlphaBlend_off=1` 或 `Auto_AlphaBlend=0` 才是标准 `SRCALPHA/INVSRCALPHA`。此前 billboard/strip/cylinder 一律当加色，现在显式 `Auto_AlphaBlend=0` 的对象会走标准 alpha；`AxisBillbord` 缺省按原版默认 1（竖直 billboard）；`Cylinder_FlipUV` 缺省 1。

已实现（2026-12-06）：

1. **DecressTask**：按 `rtk_prt_std_atomic_task_facets::SetEmissionTime` 的语义，把 `Pose.EmissionLimit` 从 1 线性降到 0（`Incress=1` 反向升到 1）；`AdvanceParticles` 用 `capacity * EmissionLimit` 作为当前允许的存活粒子上限，已有粒子不删除，只停止新增。
2. **PreRender_Time**：非 loop 效果创建后按对象的 `PreRender_Time` 预跑粒子模拟（0.05s 步长，上限 10s），烟尘/云雾首帧就是满的；loop 场景仍走原来的 2s 整体预填充。注：IDA 重建里只找到该属性写入、没找到明确 consumer，按属性语义实现，后续可用 APItrace 复核。
3. **粒子 Axis_XZ**：`Attr_Prt_Axis_XZ=1` 的粒子改按原版 `EffectVisualObject::UpdateTransform` 的 property 分支：世界 Y 向上、水平朝向相机，而不是屏幕对齐 quad。
4. **粒子 Prt_Strip（399）**：按发射顺序把相邻存活粒子连成一条朝向相机的 ribbon（`BuildParticleStripMesh`），单绕序（特效材质均为 two-sided，避免双份加色）；UV 沿整条带 0→1，宽度取两端粒子当前 X 尺寸。未使用的索引槽指向三段清零顶点，固定索引缓冲长度、不触发退化三角形告警。原版 `Prt_Strip_Twice` 影响 PTank 的 frame 变换路径，这里不再额外复制几何。
5. **渲染排序**：`Attr_Render_Last`（billboard/strip/cylinder/clump，缺省 1）与粒子 `Attr_Render_BeforeClump` 进入对象创建顺序：BeforeClump → 普通对象 → clump/粒子 → Render_Last，alpha 图层叠放顺序与原版队列一致。
6. **Sound3DObject/PlaySound3DTask**：EFT 的 622 个音效对象/686 个任务按 `PlaySound3DTask` 的 Wait/Expect 时间触发；`Loop>0` 的 9 个任务循环播放，对象重入时按原版 per-object latch 先停旧样本；实例销毁时停止仍存活的句柄。现有资产 `Attr_Sound3D_2D` 全为 0，走 2D 路由。

剩余缺口：

1. **粒子渲染模式**：`Is_Billboard=1012` 已由默认 quad 覆盖；`Is_Point=251`、`Axis_FacePoint=248` 已解析但未改变几何。原版 `Is_Point` 走 `InitializeResource(!point)` 的 PTank 分支，`Axis_FacePoint` 只在 billboard collection 上 `SetCollectionEnabled`；两者在现有 2D quad/ribbon 渲染下没有可复现的视觉差异，保留为后续 APItrace 复核项。
2. **MessageTask（104）/ StartCameraTask**：原版效果会触发 ATK 战斗消息和镜头任务；属玩法/战斗联动，等战斗系统接入时一起做。
3. **TrackTask（19）**：`RpSpline` 路径采样（`Attr_Task_Track_Position`、Sample/Coeff/Time/Loop/Autoface），影响少量沿曲线飞行的特效。
4. **Cylinder**：现有资产没有 `Cylinder_Angel!=360`，`Asterialize/Shrink_Size` 也未见使用；暂不实现。
5. **UI 菜单点击音效**：原版 CEGUI 控件的 `wa01/wa06` 等反馈音尚未接到 JSON/UMG 菜单（脚本和 EFT 音效已覆盖）。

审计工具：`PAL4_EFFECT_AUDIT=1` 运行 `tools/Pal4Tests` 会打印对象/任务/缺省属性/音效统计；`PAL4_EFFECT_AUDIT_DETAIL=1` 额外打印每个 strip 粒子和 Sound3D 任务。`Pal4EffectChecks`、`Pal4SoundChecks` 固定混合默认值、strip/Render_Last/音效解析和 `PALSound` 解析的回归。

审计发现 `H_B19_X05` 的音效对象引用 `type.wav`，零售 `PALSound` 中不存在该文件（原版同样无法播放），播放端只告警一次。

PIE 实测（2026-12-06，柳府 `liu-residence`）：`sound WJ001,1` 与 `sound WA01,-1` 分别解码 22kHz mono WAV 并播放（current/detached 两条路径），`sound-stop`/`sound-stopid` 正常；`effect H_081` 播放 `WE050.wav` 一次、`effect H_112` 循环 `WE066.wav`；`sound-stats` 为 `played=4 failed=0`；`effect Y_004` 的 `Prt_Strip` 实例正常渲染且无退化三角形告警。最终日志、截图与 Result.json 在 `Saved/Review/Pal4Sound-20261206-161839`（`verify_pal4_sound.py`，10 项检查）。

### 主菜单 XML 驱动的收尾

原版 `MainWindow.xml` 继续作为元素、矩形、贴图和按钮三态的唯一来源；C# 只保留锚点 patch 和项目逻辑。以下是把 patch 从“抄几何”变成“写约束”的收尾项：

1. **边框带跨度改成关系式**。删除 `Pal4StartMenuLayout.BuildImage` 里的 `72/338/291/502/106/396/325/438`，改为从解析出的角块矩形推导（上带从 `zuoshang` 右边缘到 `youshang` 左边缘，下带从 `xia2` 右边缘到 `youxia1` 左边缘，左带从 `zuoshang` 下边缘到 `zuoxia` 上边缘，右带从 `youshang` 下边缘到 `youxia1` 上边缘）。
2. **显式 z-order**。按 XML 文档顺序 + `AlwaysOnTop` 生成 JSON `zorder`：`logo` 在 8 个按钮之后；10 张边框图和 `an` 是 `AlwaysOnTop`，应盖在按钮之上。当前实现把所有图片先发、按钮后发，层级是偶然结果。
3. **动态槽显式接管**。`di` 是全屏背景但 XML 无 `Image`，现由 ZJM 3D 背景替代；`an` 是全屏 `AlwaysOnTop` 遮罩，现被跳过，后续接脚本淡入淡出。两处都应在代码/日志里写明归属。
4. **逻辑画布尺寸**。`800×600` 从 Root 的 `UnifiedAreaRect` 读取（XML 已声明），不要再用常量。
5. **未知 ID 兜底**。锚点表未命中的元素默认 `top_left` 并打 warning，避免改 ID 后静默错位。

### OpenPAL3 对齐评估（2026-12-01）

- **视频**：保留现有“运行时转换 + `Saved/Movies/PAL4` 缓存”方案（用户决定），不改 OpenPAL3 的 in-process FFmpeg 解码。
- **Loading**：已对齐 `loading_overlay.p7` 的三条合成规则——`ditu` 暗底铺满整个视口、`ImgMask` 从右往左缩、`juaner` 中心跟随亮条前沿；已知进度做指数缓动，未知进度做往返动画。遮罩仍用合成黑条，因为我们的 `loading.xml` 里 `ImgMask` 坐标与 p7 使用的版本不同。
- **`giUnknown`（槽 90）**：Steam 全量调用已确认无参数，不再按场景打白名单；原副作用仍待确认和恢复。
- **相机**：上游 `9b7680ac` 实现了原生 orbit / 逐角色跟随；我们保留当前 follow 结构，本轮只调右键灵敏度、Q/R 速度和光标/捕获；orbit/逐角色跟随本身未移植，等具体需求再对照。
- **机关/攀爬**：上游 `mechanisms.rs`/`platform_motion.rs`/`rewards.rs` 已实现存储式旋转、平移、定时激活、机关奖励和联动；我们目前只补了 `GET_ITEM` 内置拾取和 XZ 邻近交互。M02/1 下山段的 `LinkObj01`（`Generic`、examine=`func1001`、d=143）在崖底、玩家在崖顶，PAL4 邻近触发器只算水平 XZ 距离，因此原版能隔 362 的落差按 F；`func1001` 直接 `giArenaLoad(M02/3)` 并把玩家放到 (-899.5,119.9,1167.6)。之前我们用 3D 距离导致够不到，已改为 XZ 并验证。`climb1` 是 `Animated`、examine 为空、researchable=false，只是自动播放的装饰/机关动画，不是本次交互目标。存储式 Machine/平台机关仍未实现，是下一个 gameplay 工作流。
- **计时器 / 存读档 / 拾取**：`01b0a834`、`b1d5f1a6`/`b6cabdf1`、`ec81f1bd`/`9fda7939` 先作为后续参考，不在本轮对齐。
- **场景入口**：OpenPAL3 的 `set_block_init_function` 只尝试 `scene_subBlock_init` / `scene_block_init`，找不到就 warning 并让场景继续加载。我们的 `FindSceneEntry` 现在分层解析：精确 sub-block/block → 房间基块约定（N02/N03→N01）→ 数字块回退 `scene_1_init` → 无 init 时 **data-only 加载，不再 abort**。房间基块仍是命名约定，权威 scene→script 映射待从原版数据/引擎恢复后替换。
- **移动速度**：`WalkSpeed=75`、`RunSpeed=150`，与 OpenPAL3 的 PAL4 director 一致；之前的 260/420 placeholder 会让剧情短距离走位瞬间到达。手动移动用 225 跑速和 C03，剧情 walk/run 分别 75/150；移动时忽略剧情动作的全身覆盖，动作只在站立时播放。UE tick 的模拟 delta 上限 0.05s，避免加载/着色器卡顿后一步跳到目标。`giPlayerDoAction` 的 sync/时长和动作/走跑混合仍待补。
- **桌面输入/光标**：GameAndUI + `ShowMouseCursor=true`，右键捕获时 `LockOnCapture` 且 `hideCursorDuringCapture=false`，光标常驻；移动端仍用 GameOnly。

### 测试与诊断

新地图精修按[标准流程](../MAP_REFINEMENT_WORKFLOW.md)固定现场、追溯资源和原版绘制、实施修复与分层验收；逐图使用[精修记录模板](../templates/MAP_REFINEMENT_REPORT.md)。柳府的具体证据仍保留在其 D3D9 对照记录中。

跨游戏的构建、设备通道、脚本清单和待完善方向见[自动化流程](../AUTOMATION_WORKFLOW.md)。

`python Script/Tools/verify_pal4_gate_directions.py` 在已有编辑器中验证柳府光门。通过 `effect-placements` 读取原始 GOB 三轴旋转，再与 `effects-state` 返回的实际实例旋转、绘制平面法线和中央轨道逐门比对；覆盖 8 个方向门、A/C 样本、网格动画指纹及原版夜间传送后的解锁。输出在 `Saved/Review/Pal4GateDirections-*`，结束时停止自己启动的 PIE。

`python Script/Tools/verify_pal4_decisions.py` 只连接已有编辑器 RC，要求 PIE 起初未运行；自动验证寿阳原版选择、默认选项、过期请求、七项分页、确认取消和提示确认，结束后停止自己启动的 PIE。按钮、键盘与 RC 的 `prompt-action` 经过同一个 C# 处理方法；`dialog-choose` 使用 `id,index`（索引从 0 开始），`prompt-state` 返回当前请求及可选项，`object-visible` 查询当前 GOB。输出在 `Saved/Review/Pal4Decisions-*`；具体语义与剩余范围见 [本轮记录](PAL4_REVIEW_FIXES_2026-12-04.md#剧情选择与物件状态)。

`Pal4.Cli` 是 headless 逻辑回归入口：`verify`/`smoke`/`play`/`story`/`run`/`evf`/`strings` 和格式工具，配合 `tools/Pal4Tests`。本轮用 `story`/`play` 抓住了墓室 `giUnknown` 解锁、Q01/N02/N03 入口和 75/150 速度回归；UE 侧用 RC `status` + 实时日志抓到了 `giArenaLoad` 的 abort 现场。

仓库内保留 [93 步前段用例](../../tools/Scenarios/PAL4/newgame-to-liu-first-meeting.json) 和 [981 步完整主线用例](../../tools/Scenarios/PAL4/newgame-to-qionghua-ending.json)，均由独立 Python client 驱动。完整用例不在中途重设进度/加载 checkpoint，包含 NPC/物件交互、选择、道具条件与结局断言。后续减少测试捷径、补自动定时机关与其余未实现宿主，并接入 CI；CLI 不验收战斗、经济、画面、输入、音频、视频播放和 UE 帧 hitch。

### Mac 视频

- 本机未安装 ffmpeg，当前走 VLC 兜底；建议执行 `sudo port install ffmpeg`，之后会优先使用 ffmpeg（`h264_videotoolbox`，失败再 `libx264`）。
- Mac 发布包需要把 ffmpeg 放到 `Binaries/ThirdParty/FFmpeg/Mac/ffmpeg`，或随包设置 `RUNTIME_BINK_FFMPEG`；否则目标机没有 VLC 时会跳过 CG。
- iOS 仍无 Bink 转换分支，移动端 CG 需要后续补（AVFoundation 不能直接解 Bink）。

## 技术研究归档

- [移植设计与研究（2026-11-29，归档）](PAL4_PORTING_PLAN_2026-11-29.md) 记录 VM 选型、宿主普查、RenderWare 样本和当时的阶段快照。
- [序章镜头与拾取验证（2026-11-29）](PAL4_CAMERA_INTERACTION_2026-11-29.md) 记录 `.cam` 解析、左右轴修正和序章拾取脚本的证据。
- [PAL4 RenderWare 材质与镜头终点（2026-11-29）](PAL4_RENDERWARE_VISUALS_2026-11-29.md) 记录独立材质、曝光和终点取景的同帧测量。

后续技术研究按主题另立文档，文件名使用 `PAL4_<TOPIC>_YYYY-MM-DD.md`。

原版绘制证据、灯笼与四主角回归、天气边界见 [D3D9 对照记录](PAL4_D3D9_REFERENCE_2026-12-05.md)。

Q08 清风涧的原版 D3D9 抓帧（水面混合/alpha test/z-write/线性雾、植被层、粒子预算）见 [原版 Trace 分析（2026-12-08）](PAL4_ORIGINAL_TRACE_ANALYSIS_2026-12-08.md)。

角色默认使用运行时 GPU 蒙皮。支持的平台在加载阶段上传原版网格、骨骼和动画数据，GPU 按动作编号和时间求姿并蒙皮。平台或动作无法使用 GPU 蒙皮时回退到 CPU。运行时对照方法见 [GPU 蒙皮记录](PAL4_GPU_SKINNING_RESEARCH_2026-12-05.md)。

GPU 特效（扩大 billboard 材质化、自定义 VF/实例化、粒子/VAT）与 DreamShader 必要性评估见 [GPU 特效研究（2026-12-06，归档）](PAL4_GPU_EFFECT_RESEARCH_2026-12-06.md)。结论：DreamShader 不解决本项目 GPU 特效运行时，且 UE5.9/Android Vulkan Mobile 不在其支持范围；暂不引入。
项目自有 Vertex Factory、逐帧 EFT 求值和平台验证方法见 [特效 GPU 实例化](PAL4_EFFECT_CUSTOM_RENDERER_2026-12-07.md)。

原版 `.dat` 存档格式解析与剧情点存档生成工具见 [原版存档生成工具（2026-12-05）](PAL4_ORIGINAL_SAVE_TOOL_2026-12-05.md)。

已注册但未实现的脚本宿主 API（168 个无 handler + 5 个显式 NoOp）见 [宿主 API 缺口清单（2026-12-06）](PAL4_HOST_API_GAPS_2026-12-06.md)，按过场/相机、NPC、GOB/特效、玩家/经济、UI、战斗、音频分级，供后续补桩。

### 动画 GOB（2026-12-05）

原版 `Animated` 类型 GOB（城门/客栈门口的黄色传送箭头 OT01/OT02、悬挂招牌 OT03 等）由 `<model>.dff` + `<model>.anm` 组成：DFF 的 0x11E 扩展带 HAnim 骨骼表，ANM 是 1.53–2.33 秒的循环关键帧（OT01 的箭片沿局部 Z 前后波动，OT03 招牌沿 Y 上下浮动）。`PAL4_GameObject-action=3`/`default-play=1`/`play-times=-1` 表示进块即循环播放。

移动端默认按引擎设备档渲染 1280×720（`r.MobileContentScaleFactor=1.0`，见 `BaseDeviceProfiles.ini` 的 `Android_Epic`/`Android_High` 等）。只改基础 `[Android DeviceProfile]` 不生效：子档覆盖父档，且本机命中 `Android_Adreno7xx_Vulkan`。项目现在在 `Config/DefaultDeviceProfiles.ini` 覆盖 `Android`/`Android_Epic`/`Android_Adreno7xx`/`Android_Adreno7xx_Vulkan` 为 `+CVars=r.MobileContentScaleFactor=2`，并在 `Config/Android/AndroidEngine.ini` 的 `[SystemSettings]` 同步；真机日志 `Setting Width=2152 and Height=1440 (requested scale = 2.000000)`。运行时 `exec r.MobileContentScaleFactor 2` 或 `r.SetRes` 不会改窗口（前者只响应 SetByConsole 的尺寸重建，后者移动端忽略）。

历史方案（已由上方运行时网格替换）。非蒙皮 GOB 动画中，`DffReader.ReadHanimBoneFrames` 解析骨骼→帧映射，`Pal4AnimatedProp` 采样 ANM 并重建帧矩阵，`Pal4SceneEntitiesView.LoadAnimatedProp` 为每个 atomic 建一个 ProceduralMesh 组件。**2026-12-06 修正**：每帧把 `frameWorld * gobLocal` 在 PAL 空间烘焙进顶点位置，再按静态 GOB 相同的 `ToUnreal` 转换上传（`UpdateProceduralVertices`），不再把 PAL 矩阵当成 UE 组件变换。此前用 `C^T * M * C` 做分量变换，真机上箭头面片会立起来、动画变成上下/左右摆动；烘焙顶点与静态 DFF 路径完全一致，面片保持与地面平行。注意两个组件层级坑：`SpawnActor` 的 actor 在挂第一个组件前没有 RootComponent，`SetActorLocation` 必须放在组件创建之后，否则所有动画 GOB 会停在世界原点；同时第一个加入的组件会成为 root，root 的 relative transform 等同于 actor transform，因此要先加一个空的 `USceneComponent` 作 root，再挂各 atomic 的 ProceduralMesh，避免变换被叠加两次。根帧位移按静态路径约定丢弃（GOB placement 已带位置）；蒙皮/多 clump 等不支持的情况自动回退静态渲染。`tools/Pal4Tests` 的 `entrance1` 用例断言 1.533 s 时长、原子帧位移，以及各采样时刻顶点仍共面（与地面平行）。

### 全屏淡入淡出（2026-12-06）

脚本用 `giFlashOutBlack/InBlack/OutWhite/InWhite(duration, [keep], sync)` 控制原版的全屏 ActDrop：
`FlashOut` 把黑/白遮罩从 0 插值到 1，`FlashIn` 从 1 到 0；`duration` 为秒，0 直接吸附到目标；
`sync=1` 时宿主挂起脚本直到插值完成（`AsHostResult.Yield`），`keep` 参数原版忽略。语义与
OpenPAL4 的 `flash_out_black`/`act_drop` 一致。

实现分两层：

- `Pal4GameSession`：`SetScreenFade(from,to,duration,white)`、`ScreenFadeAlpha/White/Active`；
  `Tick` 内每帧推进插值，`giFlash*` 已替换原来的 `NoOp`，`sync=1` 时 Yield 到插值结束。
- `APal4Driver`：JSON 全屏黑/白两个 border（`anchor:"full"`，z-order **120**，高于 HUD/对话，
  低于视频 125、触屏按钮 130 和 loading 200），每帧按 `ScreenFadeAlpha` 设 render opacity。
  完整层级：HUD/对话 100 < fade 120 < 视频 125 < 跳过/Menu 按钮 130 < loading 200。
  块加载期间 `game.Tick()` 不跑，所以 `_worldLoadActive` 分支单独调用 `TickScreenFade`，
  保证黑屏插值在 loading 时也能到 1。
- 调试命令：`flash out|in[,seconds][,white]`（例如 `flash out,1`、`flash in,0.5`）。
- `tools/Pal4Tests` 增加 6 项插值/颜色/零时长断言；脚本转场（如柳府 `func1065` 的
  `giFlashOutBlack(0.1,1,1)`）现在会真正黑屏再进入，而不是瞬间切图。

### 全屏 CG 特效（2026-12-06）

原版 `launch.exe` 的 `giCGEffPlay(int)` 声明文档给出了 0..14 的全屏特效表：
`0 灰度化、1 反色、2 柔亮、3 马赛克、4 浮雕、5 动态模糊、6 高亮、7 玻璃、
8 多色调分色、9 模糊、10 边框、11 老电视、12 星云、13 水扭曲、14 屏幕泛红`，
同一时刻只允许一个；`giCGEffStop()` 关闭。

石沉溪洞的父亲回忆（`Q01` 模块 `func2003`，由 `Q01_Q01_init` 在 story global
为 `10601` 时调用）在开场/结尾分别调用 `giCGEffPlay(11)` / `giCGEffStop`。
端口实现：

- `Pal4GameSession.CgEffect`/`CgEffectRevision`：`giCGEffPlay` 记录效果类型（重复
  Play 直接替换，Stop 清回 -1），随 `Tick` 的脚本执行更新，不影响 `CanWalk`。
  显式 `StartScene`（剧情点/读档/自动化/调试跳转）会清回 -1；脚本自己的
  `giArenaLoad` 走 `EnterBlock`，保留效果，供有意的跨块特效使用。
- `APal4Driver.ApplyDisplayGrade`：把夜晚分级和 CG 效果合到相机
  `FPostProcessSettings`。`11` = 饱和度 ×0.18 + 暖黄增益 `(1.35,1.12,0.68)` +
  暗角 0.5 + 轻微 FilmGrain 0.12，即回忆的泛黄老电视画面；同时实现 0/2/5/6/10/14
  的安全近似。其余类型只记录不猜测，避免黑屏/反色等未验证效果误伤。
- 调试：`load-state` 输出 `cg=<id>`；日志 `[game] CG effect 11 (old-tv)` 与
  `[cg] effect=11 (old-tv)`。
- `tools/Pal4Tests` 增加 8 项：默认无效果、Play/替换/Stop/重复 Stop、效果表、
  以及 `Q01/Q01` 在 global 10601 下确实触发 `giCGEffPlay(11)`；全量 313 项通过。
- PIE 验证脚本 `Script/Tools/verify_pal4_cg_effect.py`：`cg=11`、`func2003`、
  `faults=0/aborts=0`，截图 `Saved/Review/Pal4CgEffect-20261206-200004/01-father-memory-old-tv.png`
  （青鸾峰木屋回忆，世界泛黄、对白框保持原色）。

### 跟随镜头遮挡与最近距离（2026-12-06）

自由跟随镜头（`UpdatePlayerAndCamera` 的非剧情分支）原来的遮挡处理是“碰撞距离立即截断、离开遮挡后 6/s 回弹”：在墙角/门口会快速抽拉，最短可到 5%，相机贴到角色身上。现在：

- `Pal4FollowCameraDistance`：首次采样直接对齐；之后拉近 4.5/s、拉远 1.6/s 指数缓动；碰撞距离突然缩短后 0.4s 内禁止回弹，避免探针在墙角抖动时反复推拉。
- 最近距离：普通 150、`CameraMode==2` 120（3D boom 长度，约保住角色全身构图）；碰撞仍计算安全距离，极窄墙角优先保证不贴角色。
- 死区不会把距离留在最小距离以下；`closeFollow`(120) 切到普通(150) 时也会补到 150。
- **只改跟随分支**：`ScriptCameraPose`、`giCameraRunSingle` 和 `.cam` 剧情镜头走原来的 early-return，不动剧情动画镜头。
- 剧情镜头的结束条件收口为“镜头 lane 空闲”：前台/事件 VM 和队列都为空、`_cameraMotion == null`、没有对话/提示框/大地图选择时才清回跟随镜头。`giCameraRunSingle(..., sync=false)` 的插值可以在脚本结束后继续播完，不会被下一帧截断。
- `status` 增加 `cameraDist=`；`Pal4FollowCameraDistance` 的缓动/保持/最小距离在 `Pal4RegressionChecks` 有单测。

### EVF 触发器去重（2026-12-06）

设备日志（UTC `11:45:32`，本地 19:45）M01/1 韩菱纱出场：`ev_M01_1_6` 在 17ms 内被跨过两次，第一次启动 `func2002`，第二次进入事件队列；随后换块把队列清掉。触发器面在触摸输入/碰撞贴边时可能连续跨过两帧，重复入队会在剧情结束后重放。

- `StartTrigger` 对**同名且正在运行/已在队列**的触发器直接忽略；触发器结束后 0.35s 冷却，避免边界抖动重复触发。
- `EnterBlock` 清空事件队列时打印条数；`fire`/`queue` 日志带 `global0`，`crossed` 日志带 from/to，便于区分“没检测到跨越”“脚本 global 不匹配 no-op”“队列被清”。
- 新增 `trigger-state` 诊断：列出当前场景脚本触发器、玩家所在/附近的触发器、`global0`、前后台 VM 与事件队列长度。四角 EVF 是触发面而不是闭合棱柱，诊断用包围盒判断“附近”。
- 显式场景跳转（剧情点、读档、自动化 `StartScene`）会 reset 事件 VM/队列；脚本自己的 `giArenaLoad` 仍走 `EnterBlock`，保留正在执行的换场触发器。两者分开，避免旧过场脚本在新场景继续执行。
- 事件 VM 或事件队列非空时，`TryInteract` 和 GOB touch 不启动新的前台交互，避免队列脚本与对话/拾取重叠。
- `tools/Pal4Tests` 增加触发面包含、`trigger-state`、重复触发不入队和显式换场清事件车道的断言；全量 313 项通过。

### 过场动作时钟与屏幕淡入（2026-12-06）

原版 `launch.exe` 对 `giNpcDoAction` 的说明：`times=0` 循环，`>0` 循环次数，`-1`
保持在 hold 消息处。石沉溪洞父亲回忆 `func2003` 在 `giFlashInWhite(3s)` **之前**
就给 `MN003` 设置 `J01`（实际 3.667s）挥剑动作；原实现里动作时钟在纯白遮罩期间
照样前进，等画面淡入完成时动作早已结束并停在末帧，所以“喝！——喝！——喝！”处
看不到挥剑。

`ScreenFadeActive` 期间暂停站立和剧情动作的时钟，让挥剑等动作在淡入结束后衔接对白。
正在走跑的角色仍按模拟时间更新步态，因为剧情位移在淡入淡出期间继续推进。
`pose.Action != null` 的演员不受视野锥/LOD
限制，始终推进并采样动作（也不受每帧 `MaxCharacterSamplesPerFrame` 配额限制）。
但这只修了脚本动作本身：回忆的镜头 002 实际拍的是 **MN004**（模型 `236J01`，NPC
idle 就是 `J01`，木剑烘在网格里），而 `MN003/J01` 在镜头外。平板从洞口触发回忆时
玩家位置离回忆场景很远，自由跟随 LOD 用玩家位置做视野锥，MN004 没有显式 action，
于是被判“不在视野”而停止采样，画面里只剩静止的 J01 首帧——这才是“PIE 正常、
真机不挥剑”的根因。PIE 因为玩家离得近/朝向不同，恰好跨过了 LOD 门槛。

`Pal4SceneEntitiesView` 现在在有 `ScriptCameraPose` 时额外判断演员是否位于剧情镜头
前方（`IsFramedByScriptCamera`，宽容视锥 + 5000 距离上限），并按**到镜头的距离**
分档（取 eye 与 look-at target 的最近距离，兼顾长焦/宽镜头）：镜头近距（≤900）
30 Hz 且不受玩家视野锥/采样配额限制，镜头中距（≤1800）
15 Hz 但仍受共享采样预算，远距保持普通 LOD；脚本动作仍然始终优先。这样回忆镜头
里的 MN004 idle 会正常播放，密集城镇的宽镜头也不会把所有可见 NPC 都变成 30 Hz
全量蒙皮上传。剧情相机本身仍走原分支，不改变 `.cam` 镜头逻辑。

验证脚本 `Script/Tools/verify_pal4_memory_swing.py`：先把玩家传送到 `(2500,0,2500)`
（大于中距离 LOD 环），再以 global 10601 重进 `Q01/Q01`，断言日志出现
`actor 236J01 animation J01`，并截下台词 40065 的挥剑帧；本次输出
`Saved/Review/Pal4MemorySwing-20261206-211505/`（第 01/02 张截图可见木剑从背后
挥起）。平板安装同包后以同样方式 warp 到 `(2500,0,2500)` 重进 Q01/Q01 复验：
13:40:59 日志出现 `actor 236J01 animation J01`，13:41:04 播到台词 40065，截图
`Saved/Review/Pal4MemorySwingDevice-20261206-2142/` 可见木剑在手。全屏黑/白转场
只冻结角色动作，不冻结镜头、特效或脚本；这是**有意的保守策略**：遮罩期间角色
不可见，冻结最多把动作延后，不会改变脚本时序。

`giNpcDoAction` 现在会把 npc/动作/times/sync 打进日志，便于核对；`sync=true` 的动作
完成同步仍未实现（当前脚本使用 `sync=false`；跨 Core/Frontend 的完成信号容易引入
挂起，暂保持非阻塞并在日志中显式提示）。`-1` 的 hold 消息目前仍以停在末帧近似
（ANM 解析没有 hold 事件时间）。

### 世界地图与御剑（2026-12-06）

原版 `worldMap.csb` 有 21 个零参数目的地函数（`Q01`…`M19`）和 `init`。`init` 按当前剧情
进度调用 `giWorldMapSetState(目的地, 1)`，把已解锁地点写进大地图；目的地函数自身执行
`giArenaLoad`、`giPlayerCurrentSetPos/Ang`、`giCameraSetMode`、`giArenaReady` 等原版到达流程。

实现：

- `Pal4GameSession`：`giWorldMapSetState` 记录解锁表；`giShowWorldMap` 在独立 VM 里跑
  `worldMap.init`，然后 `Yield` 直到玩家选择/关闭。选择已解锁目的地后，等脚本返回空闲，
  再执行 `TryTravelByWorldMap(目的地)`（`worldMap.<目的地>`），不会把场景函数当目的地执行。
- `Pal4WorldMapLayout` / `Pal4WorldMapMenu`：直接读 `ui.cpk` 的 `layouts/WorldMap.xml`、
  `imagesets/8000.png`（地图底图）和 `imagesets/zhujiemian0.png`（21 个地点按钮的三态/禁用图），
  用 `Pal4CeguiLayoutWalker` 输出 JSON-UMG；未解锁地点显示 `olDisabledImage`，点击忽略。
- 地点可读性：每个按钮叠加中文地名（`DestinationTitles`：青鸾峰、太平村、寿阳城、陈州、
  播仙镇、琼华派、太一仙径、清风涧、即墨、居巢国、酆都、紫云架、巢湖、八公山、神农洞、
  月牙河谷、狐仙居、烈焰洞、不周山、封神陵、卷云台），字体较小、带黑色阴影，不再靠猜。
- 确认框：点已解锁地点后先弹出「是否御剑前往【太平村】？ 是 / 否」；否返回地图，是才
  执行 `worldMap.<目的地>`。确认层是地图 JSON 的最后几个子元素（暗色遮罩、面板、文字、
  两个按钮），确认期间地图按钮点击被忽略，Escape/M 等于“否”。
- Loading：`Pal4LoadingScreen.SetDestination` 把目的地放到 `loading_phase` 行，只显示
  「前往太平村」，与右侧百分比同一行且不会互相挤压；「正在准备场景 / 场景网格 / 角色」等
  阶段和明细移到下一行 `loading_detail`（较小的字体）。普通剧情转场回退到 `Pal4AreaNames`。
- 主动御剑：`CanOpenWorldMap` 在**非迷宫**场景（`Q*` 以及 `M02/M05/M11`）、剧情进度 ≥ 70500
  时显示触屏「御剑」按钮；桌面按 `M` 同样打开。打开时 `CanWalk=false`，关闭/选择后恢复。
- Q08 清风涧的蓝色传送点 `ev_Q08_Q08_2 → func1001` 先弹选择框（去醉花荫 / 御剑飞行 /
  什么都不做）；选「御剑飞行」现在会真正打开大地图，而不是空桩挂起。
- 与 OpenPAL3 仓库里的 OpenPAL4 对比：它只实现了 `giShowWorldMap` 的阻塞等待和
  `POST /v1/world_map/choose` 外部选择，`giWorldMapSetState` 是空桩，也没有渲染界面和主动御剑；
  本实现补齐了原版 UI、解锁表和目的地函数执行。PAL3 这边原本已有同类功能
  （`WorldMapEnableRegionCommand` 的 0/1/2 状态、`WorldMapManager` 非迷宫限制、
  `Pal3WorldMapMenu` 目的地列表），本轮未改动。
- `tools/Pal4Tests` 新增 11 项：非迷宫开门、`worldMap.init` 解锁、锁定目的地拒绝、选择后执行
  `worldMap.M11`、关闭恢复控制、中文地点名/确认层 JSON 等；当前带原版数据 **211** 项通过。
- 结局：M19 `func2002` 在 `giPlayMovieFinal` + 10/11/12 电影标志 + `giScriptMusicResume` 后调用
  `giGotoLogo`。该宿主函数现在置 `GotoLogoRequested`，驱动在下一帧 `ReturnToPal4Title()`：
  释放 M19 会话/视频/世界、重建标题菜单、重新创建音乐播放器并切到 `p01-1`，不再停在黑屏和
  终局卷云台 BGM。`giGotoLogoWait`（M09/Q06 的章节 logo）参数与语义未确认，仍保持空桩。

### 特效更新 LOD 实验（2026-12-06，已撤回）

柳府迷宫（M04/1）真机 profile：45 个 ambient effect 实例、428 个对象、`AmbientRange=2600`，
实验按距离将 EFT 更新设为每帧、隔帧或每四帧一次，并在镜头快速转动时强制刷新。
这会改变粒子、拖尾和音效任务的求值时机。当前已恢复每帧推进，以下数据为当时实验基线。

同一场景静止采样（776 tick）对比：

| 项目 | LOD 前 | LOD 后 |
|---|---:|---:|
| total | 9.95 ms | **6.44 ms** |
| effects | 8.06 ms | **4.47 ms** |
| fx.submit | 5.08 ms | **2.76 ms** |
| fx.build | 2.85 ms | **1.61 ms** |
| 更新次数/tick | 45 | **20.5** |

诊断 overlay 从约 14 ms（Game）降到 **10.04 ms**（Frame 16.75 / Draw 8.94 / RHI 2.19 / GPU 12.69，
60 FPS vsync 下 GPU 已接近上限）。逐帧 effect 构建**不读 CPK/磁盘**：定义、clump、贴图、材质都缓存，
`fx.submit` 包括引擎程序网格重写位置、颜色、切线和 UV 的成本。当前方案用实例化减少顶点构建和提交工作，见 [特效 GPU 实例化](PAL4_EFFECT_CUSTOM_RENDERER_2026-12-07.md)。

### 性能研究暂停

2026-12-05 按用户要求暂停扩展优化，优先整理本地成果准备提交。已验证的固定 billboard GPU 模式保留，`effects-gpu on|off|stats` 可运行时对照，引擎优化开关保持默认；CPU 粒子、门圈、天气和 CPU 蒙皮继续沿用当前实现。研究起点、收益边界和原始证据见[材质化归档](PAL4_EFFECT_MATERIAL_ANIMATION_2026-12-05.md)与[Android RHI 记录](PAL4_ANDROID_RHI_2026-12-05.md)。
