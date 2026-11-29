# OpenPAL3 的 PAL5（仙剑奇侠传五）进度静态分析（2026-11-28）

> 分析对象：`/Users/admin/Documents/Code/OpenPAL3`，`master` 分支，提交 `d38f5cc0`（2026-11-28）。
> 方法：只读源码的静态分析。**未构建、未运行**；本机没有 PAL5 游戏数据（PAL5 相关测试引用 `F:/PAL5` 且标记 `#[ignore]`）。
> 用途：为 SharpDemo 的 PAL5 UE5/UnrealSharp 移植提供上游参考、可复用结论与工作量判断。
> 本文是现状记录，不是移植实施计划。

## 1. 结论

OpenPAL3 的 PAL5 支持处于**“单场景技术验证（bootstrap）”**阶段，不是可玩的移植：

- 资产格式解码与场景渲染完成度高，且大量结论来自 clean-room 逆向（代码注释带 `Pal5.exe` 地址、D3D9 抓帧、逐字节校验）。
- 游戏逻辑只够跑通**第一幕“狂风寨”（`kuangfengzhai`）**：一个 Lua VM、一个硬编码场景，无地图切换、角色控制/动画、战斗、菜单、存档、音乐、CG。
- 项目自己的文档也如此定义：`docs/agent_interface.md:527` 称 PAL5/PAL5Q 为 “early single-script bootstrap runtimes (one Lua VM, one hardcoded intro scene, no start menu / save-load / battle)”。
- 代码规模约 **6.3k 行 Rust**（`fileformats/src/pal5` 2.6k + `shared/src/openpal5` 2.2k + `yaobow/src/openpal5` 1.5k）。
- **最后一次 PAL5 功能提交是 `751c6d93`（2026-07-02，`pal5: Refine terrain`）**；之后只有 2026-08-19 / 2026-11-26 的 agent server 通用修复。master 近期重心在 PAL3 战斗与 PAL4。

## 2. 进度时间线

| 时间 | 内容 | 代表提交 |
|---|---|---|
| 2023-02 ~ 2023-09 | 早期铺垫：纹理解析器、`role_*.bin` 资产索引、PAL5 应用入口、DFF 修复 | `2551409d` `8d99a7be` `c1e556f1` `e0a977c6` |
| 2026-06-04 | 重新启用：PAL5 入口、pkg key、macOS 纹理路径 | `6204ca96` `70682d28` `56c1c8cc` |
| 2026-06-22 | 故事 bootstrap、地形、billboard 树叶、agent server | `276111c5` `d8f5a91b` `b95b93fb` `7ecf697e` |
| 2026-06-23 ~ 06-25 | 地形多层、`.env`、天空盒、方向光、调试相机、雾、uvlist 树叶 | `78bbb488` … `87bc164e` `307d1687` |
| 2026-06-29 | 树叶贴图修正、阴影、草渲染 | `6905b1fc` `7088b770` `4e4a6db6` |
| **2026-07-02** | **最后一次 PAL5 功能提交** | `751c6d93` |
| 2026-08-19 / 11-26 | 仅 agent pump / UI mouse 的通用修复 | `50f511e7` `5e8e847e` |
| 2026-11-25 | 删除过时的 `pal5_grass_re.md` | `d2a8c663` |

分支状态：

- 远端 `origin/pal5_grass`（3 个提交，2026-06-26）**未合并且已过时**，master 的 `e561a457` / `4e4a6db6` 已取代其草渲染工作。
- 注释引用的 `generated/pal5_re/*`、`generated/pal5_leaf_re.md` 被 `.gitignore` 忽略，**逆向笔记不在仓库中**，只剩代码内注释里的结论。

## 3. 已实现的部分

### 3.1 包、脚本与 VM

