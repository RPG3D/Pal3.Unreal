# PAL5 结论索引

这里只保留容易误判的结论。原始数据和验证过程见[原版对照](../PAL5_RETAIL_REFERENCE.md)。

| 主题 | 已确认的范围 | 依据 |
|---|---|---|
| 地形和草 | Steam v20 的 `.mp` 保存烘焙色和草记录，图集查 `G_textureConfig.ini`。`.ctr` 是碰撞树。 | 原版对照 §1.2–1.3、§2.1–2.2，[地形解析](../../../Script/Pal5.Core/Formats/Pal5Terrain.cs) |
| 地面亮斑 | 狂风寨采样的 512×512 DXT5 是漫反射贴图。明暗还受 `.alp` 混合权重和顶点色影响。 | 原版对照 §1.1、§2.3 |
| 屏幕散射 | 狂风寨未显式配置 `scatterExp`，原版仍执行散射。其他地图的缺省强度待验证。 | 原版调用 25745216–25745251 |
| 角色 | `npc.SetAtPos` 只改朝向。动作按模型 ID 和动作 ID 查找，同目录可有不同绑定。 | [角色矩阵与动作对照](../PAL5_RETAIL_REFERENCE.md#actors) |
| 标题 | 主景、两套云层和扫描环各有根变换。云层 ID 为 8000。 | [10 组世界矩阵](../PAL5_RETAIL_REFERENCE.md#title-matrices) · [Logo 与按钮](../PAL5_RETAIL_REFERENCE.md#title-ui) |
| 自动化 | 原版通过 Lua 定位剧情，UE 通过 RC 调游戏命令。无需模拟手柄输入。 | [移植记录](../PAL5_PORTING_IMPLEMENTATION_2026-12-11.md) |
