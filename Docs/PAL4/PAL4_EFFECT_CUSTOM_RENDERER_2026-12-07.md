# PAL4 特效 GPU 实例化

C# 每帧推进已激活 EFT 的时间轴、父节点、粒子、拖尾和音效。距离不再决定推进频率。新的渲染路径只接收 C# 求值后的中心、尺寸、旋转和颜色，由顶点 shader 将一个静态四边形展开到视图中。

## 路径选择

- 已支持的固定轨道继续用 `Pal4GpuBillboard` 和原有 WPO 材质。固定轨道的时钟沿用 C# 暂停和恢复逻辑。
- 实例化支持没有普通 Alpha 图层的效果里的加法 billboard 和粒子。竖直面片固定世界 Z 为上方向。含普通 Alpha 图层的效果继续在原组件里提交，以维持整个效果的绘制顺序。
- 轴向粒子、粒子带、拖尾、圆柱和 clump 沿用程序网格。GPU 实例不另外求值 EFT，也不根据起止点推断中间轨道。

## 模块和数据传递

`Source/Pal4EffectRenderer` 同时包含组件、Vertex Factory 和 shader。模块在 `PostConfigInit` 注册 shader 路径。shader 只实现这个四边形需要的接口，并引用本机引擎的 Vertex Factory 接口文件。C# 绑定由 UnrealSharp 生成，只有 `Pal4.Frontend` 声明该胶水程序集。

每个实例占 **28 字节**，包含 float3 中心、float 旋转、float2 尺寸和 8 位 RGBA。颜色量化和程序网格的顶点色一致。渲染代理持有可复用的实例缓冲区，仅在有新数据时上传，并用每个批次的偏移和实例数提交四边形。只转动镜头时，shader 使用当前视图朝向，已有实例数据可以继续使用。

`SetSpriteData` 用不可变快照向渲染线程传递实例和批次。代理重建时从当前快照初始化。包围盒覆盖面片的半对角线，更新后同步到渲染场景。附着效果通过组件变换跟随角色。

## 验证

符合条件的特效默认使用 GPU 实例化。调试命令 `effects-renderer sprite|procedural` 对随后创建的效果生效，切换后重新进入同一个剧情点。运行 `python -B Script/Tools/verify_pal4_sprite_renderer.py` 可依次检查石沉溪洞、柳府和程序网格回退，验证脚本要求实际实例数据、可读截图和无脚本错误。

`effects-renderer stats` 的 `batches` 和 `instances` 是当前提交的批次与实例。 `updates` 和 `submittedInstances` 统计组件接受的快照及其实例数，用于估算提交量。实际 RHI 时间与 GPU 时间需要跟同分辨率、同机位的程序网格路径比较。

`effects-detail <名称>` 用 `sprites` 显示实例化对象的当前实例数，程序网格对象继续报告顶点数和网格指纹。

清风涧的瀑布白幕来自试验版 shader 丢失顶点色。新 shader 将 RGBA 传给材质的普通 VertexColor，标准 Alpha 水雾继续走程序网格。清风涧重叠植被优先选 `_clipNA.dff`，青鸾峰载入两个植被层，其余地图保留已有层，水面纹理单独启用 mipmap。

[早期方案与测量记录](PAL4_GPU_EFFECT_RESEARCH_2026-12-06.md)