- pkg 归档挂载：PAL5 key `Y%H^uz6i`，PAL5Q key `L#Z^zyjq`（`yaobow/shared/src/lib.rs:199`）。
- **SDFA 脚本解密完整实现**（`yaobow/fileformats/src/pal5/script.rs`）：`key8` 派生 + Blowfish-CBC，IV = `wordswap(MD5(key8 || LE32(n+1))[..8])`，内嵌 4168 字节全局 Blowfish P/S key（`blowfish_key.bin`）。代码注释声称对 1611 个同 revision 文件与 Steam 明文逐字节一致。
- `scriptlist.ini` 索引：id → `/script/<section>/<name>.lua`，入口函数=文件名（`yaobow/shared/src/openpal5/script.rs`）。
- VM：**Lua 5.0.3 32 位**（`lua50-32-sys`；`Cargo.toml:46` 的注释确认）。注意 `shared/openpal5/script.rs:4` 注释称 “Lua 5.1”，与实际 VM 不符，以 Lua 5.0 语义为准。
- `Include` / `CallScript` 在 Lua harness 中实现，绕开 Lua 5.0 不能跨 C 调用边界 yield 的限制（`yaobow/yaobow/src/openpal5/commands.rs:25`）。
- 固定从 `NewGame` 进入（script id = 1，`yaobow/yaobow/src/openpal5/director.rs:23`）。

### 3.2 资产格式解码

均在 `yaobow/fileformats/src/pal5/`，多数带偏移级注释和动态逆向证据：

| 格式 | 内容 | 状态 |
|---|---|---|
| `.pkg` | 归档挂载与条目读取；SDFA 脚本透明解密 | ✅ |
| `.lua` (SDFA) | Blowfish-CBC 解密 + PKCS#7/footer 剥离 | ✅ 完整 |
| `scriptlist.ini` | 脚本 id 表（GBK） | ✅ |
| `role_0*.bin` | 资产 id → 文件路径（复用 PAL4 的 `RoleBinFile`） | ✅ |
| `.dff` | 模型、蒙皮、HAnim、树叶卡（`prt` UserData） | ✅ 静态加载 |
| `.dds` | 纹理；处理 PAL5 的反斜杠路径 | ✅ |
| `.nod` | 场景物件；按块合并（patch/对象坐标为绝对世界坐标） | ✅ |
| `.mp` | 地形 320×320 patch、17×17 高度/法线、4 层贴图 palette、逐顶点覆盖 | ✅ 详细 |
| `.alp` | LZO1X 压缩的 64×64 混合权重；处理官方文件表损坏 | ✅ |
| `.env` | ambient/sun 颜色、雾参数、SkyBoxID | ✅ |
| `.ctr` | 草：固定深度四叉树 + 密度网格 + 自定义三角形 | ✅ |
| `uvlist.tb` | 树叶卡 atlas/UV；发现 `{t<id>}` 需 **-1 偏移** | ✅ |
| `MapInfo.ini` | 逐地图太阳方向 `sunX/Y/Z` | ✅ |

### 3.3 场景与渲染

`yaobow/shared/src/openpal5/scene.rs` + `terrain.rs` + `grass.rs`，以及 radiance 新增的 shader/组件：

- 地形 **4 层 splat**：base = slot2，overlay 依次 `1,0,3`，严格复刻原引擎的 ordered alpha-“over” 混合（`terrain.rs` 头注释）。
- 草是**贴地 overlay**（不是 billboard）：按 `.ctr` 密度网格 + `cao###` 纹理，带风摆 shader。
- 树叶：billboard + uvlist 卡、双面、可投影。
- 天空盒：锁定相机、`fog_exempt`。
- 雾：按原引擎线性 eye-space 复刻，`PAL5_FOG_FAR=6000` 标定。
- 光照：太阳方向来自 `MapInfo.ini`（**不在** `envinfo.env`），颜色来自 `.env`；建筑/地形动态光照，树叶按材质决定是否投影。
- 引擎侧为 PAL5 新增：billboard、distance cull、skybox、fog、terrain splat、grass-wind shader。

### 3.4 Lua 命令覆盖

注册命令共 **82 个**：39 个有 handler（其中若干只打日志/近似实现）、41 个空 stub、2 个 yield 特例（`Wait`、`WaitForCameraLerp`），另有 2 个引擎钩子和 harness（`Include`/`CallScript`/`__pal5_main`）。

