# PAL4 移植方向：AngelScript 字节码 VM 与资产/系统重建（2026-11-29）

> **归档**。本文保留 2026-11-29 的技术研究、方案判断和当时的开发快照。文中的「当前进展」及阶段计划均以该日期为准。持续更新的开发基线、复测和后续验收见 [PAL4 开发入口](README.md)。后续技术研究另立主题文档，文件名使用 `YYYY-MM-DD` 标注日期。**2026-12-01 后续进展见文末。**

## 当前进展

- **玩法**。CLI 和 UE 共用纯 C# 会话。正版数据回归用碰撞和 EVF 走入触发猪妖追逐，选定剧情跑完 188 句对白，剧情变量到 `11100`，零 fault/abort。
- **场景**。Win64 UE 已实拍青鸾峰的原版几何、贴图和烘焙光照，也验证了 `M02/1` 的原版天空与背景附件。青鸾峰洞内相机按墙体检测调整位置。
- **角色**。云天河已在 UE 播放站立、走跑及开场动作。当前保留 CPU 蒙皮，GPU 迁移由移动端和同屏多角色的实测决定。

第 12 节汇总当前代码边界、验证命令、截图和下一验收点。第 0–11 节保留方案研究和上游调查。

> 背景：SharpDemo 已完成 PAL3/PAL3A 的 UE5 + UnrealSharp 移植，PAL5 已完成运行时路线研究。PAL4（仙剑奇侠传四）上游是 OpenPAL3 完成度最高的一条线，但原版脚本语言是 AngelScript，直觉上比 PAL5 的 Lua 更麻烦。
> 方法：阅读 OpenPAL3 `master@b19489e0` 的 PAL4 实现（`yaobow/shared/src/openpal4` 24.4k 行、`scripting/angelscript` 4.6k 行、PAL4 格式层约 1.7k 行 + RenderWare 4.3k 行），并用**本机 Steam 正版数据实测**：
> 数据目录 `E:\Program Files (x86)\Steam\steamapps\common\Chinese Paladin 4`，
> 用 OpenPAL3 已构建的 `csb_inspect.exe` / `pal4_plot_dump.exe` 跑了解析与 API 普查。
> 结论：**PAL4 反而比 PAL5 更适合纯 C# 实现**。原因是发行版脚本是**已编译的 AngelScript 字节码**（`.csb`），不需要编译器、不需要源码解析、不需要原生库；OpenPAL3 已把模块序列化格式、123 条指令集和 318 个宿主函数序号表全部逆向出来，本机 37/37 模块解析零失败。真正的工作量在资产层（RenderWare/BSP）和缺失系统（战斗/商店/小游戏），不在 VM。

## 0. 结论摘要

1. **PAL4 脚本 = 已编译 AngelScript 字节码 + AS 模块序列化**，位于 `gamedata/script.cpk` → `/gamedata/script/<Scene>.csb`；不是源码，也没有 `.as` 源文件随游戏发行。
2. **不需要 AngelScript 引擎/编译器**。官方 AngelScript 是 C++ 库；`.csb` 虽是其模块序列化的形态，但只有版本/编译选项完全一致才可能读，且要引入原生库。直接写字节码解释器最省事——**上游 OpenPAL3 自己也是这么做的**（自研 Rust 解释器，未内嵌 AS 引擎，见 §2.3）。
3. **纯 C# 字节码 VM 是最优路线**：无原生库、无 P/Invoke、无 AOT 反向回调、无 `longjmp` 边界问题；桌面与 Android/iOS（Mono/CoreCLR）同一份代码。与 PAL5 建议"原生 Lua 5.0.3 为默认"形成对比。
4. **VM 规模可控**：1802 个函数、72 条实际用到的指令、单一引用类型（`string`）、宿主函数表 318 项。C# 侧估计 4–6k 行（含解码器、解释器、宿主分发、调试 trace）。
5. **宿主 API 面实测**：318 个注册函数 = 54 个 AngelScript 系统函数 + 264 个 `gi*`；脚本实际引用 223 个。OpenPAL3 中 **93 个是空实现**（含 `giCameraSetMode` 863 处、`giArenaReady` 734、`giOpenWeather` 514、`giStartTradeSystem` 45、`giStartCombat` 21），这是我们要补齐的语义清单。
6. **完成度**：OpenPAL3 有剧情推进、场景、移动、对话、菜单、存档与机关平台实现。战斗、商店、小游戏以及若干表现层 API 仍是桩。SharpDemo 本轮证据覆盖青鸾峰到洞口的选定剧情路径。
7. **最大单项风险不是 VM，而是战斗**（无任何上游参考）和 RenderWare DFF 的蒙皮/动画正确性。

## 1. 实测证据：脚本是字节码

本机对 Steam 版执行 `csb_inspect --root <PAL4安装目录>`：

- **37/37 个模块解析成功，0 失败**。
- 模块清单：`M01`–`M20`（20）、`Music`、`Q01`–`Q14`（14）、`script`、`worldMap`。
- 合计：**1802 个函数、21,621 条字符串、约 3.9 MB**（cpk 内未压缩体积；`script.cpk` 本体 2.5 MB）。
- 函数命名模式：`<Scene>_<Block>_init`（块入口，如 `M10_1_init`、`M10_10_init`）+ `funcXXXX`（触发器/回调）+ 少量具名函数（如 `EarthBall`、`shiyi001`）。
- 7 个模块带 `named_globals`（`M02/M07/M09/M16/Q04/Q05/Q11`，与 OpenPAL3 文档一致），其余为 0。
- 字符串在模块字符串表里，**GBK 编码**；解析时按 GBK 解码。

容器格式（OpenPAL3 `ScriptModule::read` 的规格，可直接作为 C# 解析器蓝图）：

```
u32 前缀（module id 或保留字段，解析时直接跳过）
u32 type_defs_count;   ScriptTypeDefinition  { u32 len; bytes name }
u32 type_refs_count;   ScriptTypeReference   { u32 len; bytes name }
u32 named_globals_count;  NamedGlobal { u32 len; bytes name; u8 0; u32 kind; u8[8] 0; u32 index=i }
u32 named_globals_count (重复，冗余校验)
... module_loading / module_unloading 两个函数（可为空）
... functions[]   { name, ret_type, param_types[], inst: byte[], 附加类型引用/dword 表 }
... strings[]     { GBK 字节 }
... astruct_vec2[]（全局结构体初始化函数，PAL4 当前模块均为空）
```

> 注意：`.csb` 本质上就是**原版 AngelScript 的模块序列化形态**（4 字节前缀 + 类型表 / 全局 / 函数 / 字符串表；没有 magic，也没有显式版本字段），由游戏所带的 AngelScript 版本与编译选项决定。理论上"版本和编译选项完全匹配的官方库"能读同一份序列化，但那要求逐字节对上 4 字节前缀、若干未解释的 dword 和指令编号；实际做法仍是直接写解释器（见 §7）。

## 2. 指令集与实测使用

### 2.1 指令模型

