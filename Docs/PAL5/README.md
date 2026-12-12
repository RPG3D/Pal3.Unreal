# PAL5（仙剑奇侠传五）移植文档

| 文档 | 内容 |
|---|---|
| [协作与待办](Collab/README.md) | 分工、任务队列、问题交接与结论索引 |
| [PAL5_RETAIL_REFERENCE](PAL5_RETAIL_REFERENCE.md) | 地形、草、烘焙光照和水面的原版数据与截帧对照 |
| [PAL5_PORTING_IMPLEMENTATION_2026-12-11](PAL5_PORTING_IMPLEMENTATION_2026-12-11.md) | 剧情流程 UE5 基线（已自动跑到主线结局 flag177）：工程结构、Lua-CSharp 运行时、已移植格式、剧情链/分支/选图、关键修复、运行/截图命令、缺口 |
| [PAL5_RUNTIME_STRATEGY_2026-11-29](PAL5_RUNTIME_STRATEGY_2026-11-29.md) | Lua VM 路线研究（原生 Lua vs 纯 C#），仍可作为 VM 替换依据 |
| [PAL5_OPENPAL3_STATIC_ANALYSIS_2026-11-28](PAL5_OPENPAL3_STATIC_ANALYSIS_2026-11-28.md) | OpenPAL3 PAL5 支持面的早期静态分析（历史记录；第一幕已在 2026-12-11 实际跑通） |

相关实现：

- `Script/Pal5.Core`：数据层 + Lua 主机层 + 角色蒙皮
- `Script/Pal5.Frontend`：UE 场景/角色/对白/镜头
- `Script/Pal5.Cli`：headless 探针
- `Script/Tools/make_pal5_materials.py`：`/Game/PAL5/Materials` 材质生成