| 命名空间 | 已注册 | 真实/部分实现 | 空 stub |
|---|---|---|---|
| global | 13 | Print、BeginScene、EndScene、SetWideScreen、PlayMusic(仅日志)、GetMusicID、MusicFadeIn/Out、PlaySound(仅日志)、StopLastSound、PlayCg(跳过)、Wait、WaitForCameraLerp | WaitForNpcPos/Pos3D/Anim/Turn、WaitForCgEnd |
| flag | 2 | SetValue、GetValue | — |
| player | 6 | Create、SetPos、SetVisible、Remove、IsPlayerInTeam(恒 1)、GetItemCount(恒 0) | Control、Stop、SetAt、AddItem、AddMagic、AddEquip、AddFormula、ChangeMP、ChangeHP |
| npc | 8 | Create、SetPos、SetPos3D、MoveTo/RunTo(瞬移)、SetVisible、Destroy、IsCreated | SetAt、SetAtPos、SetAnim、AddAnimChain、TurnTo*、AddPatrolPoint、SetPatrolType、SetSpeed、FloatTo、CreateSE/Object/Chest |
| camera | 3 | ChangeCameraStatic、ChangeCameraStaticEye、ResetLerp | ChangeCameraPath、ChangeCameraStaticToNpc、Save、Resume、Shake |
| effect | 2 | FadeIn、FadeOut | SetFilterTexture |
| ui | 3 | Dialog、Message、CloseStartMenu(空) | SetDialogFontSize、MirrorPic、Dialog_t、AddQuest |
| map | 2 | ChangeNoScript(仍载入 bootstrap)、GetCurrentMapID(恒 1) | Change、AddEvent、CreateNameSE |

运行行为：

- 场景加载、NPC/Player 创建/放置/显隐/移除、静态/lerp 相机、淡入淡出、ImGui 对话框（GBK 解码）、flags。
- `global.BeginScene(_scene_id)` 忽略 id，`ensure_scene()` 硬编码 `BOOTSTRAP_SCENE = "kuangfengzhai"`（`context.rs:37,313`）；`map.Change` 是空 stub。
- 音频：`bgm` source 已创建但从未喂数据；`PlayMusic`/`PlaySound` 只写日志。
- CG：`PlayCg` 直接跳过。

### 3.5 Agent server

支持 `/v1/state`、输入注入、pause/step/fast-forward、`/v1/dialog/advance`、截图、camera pose、PAL5 独有的 free-fly debug camera。

不支持（返回 `not_implemented`）：存档/读档/模式控制、对话选择、场景触发器、场景物件枚举、脚本 globals、script eval、trace（`yaobow/yaobow/src/openpal5/agent.rs:95-130`）。

## 4. 缺口与阻塞项（按对移植的影响排序）

1. **地图切换不存在**：`BeginScene`/`ChangeNoScript` 都忽略地图 id，只加载 `kuangfengzhai`；`map.Change` 为空；没有 map id → 地图名解析（`map.xml`/`MapInfo.ini` 映射在注释中明确是 follow-up）。**剧本一旦离场就断。**
2. **角色系统几乎为零**：无玩家控制（`player.Control`/`Stop` 为 stub）、无移动/碰撞/交互按键；`MoveTo`/`RunTo` 是瞬移；NPC 位置 `y=0`（不采样地形高度，`context.rs:376`），会悬空或埋地；`SetAnim`/`AddAnimChain`/`TurnTo`/巡逻全为 stub——即使 DFF loader 支持蒙皮与 HAnim，运行时不驱动任何动画，角色是静止姿态。
3. **战斗完全没有**：PAL5 相关目录中没有任何 battle/combat 代码（PAL3 的战斗实现是另一条线）。
4. **菜单/存档/道具/技能/任务/商店不存在**：`ui.AddQuest`、`player.AddItem/AddMagic/AddEquip/AddFormula` 为 stub；flag 只存在内存 `HashMap`，进程退出即丢。
5. **音频/视频是空壳**：Music/Sound 只有日志（注释说 Music.pkg 的 `pNN.smp/mp3` 接线是 follow-up），CG 跳过。**引入 CG 的剧情会卡住/黑屏。**
6. **UI 极简**：只有一个 ImGui 文本框；无头像/说话人（`ui.Dialog_t` stub）、无选项、无 message 样式；PAL5 本身不带字体，回退系统字体。
7. **过场镜头**只支持 static/lerp；path、shake、static-to-npc 都是 stub。
8. **脚本 API 覆盖面未知且明显不足**：只有 82 个名字；未注册函数在 Lua 里是 `nil` 调用，会抛错并让 VM `mark_finished`（`director.rs` 的 `vm.execute()` 错误路径），整段剧情停住。真实 PAL5 API 大概率是数百个。
9. **PAL5Q 只是复用同一路径**，没有单独验证。
10. Agent 的游戏语义端点（teleport/save/globals/trace/choice）基本未实现。

## 5. 对 UE5/UnrealSharp 移植的可复用价值

### 5.1 可直接作为规格复用