- 123 条指令（编号 0–122），每条长度固定，`INST_LENGTH[256]` 表可直接照搬。OpenPAL3 实现了 116 条，7 条（`LOADOBJ/GETOBJ/REFCPY/GETREF/SWAP48/SWAP84/OBJTYPE`）是 `unimplemented!()`。
- 栈式 VM：`byte stack[65536]`（向下增长）、`sp/fp`、`r1/r2` 寄存器、`obj` 对象寄存器、调用帧 `(module, function_index, pc, fp)`。
- 函数体是原始字节流 `inst: byte[]`；`pc` 从 0 开始。
- 运行时"让出点"：`SUSPEND`(108)、`CALLSYS`(97)、`RET`(13) 三个指令会让 `execute()` 返回，下一帧继续。
- **指令流编码（实测确认）**：文件里是 packed 形式（opcode 字节后紧跟操作数），函数声明的 size 是**内存镜像**长度（每条指令 4 字节 opcode 字 + 操作数）；解析器按声明长度构造内存镜像、按 packed 消费文件。证据：`M10.func2001` 开头的 packed 序列 `01 02 00 6C 63 FF FF FF FF 5F ...` 在文件中存在（0x2600），aligned 序列不存在。

### 2.2 本机全模块 opcode 直方图（实测汇总）

| 指令 | 次数 | 说明 |
|---|---|---|
| `CALLSYS` (97) | 106,451 | 宿主函数调用（含返回后立即 return） |
| `POP` (0) | 90,215 | 变长出栈 |
| `PSF` (7) | 87,567 | 取栈帧局部地址 |
| `SET4` (2) | 86,464 | 写 4 字节常量 |
| `SUSPEND` (108) | 67,239 | 每帧让出 |
| `FREE` (110) | 43,576 | 释放字符串对象 |
| `GETOBJREF` (118) | 43,551 | 取对象引用 |
| `STOREOBJ` (112) | 43,497 | 存对象到栈位 |
| `RD4` (3) / `STORE4` (10) / `RECALL4` (11) | 43,497 各 | 局部变量读写 |
| `STR` (90) | 43,493 | 字符串字面量入栈 |
| `COPY` (64) | 17,411 | 块拷贝 |
| `SET8` (66) | 6,027 | 写 8 字节常量 |
| `CALL` (12) | 214 | 模块内函数调用 |
| `CALLBND` (98) | 0 | 绑定函数调用（PAL4 数据未使用；OpenPAL3 里是空实现） |
| `ALLOC` (109) | 78 | 构造字符串对象 |
| `LOADOBJ` (111) | **3** | 仅在 `M10.func7006`，OpenPAL3 未实现 |
| `GETOBJ`(113)/`REFCPY`(114)/`GETREF`(119)/`SWAP48`(120)/`SWAP84`(121)/`OBJTYPE`(122) | 0 | 实际未使用 |

- 实际使用 **72 条**指令；浮点以 `f32` 为主（`ADDF` 等 14 次、`f64` 相关合计约 10 次）。
- **关键发现**：`LOADOBJ` 在 `M10.func7006` 出现 3 次，而 OpenPAL3 的实现是 `unimplemented!("byte code 111 - loadobj")`（会 panic）。C# 版本必须实现它——语义是"把栈上该参数位的对象指针装入 obj 寄存器"，典型模式：
  ```
  Alloc{0,-14}; Rdsf4{7}; CallSys{-17}(string.operator=); LoadObj{7}; Psf{4}; Free{0}; Psf{3}
  ```
  即字符串比较后把结果对象返回给调用者。
- `ALLOC/FREE/STOREOBJ/GETOBJREF/CHKREF` 全部围绕**字符串**对象：PAL4 的脚本**没有其它引用类型**。这使 VM 的 GC 简化为"字符串索引堆 + 显式 Free"。

### 2.3 上游形态：自研 AS 字节码解释器（不内嵌 AS 引擎）

**结论：OpenPAL3 没有链接 AngelScript 官方 C++ 库，而是自己写了一个 AS 字节码解释器。** 证据：

- Cargo 依赖里没有任何 AngelScript 项；唯一的脚本引擎依赖是给 PAL5/SWD5 用的 `lua50-32-sys`（原生 Lua 5.0.3）。
- `yaobow/shared/src/scripting/angelscript/` 全部是自研实现：`vm.rs`（2950 行，手写 `match opcode` 派发）、`module.rs`（692 行，自己解析模块序列化）、`disassembler.rs`、`trace.rs`、`debug.rs`。
- 宿主调用是自研约定（`ScriptGlobalContext` + `as_params!` + `CallSys` 负序号索引），不是 `asIScriptContext` 那一套。

为什么这样选：

1. **`.csb` 与那个 AS 构建强绑定**：4 字节前缀、若干未解释的 dword、指令编号、float 配置都来自原版编译选项。要"内嵌官方引擎"必须重建**版本与编译选项完全一致**的 C++ 库再写跨语言桥，错一位就全盘读不了。
2. **游戏只用了一个很小的子集**：字符串是唯一引用类型、72/123 条指令、54 个系统函数只用到 6 个。为这点子集内嵌整套 C++ 引擎（还要 5 平台打包 + FFI/AOT）不划算。
3. **自研才能做运行时需要的东西**：`CallSys` 直调宿主、`Yield` 续体、逐帧 `Suspend`、执行 trace、`asdebug` 断点、agent 对拍。

对照（重要）：**PAL5 他们反过来内嵌了原生 Lua 5.0.3**，因为 PAL5 是明文 Lua 源码、需要完整语言语义，自己写解释器风险高；PAL4 是字节码，写解释器反而更省。这正好印证两条研究文档的分工：**PAL4 纯 C# VM；PAL5 原生 Lua / xLua 5.1.5**。

对我们的含义：

- 上游 VM **不是通用 AngelScript 实现**，只是"能跑 PAL4 脚本的子集"：116/123 条指令、54 个系统函数中 48 个是 `panic` 桩、`CallBnd` 空实现。
- C# 版要覆盖同一子集，并补上已知缺口（`LOADOBJ`、`sqrtf`、`string::operator +`）；未知指令/函数的默认行为改成"记日志 + 降级"而不是 panic（见 §10）。
- 我们**不需要实现 AS 语言本身**（没有 parser/compiler/语义检查），只需要解释器 + 宿主表。

## 3. C# VM 实现蓝图

### 3.1 机器模型

```csharp
sealed class AsVm
{
    const int StackSize = 65536;
    byte[] _stack;             // 向下增长，sp 从 StackSize 开始
    int _sp, _fp;
    uint _r1, _r2;
    int _obj;                  // 对象寄存器（堆下标）
    List<AsFrame> _frames;     // (module, functionIndex, pc, fp)
    ScriptModule _module;      // 当前场景模块
    List<string?> _heap;       // 字符串堆（null 已释放）
    uint[] _globals;           // AngelScript 全局变量区（默认 48 个 u32，存档持久化）
    AsGlobalContext _ctx;      // 宿主函数表 + 全局函数表
}
```

### 3.2 执行模型

