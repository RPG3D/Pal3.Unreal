# PAL5（仙剑奇侠传五）移植文档

| 文档 | 内容 |
|---|---|
| [协作与待办](Collab/README.md) | 分工、任务队列、问题交接与结论索引 |
| [PAL5_RETAIL_REFERENCE](PAL5_RETAIL_REFERENCE.md) | 地形、草、烘焙光照和水面的原版数据与截帧对照 |
| [PAL5_PORTING_IMPLEMENTATION_2026-12-11](PAL5_PORTING_IMPLEMENTATION_2026-12-11.md) | 剧情流程 UE5 基线（已自动跑到主线结局 flag177）：工程结构、Lua-CSharp 运行时、已移植格式、剧情链/分支/选图、关键修复、运行/截图命令、缺口 |
| [PAL5_RUNTIME_STRATEGY_2026-11-29](PAL5_RUNTIME_STRATEGY_2026-11-29.md) | Lua VM 路线研究（原生 Lua vs 纯 C#），仍可作为 VM 替换依据 |
| [PAL5_OPENPAL3_STATIC_ANALYSIS_2026-11-28](PAL5_OPENPAL3_STATIC_ANALYSIS_2026-11-28.md) | OpenPAL3 PAL5 支持面的早期静态分析（历史记录；第一幕已在 2026-12-11 实际跑通） |

## 五前传开场试验

桌面启动器选择「仙剑奇侠传五前传」会直接运行原版 `NewGame`。优先读取 `PAL5Q_DATA`，其次是 `Saved/GameHost/GamePaths.ini` 的 `[pal5q]` 下的 `DataPath`，最后查找 Steam 安装目录。使用带有解包目录的 Steam 版数据。本传仍使用 `PAL5_DATA` 和 `[pal5]`。

两作共用 `Pal5.Core` 和 `Pal5.Frontend`。可执行的地图初始化和主线触发范围由 [Pal5Profile](../../Script/Pal5.Core/Game/Pal5Profile.cs) 限定，地图脚本编号来自 `MapInfo.ini`，触发区来自地图 Lua 的 `map.AddEvent`。前传不按旗标推算剧情编号。增加路线时先核对地图脚本、事件条件和目标脚本，再扩展回归。

在工程根目录运行以下命令，用本机游戏数据验证明州室内、明州街道、瑕卖艺和夏侯府门口。测试以移动输入进入两个剧情区域，检查任务 501 至 503。

```powershell
dotnet run --project Script/Pal5.Cli -c Release --no-launch-profile -- --data "E:\Program Files (x86)\Steam\steamapps\common\Chinese Paladin 5 Prequel" check-prequel
dotnet run --project Script/Pal5.Cli -c Release --no-launch-profile -- check-actors
```

当前验证范围止于回府后接到前往正厅的任务。移动只使用地形高度和坡度限制，建筑碰撞、前传标题场景、对白头像和移动端入口尚未接入。

## Android 数据

只改托管代码或外部布局时，参见 [Android 快速更新](../ANDROID_UFS_PATCH.md)。

手机原版数据放在 `/sdcard/Download/PAL5/`。保留 `Config`、`Map`、`Model`、`Texture`、`Sound`、`Music`、`Movie`、`script`、`UI` 和 `flash` 目录。注意 `flash/EXJ_BTJM_nvwoLOGO_*.log` 是菜单动画时间轴，清理运行日志时请保留。缺少这些文件会跳过凤凰入场。地名动画还需要 `flash/EXJ_CJTS_*.log`，拷贝时建议保留完整 flash 目录。

相关实现：

- `Script/Pal5.Core`：数据层 + Lua 主机层 + 角色蒙皮
- `Script/Pal5.Frontend`：UE 场景/角色/对白/镜头
- `Script/Pal5.Cli`：headless 探针
- `Script/Tools/make_pal5_materials.py`：`/Game/PAL5/Materials` 材质生成
