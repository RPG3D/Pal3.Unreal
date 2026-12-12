# PAL5（仙剑奇侠传五）UE5 / UnrealSharp 移植实施记录（2026-12-11）

> 本文记录本轮实际落地的代码、数据结论与验证结果。定位是“剧情流程可运行基线”，不是完整移植计划。
> 数据：Steam 版 `Chinese Paladin 5`（完全解包的 `Config/`、`Map/`、`Model/`、`script/`）。
> 参考：OpenPAL3 `master` 的 PAL5 第一幕实现（2026-12-04 一批提交）。

## 1. 结论

剧情流程已经能从 NewGame 自动跑到**主线结局**（flag 5001=177，所有修为全满/片尾；快进日志 `Pal5Story-skip171/`），story-only 主线脚本链已走完；只有 `global.Restart` 注册为 no-op（结尾重开是 launcher 的事）。，并支持不改变 5001 的选项分支：

- `NewGame → Include(9601) → CallScript(7001) → m001_1` 完整执行，27 段对白、23 个 NPC、镜头切换、淡入淡出、地图 24→14。
- story-only 自动续接已实测通过 `m001_5 → m001_6 → m002_1 … m002_6 → m003_1 … m003_5`：flag 6→20，场景覆盖 map 5/7/11/14/20/24/25/101/102；`唐雨柔加入队伍`、`获得/失去凤鸣草`、`合成系统开启`、`封印系统开启` 等 `ui.Message` 正常显示。
- `ui.DialogChoose` 的首参是结果标志位。交互时等待玩家选择，CLI 快进选择第一项。`Pal5StoryFlow` 为未设置的剧情门槛补值，保留已有选择。
- 地形（`.mp/.alp` 四层贴图混合）、`.nod` 场景物件、天空盒、角色 DFF/蒙皮/ANM、对白面板都已显示；材质默认改为 **DefaultLit + 常量环境光 0.45**（`M_Pal5SurfaceLit/M_Pal5MaskedLit`），PAL5 的 `_N.dds` 法线仍未接。
- Headless（无渲染）回归：461 次 Lua resume / 460 次 yield / 27 次对白跑完第一幕；CLI 可重复验证。
- 没有修改 UnrealSharp 插件。新增的 UClass（`APal5Driver`）只需一次原生 Editor 构建刷新 UHT，再走既有 `ModulePublisher Editor all`。

## 2. 工程结构

| 路径 | 作用 |
|---|---|
| `Script/Pal5.Core` | 纯数据/逻辑层：VFS、GBK、role/script/MapInfo 索引、`.mp/.alp/.nod/.env/.ctr/.uvlist`、Lua 主机层、演员模型 |
| `Script/Pal5.Frontend` | UE 适配：`APal5Driver`、地形/物件/角色/对白/淡入淡出 |
| `Script/Pal5.Cli` | 无 UE 的探针：`info`、`map`、`story`、`model`、`actor`、`anim`、`texture`、`scan`、`props` |
| `Script/Tools/make_pal5_materials.py` | 生成 `/Game/PAL5/Materials/M_Pal5*`（当前 unlit 基线） |
| `Script/GameHost/Resources/Games.json` | 新增 `pal5` 条目 |
| `Script/Pal5.Frontend/Layouts/` | `Pal5Dialog.json`、`Pal5Fade.json` |

## 3. Lua 虚拟机决策

- 2026-12-13 起使用 **Lua-CSharp 0.5.8**（纯 C#、Lua 5.2 语义）。`Pal5.Core` 通过 NuGet 引用 `LuaCSharp`，CLI 与 UE 共用 `Pal5LuaDirector`。
- 没有原生 Lua、没有 C/C++ 桥接；host API 全部是 C# 回调，符合 UnrealSharp 的托管模型。
- 脚本普查（2721 个 `.lua`）：
  - Lua-CSharp 与 MoonSharp 均可解析相同的 2716 个文件；4 个是原版本身语法残缺的脚本（`battle_aie09`、`qingmuzhongnian`、`Out_yingxiongshanzhuang_kefang2`、`yingxiongshanzhuang_bossnpc`），1 个 `skill/skill137.lua` 是 SDFA 加密文件。
  - `arg`、`setfenv/getfenv`、`table.getn/setn`、`string.gfind`、`math.mod`、`gcinfo`、`loadstring`、`...`、`goto` 均未使用。
- 协程语义：`global.Wait`、`WaitFor*`、`ui.Dialog` 都放在 Lua harness 里用 `coroutine.yield`，不跨 C# 回调 yield；`Include/CallScript` 也是 Lua harness + `__pal5_load` 宿主函数。
- 每次 Update 最多恢复一次 Lua 协程。宿主回调同步完成，等待时间随游戏时钟推进。禁止从后台线程恢复剧情。仅开放基础函数、表、字符串、数学和协程库，移除文件加载等入口。脚本按 ID 从 VFS 读取并用 GBK 解码。
- 切换剧情或退出时，已挂起的 Lua 线程仍有调用栈，Lua-CSharp 0.5.8 不允许直接 Dispose。丢弃其引用交给托管 GC，避免恢复并执行旧剧情。退出时释放主状态并退订视频回调。
- 第一幕回归命令为 `dotnet run --project Script/Pal5.Cli -c Release --no-launch-profile -- story`。预期地图 14、flag 5001 为 2。迁移时额外用独立脚本按 Pal5StoryFlow 顺序对比两版，共 189 段、5351 次对白、41503 次恢复，逐段检查点与控制台输出一致。Steam 索引的 7097（m026_back.lua）缺文件，两个测试都显式跳过了该条目，游戏逻辑未增加跳过规则。

## 4. 已移植的数据格式

| 格式 | 位置 | 结论 |
|---|---|---|
| `role_0N.bin` | `Pal5RoleIndex` | 3350 个资产；v105 头部有 4 个 u32 padding；item = id + 17 u32 + 3 f32 + 4 个 GBK NUL 字符串。动画绑定 = role bin 中 `.anm\0` + LE32 id（2891 条） |
| `scriptlist.ini` | `Pal5ScriptIndex` | 4434 条；`[section]` → `script/<section>/<name>.lua`，入口函数 = 文件名 |
| `MapInfo.ini` | `Pal5MapCatalog` | 159 张地图；`ID`→`Name`，太阳方向来自 `sunX/Y/Z` 相对 `MidMapArray` 中心 |
| `.mp` | `Pal5TerrainFile` | GameBox 0x0001e240 + zlib；按 320 对齐 bbox 扫描 patch；每 patch 17×17 高度/法线、4 槽 palette、逐顶点 layer、base id、footer 4 层 id |
| `.alp` | `Pal5AlpFile` | 256 项表（2–3 项损坏，按物理连续性恢复）；LZO1X → 64×64 四通道权重；slot 映射 `b2,b1,b0,b3` |
| `.nod` | `Pal5NodFile` | GameBox；100 字节名字 + pos/scale/rot + id/assetId + AABB；块坐标即绝对世界坐标 |
| `.env` | `Pal5EnvFile` | ambient/sun、雾色、`fog_param_a/b`、SkyBoxID（role asset id） |
| `uvlist.tb` | `Pal5UvList` | 尾部 12 字节索引表**不是按 id 全局有序**（OpenPAL3 只取到最后 10 条）；改为按“id 合理 + 记录范围在本条之前”回退，恢复 **3315** 条；`{t<id>}` 绑定 `entries[id-1]` |
| DFF/ANM | 复用 `Pal4.Core.Formats` + `Pal5ActorModel` | PAL5 atomic 没有 `0x1f` renderable 扩展（flags=0x05），不能按 PAL4 规则过滤 |

## 5. 关键修复与结论

1. **角色不能应用 atomic frame 变换**  
   PAL5 角色 DFF 的 atomic 往往挂在 `frame=7` 等骨骼 frame 上；该 frame 带 90° 旋转。蒙皮顶点本来就在 model space，skin 矩阵已包含 bind pose。把 `frameTransform` 再乘到 skinned 顶点上会把角色旋转/平移成横躺。现在只对未蒙皮 atomic 应用 frame 变换。
2. **DFF atomic 过滤**  
   PAL4 用 `atomic.Extensions` 里的 `0x1f` 判断可渲染；PAL5 的 atomic extensions 为空，必须改为“有三角形 + 有 UV”判断，否则场景只剩地形。
3. **曝光**  
   `UCameraComponent` 必须像 PAL4 一样关闭物理相机曝光：
   `Override_AutoExposureApplyPhysicalCameraExposure=true; ApplyPhysicalCameraExposure=false;`
   并设置 Manual 测光、`ExposureCompensation=0`、Highlight/ShadowContrast=1、Vignette=0。缺这一组时，UI 正常但 3D 画面只有 0–12/255。
4. **对白 UI**  
   `URuntimeJsonWidget` 在 `AddToViewport` 后第一帧前 `TryGetElementViewportRect` 会是 0；布局本身没问题。用 `TakeScreenshotUI`（`SHOT SHOWUI`）才能截到 UMG；`HighResShot` 不含 Slate。
5. **第一幕的镜头和过场**  
   静态相机/lerp/淡入淡出/对白/宽屏/角色移动与动画都可用；`camera.ChangeCameraPath` 仍是 stub（与 OpenPAL3 相同），所以 `map.Change(1,14)` 后的山道镜头会停留在上一个静态机位。
6. **对白颜色标记**  
   原版用字面量 `cff9900|...r|`（不是 0x01/0x02 控制字符）。`CleanDialogMarkup` 现在同时剥两种形式，避免对白里露出 `...`。