- `Execute(float dt)`：循环取指、解码、执行；遇到 `Suspend`/`CallSys`/`Ret` 返回（不由宿主函数 push 返回值）。
- 每帧由 director 调用一次；`giWait` 等通过 continuation 继续。
- 多脚本：`task_scripts` 列表支持 `giTimeScript` 周期脚本与主脚本并发；执行顺序为"主脚本 → 各任务脚本"。
- `giArenaLoad` 切换场景时**切换当前 module 与 block 入口函数**；必须防止"切换后继续按旧函数字节流解码"（OpenPAL3 有专门回归测试：`continuation_switching_function_does_not_execute_stale_bytecode`）。
- 调用约定细节：局部变量按 `fp - index*4` 寻址；`Call`(12) 按函数下标切换模块内函数；`Ret` 恢复调用者并令 `sp = fp + param_words*4`；`Suspend`(108) 只返回、下帧从下一条指令继续。
- 错误恢复：
  - 栈越界 → fault → 终止当前脚本（不要抛穿宿主帧）；
  - 宿主可主动 `AbortScript()`（如场景加载失败）；
  - **PAL4 字节码 + 宿主表并非完全栈平衡**，长时间运行 `sp` 会累积漂移（OpenPAL3 观察到 `sp=327404` 对 64KiB 栈），空闲时必须 `RebaseStack()`。C# 要保留同样的恢复策略，不要假设静态平衡。

### 3.3 宿主函数约定（最容易做错的部分）

- 字节码 `CallSys { idx }` 的 `idx` 是**负数**：实际序号 = `-idx - 1`（`-17` → 表下标 16）。
- 参数按声明顺序从栈上 `stack_pop<T>()` 读取；**返回值写 `r1`**，由紧随其后的 `Rret4` 压栈。宿主函数直接 push 栈会导致累积泄漏（PAL4 字节码从不读宿主 push 的栈值）。
- 需要等待的宿主函数返回 `Yield(continuation)`：
  - `ContinuationState.Loop`：本帧继续等待；
  - `Completed`：恢复脚本执行；
  - `Concurrent`：PAL4 未使用/保留。
- C# 建议用与 Rust 版同构的闭包续体：
  ```csharp
  delegate HostResult HostFn(AsVm vm, string name);
  abstract record HostResult { record Completed : HostResult; record Yield(Func<AsVm,float,ContinuationState> Cont) : HostResult; }
  ```
  不建议直接用 `async/await`（调度点、重入、异常语义都要与逐帧驱动严格一致，闭包更可控）。
- 宿主表顺序 = 原版 `Pal4.exe` 的注册顺序，**绝对不能改**。

### 3.4 数值与字符串

- 用 `float` 保持 32 位语义；`double` 指令实现但不用优化。
- 整型除零/取模按 AngelScript 语义处理（参考 OpenPAL3 的 `div(0)`/`xmod(0)` 实现；C# 里 `int.MinValue % -1` 等边界要显式处理）。
- 字符串：解析期 GBK → C# `string`；`Str` 指令压字符串表下标；`string@` 工厂 `ALLOC` 到堆。实测脚本只引用 7 个系统函数：
  `string@`(1712 个函数引用)、`string.operator=`(19)、`string.operator+=`(18)、`string.AddAssignIntToString`(17)、`sqrtf`(4)、`string::operator +`(1)、`string.AssignIntToString`（注册但未被静态引用）。
  **注意**：OpenPAL3 把 `sqrtf` 和 `string::operator +` 注册为 `not_implemented`（panic），如果这两处被执行会崩溃；C# 版本必须补上。

### 3.5 是解释器，不是翻译器；分三层落地

- **不生成 C# 代码**：不把字节码转译（transpile）成 C#。解释器直接执行原始字节流。原因是 `giArenaLoad` 会在运行中切换模块与入口函数、`Suspend/Yield` 把执行按帧切分，转译/codegen 反而更复杂；解释器还让断点、单步、调用 trace 全部掌握在自己手里。
- **三层分工**（避免把"实现 API"误估成写绑定）：
  1. **骨架**：解释器 + 318 项宿主表（未实现项按签名正确消费参数、返回 0、记日志）；
  2. **器官**：264 个 `gi*` 背后的游戏系统——场景/角色/相机/对话/菜单/存档/音频/视频。上游用了约 2.4 万行 Rust 才撑起来，这才是大部头；
  3. **皮肉**：资产层（DFF/BSP/GOB…）+ 缺失系统（战斗/商店/小游戏），与 VM 解耦但决定可玩性。
- **增量策略**：先用日志桩跑通全脚本，按剧情路径统计实际命中，再逐个补真实现。stub 下脚本通常继续跑（例外：`giShowWorldMap` 这类显式等待会挂起，直到有选择）。
- **签名纪律**：宿主函数消费的参数个数/类型必须与原版一致，错一个就会栈错位且累积。宿主表里固化签名，开发期断言 + 运行期栈平衡检查。
- **最小可玩闭环**（可作阶段 3 的验收）：一个场景 + 玩家移动 + 对话 + 场景切换 + 存档，对应约 30–40 个核心 `gi*`。

## 4. 宿主 API 面（本机实测普查）

### 4.1 规模与来源

- 注册表总计 **318** 项 = `global_context.rs` 的 54 个系统函数（`ArrayObject*`、`GCObject_*`、`string.*`、`abs/fabs/sqrtf/sinf/...`）+ `scripting.rs` 的 264 个 `gi*`。54 个系统函数里只有 6 个有实现（`string@`、`string.operator=`、`string.operator+=`、两个 int→string、`abs`），其余 48 个是 `not_implemented`（调用即 panic）。
- 脚本实际引用 **223** 个。
- 序号映射：系统函数占 0–53，`gi*` 从 54 开始。**任何一项缺失/顺序变化都会让后面全部错位**。系统函数里有 3 组重名（`ArrayObjectAt_Generic`、`GCObject_AddRef_Generic`、`GCObject_Release_Generic` 各注册两次），C# 表**不要按名字去重**，必须按注册项逐条保留。
- 获取方式（建议独立于 OpenPAL3 重新提取）：
  1. 从 `Pal4.exe` 的 `asIScriptEngine::RegisterGlobalFunction` 调用序列/字符串表恢复名字与顺序（IDA/Ghidra 或自写扫描器）；
  2. 用 OpenPAL3 的表做交叉校验；
  3. 运行期验证：在 C# 表里每个 index 打印名字，跑 `M01_1_init`，确认 `CallSys -17` 确实是 `string.operator=`、`-55` 是 `giIMMBegin`（本次实测 `M10.func2001` 的调用序列符合）。

### 4.2 使用频率 Top 45（按引用它的函数个数）

| 宿主函数 | 函数数 | | 宿主函数 | 函数数 |
|---|---|---|---|---|
| `string@` | 1712 | | `giFlashInBlack` | 253 |
| `giPlayerLock` | 948 | | `giIMMBegin` / `giIMMEnd` | 243 |
| `giPlayerUnLock` | 936 | | `giPlayerSetDir` | 238 |
| `giCameraSetMode` **[空]** | 863 | | `giCameraRunSingle` | 223 |
| `giPlayerCurrentSetAng` | 772 | | `giCameraPrepare` | 222 |
| `giPlayerCurrentSetPos` | 740 | | `giSetObjectVisible` | 218 |
| `giArenaReady` **[空]** | 734 | | `giPlayerWalkTo` | 215 |
| `giArenaLoad` | 651 | | `giCameraSetCollide` **[空]** | 202 |
| `giOpenWeather` **[空]** | 514 | | `giPlayerSetAng` | 174 |
| `giNpcResumeBeh` **[空]** | 512 | | `giPlayerSetPos` | 173 |
| `giCurrentPlayerFaceToNpc` | 509 | | `giPlayerDoAction` | 168 |
| `giNpcFaceToCurrentPlayer` | 478 | | `giSetNpcVisible` | 166 |
| `giNpcResetDir` | 478 | | `giPlayerSetVisible` | 166 |
| `giTalk` | 442 | | `giPlayerEndAction` | 164 |
| `giRandTalk*` **[空×3]** | 386 各 | | `giPlayerUnHoldAct` | 158 |
| `giCameraAutoSeek` **[空]** | 297 | | `gi2DSoundPlay` | 156 |
| `giWait` | 289 | | `giPlayerCurrentSetVisible` | 156 |
| `giFlashOutBlack` | 287 | | `giCameraSeekToPlayer` | 128 |
| `giSetPortrait` | 254 | | `giArenaReadyRestore` **[空]** | 123 |

