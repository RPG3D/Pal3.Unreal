# PAL5 / PAL5Q Specs

《仙剑奇侠传五》与《仙剑奇侠传五前传》共用 `Pal5.Core`、`Pal5.Runtime` 与 `Pal5.Frontend`，本目录的规范同时约束两作；存在差异的地方单独注明 PAL5 / PAL5Q。

## 规范文件

- [DATA_FORMATS.md](DATA_FORMATS.md) — 原版数据格式、VFS 与 `Pal5.Core` 解析器
- [GRAPHICS.md](GRAPHICS.md) — 场景渲染、光影、阴影、雾、天空与散射
- [UI.md](UI.md) — 共享布局、字体、标题/剧情/战斗 HUD 与屏幕效果
- [INPUT.md](INPUT.md) — 桌面/触屏输入、战斗操作、暂停与性能 HUD 手势
- [AUDIO_VIDEO.md](AUDIO_VIDEO.md) — 音乐、音效、语音、视频与解码路径
- [VERIFICATION.md](VERIFICATION.md) — 构建/边界检查、抓帧、截图和设备验证
- [CONFORMANCE.md](CONFORMANCE.md) — 三端一致性矩阵（权威状态）

## 共享权威实现

| 层 | 位置 |
| --- | --- |
| 数据格式与资源索引 | `ModelController/Pal5.Core/Archive/`、`ModelController/Pal5.Core/Formats/` |
| 场景/存档/Lua 调度 | `ModelController/Pal5.Core/Game/` |
| 战斗、剧情与菜单规则 | `ModelController/Pal5.Runtime/` |
| 共享 UI 布局 | `ModelController/Pal.UI/Layouts/Pal5/`、`ModelController/Pal.UI/Layouts/Shared/` |
| 标题相机数据 | `ModelController/Shared/Data/Pal5TitleCamera.json`、`Pal5QTitleCamera.json` |
| 目录与启动配置 | `ModelController/Shared/Data/Games.json` |
| 前端入口 | `View/Unreal/Script/Pal5.Frontend/`（`Pal5GameModule` / `Pal5QGameModule`）及对应 View 适配文件 |

## 当前基线（2026-12-23）

- 战斗已按 UE 重设计为共享 60 Hz 实时战斗（`Pal5.Runtime.Pal5Battle` / `BattleAbilitySystem` / `Pal5BattleRules`）；旧回合制 `Pal.Combat` 与 `Pal5Combat` 不再被 PAL5 调用。
- 原版数据以 Steam 解包目录为输入，由 `Pal5Vfs` 读取；仓库不保存任何原版资源或密钥。
- 渲染对齐以桌面 D3D9 APItrace 的阴影/雾/光照数据为证据；三端实现程度和剩余差异见 [CONFORMANCE.md](CONFORMANCE.md)。
- Unity 7 / Godot / Unreal 三端都应通过同一 MC `net10.0`（Unity 的 MC DLL 通过 `View/Unity/Tools/build-core.ps1` 按 `netstandard2.1` 构建）运行相同共享规则。

## 修改约定

修改 PAL5 的数据格式、共享规则或布局时，先更新本目录对应条目与 `CONFORMANCE.md`，再改 `ModelController/`，最后适配三个 View。View 侧只允许保留引擎适配和明确标注 `[Approx]` / `[Open]` 的近似。
