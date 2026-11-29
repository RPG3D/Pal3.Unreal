# PAL5 运行时路线研究：原版 Lua 还是 C# 改写（2026-11-29）

> 背景：SharpDemo 已完成 PAL3/PAL3A 的 UE5 + UnrealSharp 移植。PAL5（仙剑奇侠传五）没有 Unity 版可复用，需要决定游戏逻辑层怎么落地：直接支持原版 Lua 脚本，还是用 C# 重写。
> 方法：阅读 OpenPAL3 源码与 `lua50-32-sys`、检查本仓库 UnrealSharp 的移动端能力、核对公开的 PAL5 脚本工具资料。**本机没有 PAL5 游戏数据，未构建、未运行、未做真实脚本普查。**
> 结论：**保留原版 Lua 脚本是必须的；“全部用 C# 重写游戏逻辑”不可行。真正的选择是 VM 用原生 Lua 5.0.3 还是 C# 实现**。默认建议原生 Lua 先跑通，C# VM 由脚本普查结果决定，二者放在同一接口后面。

## 0. 结论摘要

- PAL5 的游戏逻辑（剧情、任务、NPC 行为、战斗、UI 流程、存档流程）几乎都在 **1,600+ 个明文 Lua 5.0 脚本**里。放弃脚本 = 重新创作整部游戏，不现实。
- OpenPAL3 的“完成度”主要是**资产格式 + 渲染**；游戏层只有单场景 bootstrap：82 个 Lua 命令、其中 41 个是空实现、地图切换硬编码。移植的主要成本在主机 API 和游戏系统，不在 VM。
- VM 有两条可行路线：
  - **A. 原版脚本 + 原生 Lua 5.0.3**（OpenPAL3 已验证）：语义最稳、工作量最小；代价是各平台原生库与 C# 互操作。
  - **B. 原版脚本 + 纯 C# Lua 运行时**：无原生依赖、调试最方便；代价是 Lua 5.0 语义兼容性，需要移植或适配。
- 先花 1–2 天做**脚本普查**（解密脚本、统计 API 调用、检查 5.0 专有特性），用数据决定 A/B。若脚本不依赖 `arg`/`setfenv`/`gcinfo` 等 5.0 专有语义，B 可以用 MoonSharp/Lua-CSharp + 兼容垫片，成本大幅下降。
- **不建议**为“全 C#”手写 Lua 5.0.3 移植，除非原生路线在目标平台被卡死。Lua 5.0.3 只有约 1.45 万行 C（核心 7.7k + 标准库 3.8k），但语义正确性需要用全部脚本做差分验证。

## 1. 先校正“PAL5 完成度”

OpenPAL3 的 PAL5 在**视觉/资产**上确实完整：

- `.pkg` / SDFA 脚本解密 / `scriptlist.ini` / `role_*.bin` / `.dff` / `.dds` / `.nod` / `.mp` / `.alp` / `.env` / `.ctr` / `uvlist.tb` / `MapInfo.ini` 都有解码器；
- 地形四层 splat、草密度网格、树叶 uvlist、天空盒、雾、方向光、阴影都已复刻。

但**游戏层**仍是第一幕验证：

- 只加载硬编码的 `kuangfengzhai`（`yaobow/yaobow/src/openpal5/context.rs:37`）；
- `global.BeginScene` 忽略场景 id，`map.Change` 是空 stub；
- 82 个注册命令中 41 个是空实现，`npc.SetAnim` / `npc.SetAtPos` / `player.Control` / `player.AddItem` / `ui.AddQuest` / 战斗相关全部未实现；
- 没有地图切换、玩家控制、存档、菜单、音乐、CG。

社区脚本示例还出现了 OpenPAL3 未注册的 `ui.DialogChoose(var, dialogId, opt1..opt4)`（见参考链接）。也就是说，**真实 API 面比 82 个大得多**，必须用实际脚本普查。

> 结论：把 OpenPAL3 当作“资产/渲染参考 + Lua 桥设计参考”，不要当作“游戏逻辑已就绪”。