（**[空]** = OpenPAL3 里是仅取参、无行为的 handler。）

### 4.3 OpenPAL3 的空实现清单（93 个被脚本引用）

按影响排序（括号内为引用函数数）。另有 3 个特殊项：`giArenaGetName` / `giArenaGetArea` 被注册到 `not_implemented`（调用即 panic），`giCameraRunCircle` 是 warn + 返回 1：

- **相机**：`giCameraSetMode`(863)、`giCameraAutoSeek`(297)、`giCameraSetCollide`(202)、`giCameraSetDistOptEnable`(40)、`giCameraCtrlYPR`(3)、`giCameraCtrlDist`/`giCameraCtrlYPRD`
- **场景就绪/提示**：`giArenaReady`(734)、`giArenaReadyRestore`(123)、`giArenaHint`(3)、`giArenaSkillEnable`(3)
- **天气/表现**：`giOpenWeather`(514)、`giCloseWeather`(7)、`giEffectPlay*`(3–29)、`giCGEffPlay/Stop`(17)、`giMSTBlendIn/Out`(4/1)、`giEnableShadow`(4)、`giEnableSTS`(3)、`giEventVolumeVisible`(42)、`giFlashOutRed`(1)
- **NPC 行为/情感**：`giNpcResumeBeh`(512)、`giNpcPauseBeh`、`giNpcSetEmotion`(17)、`giNpcResetEmotion`(5)、`giNpcCreate`(1)、`giNpcDelete`(1)、`giNPCFlyTo`(4)
- **随机闲聊**：`giRandTalk` / `giRandTalkPush` / `giRandTalkRelease`（386 各）
- **商店/战斗/小游戏**：`giStartTradeSystem`(45)、`giStartCombat`(21)、`giAddCombatMonster`(21)、`giConfigCombat*`(15–17)、`giStartJigsawGame`(12)、`giStartPuzzleGame`(5)
- **UI 弹窗**：`giShowSignpost`(26)、`giShowHint`(24)、`giShowQuestDialog`(19)、`giShowTutorial`(15)、`giShowInnDialog`(6)、`giShowPoetry`(2)、`giStartUiTimer`/`giPauseUiTimer`/`giClearUiTimer`/`giResumeUiTimer`
- **Misc**：`giSetTempGameState`(34)、`giHideGASkillObject`(36)、`giMonsterSetHide`(52)、`giMonsterStopPursuit`(76)、`giAddPlayerFavor`(20)、`giSetMinimapLevel`(9)、换装 `giPlayerGarb1/2`、宠物 `giPetShow`、`giPlayerTakeARest`(12)、`giSystemExchange`、`giWorldMapSetState`、`giUnknown`(101)、`giGotoLogo(W)`
- **注意**：`giUnknown` 是当前源码对宿主槽 90 的标签，原版声明和副作用待确认。Steam 字节码静态扫描得到 29 个模块、136 个调用点。`giArenaReady` 在 OpenPAL3 中为空实现，原版语义待确认。

## 5. 资产层（真正的工程量）

### 5.1 与 PAL3 的复用关系

PAL3 与 PAL4 的几何/场景格式**几乎不重叠**：

| 能力 | PAL3（SharpDemo 已有） | PAL4 | 复用 |
|---|---|---|---|
| 归档 | CPK（magic `RST\x1a`） | **同 magic**（已用 xxd 验证） | 容器可复用，需验证条目命名/哈希 |
| 模型 | MV3 / MSH / CVD | **RenderWare DFF** | 不复用 |
| 场景 | SCN/CVD | **BSP(DFF) + GOB + EVF + NPC + CAM + ltmap** | 不复用 |
| 贴图 | TGA/BMP/DDS | 同 | 复用 |
| 视频 | Bink（RuntimeBinkVideo） | 同 | 复用 |
| 音频 | AudioManager | MSS `.smp` + mp3 | 部分复用，需 `.smp` 解码 |
| UI | UMG/RuntimeWidgetLayout | CEGUI 资源（`ui.cpk`） | 框架复用，资源/布局需新做 |

### 5.2 需要新建的格式层（C# 估计）

| 格式 | 内容 | OpenPAL3 参考规模 |
|---|---|---|
| `.dff` / rwbs | RenderWare 模型、几何、材质、蒙皮、Frame/Atomic、World、Extension | ~4.3k 行 Rust（`fileformats/rwbs`）+ `loaders/dff.rs` 2k |
| `.bsp` | 场景静态世界（本质是 DFF + 光照贴图 UV） | `loaders/bsp.rs` 145 行 |
| `_ltMap.cfg` / lightmap | 世界光照贴图 tint/intensity | `pal4/ltmap.rs` 121 行 |
| `.gob` | 场景物件：类型、固定属性、GOM 任务、机关 | `pal4/gob.rs` 1087 行 |
| `.evf` | 事件/触发器 | `pal4/evf.rs` 82 行 |
| `.cam` | 相机关键帧 | `pal4/cam.rs` 94 行 |
| `database.cpk` | 物品/装备/技能/怪物/商店表 | `pal4/database.rs` 302 行 + `docs/pal4_gameplay_reference.md` 1887 行 |
| `.anm` | 骨骼/刚体帧动画 | `loaders/anm.rs` 82 行（帧数据在 rwbs） |
| `.smp` | MSS 音频 | `loaders/smp.rs` 15 行 |
| 特效 | `Effect.cpk`/`MatFX.cpk` | 需单独评估 |

### 5.3 UE5 渲染映射建议

- **BSP 世界**：按材质分组生成静态网格（运行时 DynamicMesh 或离线转 UAsset）；光照贴图作为独立 UV1 + 自发光/unlit 叠加材质，保留原版烘焙观感。PAL4 场景带 `_water.dff`、天空盒、天气，需要单独处理。
- **DFF 角色/NPC**：C# 解码 HAnim、Skin 和 ANM，采用运行时 CPU 蒙皮和 UE 网格上传。云天河已走通。后续按第 12.5 节的移动端测量评估 GPU 顶点变形。
- **GOB 物件**：Actor + 刚体/UV 动画组件；机关（门、开关、平台）用 C# 机制层驱动。
- **菜单/对话**：UMG。OpenPAL3 是"原生复刻 CEGUI 界面"，我们不必逐像素复刻，先做功能等价的 UMG。
- **迭代策略**：先运行时解析（和 PAL3 一致，改数据即可见），移动端性能不够再上离线转换管线。

