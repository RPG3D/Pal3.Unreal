# PAL5 Conformance Matrix

| 项 | 值 |
| --- | --- |
| 状态 | Active（持续更新） |
| 适用范围 | PAL5 / PAL5Q |
| 最后更新 | 2026-12-23 |

状态图例：✅ 已实现并验证；⚠️ 已实现/部分实现仍有已知差异；❌ 未实现；⏸ 本阶段明确不做。

> 本表是共享契约的进度视图；具体数值/证据见对应规范。所有三端共享能力以 `ModelController/` 为准，View 侧只列差异。

## 1. 共享层与数据

| 能力 | ID | Godot | Unity | Unreal | 说明 / 证据 |
| --- | --- | --- | --- | --- | --- |
| MC 多目标构建/共享规则 | `SHARED.ARCH.LAYER.001` | ✅ | ✅ | ✅ | Unity 通过 `build-core.ps1` 构建 `netstandard2.1` DLL；其余 `net10.0` |
| PAL5 VFS / GBK / 配置表 | `PAL5.DATA.*` | ✅ | ✅ | ✅ | 共用 `Pal5.Core`；Unity 的 CP936 由 I18N DLL 提供 |
| 地形 / ENV / NOD / CTR / BPD / PATH | `PAL5.DATA.*` | ✅ | ✅ | ✅ | 同一 `Pal5.Core` 解析器 |
| 模型 DFF 材质扩展 / UVL / 草配置 | `PAL5.DATA.*` | ✅ | ✅ | ✅ | `Pal5DffSurface`、`Pal5UvList`、`Pal5Grass*` |
| 剧情/Lua/存档共享规则 | `PAL5.DATA.SAVE.001` | ✅ | ✅ | ✅ | `Pal5LuaDirector` / `Pal5StoryController` / `Pal5Save` |
| 实时战斗共享规则 | `PAL5.INPUT.BATTLE.001` | ✅ | ✅ | ✅ | `Pal5.Runtime.Pal5Battle` / `BattleAbilitySystem` / `Pal5BattleRules`；三端仅 View 适配 |

## 2. 图形与光影

| 能力 | ID | Godot | Unity | Unreal | 说明 / 证据 |
| --- | --- | --- | --- | --- | --- |
| 显示空间草/树端点公式（去 `sqrt`/`1.3`/`1.04`） | `PAL5.GFX.COLOR.001` `PAL5.GFX.GRASS.001` | ✅ | ✅ | ⚠️ | 三端脚本/资产均已改为 `to_display`/`to_linear` 端点；Unreal 三张材质已重生成并通过 commandlet 重编译，待 PIE/真机视觉回归 |
| 草阴影 raw alpha 0.1 | `PAL5.GFX.SHADOW.004` | ✅ | ✅ | ✅ | Unity `Pal5ShadowMap` 0.1；Godot `grass.gdshaderinc` shadow pass 0.1；Unreal `M_Pal5Grass` ShadowReplace 缩放 `(2/3)/0.1` |
| 树阴影 alpha 0.8 | `PAL5.GFX.SHADOW.004` | ✅ | ✅ | ✅ | Godot `shadow_cut=0.8`；Unity `PAL5_TREE_SHADOW_CUT=0.8`；Unreal `M_Pal5Tree` ShadowReplace alpha×0.5 相对 0.4 裁剪 |
| 通用 masked 阴影 alpha 0.4 | `PAL5.GFX.SHADOW.004` | ✅ | ✅ | ✅ | Godot tree/masked 0.4；Unity `Pal5TitleMasked` 0.4；Unreal tree 0.4 基准 |
| 3 级联阴影图集 / 4×4 bilinear PCF | `PAL5.GFX.SHADOW.001`–`.003` | ⚠️ | ⚠️ | ⚠️ | Unity 自建 3 级联（半宽 368/906/2200，3×3 tent PCF，移动 1024）；Godot 用引擎方向阴影图集；Unreal 用引擎 3 级联（距离 2200），均未逐像素复刻零售 2048 R32F 图集 |
| 地形显示空间光照 | `PAL5.GFX.TERRAIN.001` | ⚠️ | ⚠️ | ⚠️ | 三端已有实现，需同机位逐通道对比 retail 抓帧 |
| 雾 / 天空 / 散射 / 水面 | `PAL5.GFX.FOG.001` `PAL5.GFX.SKY.001` | ⚠️ | ⚠️ | ⚠️ | ENV/MapInfo 参数已接入，视觉校准待补 |
| 标题相机共享数据 | `PAL5.GFX.TITLE.001` | ✅ | ✅ | ✅ | 共享 `Pal5TitleCamera.json` / `Pal5QTitleCamera.json` |
| 标题入场遮罩 / PAL5Q 黑屏修复 | `PAL5.UI.TITLE.001` | ✅ | ✅ | ⚠️ | Godot/Unity 已修复并验证；Unreal 标题流程待补同项验证 |