## 2. 关键事实：PAL5 脚本是明文 Lua 5.0 源码

证据：

1. OpenPAL3 的解密器测试夹具 `yaobow/fileformats/src/pal5/test_fixture.plain`（85 字节）就是 GBK 注释的 Lua 源码：
   ```lua
   -- 仙剑奇侠传五 前传?
   function prelogue()
   -- 北京软星
       global.Include(9601)
   
   end
   ```
   测试断言解密结果以 `end` 结尾。
2. 社区 MOD 工具 `Pal5_MODScript` 直接编辑解密后的 `_decode.lua` 源码，按 PKG 内部路径放入 `MODScript/` 即可热加载。
3. 官方/社区脚本转储规模约 1,600+（OpenPAL3 称 1,611 个同 revision 文件逐字节一致；社区版本称 2,000+，含 DLC）。

因此：

- **不需要 32 位 Lua 字节码加载器**。`lua50-32-sys` 里 `LoadSize` 强制 `uint32_t` 的补丁是给“32 位进程编译出来的字节码”用的；PAL5 是源码，用不到（该补丁很可能服务于 SWD5 的 `0000.C01` 编译块）。
- 运行时需要在加载时编译源码；一个 Lua 5.0 源码解释器即可。
- 脚本是 **GBK 字节流**；Lua 字符串按字节保存，主机 API 在 UI 边界解码 GBK。

### 2.1 脚本执行模型（必须复刻）

OpenPAL3 的设计（`yaobow/yaobow/src/openpal5/commands.rs`）：

- 一个 Lua 全局状态 + 一个 coroutine thread；
- `scriptlist.ini` 把数字 id 映射到 `/script/<section>/<name>.lua`，入口函数=文件名；
- `Include` / `CallScript` 用 **Lua harness** 实现（不是 C 函数），这样内层 `Wait` 的 yield 是 Lua→Lua 调用，绕开 Lua 5.0 “不能跨 C 调用边界 yield”的限制；
- `global.Wait` / `WaitForCameraLerp` 是宿主函数，直接 `lua_yield`，由 director 每帧 resume；
- `CallScript` 的入口脚本固定为 `NewGame`（id=1）。

C#/原生两种 VM 都必须保持这套语义，否则大量脚本的等待/协程行为会变。

## 3. 三条路线对比

| 维度 | A. 原版脚本 + 原生 Lua 5.0.3 | B. 原版脚本 + C# Lua VM | C. 放弃脚本，C# 重写逻辑 |
|---|---|---|---|
| 语义保真 | 参考实现，最高 | 取决于实现/适配 | 不适用（逻辑被重写） |
| VM 工作量 | 小（编译 + 绑定） | 中～大（移植/适配 + 差分测试） | 无 VM，但逻辑重写巨大 |
| 游戏逻辑工作量 | 保留原脚本，只补主机 API/系统 | 同 A | **重新创作 2,000+ 脚本对应的全部内容** |
| 跨平台 | 需各平台原生库 + P/Invoke/AOT | 纯托管，随 UnrealSharp 走 | 纯托管 |
| 调试/插桩 | 跨语言，较麻烦 | 全 C#，最方便 | 全 C# |
| 维护 | 上游 Lua 5.0.3 稳定 | 自维护 VM | 自维护整部游戏逻辑 |
| 结论 | **推荐默认** | **普查通过则优选** | **不可行** |

路线 C 为什么不可行：

- PAL5 的剧情、支线、任务、战斗、UI 流程、商店、存档流程都由脚本驱动；1,600+ 文件、含 DLC 2,000+。
- 重写等于重新做一部游戏的内容层，且没有 Unity 版代码可参考；OpenPAL3 自己也没有做。
- 只有在“只做技术演示/单场景”时才有意义。

所以真正的决策是 **A vs B**，两者都保留原版脚本。

## 4. 路线 A：原生 Lua 5.0.3

### 4.1 OpenPAL3 已经验证的部分