## 6. 游戏系统：OpenPAL3 已实现 vs 缺失

### 6.1 已实现（可作行为规格）

| 模块 | 内容 |
|---|---|
| `session.rs` / `modes.rs` | 启动菜单、新游戏/读档、StartMenu/Story 模式 |
| `director.rs` | 帧驱动、模式切换、agent 命令 |
| `scene.rs` / `asset_loader.rs` | 场景装配（BSP/GOB/NPC/EVF/水域/天空） |
| `mechanisms.rs` (3203) | 机关：门、开关、电梯、滚石、翻板、组合运动、相机裁剪平台 |
| `platforms.rs` / `platform_motion.rs` | 平台运动学（线性/旋转/组合/返回/带停留） |
| `native_dialog.rs` (962) | 原生对话框：头像、说话人、分页、打字机、选项 |
| `menu_state.rs` / `menu_preview.rs` / `save_slots.rs` | 系统菜单（状态/物品/装备/系统四个页签）、存档槽预览、3D 预览 |
| `rewards.rs` (1254) | 奖励、宝箱结算、拾取、提示 |
| `transition.rs` (1003) | 场景切换、加载遮罩、淡入淡出 |
| `persistent_state.rs` (1297) | 剧情 flag、队伍、背包、场景状态（自定义 JSON 存档） |
| `gameplay.rs` / `rewards.rs` | 战斗外数值：等级、金钱、好感、配方 |
| `audio` / `video` | BGM/SFX、Bink 播放与跳过 |
| `uv_anim.rs` | 云/水 UV 动画 |
| `agent.rs` + `pal4_planner` | 自动化：状态、触发器、对象、对话选择、世界地图、trace、截图 |

### 6.2 缺失（必须自己做）

1. **战斗系统**：`giStartCombat` / `giAddCombatMonster` / `giConfigCombat*` 全空。PAL4 是回合制 + 连携技/五灵相克，需要战斗数据、战斗场景（`CombatWorld`）、UI、AI、技能/效果、胜负结算与剧情回填。OpenPAL3 的 `transition.rs` 注释也明确把"剧情↔战斗往返"列为未来工作。
2. **商店/交易**：`giStartTradeSystem`（45 处引用）空实现；`shopdb.db` 只有解码工具。
3. **魔法/锻造/任务菜单**：状态/物品/装备/系统四个页签可用，**Magic / Forging / Task 页签被禁用**；`giAddPrescription` 空；`giCheckMagicMastered` 恒返回 1 以跳过新手教学。物品效果只保留确定性的 HP/MP 回复，复活/状态/战斗专用道具被刻意禁用。
4. **小游戏**：`giStartPuzzleGame`（5）、`giStartJigsawGame`（12）；结果恒为 1。
5. **世界地图 UI**：只有选择逻辑（`giShowWorldMap` 挂起等 `(scene, block)` 选择，`giWorldMapSetState` 空），**没有渲染的地图界面**；真实玩家没有 agent 代为选择时会一直等。
6. **表现层**：相机模式/自动跟随/碰撞、特效播放（`giEffect*`、`giCGEff*`、`giMSTBlend*`、红闪）、天气、随机闲聊、UI 提示/教程/诗签/招牌、临时状态（`giSetTempGameState`）、`giCameraRunCircle`（warn + 返回 1）。
7. **动作重复次数**：`giPlayerDoAction` / `giNpcDoAction` 的正数标志被当作"播放一次"（TODO 标注 ">0 means playing n times"）。
8. **开始菜单二级按钮**：选项 / 影片 / 关于 无响应。
9. **原版存档兼容**：OpenPAL3 用自己的 JSON 存档（100 槽、含缩略图、原子写入），不支持旧 `.sav` 迁移。若要读原版存档需额外逆向。
10. **平台功能**：Steam 成就/云存档不需要。

## 7. 方案对比

| 方案 | 可行性 | 说明 |
|---|---|---|
| **A. 纯 C# 字节码 VM（推荐）** | ✅ | 直接解释 `.csb`；无原生依赖；桌面+移动同一份代码；调试/插桩最方便 |
| B. 官方 AngelScript C++ 库 + P/Invoke | ❌/低 | `.csb` 是 AS 模块序列化，但只有**版本与编译选项完全一致**的官方库才可能读（4 字节前缀、未解释 dword、指令编号都要对上）；还要原生库 + 多平台打包 + AOT 反向回调 |
| C. `.csb` → 官方字节码再喂官方 VM | ❌/低 | 格式已经是 AS 序列化，没有"转换"环节；等价于方案 B 的版本锁定与原生库限制，收益为零 |
| D. 用社区反编译的 `.as` 源码重新编译 | ❌ | 反编译不完整（社区只发布了部分场景）、不能作为发行依赖；还需要编译器与宿主绑定 |

补充：上游 OpenPAL3 自己也没有内嵌 AngelScript 引擎、而是自研解释器（见 §2.3），这是方案 A 最直接的旁证。社区另有 PAL4 反编译脚本项目（Gitee `betesla/pal4_-high-resolution` 的 `Rescirpt.zip`，B 站有发布视频），可用于**阅读语义**（如 `func7006` 到底做什么），但不适合作为运行时方案。

## 8. 分阶段计划（量级参考，不是承诺）

### 阶段 0：数据基线 + C# 解析器（3–5 天）

- C# 写 `.csb` 容器解析器 + 37 模块单元测试（对齐 `csb_inspect` 的 fns/strings/globals 统计）。
- 从 `Pal4.exe` 提取 318 项宿主函数名与顺序，生成数据表；与 OpenPAL3 表交叉校验并写断言测试（`Table[16] == "string.operator="`、`Table[54] == "giIMMBegin"`）。
- 把本机 opcode/API 普查结果固化为回归测试。
- 测试输入用环境变量指向本机安装（如 `PAL4_ROOT`），**不要把 `.csb` 或任何游戏数据提交到仓库**（OpenPAL3 的原始数据测试也是 `#[ignore]` + 环境变量门控）。

### 阶段 1：VM 核心（2–3 周）

- 解码器（`INST_LENGTH` + 操作数）、解释器（72 条实际指令 + 其余按需）、栈/帧/堆/全局。
- 宿主分发 + `Yield` 续体 + `Suspend` + 错误恢复。
- 用 `M01_1_init` 跑通到第一个 `giArenaLoad`，并输出"宿主调用序列 trace"与 OpenPAL3 对拍。
- 目标：`M01_1_init → M01_3_init` 的调用序列一致。

### 阶段 2：资产层 + 场景可视化（4–8 周）

- CPK 验证 → DFF/RWBS 解析 → UE 网格/材质；BSP + ltmap；GOB/EVF/NPC/CAM/DB。
- 一个完整场景（M01 青鸾峰）可视化 + 玩家/NPC 放置 + 基础动画。
- 这是第二个技术风险闸门：DFF 蒙皮/材质/光照贴图的观感与性能。

### 阶段 3：游戏系统（6–10 周）

