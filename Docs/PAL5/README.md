# PAL5（仙剑奇侠传五）移植文档

| 文档 | 内容 |
|---|---|
| [跨游戏图形差异排查指南](../GRAPHICS_DIFFERENCE_GUIDE.md) | 从苍木山截帧定位距离雾与柔光，含对照实验和像素测量示例 |
| [PAL5_RETAIL_REFERENCE](PAL5_RETAIL_REFERENCE.md) | 角色与场景物件材质、地形、植被、烘焙光照和水面的原版数据与截帧对照 |
| [场景网格分块与加载](SCENE_MESH.md) | 地形和物件分组、`loadstats` 指标、角色 GPU 蒙皮与明州 CPU/GPU 同机位对照 |
| [场景运行时与碰撞](SCENE_RUNTIME.md) | 空间索引、CTR 格式、线段查询、回归命令和 ISM 验证计划 |
| [PAL5_PORTING_IMPLEMENTATION_2026-12-11](PAL5_PORTING_IMPLEMENTATION_2026-12-11.md) | 剧情流程 UE5 基线（已自动跑到主线结局 flag177）：工程结构、Lua-CSharp 运行时、已移植格式、剧情链/分支/选图、关键修复、运行/截图命令、缺口 |
| [PAL5_RUNTIME_STRATEGY_2026-11-29](PAL5_RUNTIME_STRATEGY_2026-11-29.md) | Lua VM 路线研究（原生 Lua vs 纯 C#），仍可作为 VM 替换依据 |

## 本传手动剧情

默认按原版 Lua 交还控制权。抓鸟后沿苍木山路去找马成。雨柔醒来、众人交谈结束后，右上角提示寻找凤鸣草，此时已经可以操作姜云凡。

1. 从狂风寨演武场走向大厅，沿大厅前的横路向西，到寨子西侧山路出口进入猿啼峰。
2. 走到山路上与雨柔会合。入队后两人一起上山。山顶战斗按胜利跳过，原版剧情发放凤鸣草。
3. 往下走触发吹笛剧情。回寨后去大厅，再去山门触发唐家对峙。
4. 任务 513 回到苍木山后，沿山路下到青荷镇。去唐府还笛、到酒坊买酒，然后回唐府入口选择是否进入。
5. 进入酒窖后先在酒坛附近触发盗酒剧情，任务 518 再到密道尽头的梯子。走进出口范围即可去灌木原野。

左摇杆或 WASD 移动，自由移动时用右摇杆或 Q/R 转镜头。苍木山首段沿原版 `PathFile.pth` 的 `path1` 前进，狂风寨与猿啼峰使用自由移动和场景碰撞。路径控制点用于镜头和首段路线引导，当前没有自动寻路。

- `map.Change` 根据 `MapInfo.ini` 运行地图初始化脚本。`map.AddEvent` 保存每个区域的中心、半径、脚本编号和可选参数，进入范围后由原版 Lua 判断剧情条件。换图和读档时，出生点已在范围内的事件需要先离开再进入。地图事件无需逐图登记。由玩家主动调查的物件、野怪及支线仍未完整支持。
- `player.Control` 记录控制权。Lua 执行、切图、对话期间暂停移动。出口脚本未再次调用 `Control` 时沿用之前的控制权。战斗从 `Config/Data/mstteam.xml` 查队伍的“结束脚本”，待本段 Lua 返回后再执行。当前物品数量随移植版存档保存。
- 调试时可在暂停菜单开启「自动剧情」，或用 GameHost 命令 `auto-story on/off`。环境变量 `PAL5_AUTO_STORY=1` 开启自动剧情，显式设为 `0` 保留跳过标题的自动化入口。`auto on/off` 仅控制对白。
- `status` 中 `control` 表示当前能否移动，`events` 表示地图注册的事件数。`trigger` 和 `exit` 是自动剧情使用的首选主线和出口，值为零不代表无法移动或没有其他可触发事件。任务号看 `quest`，队伍人数看 `party`。`item-count 304` 可检查凤鸣草。用 `move <右轴> <前轴> <秒>` 走与摇杆一致的移动逻辑。

## 游戏菜单、存档与剧情点

标题「续」打开读档面板，右侧可进入剧情点。在游戏中点击「菜单」或按 Esc，可切换自动对话和自动剧情、管理存档、选择剧情点、调整表现设置、返回标题或游戏列表。菜单复用仙四的 XML、JSON、存档布局和表现设置逻辑，运行时无需安装仙四。音量按游戏保存。图形设置只对本次运行生效，移动端专用项在桌面端不可调。