- Lua 5.0.3 C 源码（14,561 行：核心 7,687 + 标准库 3,800 + 头文件）；
- 通过 Rust FFI 调用，只用到 **48 个 C API 函数**（`lua_open`、`luaL_loadbuffer`、`lua_resume`、`lua_yield`、`lua_pushnumber/string`、`lua_next` 等）；
- PAL5 只加载源码，不需要 32 位字节码补丁；
- 桌面端已实际跑通第一幕。

### 4.2 C# 互操作设计（建议）

不要让 C# 直接持有 `lua_State` 并逐个参数 P/Invoke，也不要在 C# 回调里调用 `lua_error`（longjmp 穿过托管帧是未定义行为）。建议：

1. 原生侧提供一个小 C shim（`pal5_lua_shim.c`）：
   - `pal5_create/destroy`、`pal5_load_chunk`、`pal5_resume`、`pal5_register_namespaced`；
   - 每个宿主函数是一个 C thunk：从 Lua 栈读出数字/字符串，写入一个简单的参数缓冲区，调用**一个** C# 分发器；
   - C# 返回状态 + 返回值；错误由 C shim 在托管帧返回之后调用 `luaL_error`；
   - `Wait` 等 yield 函数完全在 C 里 `lua_yield`，不经过 C#。
2. C# 侧：
   - `[UnmanagedCallersOnly]`（CoreCLR）或 `[MonoPInvokeCallback]`（Mono）静态分发器；
   - 上下文用 `GCHandle`/静态表按 `lua_State` 关联；
   - 所有回调 try/catch，异常转成错误码，绝不让托管异常穿出。
3. 平台：
   - Win64：静态/动态库随插件打包；
   - macOS：x64（本机）+ arm64 的 universal 或分 arch；
   - Android：arm64-v8a `.so`，UE ThirdParty 模块 + APL 打包；
   - iOS：静态链接进可执行文件，C# 侧用 `__Internal`（UnrealSharp 的 resolver 已支持）。
4. 本仓库的 UnrealSharp fork 已在 Android/iOS arm64 上验证 Mono 和 CoreCLR 两种运行时，P/Invoke 与反向回调在两条运行时上都有可行路径；iOS 用 Mono 时优先 `MonoPInvokeCallback`。

### 4.3 优点 / 风险

优点：

- 与 OpenPAL3 使用同一份 VM，语义风险最低；
- 脚本里任何 5.0 行为（`arg`、`setfenv`、`table.getn`、`string.gfind`、`math.mod`、弱表、数字格式）天然一致；
- 性能好，GC 独立；
- 原生库很小，编译简单。

风险：

- 5 个平台的原生构建/打包/签名；
- 反向回调在 iOS AOT 上的注册方式；
- longjmp/异常边界必须严格设计；
- 跨语言调试成本。

## 5. 路线 B：纯 C# Lua 运行时

### 5.1 现状：没有现成的纯 C# Lua 5.0

| 项目 | 语言版本 | 许可 | 平台 | 与 5.0 的差距 |
|---|---|---|---|---|
| Lua 5.0.3 原版 | 5.0.3 | MIT | C，全平台 | 基准 |
| KopiLua | 5.1.5 | MIT | C# | 5.1 语义；`arg`、`table.getn/setn`、`string.gfind`、`math.mod` 等需回退 |
| MoonSharp | 5.2（约 99%） | BSD-3 | .NET/Mono/Unity/IL2CPP/iOS AOT | 5.2 语义；无 `setfenv/getfenv`、`table.getn`、`string.gfind`、`math.mod`，弱表不支持 |
| Lua-CSharp | 5.4 | MIT | .NET/Unity/IL2CPP | 5.4 语义；5.0 库函数差异更多 |
| NetLua | 5.2 | MIT | C# | 较旧，缺 debug |

没有活跃维护的纯 C# Lua 5.0 实现。可选做法：