7. **音频与 CG**  
   - BGM/SFX 已接 `UPal3AudioHelper.PlayAudio`：`Music/*.mp3|wav` 与 `Sound/*.wav`；第一幕实测 BGM id=2（2,092,336 字节，handle=1）、鸟叫 4007/4101。
   - CG 播放已实测：`PAL5_PLAY_CG=1` 时 `Movie/0.bik`（141,880,696 字节）经 `RuntimeBinkConversion` 转成 21 MB `Saved/Movies/PAL5/0.mp4`（约 14 秒），`RuntimeBinkVideoWidget` 正常播放（`Pal5CG/movie-016s.png` 为锁妖塔/闪电画面）。默认仍不播，`PAL5_PLAY_CG=1` 启用；缓存后秒开。
   - CG 两个坑已修：`RuntimeBinkConversion` 要求输入名以 `.staged.bik` 结尾（原先只用 `.bik` 会返回 null）；全屏 fade 的 z-order 必须低于视频（125），否则 `NewGame` 的 `effect.FadeOut` 会把视频盖成全黑（fade 从 160 改为 120）。

## 5.1 剧情链与新增剧情指令（2026-12-11 追加）

- 新增 `Pal5PathFile`：解析 `Map/<map>/PathFile.pth`（count + 命名点列 + type + 4 个尾部 float），`m001_4` 等地图的 `camera.ChangeCameraPath` 先用首点做稳定取景 fallback（时序未逆向，未猜动画速度）。
- `Pal5ScriptContext` 新增剧情指令：`npc.CreateFloat/DashTo/Stop/AddRefItem/RemoveRefItem`、`camera.ChangeCameraBindNpc/SetBindNpcOffset/ChangeCameraFixDegree`、`effect.FadeInWhite/FadeOutWhite`、`ui.Dialog_t/Popo/FinishQuest`、`global.SetMotionSpeed`、`player.Add/GetWeaponModelID`。
- `battle` 命名空间注册为惰性表（no-op），跳过战斗；`Pal5LuaDirector.StartScript` 可在保留上下文的情况下启动下一段剧情。
- `APal5Driver` 的 story-only 续接已通用化：主脚本结束后优先取 `7000 + flag5001`（mainline 过滤）；若该 id 已执行/不存在，则按**脚本名的 chapter/part 顺序**找下一段（不是 id+1，因为 m014 在 154xx、m027 在 753x），并为下一段的 gate flag（如 5002/8000）补值。进度保持**单调 chapter 顺序**：m014_1 会把 5001 重置为 28 做回忆，驱动不会因此回头重播 m007_2_a。`PAL5_AUTO_STORY=0` 可关闭。
- `ui.DialogChoose` 自动选第一项并把选项 flag 置 1；跳过战斗/商店的取舍不变，不是原版流程的完整复刻。
- 新增 `npc.SetAnimSpeed/TurnToPlayer/GetAt/GetCurrentID/SetRot/SetAppear/StopSE/SetSEVisible/CreateScaledSE`、`player.MoveTo/MoveBackTo/GetPos/SetAtPos`、`global.PlaySoundLoop/WaitForPlayerPos/WaitForNpcDisappear`、`effect.Clear/Heat/BlackWhite/Sepia` 等剧情相关 host；`battle.*` 为静默 no-op，不再刷 unimplemented 日志。
- 实测快进（`Saved/Review/pal5_story_skip.py`，`skip` 命令按 1/30s 模拟、无真实等待）：flag 9→15、15→20、20→26、26→32 连续推进，覆盖 map 5/7/11/14/20/24/25/33/43/52/65/101/102；到 flag32（第八章）时剧情相关 unimplemented 为 0。
- 第三十六章出现 `player.GetLevel`（返回等级，当前固定 1，只影响提示/条件）；结局 `global.Restart` 为 no-op。
- 到达判定：`WaitForNpcPos` 的容差从 1 世界单位放宽到 4。m026_2 里 `RunTo(53,3338,2237)` 后等待 `(3341,2237)`，原版容差显然大于 3；1 单位容差会让 NPC 停在 3338 时永久卡住（`[PAL5] wait npc` 诊断可见）。
- 原版矩阵确认 `npc.SetAtPos(handle,x,z)` 保持站位并朝向目标点，`npc.SetPos` 才改变位置。详见[角色与竹筐核查](PAL5_RETAIL_REFERENCE.md#actors)；`npc.CreateSE(handle,id)` 仅请求附着特效，未实现的效果暂时跳过，不能删除角色；`npc.SetAppear(handle,2)` 也要满足 `WaitForNpcDisappear`（m014_5 否则永久卡住）；`player.SetAtPos` 为朝向别名。`WaitForNpcDisappear` 现在判定“不存在 / 不可见 / Appear==2”。
- 顺序续接实测：`m013_6_e(flag51) → m013_leave → m014_1(15423) → m014_1_a/b(15458/15459) → m014_2/3(15424/15425) → m014_4/5(15426/15427)`，map 103/38/73/59/12，未再回头重播第七章；m014_5 的 `npc.SetAppear(51,2) + WaitForNpcDisappear(51)` 已能通过（flag55，唐雨柔离开队伍）。
- 分支取舍：`m013_6_a..e` 是互斥的同伴分支，当前 story-only 会按顺序全部播放（a/b/c 各自 gate 5005/5006/5007==0，d 是 5004 选项、e 是后续）；这保证能拿到 d/e 的 flag51，但不是原版只播一支的行为，后续需要按选择解析分支。
- 头像表修正：npcdata 里 `小蛮(3)->模型4`、`龙幽(4)->模型8`，原映射 4→bq-l@/8→bq-m@ 会显示错人；改为 `4→bq-m@`、`8→bq-l1@`，并确认 `bq-l@` 前两行是姜云凡、`bq-l1@` 是龙幽、`bq-m@` 是小蛮（`Pal5Story-jump7026portrait/028s.png` 小蛮头像正确）。
- 纹理路径兜底：零售模型存在目录拼写不一致（`Model/MonsterP5/boss/morongfuren` → `Texture/MonsterP5/boss/murongfuren`），导致慕容夫人等角色全白。`LoadTexture` 在规则候选失败后按 `Texture/**/*.dds` 的 basename 建一次大小写不敏感索引兜底；map102 复验无 `texture missing`，白色剪影消失（`Pal5Story-skip33/done01.png`）。

## 6. 第一幕运行数据（实测）

- 地图 24 `kuangfengzhai`：1 个 terrain block、246 patches、423 个 nod、401 个可索引资产；terrain 245 sections、object 746 sections、447 张纹理；场景构建约 2 秒。
- 地图 14 `kuangfengshanlu`：2 个 block、510 patches、592 个 nod。
- Headless 第一幕：`resumes=461 yields=460 dialogs=27`，终态 `map=14`、`flag 5001=2`、`quest=501`、22 NPC、1 player。
- UE 第一幕：`npcs=24`（含玩家/NPC），对白面板显示“方采薇 / 呜——”与头像，镜头从村口俯视推轨到抓鸟特写；最新全流程证据在 `Saved/Review/Pal5Dialog-final/`（27 张对白/场景截图，`TakeScreenshotUI` 含 UMG），最终 `scene=kuangfengshanlu map=14`、`flag5001=2`、`finished=True`。
- BGM/音效实测：`music id=2 type=mp3 bytes=2092336 handle=1`、`sound id=4007 bytes=434744`、`sound id=4101 bytes=1937320`。
- PAL4 回归：更新 UnrealSharp 运行时后重新启动 PAL4，标题菜单 `ZJM.bsp` + BGM `p01-1`、Q06H 存档加载、GOB/角色动画/BGM `p03` 均正常（`Saved/Review/Pal4Xuanxiao-regress/`）。
- 剧情链续接实测（story-only，跳过战斗/EVT）：`Pal5Story-chain2/` 已从 m001_1 自动进入 m001_2（flag3）、m001_3（map14，34 NPC，猴群）、m001_4（map101 `sn_kuangfengzhai`，31 NPC）；`m001_3`/`m001_4` 截图见 `140s.png`/`215s.png`。m001_4 有刻意的黑场和眨眼过渡。对白 51485–51494 必须保持可读，纯黑且看不到「继续」属于遮罩层级错误。
- 快进链路证据：`Pal5Story-skip5/`（flag5→9：m001_5 m001_6 m002_1 m002_2）、`Pal5Story-skip9/`（flag9→15：m002_3…m003_2，含 map25/5/102）、`Pal5Story-skip15/`（flag15→20：选项 5002、m003_4…m004_x，含 map11/20）、`Pal5Story-skip20/`（flag20→26：map65 仁杰山洞、小蛮加入）、`Pal5Story-skip26/`（flag26→28 及 7052-7060：map43/101/33）、`Pal5Story-skip28/`（flag28→32：map25/33/24/5）、`Pal5Story-skip32/`（flag32→36：map6/102/20/11，获得黑王羽毛/失去玉佩）、`Pal5Story-skip36/`（flag36→40：map31/34 开封）、`Pal5Story-skip40/`（flag40→46：map12/16/34，合击技）、`Pal5Story-skip46/`（flag46→50：map15/108/59）、`Pal5Story-skip50/`（flag50→53：m013 分支/离开 + m014_1..3，map16/25/38/59/73/103）、`Pal5Story-skip54/`（m014_5→55）、`Pal5Story-skip55/`（flag55→60：map12/47 蜀山）、`Pal5Story-skip60/`（flag60→65：m016_1…m016_3_1）、`Pal5Story-skip65/`（flag65→71：m016_3_2…m017_3，map8/21/24，龙幽归队、半个时辰后）、`Pal5Story-skip71/`（flag71→78：m017_4…m017_6，map28/22 霹雳荒原）、`Pal5Story-skip121/`（flag121→125：m026_2…m026 结尾，map5/26/35/52，龙幽/小蛮离队归队）、`Pal5Story-skip125/`（flag125→150，30 段：m027_1…m031_4，map13/15/23/24/43/44/46 等，魔教/失回光草等，100+ NPC）、`Pal5Story-skip150/`（flag150→171，30 段：m031_5…m036_2，map31/34/45/47/72/104/109 等，开阳宫/神农鼎）、`Pal5Story-skip171/`（flag171→177：m036_3…结局，map29/41/50 + battlemap_SYTBoss/jiantai2，所有修为全满）、`Pal5Story-skip33/`（慕容夫人纹理修复复验）。`done01..05.png` 为每段结束帧。
- 相机：`camera.ChangeCameraStaticToNpc(x,y,z,handle)` 已按 4 参数实现；`ChangeCameraStaticEye(x,y,z)` 保留当前 look；`ChangeCameraFixDegree(yaw,height,distance)` 改为绕队长定位（此前误当 FOV）。`Pal5MapResolver` 用“镜头眼高与地形高度差”为无显式 `map.Change` 的主线脚本选图，且当前地图高度合理时不切换。
- `PathFile.pth` 已解析：map14 24 条、map24 8 条轨道；当前只用首点做取景 fallback，时序未猜。
- **全屏滤镜/宽银幕遮罩**：`effect.SetFilterTexture(id,0)` 已接。PAL5 的 `Texture/UI/UIP5/7003-7010` 是 32 位 TGA/DDS 的 **alpha letterbox mask**（上下不透明、中间透明）；`Pal5Tga` 解码 TGA，`Pal5GameData.LoadOverlayImage` 统一成 RGBA，frontend 把 RGB 置黑、保留 alpha，作为 z=90 的全屏 image 叠在 3D 上（对话框 z=100 仍在其上）。`7005@.dds` 512×512 对称上下黑边已实测（`Pal5Filter-7005/on.png`）；`7003.tga` 1024×768 非对称遮罩也通过 TGA 解码（`Pal5Filter-7003/on.png`）。`SetWideScreen` 本身仍只记录状态，没有额外黑边。
- **对白语音**：`Sound/speech/<stringId>.wav`（5863 条、约 2.5 GiB）按 `ui.Dialog` 的 stringId 播放；实测 `voice id=51583 duration=0.55`、`id=51584 duration=4.82`。自动推进模式下 `VoiceHoldSeconds` 参与 hold，避免 0.8s 自动跳行把长语音截断；手动点击仍会 `StopVoice`。语音只做 2D 播放。

## 7. 当前缺口（按优先级）

1. **音频**：BGM/音效/循环环境音/对白语音已接（`Pal5AudioPlayback`）；`PlayMusic` 使用脚本音量（0–100，`-1` 现在会真正停止），`MusicFadeIn/Out` 用 `SetAudioVolume` 逐帧渐变，`PlaySoundLoop` 循环播放，`UiDialog` 按 stringId 播 voice 并用 WAV 时长控制自动推进。仍是 2D 声源，没有 `CreateSE` 的 3D 距离衰减/声像。
2. **开场 CG**：已实测转换+播放（136 MiB → 21 MB MP4），默认跳过；`PAL5_PLAY_CG=1` 启用，缓存命中后秒开。
3. **相机路径**：`PathFile.pth` 已定位（头 + `path1/camera1` 点列），但采样/时长规则未验证，暂不猜。
4. **滤镜语义**：`SetFilterTexture` 已按 letterbox mask 实现；但 7003/7004 的上下边不对称，是否应保持 4:3 宽高比（而不是拉伸到 16:9）仍需原版抓帧对比。`2598` 等 id 在 UI 目录没有文件，当前会记 `filter missing` 并忽略。
5. **点光源**：`player.AddPointLight/SetPointLightFlash`、`map.SetAmbColor/SetDirColor/EnablePreLight/ChangeFog/SetGrassColor` 目前注册为 no-op（避免 unimplemented 日志），m017_2 霹雳荒原的闪电/点光和 m021_6 的洞内灯光还没有实际光照效果。
6. **草地** 原版阴影图受光仍需对照。当前实例布局与光照依据见 [原版数据对照](PAL5_RETAIL_REFERENCE.md)。
5. **树叶卡**：已按 `uvlist.tb`（3315 条）生成 DFF 无 UV 的 leaf quad（`{t<id>}{s<pct>}`），场景 object sections 从 746 增至 768；更细的 `[W]` 风摆/碰撞 curtain 仍未做。
6. **材质**：lit 基线已落地（DefaultLit + 环境光 0.45，`PAL5_LIT=0` 可回退 unlit）；A/B 证据 `Pal5Story-jump7006lit2/`（map7 户外）与 `Pal5Story-jump7026lit/`（map52 洞穴）。PAL5 原始还有 `_N.dds` 法线、逐材质 specular/反射；当前 roughness=0.9、specular=0.1 是近似。
8. **对白头像/选项/任务提示**：头像已接 `bq-l@/bq-t@/bq-m@/bq-2NPC2@/bq-2NPC8@`，5 列 × 4 行表情 UV；`DialogChoose` 自动选第一项（无 UI），任务提示 `ShowHelpDlg/Popo_Auto` 部分为 no-op。
9. **玩家控制/地图切换后的 gameplay**：第一幕结束后 `player.Control(1)` 只是状态，尚无移动/碰撞/交互。
10. **SDFA 脚本**：仅 `skill137.lua` 一个加密文件；OpenPAL3 的 SDFA 解密器尚未移植，第一幕不需要。

## 7.1 UnrealSharp 与 UE 5.9 绑定

切换引擎版本后，原生模块、引擎托管程序集、生成的 Glue 和业务程序集需要匹配。旧绑定对已移出 `UGameplayStatics` 反射表的 Cascade 函数做参数查询，曾导致启动断言。

1. 关闭占用本工程的 Editor，等其他 UAT 完成。需要强制全量导出时，将对应目标的 `GlueGeneratorTimestamp` 移至备份目录。Win64 Editor 的标记位于 `Plugins/UnrealSharp/Intermediate/Build/Win64/UnrealEditor/Inc/UnrealSharpCore/UHT/`。
2. 按下一节的原生构建命令加 `-ForceHeaderGeneration`，确认日志出现 `Re-exporting all bindings` 和引擎绑定重建成功。
3. 执行 `ModulePublisher Editor all`，验证启动清单、进入游戏、退出并重新进入。保留 `Bind_UFunction` 对无效函数的断言。

## 8. 复现命令

```powershell
# 数据探针
dotnet run --project Script/Pal5.Cli -- info
dotnet run --project Script/Pal5.Cli -- map 24
dotnet run --project Script/Pal5.Cli -- actor 1 201
dotnet run --project Script/Pal5.Cli -- story

# 生成材质（UE 编辑器 commandlet）
UnrealEditor-Cmd.exe SharpDemo.uproject -run=pythonscript `
  -script=D:/UEProject/SharpDemo/Script/Tools/make_pal5_materials.py -unattended -nopause -nosplash

# 刷新绑定 + 发布托管（新增 UClass 后必须先跑一次原生 Editor 构建）
D:/Code/UE5/Engine/Build/BatchFiles/Build.bat SharpDemoEditor Win64 Development `
  -project=D:/UEProject/SharpDemo/SharpDemo.uproject -WaitMutex
dotnet run --project tools/ManagedModules/ModulePublisher.csproj -- Editor all --engine-root D:/Code/UE5

# 第一幕自动截图（GameHost 选 pal5）
python Saved/Review/pal5_dialog_probe.py full 30
```

环境变量：

- `PAL5_DATA`：PAL5 安装目录（默认取 `Saved/GameHost/GamePaths.ini` 的 `pal5` 或本机 Steam 路径）。
- `PAL5_DISABLE_FADE=1`：关闭全屏淡入淡出 widget（调试）。
- `PAL5_PAL4_MATERIALS=1`：强制用 PAL4 材质（A/B）。
- `PAL5_DISABLE_FOG/SKY/LIGHTS=1`：逐项关闭场景效果。
- `PAL5_AUTO_DIALOG=1` / `PAL5_AUTO_DIALOG_SECONDS=n`：自动推进对白（自动化）。
- `PAL5_PLAY_CG=1`：播放开场 Bink CG（首次会转换 136 MiB -> MP4，耗时较长）。
- `PAL5_CULL_DISTANCE=n`：NOD 物件距离裁剪（默认 20000）。

## 8.1 第三方依赖

- **Lua-CSharp**（MIT）由 NuGet 还原。发布产物需包含 `Lua.dll` 和 `Lua.Annotations.dll`。
- PAL5 的 RenderWare DFF/ANM/DDS 读取复用 `Pal4.Core/Formats` 的源码链接（编译进 `Pal5.Core`），因此两个程序集里存在同名 `Pal4.Core.Formats.*` 类型；当前运行/加载正常，但后续若做跨程序集反射或类型身份比较，建议抽成独立 `Rw.Core`。

## 9. 后续 TODO（2026-12-11 记录）

优先级从高到低：

1. **脚本 API 覆盖**：剧情相关 host 已从 73 个扩到 100+；第一至第三章快进实测只剩 `player.SetAtPos`（已补），`battle.*` 静默跳过。后续章节仍可能有战斗/商店/系统类调用，在跑到对应章前用 `pal5_story_skip.py` 扫描并补齐；`DialogChoose` 只自动选第一项，尚无选项 UI。
2. **剧情后 gameplay**：`player.Control(1)` 之后没有移动/碰撞/交互；没有 EVT（`<map>.evt`）触发器、NPC 巡逻/随机对话/战斗触发，第一幕结束即停在原地。
3. **游戏系统**：战斗、存档/读档、菜单、道具/技能/装备/商店/任务都没有实现；PAL5 存档格式也尚未逆向。
4. **场景/渲染保真**：`.ctr` 草地（当前只有地形贴图 + NOD 草簇）、`PathFile.pth` 相机路径（当前 stub）、PAL5 特效/粒子（`Particle.tb`/`Prt.bin` 等未接）、lit + `_N.dds` 法线材质（当前全 unlit）。
5. **音频/CG 收尾**：BGM/SFX 可用，但音量/淡入淡出/3D 声源/语音未精调；Bink CG 播放类已实现但默认跳过，需在干净机器验证 136 MiB 转换与播放。
6. **Android** 需装机验证 Lua-CSharp 在 Mono 下的剧情、退出与性能。

## 10. 验证边界

- 本文的“跑通”指脚本执行、场景/角色/对白/镜头可见，不等于与原版逐帧视觉一致。
- 未做音频、CG、草地、法线光照、相机路径、战斗、存档、菜单的对比验证。
- `PathFile.pth` 与 `uvlist.tb` 的完整语义仍需更多原版抓帧/trace 证据；当前不基于猜测改这些数据。

## 11. Android 打包与设备（2026-12-11 追加）

- 打包命令：`BuildAndroid.bat Development`；产物 `Binaries/Android/SharpDemo-arm64.apk` + `Saved/StagedBuilds/Android.obb`（约 247MB + 115MB）。
- 启动器布局：`GameLauncher.json` 改为 2 列网格（`columns=2`，`fullRowGames=["pal4","pal5"]`）——pal3/问情篇第一行，pal4、pal5 各独占一行；面板 960×700，滚动区 892×360，为后续游戏留空间。pal3a 标题简写为「问情篇」。
- UFS staging：`Config/DefaultGame.ini` 除了 Pal3/Pal4 Layouts，必须加
  `+DirectoriesToAlwaysStageAsUFS=(Path="../Script/Pal5.Frontend/Layouts")`，否则 PAL5 对白/淡入淡出/滤镜 JSON 不进包；GameHost Resources 目录已包含 `Games.json`。
- PAL5 数据：手机 `/sdcard/Download/PAL5` 全量约 7.4GB（Config/Map/Model/Texture/Sound/Music/Movie/script/UI/flash）；`GamePaths.ini` 加 `[pal5] DataPath=/sdcard/Download/PAL5`。
- **历史问题（旧 MoonSharp 的 Android 黑屏）**：`new Script(CoreModules.Preset_Complete)` 会初始化 IO 模块，`Console.OpenStandardInput()` 在 Android 抛 `PlatformNotSupportedException`。改为 `CoreModules.Preset_SoftSandbox` 后，headless 第一幕回归 `396 resumes / 27 dialogs / flag5001=2`。
- 用 UAT `-SkipCook -Pak -Stage` 重打 OBB 时，`BuildAndroid.bat` 的 Mono BCL staging 步骤不会执行；必须手动复制
  `Plugins/UnrealSharp/Source/ThirdParty/DotNetRuntimeSDK/Mono/Android/arm64/runtime/*.dll|pdb` 到 `Content/Managed/Android`，否则启动报 `Mono runtime files are missing`。
- MIUI 会拦截 `adb shell input tap`（`INJECT_EVENTS`），启动器“开始游戏”步骤只能人工点按；设备验证时避免在用户使用手机期间安装/启动。

> 以下为分阶段实验记录。地形、植被和水体的当前实现与验证结论见 [原版数据对照](PAL5_RETAIL_REFERENCE.md)。

## 12. 环境表现第一轮（2026-12-11 追加）

- 解析 `MapInfo.ini` 的 `PreLit/DLit/Ambient/HDRExp/HDRBright/UseFog/VolumeFog/SkyRot/VisLenScale`（`Pal5MapInfo` 可选字段，`Pal5Scene.Info` 暴露）。
- 材质 ambient：`0.15 + 0.55 * max(env.Ambient 亮度, MapInfo.Ambient)`，写入 lit 材质的 `Ambient` 标量；方向光强度 `3 + 4*DLit`（限幅）。
- 增加一盏**无阴影反向补光**（`_fill`），强度 `0.35 + 1.25*envAmbient`，颜色取 `.env` ambient；方向光 `SourceAngle=2.5°` 柔化阴影。A/B 见 `Pal5Story-jump7006fill/`、`Pal5Story-jump7006soft/`。
- `.ctr` 草地第一版：新增 `Pal5CtrFile`（zlib + depth-5 quadtree，leaf 8×8 density，tile 160，16×16 cell group/20 单位格），`Pal5MapBlock.Ctr` 加载；`Pal5TerrainTexture.Bake` 在 4 层地形烘焙后按 `density/7*0.75` 混合 `Cl###` 草纹理。map7 首块 1024 leaves、map24 460 leaves；已验证会进入烘焙（`[PAL5] ctr grass patch ... texels=16384`），视觉强度仍是第一版近似。
- 已知未做：`UseFog/VolumeFog` 的精确体积雾、HDR 曝光/泛光、天气/点光、EFT/SE 粒子、水面 UV；`.ctr` 的 tex1/多层/密度语义还需原版抓帧校准。


## 13. UI 模块第一版（2026-12-11 追加）

- **标题菜单** `Pal5TitleMenu`：按 `UI/StartMenuDlg1280.xml` 的按钮坐标缩放布局（新开始 698、旧回忆 773、前尘忆梦 850、关于 1004、退出 1082；y=455，槽位 128×512）。原版 banner 图在打包 UI atlas 里没有 loose 文件，第一版使用项目自己的深青/玉色按钮；原版槽位有 53px 重叠（128 宽、75 间距），JSON 按钮收窄到 72 并保持槽位中心，避免互相盖住。Enter/Space 或点击「新的开始」进入游戏，Esc 退出到启动器；`PAL5_AUTO_STORY=0` 时跳过标题（自动化/快进探针）。
- **HUD** `Pal5Hud`（z=101）：左上地图名 toast（`Config/Data/map.xml` 的 area 名称按 地图1..地图5 反查；map24=狂风寨），6 秒后淡出；右上「菜单」按钮供触屏打开暂停菜单。
- **对白/选项** 采用（结果标志位、说话人编号、问题文本、选项一、选项二、选项三），空的第三项不显示。选择后写回从 1 开始的序号，Lua 协程恢复运行。m005_2 写入 5003，m005_3 读取该标志位。
- **暂停/声音** `Pal5PauseMenu`（z=140）：继续游戏 / 声音设置 / 返回启动器 / 退出游戏；设置页音乐、语音音量 ±10%，`Pal5AudioPlayback.MusicGain/VoiceGain` 即时生效（语音在播时直接调音量）。Esc 或 HUD 菜单开关。
- 调试命令：`title-skip`、`pause`、`pause-settings`、`choice-demo`、`choice-pick <n>`；截图 `Saved/Review/Pal5UI/{title,scene_hud,choice,pause,pause_settings}.png`。
- 仍待做：Loading 屏、消息/确认框专用样式、标题/菜单原版 atlas 贴图（`NormalPic` 2721/2792/... 与 `button0N@.dds` 的 UV 映射未解）、存档/读档 UI。

## 14. 植被动画第一版（2026-12-11 追加）

- **`.ctr` 语义修正**：结合 OpenPAL3 的 clean-room RE，density `1` 是草 verge、`2` 是过渡、`5/7` 是裸路/石路；`Pal5TerrainTexture.ApplyGrass` 原 `density/7*0.75` 会把路刷绿，已改为 `1→0.62 / 2→0.28 / 其它→0.08`，并加 `PAL5_DISABLE_CTR=1` 关闭 overlay。
- **草叶网格**：`Pal5SceneView.BuildGrass` 遍历 `.ctr` 20 单位格，仅 `density==1`、hash 覆盖率 52% 且坡度不超过 28/20 单位的格子生成 1 个 tuft；每个 tuft 两条正交 quad（8 顶点/24 索引），根在 `Terrain.HeightAt` 上 +2 单位，高 28×(0.7~1.4)、半宽 11×(0.7~1.4)。程序化 128×128 草叶 alpha 贴图（18 根叶），材质复用 `M_Pal5MaskedLit`（two-sided masked）。
- **风摆**：`UpdateGrass` 以 30Hz 更新相机 4600 单位内的 section；`sin(time*1.5+phase)*30` 水平偏移，根顶点权重 0、叶尖 1（对应 `grass.vsh` 的 time/amplitude/sine + 底部锚定）。`PAL5_GRASS_BLADES=0` 关闭；日志 `[pal5] grass tick ...` 验证在跑。
- map24 首块在坡度过滤后 3095 tufts / 1 section；截图 `Saved/Review/Pal5GrassFinal|GrassFocus/`（绿色最终版）。
- 已知限制：草叶是 CPU 顶点更新（非 material WPO），密集区每帧上传约 2.5 万顶点；已按 20 单位坡度 >28 跳过陡坡，但岩石/NOD 交界仍可能冒草（尚未按 NOD 包围盒剔除）；草色/密度还需与原版抓帧校准。**离屏 `SHOT` 连续截图可能因后台视口节流返回同一帧（像素 diff 为空），动画以 `[pal5] grass tick` 与顶点 delta 日志验证，最终以真机/录屏复核为准。**


## 15. Loading / 原版菜单贴图 / 天气 / 水面（2026-12-11 追加）

- **Loading 屏** 分阶段构建地形、场景物件、草和收尾资源。每次更新最多处理 3 个地形 patch、6 个场景物件或 3 个植被 patch。植被阶段按贴图分组，每个网格最多 2,048 丛，上传后让出当前帧。加载背景图由 PAL5_LOADING_ART=1 开启。
- **原版菜单贴图**：StartMenu 的 `NormalPic` id 表在引擎私有数据中不可直接解，改为从 `Texture/UI/UIP5/button01..04@.dds` 的 16×4 张 128×512 cell 中取“完全点亮”的帧：`button01(1,1)`=故事初始、`button02(0,0)`=往事重现、`button02(8,2)`=仙剑起源、`button03(8,1)`=制作讯息、`button04(8,3)`=离开游戏。标题菜单改为 image+透明命中 button，保持原版 698/773/850/1004/1082、y455、128×512 的重叠扇面；DPI 补偿后 720p 下 scale≈1.06（设计单位）/物理 0.70。
- **天气** 支持雨、雪、落叶，按 map.Weather 的数量与速度参数更新。PAL5_WEATHER_COUNT 可显式覆盖粒子数。主线 m018_2 使用 196、25，m014_5 使用 230、45。
- **水面** 从 envinfo.env 读取独立水面。NOD 水流贴片按透明通道和专用纹理名识别，只有这些贴片进入滚动 UV 路径。
- 狂风寨的水车和点将台贴图走普通物件材质，全图有 1 个环境水面、0 个水流贴片。
- **验证边界**：`-game` 后台/离屏 `SHOT` 会复用最后一帧世界画面（草摆/雨雪/水 UV 的连续截图 diff 为空），加载屏与 UMG 变化能正常截到；世界动效需真机或录屏复核。加载屏截图 `Saved/Review/Pal5LoadingOnly/loading.png`（真实转场）与 `Saved/Review/Pal5UI/loading_test.png`（93% 测试态）；标题原版 banner 见 `Saved/Review/Pal5UI/title.png`。
- 注意：`ModulePublisher` 有时不复制 `PluginRegression*.dll`，Binaries/Managed 里旧 DLL 会导致启动 `PluginRegression fatal: type initializer for '<Module>'`；从 `Script/PluginRegression/bin/Debug/net10.0/` 手动覆盖即可（2026-12-11 已复现并修复）。


## 16. 原版 D3D9 渲染流程（apitrace 2026-12-11 追加）

- 工具：`D:\Toolspitrace-14.0-win32` 的 32 位 `d3d9.dll` wrapper；原版 `Pal5.exe` 直接启动会以代码 53 退出，需在游戏目录放 `steam_appid.txt=681830` 才能脱离 Steam 启动（已恢复/清理）。
- 抓帧：`Pal5.trace` 385MB / 44,826 frames（菜单场景，锁屏下窗口只有 128x720）；切片 `Saved/Review/Pal5Trace/menu_slice.trace`（frames 44000-44100）。
- 单帧 pass 结构（`apitrace dump` 统计）：

  | 顺序 | RenderTarget / viewport | Draw | 说明 |
  |---|---|---|---|
  | 1 | 2048×2048 | 1 | 清 TARGET+ZBUFFER(白)，阴影/深度 pass |
  | 2 | 6144×2048 | 1 | 大尺寸中间 RT（光照/静态图集类） |
  | 3 | 2048×2048 | 1 | 第二次阴影/深度 pass |
  | 4 | 6144×2048 | 1 | 第二次大 RT |
  | 5 | 主 RT 128×720 | 187 | 清黑 + 场景绘制（Z/Stencil） |
  | 6 | 64×360 ping-pong | 7×1 | Glow/HDR 降采样+模糊链 |
  | 7 | 主 RT 128×720 | 1 | Glow 合成 |
  | 8 | 512×512 ping-pong | 3×1 | 反射/折射类 RT |
  | 9 | 主 RT 128×720 | 1 | 反射/折射合成 |
  | 10 | 主 RT 128×720 | 3 | 清黑后 UI/叠加层 |
  | 11 | 32×180 | 1 | 清红(0x00FF0000)，HDR 亮度/眼睛适应 |
  | 12 | 主 RT 128×720 | 5 | 最终 composite/UI |

- `Config/option.ini` 原版设置：`HDR=1`、`Glow=1`、`Refraction=1`、`Reflection=4`、`NormalMap=1`、`ShadowQuality=3`、`ShadowMapLevel=2`、`PreLit=100`、`GrassDist=10`、`ParticleEffect=3`。
- **我们缺的**：
  1. 原版是 HDR + Glow + 动态眼睛适应（32×180 亮度 pass）；我们之前 `ToneCurveAmount=0`、`AEM_Manual`、Bloom=0，是线性平光输出。
  2. 原版有 512×512 反射/折射 RT（水面 `waterX2`）；我们只有 UV 滚动。
  3. 原版 `NormalMap=1`，资产有 147 个 `_NRM.dds`；我们只绑 diffuse，没有切线/法线材质。
  4. 原版 `PreLit=100` 与大量 building lightmap；我们地形/建筑仅用贴图×常量 ambient。
  5. 原版阴影/Glow/合成多 pass；我们用 UE 单方向光 + 基础后处理。
- 已落地的第一轮修正：`APal5Driver` 默认 `ToneCurveAmount=1`、`AEM_Histogram`、`BloomIntensity=0.7`、`BlueCorrection=0.6`，保留 `PAL5_HDR=0` 回退线性；对白 widget 改 `interactive=true` 并移到 z=110（之前 `false` 时按钮永远收不到触摸，这是“继续无反应”的根因）；草叶改 3 个交叉面、高度 46、覆盖率 78%。
- 仍待做：在未锁屏的桌面上加载原版存档抓 **gameplay** trace（当前 trace 是 3D 菜单背景），再按 gameplay 的 lightmap/normal/反射/粒子 pass 继续对齐。


## 17. 植被修正：grassPack 才是原版草卡（2026-12-11 追加）

- 关键发现：`.ctr` leaf 的 **Tex0 选择的是 `Texture/grass/grassPack*.dds`**（0→grassPack，1→grassPack02…15→grassPack16），不是 `Texture/TerrainTexture/cao###`。`grassPack` 是 1024×128 的图集，横向 8 个 128×128 草/花卡；`grass.vsh/psh` 采样 grassPack + lightMap × ambColor。
- 之前把 Tex0 当 terrain texture 用，导致地面被 cao 噪声纹理刷绿、草叶是自制造型 → “植被不对”。已修正：
  - `Pal5GameData.LoadGrassTexture(tex0)` 按编号加载 grassPack；
  - `BuildGrass` 按 Tex0 分组，每个 tuft 随机取 8 帧之一作为 UV，两个交叉面；
  - 关闭 `.ctr` 地形 overlay（仅 `PAL5_CTR_OVERLAY=1` 保留调试）；
  - map24：4715 tufts / 16 sections / 16 张 grassPack；截图 `Saved/Review/Pal5UI/scene_hud.png`（右下角可见原版草/白花）。
- HDR 第一轮效果已出：画面高光和阴影比之前有层次，仍然偏亮；后续按原版 32×180 亮度 pass 继续调曝光/对比。


## 18. 法线贴图第一版（2026-12-11 追加）

- 新增 `M_Pal5SurfaceLitNormal`（`Script/Tools/make_pal5_materials.py`）：Diffuse + NormalMap 参数、DefaultLit、Ambient 自发光，已生成 `Content/PAL5/Materials/M_Pal5SurfaceLitNormal.uasset`。
- `Pal5SceneView`：
  - 按 diffuse 名尝试 `_NRM` / `_N` companion（处理部分 DFF 纹理名带 `Texture/` 前缀的问题）；
  - 因 `CreateMippedTextureFromRgba` 固定按 sRGB 上传，先对法线 RGB 做 linear→sRGB 预编码，采样后还原线性法线；
  - 为对象三角面计算 MikkTSpace 风格的 tangent/bitangent（含 handedness），通过 `UpdateMeshSection` 的 tangents 参数上传；
  - 仅 opaque surface 走 normal 材质，masked/translucent 保持原材质避免 alpha 破坏。
- map24：object sections 768，纹理 555（+87 normal），PC 截图 `Saved/Review/Pal5SceneProbe/scene.png`；法线细节在水车木梁/岩石上可见。


## 19. Android PAL5 材质 cook 修复（2026-12-11 追加）

- 发现 `Config/DefaultGame.ini` 只 AlwaysCook `/Game/PAL3` 和 `/Game/PAL4/Materials`，**漏了 `/Game/PAL5/Materials`**。Android 包里 `M_Pal5*` 缺失，`Pal5SurfaceMaterial` 会回退到 PAL4 材质——这是 PC `-game` 和手机画面不一致的关键原因之一。
- 已加 `+DirectoriesToAlwaysCook=(Path="/Game/PAL5/Materials")`；新包 `Manifest_UFSFiles_Android.txt` 已确认 7 个 PAL5 材质（含 `M_Pal5SurfaceLitNormal`）进包。
- 法线材质与 tangents 已在 PC 验证：map24 object sections 768、纹理 555；新 Android 包的 pak 内 `Pal5.Frontend.dll` 54,476B。


## 20. 丁达尔/水体第一版（2026-12-11 追加）

- 原版 `LightScatter=1` + `Shader/lightScatter.psh`：80 次径向模糊的屏幕空间 god-ray（ScreenLightPos/Density/Weight/Decay/Exposure）。
- 我们用 UE 原生 **体积雾 + 方向光散射** 做等价：
  - 新增 C++ 辅助 `UPal3AssetHelper.ConfigureVolumetricFog/ConfigureVolumetricLight`（`Source/SharpDemo/Pal3AssetHelper.*`），因为 UnrealSharp 5.9 的 `UExponentialHeightFogComponent` 绑定缺少这些字段；
  - `ApplyFog` 开 `bEnableVolumetricFog`、Albedo(1,0.96,0.88)、Distance 9000、Extinction 1.5、Scattering 0.55；太阳 `VolumetricScatteringIntensity=3`、`bCastVolumetricShadow=true`；`PAL5_VOLUMETRIC_FOG=0` 可关。
- 水体：第一版曾给 `water/shui` section 降 alpha+tint，但 PAL5 大量水流片命名 `shui*`，会变成盖在水车上的蓝色平面，已回退为“author 的 translucent + UV 滚动”。仅显式包含 `water` 且不含 `shui` 的纹理使用新 `M_Pal5Water`（DefaultLit+Translucent+Panner 法线+高光）。PAL5 的 512×512 反射/折射/`waterX2` 波层仍未复刻。
- 截图：`Saved/Review/Pal5SceneProbe/scene.png`（体积雾/水面色调）。


## 21. 草的环境光近似（2026-12-11 追加）

- 原版 `grass.psh` 用 `grass * lightMap.r * ambColor`；我们没有 terrain lightMap UV，改为按草簇所在 **地形 normal · sun + env ambient** 计算亮度，按 grassPack 分组累计平均，写入 `M_Pal5MaskedLit` 的 `Ambient` 标量（每组一个材质实例）。
- 同时修正 `Pal5SurfaceMaterial`：masked lit 材质之前从未写入 `Ambient`，一直用默认 0.45；现在所有 `*Lit` 材质都按地图/组 ambient 设置。
- map24 草/花颜色自然，阴影侧的草略暗；截图 `Saved/Review/Pal5SceneProbe/scene.png`。


## 22. 水体材质与最终包（2026-12-11 追加）

- 新增 `M_Pal5Water`（DefaultLit + Translucent + `WaterTint`/`Opacity` + `NormalMap` Panner 0.03/0.015），由 `ZS_shishui01_n.dds` 提供水面法线；只有显式 `water` 且不含 `shui` 的纹理使用它，`shui*`/`pubu` 保持原版 translucent + UV 滚动，避免出现盖住水车的蓝色平面。
- 新包 Manifest 已含 `M_Pal5Water.uasset`；草的环境光分组、体积雾、法线、grassPack、PAL5 材质 cook 全部在包内。
- 仍未做：真正的 512×512 反射/折射（waterX2）、EFT/Prt 粒子、点光、3D 声源、HDR 精调。


## 23. 与原版同镜头对比 + 管线级修正（2026-12-11 深夜追加）

### 23.1 对比方法
- 原版：直接截取用户当前运行的 PAL5 窗口（1550x877 客户区），停在开场「方采薇 / 斗笠 / 飞鸟」镜头。
- 我们：`Saved/Review/pal5_scene_sequence.py` 启动 `UnrealEditor -game`，走同一段开场脚本，按 2s 间隔抓 24 帧，取同一相机位（`eye=4573,654,4459 look=4563,622,4553`）的帧对比。
- 原版该帧地面均值 `(58,66,27)`；修正前我们 `(196,181,132)`，明显过曝且偏灰。

### 23.2 原版材质着色器证据（游戏目录 `Shader/`，D3D9 汇编）
- `terra_sm4p.vsh`：`light = Ambient + DLit*lit(N·L)`，输出 `o1 = v4`（顶点色 RGB）+ N·L 到 alpha；点光累加到 `o2`。
- `terra1_sm4p.psh`：`tex = s0(v3)`，`light *= v0(顶点色)`，`light += v8(点光)`，最后 `tex*light` 并按高度雾 `lrp` 到雾色；`.alp` 权重图 `s1` 手动 3x3 双线性采样后 4 层加权。
- `grass.vsh`：`sin(param.x*0.159+0.5)` 风摆，顶点 `UV.z` 为摆幅、`UV.y<0.2` 为根；`grass.psh`：`grass * max(lightMap.r,0.2) * ambColor`（烘焙亮度取色，非实时太阳）。
- `normalmap_plit.vsh/psh`：模型 prelit = `max(v3.xyz, c7)` 顶点色，再乘实时 `Ambient + N·L` 与贴图（方采薇的 DFF 顶点色为白，故对她的影响为零）。
- `HDR/finalPass2.psh`：`exposure=fExposure/(lum+0.001)`；tonemap `0.5*x*(0.667x+1)/(x*(0.667x+1)+1)` 后叠加 bloom。
- `HDR/bright.psh`：亮部阈值 = `HDRBright`（kuangfengzhai 0.3），不是固定 1.0。
- `MapInfo.ini`：每图 `PreLit/DLit/Ambient/HDRExp/HDRBright`；kuangfengzhai `PreLit=0.3 Ambient=0.65 DLit=0.6 HDRExp=0.08`。

### 23.3 已实施修正
1. **宿主光照压制**：PAL5 复用 PAL3 的 `LV_Pal3` 世界，该关卡自带一盏 10 lux 太阳（之前从未被替换，PAL5 一直吃它的光）。`BeginSceneLoad` 里枚举 `ADirectionalLight/ASkyLight/AExponentialHeightFog/ASkyAtmosphere` 并压掉，`DisposeSession` 恢复默认值；再按 MapInfo 生成 PAL5 自己的太阳（强度 `π*DLit`）。
2. **固定曝光**：`AEM_Manual` + `EV = 0.5 + log2(HDRExp/0.08)`。实测 EV 扫值：-1→地面(24,24,7)，0→(42,48,17)，+1→(74,81,35)，**+0.5 ≈ (58,63,25)**，与原版 (58,66,27) 对齐。`PAL5_EXPOSURE_EV`/`exposure <ev>` 可覆盖。
3. **地形 splat**：新增 `M_Pal5TerrainSplat`（4 张 Layer 贴图 + `.alp` 权重图加权，权重 RGB 预编码 sRGB、A 保留线性），替换原先 512→128px 的 CPU 烘焙；层贴图 UV 改为世界空间 **1 次/320u patch**（UV0，跨 patch 连续；4× 会让不可平铺的贴图边缘形成 4.3m 网格块），权重图走 patch 0..1 的 UV1；`Pal5TerrainTexture.BuildSplat` 生成 64x64 权重图，`Pal5SurfaceMaterial.CreateTerrainSplat` 建 MID；`PAL5_TERRAIN_SPLAT=0` 可回退。
4. **草**：`.ctr` density 1/2 都生成草（开场该区域 density2 有 365 格、density1 只有 76 格，之前只认 1 所以几乎裸地）；density1 2 丛、density2 1 丛；`grassPack` 是 **4 列** 256 宽 clump（不是 8 列 128 宽），UV 改为 `frame/4`、宽高比按 `(width/4)/height`，高度降到 14u；`.ctr` leaf 的 **Tex0** 用于 density1（高草/香蒲），**Tex1** 用于 density2（细叶过渡草，grassPack14），已在 `Pal5CtrFile.Grid` 里同时保存。
5. **Bloom**：阈值 1.0 → 0.35（对齐 HDRBright），强度 0.7→0.6。
6. **雾**：`MapInfo UseFog=0` 时不再套用 `.env` 距离雾（kuangfengzhai 本身无雾）。

### 23.4 地面色块定位（2026-12-11/12 追加）
- 现象：lit splat 地面出现 2~3m 轴对齐明暗块。
- 隔离链：
  1. `viewmode unlit`（同一 splat 材质/相机）地面平滑 → 不是贴图/`.alp` 权重本身。
  2. 工程本来就 `r.DynamicGlobalIlluminationMethod=0`、`r.Shadow.Virtual.Enable=0` → 排除 Lumen/VSM。
  3. `PAL5_TERRAIN_SMOOTH_NORMALS=1` 高度场法线 A/B、`objshadow 0`（对象不投影）、`terrashadow 0`（地形不投影）后色块仍在。
  4. 宿主 PAL3 关卡 `AStaticMeshActor` 数量为 0；天空/草/地形创建时均已 `CastShadow=false`。
  5. `r.ShadowQuality 0` 后色块完全消失 → 与阴影相关，但投射者不是对象/地形/宿主静态网格。
- 权重贴图去 mip 试验无改善，已回退 mipped 版本。
- 结论：lit 下的大块明暗由“阴影 + `.alp` 层混合区域”共同放大；`.alp` 区域在 unlit 下就有（柔和），原版地面也有类似苔藓/泥土块。后续方向：逐个 primitive 复核 `CastShadow`（草/角色/天空）或加大 shadow bias/软化阴影，而不是改 splat。

### 23.5 待验证/剩余
- 本轮对比帧：`Saved/Review/Pal5Compare/Compare2/`（cutscene/ground_close/ground_mid）。
- 仍需：bloom/对比度微调、水面 512 反射折射、EFT/Prt 粒子、点光、3D 声源；Android 新包验证。


## 24. 草着色器对齐（2026-12-12 追加）

### 24.1 原版 grass.vsh / grass.psh 语义
- 顶点：`v1.xy` 是 clump 图集 UV，`v1.z` 是摆幅权重，`v1.y<0.2` 为草尖（摆动），其余为根固定；风 `sin(param.x*0.159+0.5)`，水平位移同时加在 x/z（斜向），幅度参数 `param.y`；`oT1=v2` 是 **lightMap UV**（第二套 UV）。
- 像素：`lightMap = tex(s1, v2)`；`light = max(lightMap.r, 0.2)`；`color = grassTex * light * ambColor`，`alpha = grassTex.a * alphaBooster`。**没有法线、没有实时光、没有 shadow map**——草完全靠烘焙亮度取色。

### 24.2 我们之前的偏差
- 用 `M_Pal5MaskedLit`：吃实时太阳 + 每组常量 ambient，没有 lightMap，草不跟地面明暗走；
- 摆幅写成 30 世界单位（约 1.6m），草会大幅甩动，且方向只有 X。

### 24.3 已实施
- 新增 `M_Pal5Grass`（Unlit + Masked + TwoSided）：`Diffuse * max(LightMap.r, 0.2) * AmbientColor`，`LightMap` 用 TexCoord(1)。
- 草网格 UV1 = block 内 `(x,z)/5120`；每个 block 生成一张 64x64 的“地面亮度图”（`Pal5TerrainTexture.BakeBlockLightMap`：4x4 texel/patch，采样 splat 颜色并做 `0.12 + 2.2*v` 增益），作为 LightMap 绑定；`AmbientColor` 取 `.env` Ambient。
- 摆幅改为 2.5u、斜向 `(sway,-sway,0)`、根部固定；`UpdateMeshSection` 同步上传 UV1；密度每格 2 丛、高度 12u（density2 用 Tex1 细叶草）。
- 颜色补偿：D3D9 在显示空间相乘、UE 走 sRGB→线性→tone curve 会压掉绿色中间调。实测草区 原版 (53,87,20) vs 我们 (51,68,22)；给草 ambient 乘 `(1.0,1.45,0.78)` 后 (50,81,19)，B 已对齐，G 仍差 ~7（高光被 ACES 类曲线去饱和，原版 p90 G=127 vs 我们 101）。
- 结构（2026-12-12）：之前每格固定 2 丛、抖动 ±8.5 限制在格内、交叉面固定 0°/90°、宽高绑定、按整格 UV 采样（clump 底部透明 padding 导致部分帧“浮”）。现改为 2-3 丛（density1）/1-2 丛（density2）、三档尺度 1.0/0.72/0.55、抖动整格（允许邻格交叠）、高度 0.6-1.5×、宽度独立 ±15%、每丛随机 yaw、按每帧最低不透明行 `FrameBottom` 对齐地面、density 边界 15% 混用另一种草型。map24 16,153 tufts/16 sections。
- 兜底：`M_Pal5Grass` 缺失时回退 `M_Pal5MaskedLit`。
- 验证帧：`Saved/Review/Pal5Compare/Compare2/cutscene.png`（GrassShader 探针）。



## 25. 草生成器静态 RE（0x6d4510，2026-12-12）

### 25.1 方法
- 从用户运行中的 Pal5.exe 只读 dump 35.7MB 内存镜像（`Saved/Review/Pal5Dump/Pal5Image.bin`，基址 0x400000；.text 已在内存解密），重建可加载 PE `Pal5Unpacked.exe`（section raw = RVA），用 IDA Professional 9.4 头less 反编译；0x6d4510 与 0x77bc20 均为有效 MSVC 函数。
- 结果文件：`grass_generator.c`（687 行）、`terrain_loader.c`、`callers.txt`（caller 0x76e0e0）。

### 25.2 关键语义（与我们的实现对照）
1. **每个实例 3 个 quad**：`384*count` 顶点缓冲 = 12 顶点/实例（32B/顶点），三个索引缓冲 36/24/12 字节 = 3/2/1 个 quad 的 LOD；生成时先写一个 quad，然后 `sub_6D8650(π/3)` 旋转 60° 再写两个。→ 我们原来 0°/90° 两个面，已改为 **yaw / yaw+60° / yaw+120°**。
2. **随机朝向**：`sub_6D8650(rand*2π)`，每个实例随机 yaw。
3. **UV1（lightMap）**：`u = (localX/320)*16/18 + 1/18`，即 320u patch 内 **16×16 格 + 1 texel 边框**、20u 一格、连续采样；每格颜色来自实例/地形的 4 字节颜色数组（`+4*cell+0..3`，见 25.3）。→ 我们已改为 **每 block 288×288 light atlas**（16×16 patch × 18 texel），UV1=(patch*18+cell+frac+1)/288。
4. **高度/宽度**：`height = rand * context[36] + rand`，宽度来自随机整数表；实例记录 44 字节（位置/UV/颜色/缩放）。
5. **颜色**：生成器读取每格 4 字节（RGBA）并写入顶点/光照数据；`max(lightMap.r,0.2)` 来自该数据（我们目前用地形 splat 颜色做代理）。
7. 实施验证（map24 16,153 tufts）：草区均值 原版 (53.2,87.3,19.9) vs 我们 (53.5,84.0,20.1)，已基本对齐；3 quad/60° 让侧面和俯视都更饱满。帧：`Saved/Review/Pal5Compare/compare_cutscene.png`。
6. 实例数量来自 map 对象 `+260` 的 44 字节记录 vector（`.ctr` 预处理产物），不是直接在生成器里从 density 推。

### 25.3 待办
- 解析 `.ctr` 的 per-cell 颜色（extra triangle 的 u32 color 或 4B/cell 数组），替换 splat 代理，得到原版精确的草亮度图案。
- GPU apitrace 需要独占运行（Pal5 单实例 mutex），用户原版进程在跑时无法再起第二个；需要用户关闭原版或改用注入方式。


## 26. 草堆连接感 + 地面光影（2026-12-12）

### 26.1 草堆为什么“孤立”
- 旧参数：每 20u 格 2-3 丛、抖动 ±8.5（限制在格内）、22% 格跳过、0°/90° 双面、卡片偏窄、高度 0.6-1.5×。
- 原版实例来自 `.ctr` 预处理 vector（44B/实例），每个实例 **3 个 60° quad**、随机 yaw；相邻实例的卡片大面积交叠，形成“大小草丛连一起”。
- 修正：density1 3-4 丛 / density2 2-3 丛、跳过率 8%、抖动整格（允许跨格）、变体尺度 1.0/0.8/0.65/0.5、卡片宽度 ×1.15、坡度过滤 40u；3 个 60° 面（RE 结论）。map24 33,711 tufts（原 16,153）。
- 风摆移到材质 **WPO**（顶点色 r=风力权重、g=相位），与 grass.vsh 一致，CPU 不再每帧重写 40 万顶点。

### 26.2 地面光影
- 原版有独立 `grass_shadow.vsh/psh`：草参与 shadow map。我们之前 `_grass.CastShadow=false`，地面缺少草的接触阴影/光斑。
- 已默认开启（`PAL5_GRASS_SHADOW=0` 可关），A/B 帧 `Saved/Review/Pal5Compare/Compare2/ground_grassshadow.png` vs `ground_lit.png` 能看到草下阴影。
- 另外解析了 `.mp` 每顶点颜色块（RGB10A2 解码均值 ~0.32,0.35,0.16，橄榄色），已加顶点色上传 + 材质 VertexColor 乘算，默认开启（`PAL5_TERRAIN_VCOLOR=0` 上传白色回退，`PAL5_VCOLOR_GAIN` 默认 2.5 把均值拉回 ~0.85）。A/B 帧 `Compare2/ground_grassshadow.png` 能看到地面烘焙明暗斑块。

### 26.3 GPU apitrace 尝试
- 关闭用户原版后可独占启动 traced 实例；但标题菜单对 `SendInput`/`PostMessage`/键盘注入均无响应（DirectInput 独占），无法自动点“初”进入首场景；trace 只含菜单，已删除，游戏目录已还原。机器装有 ViGEmBus，后续可用虚拟手柄 XInput 再试。


## 27. Lua 备份与 apitrace 首场景 trace（2026-12-12）

- PAL5 的脚本是散装 `script/`（2722 个文件，9.1MB），不是 script.pkg；已完整备份到 `Saved/Review/Pal5LuaBackup/Script`，后续可改 Lua 定点跳流程。
- 关闭原版后用 d3d9 wrapper + `TRACE_FILE` 重新启动，用户手动进入首场景，抓得 `Saved/Review/Pal5VegTrace/vegetation.trace`：1.24GB / 21,904 帧。
- 已确认：草地贴图按 **1024×128 DXT5** 创建（call 4995，grassPack 布局）；末帧是狂风寨寨门建筑，草 draw 需要从草可见帧继续找。
- trace 中模型每个 draw 的 c15..c250 是 **点光参数块**（4 float 颜色 + 位置/范围/强度），证实原版点光数组；对应我们尚未实现的 `player.AddPointLight`。
- 工具用法：`apitrace dump --grep="Present|CreateTexture|SetTexture" trace`、`--calls=a-b` 取单帧、`--blobs` 导出贴图/顶点数据、`dump-images --calls=...` 导帧图。


## 28. 草风摆精确参数、地形顶点色与地面阴影（2026-12-12）

### 28.1 草风摆（全部来自 trace 实测，非手感）
- trace 末段逐帧抽取：草 draw 的 `SetVertexShaderConstantF(4)` = `{angle, 2.0, junk, angle}`；草 draw 的 FVF = `XYZ|TEX2|TEXCOORDSIZE3(0)`、stride 32，与生成器 32B/顶点一致。
- `angle` 每逻辑 tick 增加 **0.00458 rad**（只出现 0.00458/0.00918/0 三种，是固定步进累加）；同期顶点常量 c15.z（秒）每帧 +0.023，1.278s 内 angle 增加 0.2844 → 62 步 ≈ **50 Hz 逻辑 tick** → **ω = 0.00458 × 50 ≈ 0.229 rad/s**（周期 ≈ 27.4 s）。
- `grass.vsh` 语义（汇编直读）：`sway = sin(angle) * v1.z * c4.y`，**只对 v1.y<0.2（叶尖）生效**，根部固定；偏移**同时加在 x 和 z 上且同号**（对角）；**没有**每丛相位。
- 每丛权重来自生成器 `sub_6D7C20(rand, 0.5, 1.0)` → uv0.z ∈ [0.5,1]。
- 实施：`Pal5SceneView` 顶点色 r=尖端权重(0.5~1)/根部 0，g 恒 0；`M_Pal5Grass` WPO 改为 `sin(Time*0.229) * VertexColor.r * 2.0`、`Append(sway, sway, 0)`。旧 1.5 rad/s、2.5u、(sway,-sway) 废弃。

### 28.2 地形顶点色（真值来自 trace 的 VB blob）
- 从 `IDirect3DVertexBuffer9::Lock`（call 11809774 起，SizeToLock=12716=289×44）导出原版地形 VB：`D3DFVF_XYZ|D3DFVF_NORMAL|D3DFVF_DIFFUSE|D3DFVF_TEX2`，44B/顶点 = pos12+normal12+**D3DCOLOR4**+uv0 8+uv1 8。
- 实测颜色为 ARGB8（alpha=255）：平地块全白 `0xFFFFFFFF`；有植被的块是绿色/暗色（如 `0xFF638556`）——**烘焙光/色偏**，不是实时算出来的。
- `.mp` 颜色块位置已确认（record+1458），但编码不是普通 ARGB：`0xBF800000`（float -1.0 哨兵）逐顶点精确对应 VB 白色（206/206），其余值与 VB 颜色一一对应但位打包方式未知；因此**放弃解码 .mp，直接从 trace VB 提取**。
- 已落地：`Script/Tools/pal5_terrain_light.py` 把 256 个 patch 的 289×RGB 写成 `Script/Pal5.Frontend/Data/Pal5TerrainLight.bin`（225KB，格式 `P5LC`，key = mapId+minX+minZ），作为 EmbeddedResource 打进 `Pal5.Frontend.dll`；`Pal5SceneView` 优先用该表（`PAL5_VCOLOR_GAIN` 默认 1.0），无表时才回退 .mp 解码。
- 验证：`-game` 日志 `terrain first patch ... bakedLight=256`；新帧与旧帧平均像素差 14.3（整体亮度均值不变 78/89/35），地面明暗图案已由原版数据驱动。
- 仍缺的“亮斑”：已 dump 该 draw 的 stage1 **512×512 DXT5**（CreateTexture call 16614247，整图上传 call 16614250 → blob 262144B，`Saved/Review/Pal5VegTrace/lightmap/blob_call16614251.bin`），解码后是**苔藓/碎石地面漫反射贴图**（均值 131/146/63，绿色），不是 lightmap。结论：原版地面明暗 = 4 层地形贴图混合（s1 的 4-tap 双线性采的是 `.alp` 权重图）+ 顶点烘焙色；我们两者都已具备（splat + 28.2 的 VB 色表），后续只需对齐层混合与曝光，不再需要额外 lightmap。

### 28.3 地面阴影与移动端 CSM
- PC 上 CSM 已生效：`ground_lit` vs `ground_grassshadow` 平均差异 17.1（>8 像素 55.8 万），`grassshadow` vs `terrashadow 0` 差异 15.3。
- 移动端：UE 移动 CSM 只接受 **Movable** 方向光，`ADirectionalLight` 类默认 Stationary。`ApplyLighting` 生成太阳后立即 `LightComponent.Mobility = EComponentMobility.Movable`。
- `Config/Android/AndroidEngine.ini` 固定 `r.ShadowQuality=3`、`r.Shadow.MaxCSMResolution=2048`、`r.Shadow.CSM.MaxCascades=2`、`r.Shadow.DistanceScale=1.5`。
- 原版地面还有“树叶间隙亮斑”（`orig_seq_0` 可见），来源应为烘焙光/阴影图，尚未还原，与 28.2 一起处理。

### 28.4 参考库
- 已 clone `aap/librw` 到 `D:/Code/librw`（仓库外），作为 RenderWare DFF/ANM/HAnim/材质语义参考（`clump.cpp`/`geometry.cpp`/`hanim.cpp`/`matfx.cpp`），不作为依赖。PAL5 的水/草/地形是自定义 D3D9 着色器，librw 只对模型/动画格式有帮助。

### 28.5 后续（按证据推进）
1. `.mp` 颜色块：用 VB 颜色多重集反查文件内偏移，修正解码后替换 `PAL5_TERRAIN_VCOLOR` 的假数据。
2. 天空盒：`envinfo.env` skybox id=2003，核对 `FindAsset(2003)` 的 dff+dds 与 `M_Pal5Sky` 朝向/尺寸。
3. 水：`waterX2.vsh` 4 层 UV（×1/2/4/8）+ `frac(t*0.01)` 滚动，PS 含折射(s1)/反射(s2)/Fresnel/法线扰动；先做 SceneColor 折射 + 菲涅尔 + 4 层法线滚动。
4. 丁达尔：`lightScatter.psh` 为 80 次径向模糊后处理（Density/128、Decay、Exposure、ScreenLightPos），MapInfo `scatterExp` 控制强度（狂风寨未配置）。
5. 水车/瀑布：GOB 动画 + EFT/Prt 粒子。



## 29. 草实例分布分析（2026-12-12，回答"道路稀疏/高低错落"）

### 29.1 生成器输入结构（从 0x6d4510 汇编/反编译）
- 实例数量：`sub_550190(context + 260)`，context 是 map block；数组元素 44 字节。
- 实例记录基址：`*(float**)(context + 4)`，循环通过 `sub_54F000(i)` 取 **索引**（间接索引，不保证顺序）。
- 逐实例字段用途（反编译行号见 grass_generator.c）：
  - `record[+4] - 4.0` → 实例**根 Y**（高度基准）。
  - `record` 经 `sub_6D3CC0` 填充 v35[91]/[92] → **格内抖动分数**（0..1），再乘 `context[40]`（格宽 20u）加到格中心。
  - `v35[93] * context[36] + v35[73]` → 实例**高度**（v35[93] 来自记录，context[36] 是全局高度系数）。
  - `v35[94]` → 同时用于 **yaw（×2π）** 和 **摆幅权重 `lerp(0.5,1.0,rand)`**（同一随机场）。
  - 每格颜色：从 `*(u32*)(v6+96) + 4*index` 取 4 字节，按 +3/+2/+1/+0 分别读作 RGBA 通道（这就是 max(lightMap.r,0.2) 的来源）。
- 关键结论：**.ctr 里没有可直接读取的实例表**；44B 记录是在地图加载时由 .ctr 密度 + 随机数**运行时生成**的（每次进入地图位置不同）。因此复刻的正确目标是**分布规则与密度语义**，不是固定坐标。

### 29.2 我们当前的偏差（对应你看到的现象）
- 我们用"每格固定 3-4 丛（density1）/2-3 丛（density2）"合成实例，**不区分路面和路边**；
- 高度用 `12u * 0.6-1.5 随机`，不是记录里的 `record 高度 * context[36]`，所以缺少真实的高低错落；
- 摆幅权重区间与 yaw 用独立随机，原版两者由同一个记录字段驱动（`v35[94]`）。

### 29.3 复刻方案（待执行的下一步分析）
1. **找 .ctr 加载器**：IDA 搜索 `.ctr` 字符串 → 反编译该函数，确认密度字节（1/2/5/7）到"每格实例数/是否长草"的精确映射，以及记录 +260 数组的构建公式（含随机种子）。
2. 用该映射替换 `Pal5SceneView` 的合成规则：路面（高密度值）实例数 0/极少，路沿按密度递减；高度用 `context[36]` 系数 + 记录随机，yaw 与摆幅权重共用一个随机场。
3. 颜色：继续用已实现的 `.ctr` 每格 4 字节颜色（按 +3/+2/+1/+0 通道顺序），替换 splat 代理。
4. 验证：同机位截图对比草丛密度梯度（路中心 → 路边 → 坡地）与高度分布直方图。

### 29.4 更正（同日 IDA 复核）
- **`.ctr` 是碰撞树**（`sub_7846F0` → `sub_77B390`，日志 "ImportCollisionTree FAILED"），不是草密度文件；同批加载 `.mp`/`.ctr`/`.nod` 分别对应地形/碰撞/物件。
- **草数据在 `.mp` version≥10 的尾部**：`sub_77BC20` 读 u32 调色板条目数 → 每项 4B（`sub_76E060`，v≥11 再 4B `sub_76E090`）→ 4B（`sub_76E0C0`）→ `sub_76E0E0`（草生成器入口）。每格 4B RGBA 与 44B 实例记录由此构建。
- 因此修复路径改为：补全 `Pal5TerrainFile` 的 `.mp` 版本尾部解析 → 用原版每格颜色/实例规则铺草；`.ctr` 线不再阻塞植被。