## 3. UI / 输入 / 音频视频

| 能力 | ID | Godot | Unity | Unreal | 说明 / 证据 |
| --- | --- | --- | --- | --- | --- |
| 共享布局与同步 | `PAL5.UI.LAYOUT.001` | ✅ | ✅ | ✅ | Godot 读程序集；Unity `StreamingAssets/Data/Layouts/`；Unreal `Script/Pal5.Frontend/Layouts/` |
| 对话框 / 选项 / 提示 | `PAL5.UI.DIALOG.001` | ✅ | ✅ | ✅ | 共用 `Dialog.json` 等共享布局 |
| 战斗 HUD | `PAL5.UI.BATTLE.001` | ✅ | ✅ | ✅ | 共用 `Pal5Battle.json`；各端仅适配渲染/输入 |
| 演练/暂停/菜单 | `PAL5.UI.PRACTICE.001` `PAL5.UI.MENU.001` | ✅ | ✅ | ✅ | 共用 `Pal5Practice.json` / `PresentationMenu.json` 等 |
| 字体（霞鹜臻楷 + Lora SemiBold） | `PAL5.UI.FONT.001` | ✅ | ✅ | ✅ | Unity 运行时 TMP SDF；TMP Essential Resources 不提交 |
| 桌面键位（探索/对话/战斗/菜单） | `PAL5.INPUT.*` | ✅ | ✅ | ✅ | 三端键位表一致；战斗动作由共享规则判定 |
| 触屏摇杆/按钮/点击队列 | `PAL5.INPUT.TOUCH.*` | ✅ | ✅ | ✅ | 共用 `TouchStick.json` 与布局按钮区域 |
| 性能 HUD F3/三指 + 环境变量 | `PAL5.INPUT.PERF.001` `SHARED.PERF.001` | ✅ | ✅ | ✅ | 三指避免 Unreal 四指控制台；采样/格式共享 |
| BGM / SFX / 语音 | `PAL5.AV.MUSIC.001` `PAL5.AV.SFX.001` | ✅ | ✅ | ✅ | 三端解码路径不同但共享资源 ID；Unreal 依赖 `dr_libs` |
| 启动器随机 BGM（15 首池） | `PAL5.AV.LAUNCHER.001` | ✅ | ✅ | ✅ | `LauncherMusic.cs` 三端一致 |
| Bink 视频/过场 | `PAL5.AV.MOVIE.001` `.002` | ⏸ | ⏸ | ⚠️ | Godot/Unity 默认跳过并 `EndMovie`；Unreal 仅 `PAL5_PLAY_CG=1` opt-in |

## 4. 构建与设备验证

| 能力 | ID | 状态 | 说明 |
| --- | --- | --- | --- |
| 边界/资源同步/共享构建检查 | `SHARED.TEST.001` | ✅ | `verify-boundaries.ps1`、`sync-view-assets.ps1`、`dotnet build DotNetPal.sln` |
| Godot Android Release APK | `PAL5.VERIFICATION` | ✅ | `PalGodot-Android-Release-arm64.apk` 构建/签名/校验通过，已装 K80 Pro |
| Unity Android Release APK | `PAL5.VERIFICATION` | ✅ | CP936 显式 `EncodingProvider` 修复后 IL2CPP Release 重打（62,126,841 字节，sha256 `17f40ce6…`），已装 K80 Pro；PAL5 标题加载验证通过 |
| Unreal Android 调试 APK | `PAL5.VERIFICATION` | ✅ | 官方 UE 5.9 不支持 Test，已改产 Development（259,555,728 字节）并安装 K80 Pro |
| 平板与 K80 Pro 双机安装 | `PAL5.VERIFICATION` | ⚠️ | K80 Pro 已装当前三端；平板离线，待重新开启无线调试后补装 |

## 5. 更新规则

- 每次完成一个规范条目或发现差异时修改本表；`✅` 必须附验证证据（构建成功、截图/日志或测试记录，写入 `VERIFICATION.md`）。
- 不得把仅有代码存在但未验证的项目标为 `✅`；无法确认时用 `⚠️` 并写清缺少的验证。