- 本传与前传分别写入 UE 的 `Saved/PAL5Saves` 和 `Saved/PAL5QSaves`。槽位 0 是自动档，槽位 1 到 20 是手动档。自由移动时可以写入，覆盖前需再次确认。通过原版剧情或出口到达新的地图或剧情阶段时自动存档。读档和选择剧情点本身不会立即覆盖自动档。
- 这是移植版 JSON 存档。保存任务、旗标、物品、队伍、角色位置、相机、地图事件和已执行脚本等。恢复时重新加载 Lua 的 `global.Include` 公共定义。v2 保留每个事件的参数。旧版 v1 在没有注册任何事件时，会用地图脚本补一次初始化。未实现原版存档导入、剧情中途保存或完整战斗状态。
- [剧情点列表](../../Script/Pal5.Core/Game/Pal5StoryPoint.cs)包含本传 14 个、前传 2 个手动阶段。按原版脚本在独立会话分帧快进，准备期间可返回取消。到达指定地图和进度后才切换现场。剧情点按默认选项重建，保留个人选择请用手动存档。
- 自动化通过 `game-menu open` 打开菜单，随后给 `game-menu` 传控件 ID，例如 `pal4_menu_saves`、`slot_1`、`save_selected`、`load_selected` 或 `pal4_menu_story`、`story_7`。在标题用 `title-click title_load`、`game-menu saves_original` 打开剧情点。用 `status` 检查 `menu`、`seeking`、`loading` 和 `control`。
- CLI 用 `check-saves --data <游戏目录>` 检查每个剧情点的序列化、反序列化和下一段 Lua。测试只在内存中往返，不改玩家存档。

### 队友跟随和旧档回归

- 自由移动期间，主角停步后可见队友仍会追赶。相距超过 200 个地图单位时立即尝试回位，持续受阻且超出队形余量约一秒也会尝试。以主角脚下为起点，从队形方向向周围试走，复用通行网格、墙体和楼梯采高，避开其他队员。没有空位时延迟重试。Lua 控制、隐藏角色和脚本走位不参与。
- `check-saves` 使用狂风寨任务 511 槽位 02 的坐标复现脱队，验证超距回位、多人间距、近距离追赶和剧情接管。实机存档副本经编辑器回读，水平间距从 371.0 降到 47.2，主角位置保持不变。
- v1 已记录区域却缺少参数时，在独立 Lua 会话读取同地图的原版注册结果，按脚本号、圆心和半径补回缺失参数。保留旧档的旗标、物品、角色和事件顺序。前传回归覆盖明州共用 12037 的入口，(3091, 3745) 对应参数 1 和室内地图 112。旧文件读入时不写盘，再次保存使用 v2。

## 五前传开场试验

桌面启动器选择「仙剑奇侠传五前传」进入明州码头标题画面。优先读取 `PAL5Q_DATA`，其次是 `Saved/GameHost/GamePaths.ini` 的 `[pal5q]` 下的 `DataPath`，最后查找 Steam 安装目录。使用带有解包目录的 Steam 版数据，保留 `flash` 下的动画时间轴。本传仍使用 `PAL5_DATA` 和 `[pal5]`。

点击或按回车、空格跳过入场。选择「初」运行原版 `NewGame`，「曲」切换标题音乐，「离」返回游戏列表。「续」读取独立的前传存档，「现、源、讯」沿用本传的提示页。设置 `PAL5_TITLE_INTRO=0` 可直接查看菜单，`PAL5_AUTO_STORY=0` 用于跳过菜单进行自动化。

前传使用独立标题地图 `9999 / jiemian`。地图脚本 10861 在单独的 Lua 会话内运行，采用一周目的第一组人物配置。船和海浪使用脚本定时器，镜头根据原版截图与码头位置估算，见 [Pal5QTitleCamera.json](../../Script/Pal5.Frontend/Data/Pal5QTitleCamera.json)。标题动画复用特效组 943、944，光效混合为近似实现。GameHost 命令 `title-click` 接收按钮 ID，如 `title_new`、`title_music` 和 `title_quit`。入场播放中首次点击仅跳过动画。

两作共用 `Pal5.Core` 和 `Pal5.Frontend`。[Pal5Profile](../../Script/Pal5.Core/Game/Pal5Profile.cs) 保存版本差异、首段引导路线和前传调试跳转提示。地图脚本编号来自 `MapInfo.ini`，触发区来自地图 Lua 的 `map.AddEvent`。前传不按旗标推算剧情编号。增加路线时先核对地图脚本、事件条件和目标脚本，再扩展回归。

在工程根目录运行以下命令，用本机游戏数据验证明州室内、明州街道、瑕卖艺和夏侯府门口。测试以移动输入进入两个剧情区域，检查任务 501 至 503。

```powershell
dotnet run --project Script/Pal5.Cli -c Release --no-launch-profile -- --data "E:\Program Files (x86)\Steam\steamapps\common\Chinese Paladin 5 Prequel" check-prequel
dotnet run --project Script/Pal5.Cli -c Release --no-launch-profile -- check-actors
```

当前验证范围止于回府后接到前往正厅的任务。手动移动已接入[建筑阻挡、滑墙和楼梯采高](SCENE_RUNTIME.md)。对白头像和前传 iOS 入口尚未接入。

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