1. **直接移植 Lua 5.0.3 到 C#**：核心 7.7k 行 + 基础库/表/字符串/数学 3.8k 行；工作量约 2–4 周（有 VM 移植经验的话），之后用全部脚本做差分测试。
2. **以 KopiLua 5.1.5 为底，回退到 5.0 语义**：补 `arg` varargs（解析器/VM 改动，最大的一块）、`table.getn/setn`、`string.gfind`、`math.mod`、`gcinfo` 等。
3. **用现代 VM + 兼容垫片**：MoonSharp（5.2，AOT 成熟）或 Lua-CSharp（5.4，性能好），在启动时注入 Lua 垫片：
   ```lua
   table.getn = function(t) return #t end
   string.gfind = string.gmatch
   math.mod = math.fmod
   unpack = unpack or table.unpack
   loadstring = loadstring or load
   ```
   这能覆盖大部分库函数差异，但覆盖不了：
   - **`arg` 变参语义**（5.0 的 `function f(...)` 自动生成 `arg` 表；5.1+ 用 `...`）；
   - `setfenv/getfenv`（5.2 移除）；
   - `gcinfo`、`table.setn`、弱表行为、数字格式化细节；
   - “不能跨 C 调用边界 yield”的具体限制位置。

### 5.2 关键未知：脚本到底用了多少 5.0 专有特性

这必须用真实脚本普查，不能猜。普查项：

- 语法/运行时：`arg`、`...`、`setfenv`、`getfenv`、`gcinfo`、`newproxy`、`loadlib`；
- 库函数：`table.getn`、`table.setn`、`table.foreach/foreachi`、`string.gfind`、`math.mod`、`unpack`、`loadstring`、`module`、`dofile/loadfile`；
- 宿主 API：所有 `global.*`、`npc.*`、`player.*`、`camera.*`、`ui.*`、`map.*`、`flag.*`、`effect.*`、`battle.*`、`item.*`、`magic.*`、`task.*` 等调用名与参数个数；
- 解析/运行：用候选 VM 逐个编译、用 stub 主机 API 跑入口，统计失败点。

### 5.2.1 直接用 Lua 5.4 跑 5.0 源码：可行性与边界

按三个层次看：

- **能解析**：大部分可以。5.0 语法基本是 5.4 的子集；例外是 `goto` 在 5.2+ 成为关键字——如果 5.0 代码把 `goto` 当变量名或 `t.field` 字段名，5.4 会直接语法错误。
- **能执行**：需要库函数垫片：`table.getn/setn`、`string.gfind`、`math.mod`、`unpack`、`loadstring`、`module`、`gcinfo`。
- **行为一致**：不能直接保证。关键差异：

| 差异 | Lua 5.0 | Lua 5.4 | 影响 |
|---|---|---|---|
| 变参 `arg` 表 | `function f(...)` 自动生成 `arg`，`arg.n` 是参数个数 | 用 `...`，`arg` 为 nil | **最大风险**：脚本里的 `arg.n` 静默失效 |
| `setfenv/getfenv` | 存在 | 5.2 已移除 | 纯 Lua 无法补，需 VM 补丁或改写 |
| 数字类型 | 只有 double | 整数 + 浮点子类型 | `tostring(3.0)`：5.0/5.2 是 `"3"`，5.4 是 `"3.0"` |
| `string.format("%d", x)` | 对 2.5 截断为 2 | 对 2.5 报错（无整数表示） | 对话/UI/坐标格式化可能报错 |
| 数字→字符串内部转换 | `..`/`tostring`/`%s` 统一按 double 格式化 | 按整数/浮点分别格式化 | 纯 Lua 无法覆盖 `..` 的内部转换，需改 VM |
| `math.random` | C `rand()` | xoshiro256** | 随机序列不同，依赖随机的玩法/存档会变 |
| 协程 yield | 可在 C 函数中 `lua_yield`，不能跨 C 调用边界 | 跨 C 边界需要 continuation（`lua_yieldk`/`lua_callk`/`lua_pcallk`） | OpenPAL3 的 `Wait` + harness 需重新验证 |
| 线程全局表 | 线程共享全局表 | 5.2+ 用每函数 `_ENV` | `Include`/`CallScript` 的共享全局语义需确认 |

