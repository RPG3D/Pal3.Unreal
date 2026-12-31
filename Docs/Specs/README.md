# 跨引擎复刻规范（Specs）

本目录保存 DotNetPal 跨引擎共享的复刻契约：原版数据格式、渲染/光影语义、UI 布局、输入、音视频与验证流程。目标是让 Godot、Unity、Unreal 三个 View 按同一份契约对齐，而不是各自凭截图和经验实现。

这些规范放在 `Docs/` 而不是 `View/`：它们约束所有 View，但不属于任何一个引擎。引擎特定的实现说明仍然放在 `View/<Engine>/Docs/`，项目 README 只放在仓库根目录。

## 规范层级

发生冲突时按以下优先级处理，并同时修正不一致的一方：

1. **Retail 证据**：原版游戏数据、反汇编/解析结果、D3D9 APItrace、真机/桌面抓帧。规范中用 `[Retail]` 标记。
2. **ModelController 共享实现**：`ModelController/` 中的解析器、共享规则和布局数据是可执行规范。规范中用 `[MC]` 标记。
3. **本目录规范**：把证据和共享实现整理成稳定 ID、可检查的契约。
4. **View 实现**：只负责平台适配；未达到零售语义的差异标为 `[Approx]`，尚未明确的标为 `[Open]`。

## 证据标签

| 标签 | 含义 |
| --- | --- |
| `[Retail]` | 由原版文件、反汇编或抓帧直接验证 |
| `[MC]` | 由 `ModelController` 共享代码/数据定义，当前为权威实现 |
| `[Approx]` | 已实现但仍是近似，缺少完整零售校准证据 |
| `[Open]` | 已知未解决或尚未验证，需后续补齐证据/实现 |

## 规范条目 ID

- 格式：`<游戏>.<域>.<主题>.<序号>`，例如 `PAL5.GFX.SHADOW.001`。
- 共享约定用 `SHARED.<域>.<主题>.<序号>`。
- 条目 ID 一旦发布就不再复用；废弃时保留 ID 并在原条目注明替代项或原因。
- 每个条目至少注明一个证据标签；只有截图观感而没有抓帧/解析证据的结论必须标 `[Approx]` 或 `[Open]`。

## 状态图例（CONFORMANCE 矩阵）

| 状态 | 含义 |
| --- | --- |
| ✅ | 三端已按契约实现并验证 |
| ⚠️ | 已实现，但仍有已知差异或只验证了部分场景 |
| ❌ | 未实现或明显不符合契约 |
| ⏸ | 明确暂缓 / 当前阶段不做 |

## 修改流程

1. 先在对应规范中新增或修改条目（带 ID、证据标签、影响范围）。
2. 数据格式/规则优先在 `ModelController/` 中实现；不要在 View 里复制解析器或游戏规则。
3. 三个 View 按规范适配。共享布局改动后运行 `Tools/sync-view-assets.ps1`。
4. 更新对应游戏的 `CONFORMANCE.md` 和 `VERIFICATION.md`（写清验证方法、抓帧/截图/日志与剩余差异）。
5. 至少运行边界检查与相关构建：

```powershell
powershell -ExecutionPolicy Bypass -File Tools/verify-boundaries.ps1
powershell -ExecutionPolicy Bypass -File Tools/sync-view-assets.ps1
dotnet build DotNetPal.sln -c Debug
```

## 目录

- `_TEMPLATE.md` — 新增规范文件模板
- `Shared/README.md` — 跨游戏共享约定索引
- `Shared/CONVENTIONS.md` — 分层、坐标、数据/UI/输入/音视频/性能/验证的共享契约
- `PAL5/README.md` — 仙剑五 / 仙剑五前传规范总览
- `PAL5/DATA_FORMATS.md` — 原版数据格式与 `Pal5.Core` 解析器映射
- `PAL5/GRAPHICS.md` — 原版渲染/光影/阴影规范与三端对齐状态
- `PAL5/UI.md` — 共享 UI 布局、字体、HUD 与屏幕效果
- `PAL5/INPUT.md` — 桌面与触屏输入、战斗操作与性能 HUD 手势
- `PAL5/AUDIO_VIDEO.md` — 音乐/音效/语音、视频与解码路径
- `PAL5/VERIFICATION.md` — 构建、边界、抓帧、截图与设备验证流程
- `PAL5/CONFORMANCE.md` — PAL5 / PAL5Q 三端一致性矩阵

后续 PAL3、PAL4、Gujian3 按同样结构各自增加目录；先以 PAL5 作为试点，不把旧文档整体搬进来。

## 范围之外

- 不在本目录保存原版游戏资源、密钥、解包文件、本地绝对路径或设备地址。
- 不在规范里复制大段代码；用相对路径指向权威实现（`ModelController/...`、`View/...`）。
- 不改写引擎特有的构建细节（如 Godot 引擎自编、Unity 包升级、UE 官方安装版差异）；这些留在 `Docs/ANDROID_BUILD.md` 与各 `View/<Engine>/Docs/`。
