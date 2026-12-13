# PAL5（仙剑奇侠传五）移植文档

| 文档 | 内容 |
|---|---|
| [协作与待办](Collab/README.md) | 分工、任务队列、问题交接与结论索引 |
| [PAL5_RETAIL_REFERENCE](PAL5_RETAIL_REFERENCE.md) | 地形、草、烘焙光照和水面的原版数据与截帧对照 |
| [PAL5_PORTING_IMPLEMENTATION_2026-12-11](PAL5_PORTING_IMPLEMENTATION_2026-12-11.md) | 剧情流程 UE5 基线（已自动跑到主线结局 flag177）：工程结构、Lua-CSharp 运行时、已移植格式、剧情链/分支/选图、关键修复、运行/截图命令、缺口 |
| [PAL5_RUNTIME_STRATEGY_2026-11-29](PAL5_RUNTIME_STRATEGY_2026-11-29.md) | Lua VM 路线研究（原生 Lua vs 纯 C#），仍可作为 VM 替换依据 |
| [PAL5_OPENPAL3_STATIC_ANALYSIS_2026-11-28](PAL5_OPENPAL3_STATIC_ANALYSIS_2026-11-28.md) | OpenPAL3 PAL5 支持面的早期静态分析（历史记录；第一幕已在 2026-12-11 实际跑通） |

## 五前传开场试验

桌面启动器选择「仙剑奇侠传五前传」进入明州码头标题画面。优先读取 `PAL5Q_DATA`，其次是 `Saved/GameHost/GamePaths.ini` 的 `[pal5q]` 下的 `DataPath`，最后查找 Steam 安装目录。使用带有解包目录的 Steam 版数据，保留 `flash` 下的动画时间轴。本传仍使用 `PAL5_DATA` 和 `[pal5]`。

点击或按回车、空格跳过入场。选择「初」运行原版 `NewGame`，「曲」切换标题音乐，「离」返回游戏列表。「续、现、源、讯」沿用本传的提示页。设置 `PAL5_TITLE_INTRO=0` 可直接查看菜单，`PAL5_AUTO_STORY=0` 用于跳过菜单进行自动化。

前传使用独立标题地图 `9999 / jiemian`。地图脚本 10861 在单独的 Lua 会话内运行，采用一周目的第一组人物配置。船和海浪使用脚本定时器，镜头根据原版截图与码头位置估算，见 [Pal5QTitleCamera.json](../../Script/Pal5.Frontend/Data/Pal5QTitleCamera.json)。标题动画复用特效组 943、944，光效混合为近似实现。GameHost 命令 `title-click` 接收按钮 ID，如 `title_new`、`title_music` 和 `title_quit`。入场播放中首次点击仅跳过动画。

两作共用 `Pal5.Core` 和 `Pal5.Frontend`。可执行的地图初始化和主线触发范围由 [Pal5Profile](../../Script/Pal5.Core/Game/Pal5Profile.cs) 限定，地图脚本编号来自 `MapInfo.ini`，触发区来自地图 Lua 的 `map.AddEvent`。前传不按旗标推算剧情编号。增加路线时先核对地图脚本、事件条件和目标脚本，再扩展回归。

在工程根目录运行以下命令，用本机游戏数据验证明州室内、明州街道、瑕卖艺和夏侯府门口。测试以移动输入进入两个剧情区域，检查任务 501 至 503。

```powershell
dotnet run --project Script/Pal5.Cli -c Release --no-launch-profile -- --data "E:\Program Files (x86)\Steam\steamapps\common\Chinese Paladin 5 Prequel" check-prequel
dotnet run --project Script/Pal5.Cli -c Release --no-launch-profile -- check-actors
```

当前验证范围止于回府后接到前往正厅的任务。移动只使用地形高度和坡度限制，建筑碰撞、对白头像和 iOS 入口尚未接入。

## Android 数据

只改托管代码或外部布局时，参见 [Android 快速更新](../ANDROID_UFS_PATCH.md)。

Android 启动器分别从 `/sdcard/Download/PAL5/` 和 `/sdcard/Download/PAL5Q/` 读取本传和前传的原版数据。首次启动按提示授予文件访问权限。如果已在环境变量或 `GamePaths.ini` 中指定目录，优先使用指定值。

保留 `Config`、`Map`、`Model`、`Texture`、`Sound`、`Music`、`Movie`、`script`、`UI` 和 `flash` 目录。菜单和地名动画依赖 `flash` 下的 `.log` 时间轴，包括本传的 `EXJ_BTJM_*`、前传的 `EXW_BTJM_*`。复制和清理时请保留完整的 `flash` 目录。

相关实现：

- `Script/Pal5.Core`：数据层 + Lua 主机层 + 角色蒙皮
- `Script/Pal5.Frontend`：UE 场景/角色/对白/镜头
- `Script/Pal5.Cli`：headless 探针
- `Script/Tools/make_pal5_materials.py`：`/Game/PAL5/Materials` 材质生成