结论：

- 5.4 可以“跑起来”，但对 PAL5 这种把游戏逻辑放在脚本里的项目，**不能当作兼容替代**；必须先做脚本普查，再决定是否需要 VM 补丁/垫片，并用原生 5.0.3 做差分测试。
- 如果坚持现代纯 C#：**Lua 5.1（KopiLua）在语义上比 5.4 更接近 5.0**（只有 double、保留 `setfenv`/`table.getn`），MoonSharp 5.2 次之；5.4 需要最多补丁（数字格式、`%d`、`arg`、`setfenv`、`goto`）。
- 原生 Lua 5.0.3 仍是保真基线；5.4 只适合“普查证明脚本不使用上述特性”或“愿意维护兼容补丁”的情况。

### 5.3 优点 / 风险

优点：

- 无原生库、无平台打包、无 AOT 反向回调；
- 全 C# 调试、单步、日志、热重载；
- 与 UnrealSharp 的托管模型一致；
- 可以把 VM 和主机 API 放在同一进程/同一线程，避免边界问题。

风险：

- 5.0 语义差异可能在 2,000 个脚本里以“剧情行为不对”而不是“报错”的形式出现；
- 需要建立差分测试（同一脚本在原生 Lua 与 C# VM 上产生相同的主机调用序列）；
- 自维护 VM 的长期成本。

### 5.4 xLua 通用版评估（2026-11-29 追加）

用户提出用 xLua 的 .NET 通用版（`General/`）替代自研绑定。结论：**这是目前最贴合 UnrealSharp 的 C# 侧方案，但必须用 Lua 5.1.5 + 5.0 兼容开关，不能用 xLua 默认的 5.3/5.4。**

xLua 是什么：

- Tencent 的 MIT 许可 Lua 绑定，仓库活跃（最新 release `2.1.16`，2025-09-11）。
- `General/` 提供纯 C# 用法：`XLua.Mini.dll`（反射模式）+ 各平台原生 `xlua` 库；可选代码生成提升性能。
- 官方文档/发布包只列 **Lua 5.3 / Lua 5.4 / LuaJIT**；`build/` 里同时带了 **Lua 5.1.5**。
- macOS 的 `USING_LUAJIT` CMake 分支实际编译的是 **PUC Lua 5.1.5**，说明绑定层支持 5.1。

为什么 5.1.5 是关键：

- xLua 默认 5.3/5.4 有整数子类型：`tostring(3.0)` = `"3.0"`、`%d` 对 2.5 报错、`arg`/`setfenv` 已移除，不适合 PAL5。
- 5.1.5 默认定义 `LUA_COMPAT_VARARG` / `LUA_COMPAT_GFIND` / `LUA_COMPAT_MOD`；再打开 `LUA_COMPAT_GETN` / `LUA_COMPAT_LOADLIB` / `LUA_COMPAT_LSTR=2` 后，本机编译 PUC 5.1.5 实测：
  - `tostring(3.0)` = `"3"`、`4/2` = `"2"`、`%d` 对 2.5 = 2；
  - `arg` 表可用（`f(1,2,3)` → `arg.n=2`）；
  - `string.gfind`、`math.mod`、`table.getn/setn`、`gcinfo`、`setfenv/getfenv`、`loadlib` 可用；
  - `goto` 不是关键字；
  - 嵌套 `[[...]]` 可解析；
  - coroutine 与父线程共享全局表（`Include`/`CallScript` 语义）。
- 剩余差异（需普查/测试）：
  - 使用 `...` 的 vararg 函数没有 `arg`（5.0 脚本用 `arg`，不用 `...`）；
  - 顶层 loaded chunk 的 `arg` 为 nil；
  - `string.gsub` 替换函数返回 nil/false 时语义不同；
  - `math.random` 序列不同；
  - `table.setn` 依赖 `LUA_COMPAT_GETN`；
  - 5.1 新增的 `newproxy` 在 5.0 不存在（反向不兼容不影响）。
