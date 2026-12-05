# PAL4 原版存档生成工具（2026-12-05）

用途：从 SharpDemo 的剧情点数据生成**原版 `save/N.dat`**，方便在原版 Steam 游戏中快速跳到对应故事点检查画面/特效。

## 格式依据

参考开源项目 `betesla/OpenPAL4` 的存档代码（`game/core/saves/game_save_writer.cpp`、`game_data_save.cpp`、`native_game_save_archive_buffer.*`）：

- 文件前缀：`u32 titleLen` + GBK 标题 + **0x34 字节 `GameSaveHeader`**。
  - `GameSaveHeader`：`player_102_active`、`player_models[4]`、`player_properties[4]`、`game_global`(+0x24)、`game_key`(+0x28)、`arena_record_id`(+0x2C)、`version`(+0x30)。
  - 剧情进度在 `4 + titleLen + 0x24`。
- 之后是 marker + Binary XML 段：`GA_SERIALIZE_FLAG`（GameData）、Inventory、Players、ArenaCache、ARENA、CAM_MGR、ActorControl 等。
- GameData 段（`GA_SERIALIZE_FLAG`）字段：`ElapsedTime`、`MVar`、`MovieFlag`、`dataInt0..70`、`TUTORIAL`；属性按名字字典序。
- **移植版 global 映射已验证**：`MVar = globals[0]`；`dataInt21..25,27..68` 依次对应移植版 `globals[1..47]`。用 `flow-shouyang-entry` 与原始 save 94、`morning-liufu` 与生成 save 92 对比，47 个值全部一致。
- ARENA 段字段：`world`(scene)、`area`(block)、`diff`(dataBlock)、`LeaderPos_X/Y/Z`、`LeaderRot_Y`。

## 工具

`tools/pal4_make_original_save.py`

```powershell
# 列出剧情点 / 原版存档
python tools/pal4_make_original_save.py --list-points
python tools/pal4_make_original_save.py --list-saves

# 生成到默认输出目录 Saved/PAL4OriginalSaves（不碰原版存档）
python tools/pal4_make_original_save.py --point bagongshan --slot 90
python tools/pal4_make_original_save.py --point morning-liufu --slot 90 --dry-run

# 直接安装到原版 save/（会先备份目标槽到 save/_pal4make_backup/）
python tools/pal4_make_original_save.py --point save-009 --slot 90 --install
```

输出：`<slot>.dat` + 从 base 复制的 `<slot>.png` 缩略图。

## 选择 base 与 patch 范围

- `save-NNN` 点：直接用原版 `save/NNN.dat` 作为 base。
- 其他点：优先同 `world/area/diff`，其次同 scene/block，选 progress 最接近的原始存档；可用 `--base` 强制。
- 会 patch：
  - 标题（`--title`，默认剧情点 label，按 GBK 截断到 60 字节）、header `game_global`。
  - GameData：`MVar`、`ElapsedTime`（有 snapshot 时）、`dataInt21..25/27..68`（snapshot 的 globals）。
  - ARENA：`world`/`area`/`diff`（仅当 GBK 长度不变）、`LeaderPos_X/Y/Z`、`LeaderRot_Y`。
- **不 patch**：Inventory、Players/装备、ArenaCache、Camera、ActorControl；这些沿用 base。为了故事状态一致，尽量选同 scene/block 且 progress 接近的 base；场景/block 字符串长度不同时工具会拒绝并提示换 base。

## 已验证

- 生成 `90 八公山 M05/1 30500`（base slot 9）、`91 第一章·寿阳进城后 Q03/Q03S 21700`（base slot 94）、`92 第一章·柳府翌晨 Q03/XN03 30101`（base slot 7，area/diff 从 Q03S 改成 XN03）。
- `Pal4.Cli saves` 能读取 90/91/92 的场景、进度、位置；91/92 的 `dataInt` 与对应 snapshot 47 项全部一致。
- `bagongshan` 的 slot 90 已通过 `--install` 写入原版 `save/90.dat`（base slot 9，未覆盖已有槽；原版 90 槽原先不存在），并复制 `90.png`；C# 解析器读出 `八公山 / M05/1 / 30500`。
- **尚未在原版游戏中实际读档验收**；原版 `launch.exe` 目前在柳府存档上崩溃（见另一条崩溃分析），需要先确认原版可运行。建议用 slot 90 作为“原版能否加载普通存档”的对照：若 90 能进、8 崩，问题集中在旧柳府存档；若 90 也崩，则是原版 DRM/兼容层/第三方注入问题。

## 批量刷入（2026-12-06）

`tools/pal4_install_original_saves.py` 把 `Saved/PAL4OriginalSavesAll` 里按
`10 + 剧情点序号` 命名的生成结果映射到原版 `save/` 的 0..99 槽位：

```powershell
# 先空跑看映射
python tools/pal4_install_original_saves.py --dry-run
# 装前 100 个剧情点 -> 槽位 0..99（会先备份被覆盖的槽）
python tools/pal4_install_original_saves.py --count 100 --start-slot 0
# 之后换一批：剩余剧情点从 100 开始，装到 0..42
python tools/pal4_install_original_saves.py --from-point 100 --count 43 --start-slot 0
```

- 原版读档界面只有 **10 页 × 10 行 = 100 槽**，145 个剧情点无法同时全部可见；分批用
  `--from-point/--count/--start-slot` 互换即可，`Saved/PAL4OriginalSavesAll/index.txt`
  记录当前槽位与剧情点对应关系。
- 2026-12-06 已生成 143/145 点（`flow-shouyang-guestroom` 的 `XN03Y` 与
  `fortune-trial` 的 `M10/10` 因原版 area 字符串长度不一致未生成），并把前 100 点装入
  原版 `save/0..99`，备份在 `save/_pal4_story_backup_20261206-015144/`。
- 额外在槽位 99 装了“柳府门口”对照存档（Q03/Q03S，位置 `0,-13.8,-3560`，朝 +Z），
  用于在原版里直接看柳府门口的地面箭头。目录里这份单独存为 `liufu-gate.dat/.png`，
  不占用 `99.dat`（`99.dat` 仍是剧情点 89 `save-033` 的批量素材，后续互换不会被覆盖错）。

## 限制/后续

- 只验证了 GameData/ARENA/header；Inventory/Players/ArenaCache 的 patch 需要继续移植 OpenPAL4 的各段 writer。
- 生成存档的 `ArenaCache` 来自 base；跨 block 的点（如 Q03S→XN03）可能缺少目标 block 的缓存，原版能否冷加载需实测。
- 标题长度/编码按 GBK；原版 UI 可能对长标题截断。
- 原版 `save` 目录有 83 个混合来源存档；不要用 `--install` 覆盖用户槽位，默认 90 是测试槽。