- 菜单/存档/对话/机关/平台/相机/音频/视频/世界地图。
- 以 OpenPAL3 的行为为规格，逐系统对齐；补齐 93 个空实现中影响剧情流的项（相机模式、`giSetTempGameState`、UI 计时器、NPC 行为）。
- 主线自动化验证：复用 PAL3 的自动化入口 + 截图对拍。

### 阶段 4：战斗/商店/小游戏（8–16 周，可独立评估）

- 无上游参考，需逆向原版或按数据表重新设计；建议先做"数据表 + 简化战斗"，再谈连携技/五灵/特技演出。

### 阶段 5：移动端（2–4 周）

- Android arm64 / iOS arm64（Mono + CoreCLR）打包与性能；解释器是纯托管代码，无 PAL5 那样的原生库/AOT 回调问题。

## 9. 许可与实现独立性

- OpenPAL3 仓库 `LICENSE` 是 **GPL-3.0**。逐行翻译 Rust 代码 = 衍生作品，会传染 GPL。
- 建议的独立实现边界：
  - **事实/接口**：`.csb` 字节布局、指令编号与语义、318 项注册顺序、`gi*` 名字与参数签名、各种文件格式的字段布局 —— 这些是逆向得到的事实，用我们自己的 C# 代码与测试表达；
  - **不复制**：Rust 的函数结构、注释、测试夹具；不把 OpenPAL3 的代码"机械翻译"过来；
  - **可交叉验证**：用 OpenPAL3 作为行为 oracle（跑同一脚本比对宿主调用序列），但产物是我们自己的实现。
- AngelScript 本体是 zlib 许可；我们只实现字节码解释器，不链接其代码。
- 游戏数据（`.csb`/资产）版权归原厂，不随仓库分发；普查/测试只在本机正版数据上跑。

## 10. 风险清单

| 风险 | 影响 | 缓解 |
|---|---|---|
| 宿主表序号错位 | 所有脚本调用语义错乱（可能静默） | 从 exe 独立提取 + 顺序断言 + 运行期名字日志 |
| 越界/未知宿主索引、未实现指令 | 继续执行可能破坏栈或剧情状态 | C# 记录并终止当前脚本。已有签名的兼容桩消费参数并赋明确返回值 |
| 模块全局区为空 | `Pga`/`Movga4` 正下标访问在 OpenPAL3 会 panic（PAL4 模块 globals 均为 0） | C# 侧按"未知全局读 0、写忽略 + 警告"处理，并统计命中 |
| 战斗系统缺失 | 主线可通但玩法不完整 | 单列阶段；先简化战斗 |
| DFF/RWBS 蒙皮、动画、材质 | 角色/场景观感与性能 | 先做单场景 spike；参考 rwbs 规格独立实现 |
| BSP 光照贴图迁移 | 场景过暗/过曝 | 保留原版 lightmap 自发光通路，不强行用 Lumen 重算 |
| 93 个空实现的语义不明 | 剧情分支/表现不对 | 逐个看原版行为或反汇编；优先剧情相关项 |
| 栈漂移/脚本异常 | 长会话后脚本全挂 | 复刻 fault + rebase 策略，加长跑测试 |
| 原版存档兼容 | 玩家存档不可用 | 明确不支持，或单独立项 |
| GBK 文本 | 乱码/长度错误 | 解析期转 UTF-16，UI 边界统一 |
| 许可 | 开源时 GPL 传染 | 独立实现 + 记录 clean-room 过程 |

## 11. 最终建议

1. **走纯 C# 字节码 VM（方案 A）**，不要引入 AngelScript 原生库。PAL4 的"AngelScript 麻烦"在发行版形态下已经被消解：没有源码、没有编译器、只有固定指令集；上游 OpenPAL3 也是自研 Rust 解释器（§2.3），不是官方引擎。
2. **保留完整的剧情回归**：当前 C# 全库解析和首段跨场景脚本回归通过。其余剧本、宿主语义和上游逐调用对拍继续独立验证。
3. **以已验证的青鸾峰为资产基线**。原版贴图、光照、走入剧情与云天河动画已经接入。下一步集中验证动作时序、GOB、NPC 和其他场景的玩法切换。当前状态与命令见第 12 节。
4. **战斗/商店/小游戏按产品目标裁剪**：只做剧情体验可以先跳过（OpenPAL3 已证明能推进剧情）；要完整可玩则需单列预算。
5. **与 PAL5 的关系**：PAL4 应优先。它的 VM 更简单、上游完成度高、资产虽新但格式有完整参考，而且能复用 SharpDemo 的移动端/UMG/Bink/自动化基础设施。

## 12. 当前开发基线（2026-11-29，`pal4` 分支）

之前的原型用了两套宿主。现在 CLI 和 UE 都运行 [Pal4GameSession](../../Script/Pal4.Core/Game/Pal4GameSession.cs)。Core 持有 VM、场景和数据子块、玩家位置、碰撞、EVF、对白等待和周期脚本。UE 的 [APal4Driver](../../Script/Pal4.Frontend/APal4Driver.cs) 负责 WASD 输入、坐标映射、网格上传和 JSON→UMG，仍由 GameHost 通过 `IGameModule` 加载。PAL3 和 PAL3A 继续使用原入口。

### 12.1 VM 和玩法

- `AsVm` 按 ABI 槽执行宿主调用，检查 `gi*` 实际弹栈字节数。每个会话拥有自己的宿主绑定；普通返回值桩写明确默认值。`giCheckMagicMastered` 显式允许跳过尚未接入的魔法教程，并计入桩调用。`giUnknown` 的声明仍未知，命中时中止当前脚本。Steam 数据里有 29 个模块引用该槽。
- `giArenaLoad` 保留数据子块，先解析目标入口，再切换场景并清理旧块的周期任务、移动、对白和可见性状态。`giTimeScript(180, ...)` 按 60 Hz 解释为 3 秒，当前采用空闲时运行的单任务模型。实测开场结束后，`func9001` 在第 181 个空闲 tick 开始。
- 真实玩家移动在 PAL4 的 XZ 平面进行，取地面 DFF 高度并用墙体 DFF 阻挡。EVF 使用 4 个或 8 个原始角点，按移动线段与平面或盒体相交派发。脚本移动仍用直线插值，随原版动画和寻路接口接入再细化。
- NPC 动作、CAM、头像、配音、战斗与商店仍有占位语义或桩。当前验收只覆盖青鸾峰到洞口的选定剧情路径。

### 12.2 RWBS、DFF 与 BSP

`1_wall.dff` 的 RWBS 头为 12 字节，`length` 记录 payload 长度。`STRUCT` 是原始字段叶块。`FRAME_LIST` 从 `0x24` 起，`0x24 + 12 + 0xd0 = 0x100` 正好落在 `GEOMETRY_LIST`。两条 Frame 各 56 字节，顺序为 `right/up/at/pos`、父索引和矩阵 flags，后面是 `0xb0`、`0xbc` 两个扩展块。旧的 `0xf4` 失败发生在帧扩展的字符串内。

[DFF 读取器](../../Script/Pal4.Core/Formats/DffFile.cs) 保留 Frame、Geometry/Atomic 绑定、顶点颜色、UV、材质共享索引、贴图与 mask 名称以及插件位置。`1_wall.dff` 有 1,068 顶点和 1,058 三角形，三角形区从 `0x144` 开始。`1_floor.dff` 有 942 顶点和 1,339 三角形。从 `PALActor.cpk` 读取的 `101/101.dff` 有 134 个 Frame、131 个几何和 131 个 Atomic。角色加载器继续读取其中的 Skin/HAnim 插件。