- xLua 的 LuaJIT 构建（5.1 语义）也可用，但 iOS/跨平台一致性不如 PUC 5.1.5；建议统一 PUC 5.1.5。

集成要点 / 风险：

- **目标框架**：General 的 `XLua.Mini.csproj` 是 v3.5；需用源码（`XLUA_GENERAL`）重编译到 `net10.0`。
- **原生库**：xLua 的 build 脚本只有 lua53/lua54/luajit；需新增 `LUA_VERSION=5.1.5` 目标（5.1.5 没有 `luaconf.h.in`，CMake 的 `configure_file` 要小改）。
- **AOT/iOS**：`ObjectTranslator` 使用 `CodeEmit`（Reflection.Emit）；iOS Mono AOT 需用生成代码，或改用**薄绑定**（只用 `LuaDLL` + 手写 host callback）。这是最大集成风险。
- **GBK**：用 `lua_tolstring(out len)` / `xlua_pushlstring(byte[])` 保留原始字节，不要走默认 UTF-8 字符串转换。
- **脚本加载**：`AddLoader` 是给 `require` 的；PAL5 用数字 id / `Include`，直接 `xluaL_loadbuffer(byte[])` 更合适。
- **协程**：`Wait` 用 Lua（`coroutine.yield`）实现，Lua 侧调度器 + C# 每帧 Tick；不要从 C# host 函数 yield。
- **版本锁定**：xLua 不是 NuGet 包；vendor 固定 commit，自己构建。

建议：做 2–3 天 spike——构建 xLua + 5.1.5 + 兼容开关；把 `XLua.Mini` 重编译到 `net10.0`；用 100 个真实脚本跑 host stub；在 macOS + Android/iOS（Mono/CoreCLR）验证。若 `CodeEmit` 在 iOS 失败，切薄绑定。原生 Lua 5.0.3 仍作为 oracle。

## 6. 决策门槛：先做脚本普查（1–2 天）

建议先写一个离线普查工具（可复用 OpenPAL3 的解密算法）：

1. 读取 `script.pkg`（key `Y%H^uz6i`），SDFA 解密；
2. 解析 `scriptlist.ini`（GBK），得到 id→路径；
3. 用轻量 Lua 词法扫描统计 `<ns>.<name>(` 调用，输出 API 矩阵（命名空间 × 函数 × 调用次数 × 参数个数）；
4. 统计 5.0 专有特性出现次数；
5. 用 MoonSharp / Lua-CSharp 逐个 `load` 全部脚本，记录解析失败；
6. 用最小 stub 主机 API 跑 `NewGame`/`prelogue`，记录未注册函数与运行错误。

决策矩阵：

| 普查结果 | 决策 |
|---|---|
| 不使用 `arg`/`setfenv`/`gcinfo` 等 5.0 专有语义，库函数差异可用垫片覆盖 | **B + MoonSharp/Lua-CSharp + 垫片**（最省事，纯 C#） |
| 少量库函数差异 | 同上，补垫片 |
| 使用 `arg`/`setfenv`/弱表等，且无法改脚本 | **A 原生 Lua**；或 KopiLua 回退 5.0 |
| 解析失败率高（5.2/5.4 语法不兼容） | A 原生 Lua |
| 宿主 API 面很大但 VM 兼容 | B 依然可行，VM 不是瓶颈 |

> 注意：PAL5 的脚本是游戏内容，普查应使用你本机的正版拷贝；不要把脚本转储提交到仓库。

## 7. 推荐路线（分阶段）

### 阶段 0：普查与基线（1–2 天）

- 跑第 6 节的普查工具，得到 API 矩阵 + 5.0 特性报告；
- 用 OpenPAL3 的 `test_fixture.sdfa` / `test_fixture.plain` 验证 C# 解密实现；
- 确定 VM 路线（A 或 B）。

### 阶段 1：原生 Lua 5.0.3 桌面基线（1–2 周）