- **SDFA 解密算法 + 全局 Blowfish key**（`fileformats/pal5/script.rs` + `blowfish_key.bin`）：没有它连脚本都读不出来。
- pkg 挂载、`scriptlist.ini`、`role_*.bin` 的解析规则。
- `.mp`/`.alp`/`.ctr` 的精确字节布局与语义（混合顺序、密度编码、四叉树路径=空间位置）。
- `.env` + `MapInfo.ini` 的光照/雾/天空盒规则（含“太阳方向不在 env 里”这类踩坑结论）。
- 树叶 `uvlist -1 offset`、反斜杠纹理路径、PAL5 动态光照材质规则。
- Lua 命令桥设计：命名空间注册 + harness 解决 yield 限制 + `CallScript` 入口约定。
- Agent server 可作为移植期的自动化对拍/截图基准。

### 5.2 必须自己补的

- 地图 id ↔ 场景名映射、区域/触发器。
- 完整脚本 API 面（建议先做调用面普查，见第 6 节）。
- 角色动画/移动/碰撞、战斗、菜单、存档、道具/技能、音频、CG、UI 资源。
- PAL5Q 差异。

## 6. 建议下一步

1. **脚本 API 普查（性价比最高）**：用 OpenPAL3 的 SDFA 解密器解出全部 `script.pkg`，静态扫描所有 `global.*` / `npc.*` / `player.*` / `map.*` / `camera.*` 调用，与这 82 个名字做 diff。可直接量化还差多少 API，并反推剧情用到的地图 id 与资源。
2. **地图 id 表**：解析 `MapInfo.ini` 与脚本里的 `BeginScene`/`Change` 常量，建立 id → 地图名，决定 UE5 侧关卡加载设计。
3. **用真实数据跑一次**：在带 PAL5 的 Windows 机器上 `yaobow --pal5` 抓日志，确认第一幕之后第一个失败点（预计是未注册命令或 `map.Change`）。
4. **VM 方案决策**：PAL5 的 VM 是原生 Lua 5.0.3（32 位库）。UnrealSharp 下要么 P/Invoke 该库，要么把 Lua 5.0 嵌入/移植到 C# 侧——比 PAL3 的 SCE 解释器复杂，建议尽早验证。
5. **格式层先移植**：`pkg/SDFA/mp/alp/ctr/nod/uvlist/env` 都是纯数据解析，适合先在 C# 里做成与 OpenPAL3 对拍的导入器，再用同一份资源做截图对比。

## 7. 关键文件索引（OpenPAL3 仓库内相对路径）

| 内容 | 路径 |
|---|---|
| 脚本运行时上下文（硬编码场景、命令 handler） | `yaobow/yaobow/src/openpal5/context.rs` |
| Lua 桥 / 命令注册 / STUBS / harness | `yaobow/yaobow/src/openpal5/commands.rs` |
| 帧驱动 / 入口脚本 | `yaobow/yaobow/src/openpal5/director.rs` |
| Agent 适配器（未实现清单） | `yaobow/yaobow/src/openpal5/agent.rs` |
| 场景装配（光照/雾/天空盒/物件/草） | `yaobow/shared/src/openpal5/scene.rs` |
| 地形渲染 | `yaobow/shared/src/openpal5/terrain.rs` |
| 草渲染 | `yaobow/shared/src/openpal5/grass.rs` |
| 资产加载 / 索引 / 天光 | `yaobow/shared/src/openpal5/asset_loader.rs` |
| 脚本索引 | `yaobow/shared/src/openpal5/script.rs` |
| SDFA 解密 | `yaobow/fileformats/src/pal5/script.rs` |
| 地形/草/树叶/环境格式 | `yaobow/fileformats/src/pal5/{mp,alp,ctr,uvlist,env,mapinfo}.rs` |
| PAL5 支持矩阵（项目自述） | `docs/agent_interface.md:523` 起 |

## 8. 本文未验证事项

- 未构建 OpenPAL3，未运行 `--pal5`，未用真实资源验证上述行为。
- 未实际统计 `scriptlist.ini` 的脚本数量与真实 API 调用面。
- `role_*.bin` 复用 PAL4 解析器是代码事实，但 PAL5 格式兼容性未独立验证。
- 代码注释中 “Lua 5.1” 与 “Lua 5.0.3” 的差异以实际 VM 为准；未核对真实脚本的语法特性。