[BSP 读取器](../../Script/Pal4.Core/Formats/BspFile.cs) 读取独立的 RW `WORLD` 及 plane/atomic sector，校验父块边界、扇区计数和顶点索引。青鸾峰 `PALWorld/m01.cpk` 的 `1/1.bsp` 有 38 个叶 sector、21,313 个顶点、14,212 个三角形及两组 UV。469 个材质槽中 466 个读到了 lightmap 名。`1_ltMap.cfg` 的四个 float 为 `(0.73, 0.80, 1.0, 0.0)`，零强度按 `1.0` 处理。

[Pal4WorldAssets](../../Script/Pal4.Core/Game/Pal4WorldAssets.cs) 在当前 BSP 目录内查找 DDS，按漫反射和光照贴图组合拆分网格，提交每组三角形及其两组 UV。同名 atlas 在不同场景块独立读取。[DXT5/BC3 解码器](../../Script/Pal4.Core/Formats/DdsBc3Reader.cs) 读取 DDS 首层 mip 的 RGBA8，含漫反射 alpha。

[UE 材质适配](../../Script/Pal4.Frontend/Pal4WorldView.cs) 复用已有 ProceduralMesh、RGBA 上传和 `M_Pal3Tex` 材质族。UV0 用于漫反射，UV1 用于光照。CPU 依据场景配置预处理光照贴图，再用材质 tint 恢复光照倍率。首版采用 OpenPAL3 的近似光照项 `(lightmap × 1.5 × intensity + 0.3) × diffuse × tint`，并将 UV1 限在 atlas 的边缘像素中心内。切换场景块时清除网格、材质与贴图引用。

### 12.3 场景背景与云天河

- BSP 场景同时加载关卡提供的 `_sky.dff`、`_clip.dff` 与 `_clipNA.dff`，使用同一场景块的 DDS。正版 `M01/1` 只提供 `1_clipNA.dff`，UE 实拍显示洞内相机压低并缩短跟随距离后的石门和通道；相机会沿目标到镜头的线段检测墙体。原版 `M02/1` 的天空、两类背景附件均已在 UE 加载并以调试相机实拍。
- [Pal4ActorAssets](../../Script/Pal4.Core/Game/Pal4ActorAssets.cs) 读取 `PALActor.cpk` 的原版云天河 `101`。按 Right To Render 选择 126 个 Atomic，保留 133 根骨骼、约 7,000 个顶点和 6,944 个三角形，按 5 张贴图合并为 5 个绘制分区。以 HAnim ID、骨骼索引和帧表顺序分别映射 inverse bind 和 ANM 轨道。正版 56 个 type-1 ANM 均成功读出，在每个动作的开始、中点、结束采样，全部产生有限坐标。
- [Pal4PlayerView](../../Script/Pal4.Frontend/Pal4PlayerView.cs) 通过现有 UE 接口上传模型和 PNG，并以 30 Hz 上限更新 CPU 蒙皮。UE 开场实际播放了 `C01/C02/C03`（站立/走/跑）以及 `J13`、`J23` 等动作，12 句对白完成后返回站立。当前脚本动作使用次数或末帧保持，AMF 事件和动作结束等待仍待接入。
- 本机 UE 实拍均为 1600×900。青鸾峰用开场后的默认相机，室外截图用调试相机验证背景，正式进场出生点仍待验收。 [青鸾峰与云天河](../../Saved/Screenshots/Pal4-Qingluan-YunTianhe-UE.png) · [M02/1 室外天空与植被](../../Saved/Screenshots/Pal4-M02-1-Outdoor-UE.png)

### 12.4 复测结果

| 验证 | 结果 |
|---|---|
| Steam `script.cpk` | 37/37 个 CSB，1,802 函数，21,621 字符串 |
| 场景入口 smoke | 34 个入口，120 帧上限，零 fault/abort，23 次桩调用 |
| 全 `*_init` smoke | 125 个入口，40 帧上限，零 fault/abort，68 次桩调用 |
| 开场 | 12 句对白，`global[0]` 从 10300 到 10400。以 UE 的 1.4 秒对白计时独立验证通过 |
| `play --walk` | 从开场位置以 5 单位步长移动 140 步，跨过 `ev_M01_1_6` 触发猪妖追逐。继续以手动派发 `ev_M01_1_7`，往返 `M01/1 ↔ Q01/Q01`，合计 188 句对白、`global[0]=11100`、120 次桩、零 fault/abort。帧预算耗尽且脚本仍在运行时返回失败 |
| 资产与边界 | 青鸾峰地面/墙体 DFF、角色 `101` DFF、青鸾峰、`M01/2` 及石沉溪洞 BSP 均通过。篡改内存样本中 Frame STRUCT 的长度后，读取器拒绝越过父块 |
| `bsp --textures` | 青鸾峰、`M01/2`、石沉溪洞昼夜版的网格分区、DDS 解码和光照处理均通过。青鸾峰 168 个分区，保留 14,212 个三角形，161 张漫反射与 5 张光照图全部读通，首层 RGBA 合计 56.5 MiB。三张青鸾峰贴图与石沉溪洞两张带透明度的贴图均与独立解码器逐字节一致 |
| 构建 | 刷新原生绑定后，`BuildUserGlue`、`BuildUserSolution` 和 `dotnet build Script/ManagedSharpDemo.sln` 均通过。Win64 原生验证采用已编译引擎和项目模块重链。UnrealSharp 子模块中两条 `Fatal` 日志后的不可达语句已在本机移除，解决 MSVC `C4702`，修复仍在工作树中 |
| UE 实拍 | `M01/1` 加载 168 个 BSP 分区、1 个背景附件分区和云天河的 5 个绘制分区。UE 上传按正确绕序提交地面，开场完成 12 句对白，`global[0]=10400`，零 fault/abort。`M02/1` 加载 2 个天空分区、7 个 clip 分区和 6 个 clipNA 分区 |

在 SharpDemo 根目录执行。`$data` 也可换成 Steam 安装的其他位置。

```powershell
$data = 'E:\Program Files (x86)\Steam\steamapps\common\Chinese Paladin 4\gamedata'
$cli = 'Script/Pal4.Cli/Pal4.Cli.csproj'
dotnet build $cli
dotnet build Script/Pal4.Frontend/Pal4.Frontend.csproj

dotnet run --no-build --project $cli -- verify "$data\script.cpk"
dotnet run --no-build --project $cli -- smoke "$data\script.cpk" 120
dotnet run --no-build --project $cli -- smoke "$data\script.cpk" 40 --all-init
dotnet run --no-build --project $cli -- play "$data\script.cpk" "$data\scenedata.cpk" --walk
dotnet run --no-build --project $cli -- evf "$data\scenedata.cpk" M01 1
dotnet run --no-build --project $cli -- rwbs "$data\scenedata.cpk" M01/1/1_wall.dff 3
dotnet run --no-build --project $cli -- dff "$data\scenedata.cpk" M01/1/1_wall.dff
dotnet run --no-build --project $cli -- bsp "$data\PALWorld\m01.cpk" 1/1.bsp --textures
```