即使最终选 B，也建议先做这一阶段：

- 把 Lua 5.0.3 编译成桌面静态/动态库；
- C shim + C# 分发器 + `IPal5LuaRuntime` 接口；
- 复刻 `scriptlist` / `Include` / `CallScript` / `Wait` / director 循环；
- 用原版脚本跑通 `NewGame → m001_1`，并记录完整的主机调用轨迹（trace）。

这一阶段同时产出：

- **差分测试的 oracle**：同一脚本在原生 Lua 上的主机调用序列；
- **主机 API 的调用轨迹**：直接告诉你真实 API 面有多大、参数是什么。

### 阶段 2：主机 API 与游戏系统（主要工作量）

- 地图 id → 场景名、场景加载；
- 角色/NPC 创建、动画、移动、朝向、巡逻；
- 相机静态/lerp/path；
- 对话框、选项（`ui.DialogChoose`）、头像、任务提示；
- 音频（Music/Sound）、视频（Bink）；
- 战斗、道具、技能、商店、任务、存档；
- 逐步替换 OpenPAL3 的空 stub。

### 阶段 3：VM 收敛

- 若阶段 0 判定 B 可行：把 `IPal5LuaRuntime` 的实现换成纯 C# VM，用阶段 1 的 trace 做差分回归；
- 若判定 A：保留原生 Lua，完成 iOS/Android 打包与 AOT 回调验证；把 C# VM 作为长期可选项。

### 阶段 4：移动端与自动化

- Android arm64 / iOS arm64 的 Mono 与 CoreCLR 两条运行时都验证；
- 复用 SharpDemo 的自动化入口（`PAL3_AUTOMATION_DIR` 类似机制）做脚本覆盖率与回归；
- 用 OpenPAL3 的 agent server 思路做状态/截图对拍。

## 8. 主机 API 与系统工作量（真正的成本）

| 领域 | OpenPAL3 现状 | 移植需要做 |
|---|---|---|
| 地图/场景 | 单场景硬编码，无 id 表 | map id→name、`map.Change`、区域/触发器 |
| 角色/NPC | 创建/瞬移/显隐；无动画驱动 | 动画、移动、朝向、巡逻、交互 |
| 相机 | static/lerp | path、shake、static-to-npc、保存/恢复 |
| 对话/UI | 单文本框，无选项/头像 | UMG 对话框、`DialogChoose`、菜单、任务、商店 |
| 音频 | 仅日志 | Music/Sound 格式解码与播放 |
| 视频 | 跳过 | Bink（SharpDemo 已有 RuntimeBinkVideo） |
| 战斗 | 无 | 战斗数据、流程、UI、AI |
| 道具/技能/任务 | 空 stub | 数据表、背包、技能树、任务状态 |
| 存档 | 无 | 存档格式或自定义格式，flag/场景/角色状态 |
| 世界地图 | 无 | 地图选择/传送 |

粗略量级（仅供排期参考，不是承诺）：

- 格式层 C# 移植（pkg/SDFA/nod/mp/alp/ctr/env/uvlist）：3–5 周；
- Lua VM 集成 + 主机 API 骨架 + director：2–3 周；
- 主机 API 全量 + 场景/角色/相机/对话/音频/存档：2–4 个月；
- 战斗 + UI/菜单 + 道具/任务：2–5 个月；
- 全脚本覆盖与内容验证：持续进行。

**VM 只占其中很小一部分**；不要为了“全 C#”把主要精力耗在重写 Lua 上。

## 9. SharpDemo 集成建议

现有架构已经支持多游戏模块：

- `Script/GameHost/Resources/Games.json` 增加 PAL5 条目；
- 新建 `Pal5.Frontend`（入口 `IGameModule`）与 `Pal5.Game`（游戏逻辑）；
- 新建 `Pal5.Scripting`：`IPal5LuaRuntime` + `Pal5ScriptHost` + `Pal5StoryDirector`；
- 复用 `Engine`/`UnityEngine` 兼容层、UMG、音频、`RuntimeBinkVideo`；
- 资产导入器按 OpenPAL3 的 `fileformats/pal5` 逐项移植到 C#，用其测试夹具做单元测试；
- 自动化/截图对拍沿用现有 SharpDemo 工具链。