UE 起点为 `M01/1`。`PAL4_DATA_PATH` 接受安装或 `gamedata` 目录。GameHost 命令包括 `status`、`advance`、`fire <事件名>`、`scene <场景>/<块>` 和 `global <槽>=<值>`。PAL4 对话 JSON 已加入项目打包清单。

### 12.5 CPU 蒙皮与 GPU 迁移条件

当前保留 CPU 蒙皮。云天河稳定播放时以 30 Hz 为上限采样并更新网格，每次更新向 UE 提交完整的顶点位置和法线。Win64 已验证这条路径能驱动模型和开场动作。移动端耗时和同屏多角色的成本仍待测量。

性能验收分别记录 ANM 与骨骼姿态采样、CPU 顶点变形、UE 网格上传三个阶段。先测单角色，再增加同屏角色，在目标设备上核对帧时间和帧预算。如果变形或上传成为瓶颈，再评估把顶点变形移入 UE GPU 路径。ANM 解码、骨骼姿态采样和脚本动作时序继续由 C# 负责。

### 12.6 下一验收点

1. 青鸾峰已通过 Win64 UE 游戏模式截图验证。接下来验收石沉溪洞昼夜画面、色彩空间与透明裁切，并测量首层 RGBA 上传、分区数量及加载时间。DDS 现已覆盖 DXT1、DXT3、DXT5 与 24/32-bit RGB，9 个归档共 1,846 张纹理解码零失败（DXT3 25 张、未压缩 RGB 2 张）。独立 mask 贴图仍待覆盖（PALActor 的 12,475 个材质中仅 19 个引用 alpha 纹理，去重后 4 个名称），移动端也待覆盖。
2. 验收云天河手动走跑和剧中动作时序，后续接入 AMF、角色切换与其他骨架或 ANM 类型。场景背景的 UVA 滚动、水面与天气仍有待补齐。
3. 继续把 GOB、NPC 与 CAM 接进共享会话，补齐脚本依赖的等待和可见性语义，并验证室外场景的脚本出生点和正常玩法切换。

## 附录 A：本机实测命令与结果
```bash
# 1) 模块解析（37/37 OK）
MSYS_NO_PATHCONV=1 ./target/release/csb_inspect.exe \
  --root "E:\Program Files (x86)\Steam\steamapps\common\Chinese Paladin 4"

# 2) opcode 直方图（汇总见 §2.2）
... --histogram

# 3) 剧情目录 / 宿主 API 普查（36 scenes / 252 blocks / 318 sysfns）
./target/release/pal4_plot_dump.exe --root "..." --out pal4_plot.json

# 4) LOADOBJ 定位（仅 M10.func7006，3 处）
... --file M10 --disasm func7006
```

- `M10.func7006` 的 `LOADOBJ` 上下文：
  ```
  0a70 Alloc { this: 0, index: -14 }
  0a7c Rdsf4 { index: 7 }
  0a82 CallSys { function_index: -17 }   # string.operator=
  0a8a LoadObj { param_index: 7 }
  0a90 Psf { index: 4 }
  0a96 Free { obj_type: 0 }
  ```

## 附录 B：关键文件索引（OpenPAL3 相对路径）

| 内容 | 路径 |
|---|---|
| VM 解释器 | `yaobow/shared/src/scripting/angelscript/vm.rs` |
| 模块容器解析 + 指令长度表 | `.../angelscript/module.rs` |
| 宿主表 / 系统函数 / string 语义 | `.../angelscript/global_context.rs` |
| 反汇编器 | `.../angelscript/disassembler.rs` |
| 执行 trace | `.../angelscript/trace.rs` |
| PAL4 宿主函数实现（264 个） | `yaobow/shared/src/openpal4/scripting.rs` |
| PAL4 会话/状态 | `.../openpal4/vm_context.rs`、`session.rs`、`director.rs` |
| 场景/机关/平台 | `.../openpal4/scene.rs`、`mechanisms.rs`、`platforms.rs` |
| 对话框/菜单/存档 | `.../openpal4/native_dialog.rs`、`menu_state.rs`、`save_slots.rs` |
| PAL4 格式层 | `yaobow/fileformats/src/pal4/*.rs` |
| RenderWare | `yaobow/fileformats/src/rwbs/*.rs`、`yaobow/shared/src/loaders/dff.rs` |
| 剧情目录/API 普查工具 | `tools/pal4_plot_dump/` |
| 调试工具（AS 断点/反汇编） | `tools/asdebug/` |
| 计划器（自动化推进剧情） | `tools/pal4_planner/` |

## 参考

- OpenPAL3：`D:\Code\OpenPAL3`（本机），`master@b19489e0`。
- 本机 PAL4 正版数据：`E:\Program Files (x86)\Steam\steamapps\common\Chinese Paladin 4`（Steam 版，全部资产在 CPK 内）。
- AngelScript 官方（zlib）：https://www.angelcode.com/angelscript/
- 社区 PAL4 反编译脚本（仅作阅读参考，不可作为运行依赖）：
  - Gitee `betesla/pal4_-high-resolution` release `Rescirpt.zip`（青鸾峰/石沉溪洞）
  - B 站"仙剑4反编译脚本发布[体验版]"
- 本仓库既有研究：`Docs/PAL5/PAL5_RUNTIME_STRATEGY_2026-11-29.md`（Lua 路线对比）、`Docs/PAL5/PAL5_OPENPAL3_STATIC_ANALYSIS_2026-11-28.md`。


## 后续进展（2026-12-01）

- **`giUnknown` 槽 90**：原版 `launch.exe` 只有说明「设置人物与镜头夹角对齐，同步方式: 不支持」；当前在 `Q01.func2002`、`M01.func2005` 两个无参数站点放行，其他调用点仍保持 guard。
- **场景入口**：Q01/N02、N03 回退 `Q01_N01_init`；没有 init 的块按 data-only 加载，`giArenaLoad`/`StartScene` 不再因缺 init abort。
- **剧情**：剧情点扩到 8 个，含 `M01/3` 11400、`Q01/Q01` 11400、树屋 `Pal4B` 过场后的 `M02/1` 20200、太平村初入 20200 和离开 20600；木屋 N02 55 句→11500，N03 76 句→`M02/1` 20200。下山 `LinkObj01` 的交互按原版水平 XZ 邻近判定，`func1001` 进入 `M02/3`；石头/草药走 GOB `GET_ITEM` 内置拾取。EVF 触发体按“底环+顶环”棱柱解析任意偶数顶点，太平村出口 `ev_Q02_Q02_14`（6 顶点）恢复触发并进入 `M03/1`。
- **移动**：Walk/Run 改成原版 75/150（OpenPAL3 PAL4 director），手动移动 150 + C03，UE 模拟 delta 上限 0.05s；移动时 locomotion 优先于剧情动作，动作 sync/时长与走跑混合仍待补。
- **界面/视频**：原版 `loading.xml` 全屏底/四帧精灵/遮罩/缓动；Mac Bink 运行时转换 + `Saved/Movies/PAL4` 缓存；桌面 GameAndUI + 光标常驻 + 右键镜头。
- 最新复测、截图和待办见 [PAL4 开发入口](README.md)。