## 10. 风险清单

| 风险 | 影响 | 缓解 |
|---|---|---|
| Lua 5.0 语义差异 | 剧情行为不对，难定位 | 原生 Lua 基线 + 全脚本差分 trace |
| GBK 文本 | 乱码/长度错误 | 全程 byte[]，UI 边界解码 GBK |
| 协程 yield 限制 | Wait/Include 行为异常 | 复刻 Lua harness，不在 C 函数里做嵌套调用 |
| 原生库打包 | 移动端构建失败 | 先在桌面跑通，再逐平台加 ThirdParty 模块 |
| iOS AOT 反向回调 | 宿主函数无法注册 | Mono 用 `MonoPInvokeCallback`；CoreCLR 验证 `UnmanagedCallersOnly` |
| longjmp 穿过托管帧 | 崩溃/未定义行为 | C shim 负责 `lua_error`，C# 回调只返回状态 |
| API 面未知 | 工作量低估 | 阶段 0 普查 + 阶段 1 调用轨迹 |
| 存档/战斗/UI 数据格式未知 | 系统无法实现 | 单独逆向，或先做自定义格式 |
| 性能 | 战斗/大量 NPC 卡顿 | 托管 VM 需压测；原生 Lua 风险低 |

## 11. 最终建议

1. **不要用 C# 重写 PAL5 游戏逻辑**。保留原版脚本是唯一现实的内容策略。
2. **默认选原生 Lua 5.0.3**：它是参考实现、语义最稳、OpenPAL3 已验证，且只用到 48 个 C API。
3. **先做脚本普查**：如果脚本不依赖 5.0 专有语义，现代 C# VM + 垫片可行；如果依赖，优先评估 **xLua 通用版 + Lua 5.1.5 + 兼容开关**（C# 绑定最成熟、语义接近 5.0），原生 Lua 5.0.3 作为 oracle。
4. **从第一天就把 VM 放在 `IPal5LuaRuntime` 接口后面**，用原生 Lua 的调用 trace 做 oracle，后续替换实现不影响游戏层。
5. **把精力放在主机 API 与游戏系统**：地图、角色/动画、对话/UI、战斗、存档，这些才是 PAL5 移植的主要工作量。

## 参考

- OpenPAL3：`yaobow/yaobow/src/openpal5/{context,commands,director,agent}.rs`、`yaobow/shared/src/openpal5/{asset_loader,scene,terrain,grass,script}.rs`、`yaobow/fileformats/src/pal5/*`、`docs/agent_interface.md`。
- `lua50-32-sys`（Lua 5.0.3 绑定与 32 位字节码补丁）：https://github.com/dontpanic92/lua50-32-sys
- MoonSharp（Lua 5.2、BSD-3、AOT/IL2CPP）：https://github.com/moonsharp-devs/moonsharp
- KopiLua（Lua 5.1.5、MIT、C# 移植）：https://github.com/WFoundation/KopiLua
- Lua-CSharp（Lua 5.4、MIT、纯 C#）：https://github.com/nuskey8/Lua-CSharp
- xLua（MIT，General 通用版，官方支持 Lua 5.3/5.4/LuaJIT，build 内包含 Lua 5.1.5）：https://github.com/Tencent/xLua
- PAL5 脚本 MOD 工具与脚本示例（社区资料，未验证下载）：
  - https://bbs.3dmgame.com/thread-2679230-1-1.html
  - https://patch.ali213.net/showpatch/13423.html
  - https://gl.ali213.net/html/2011/23463.html
- 本仓库 UnrealSharp 移动端运行时说明：`Plugins/UnrealSharp/README_Mobile.md`（Mono/CoreCLR 的 Android/iOS arm64 验证记录）。
