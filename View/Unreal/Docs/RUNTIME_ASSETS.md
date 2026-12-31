# Unreal RuntimeAssets 模块说明

## 静态网格

[RuntimeStaticMeshLibrary](../Source/RuntimeAssets/Public/RuntimeStaticMeshLibrary.h) 在游戏线程构建临时 UStaticMesh。单级沿用 `BuildStaticMesh`。多级调用 `BuildStaticMeshWithLODs`，一次传入从精到粗的所有几何，由 UE 按屏幕占比选级。调用方负责提供简化几何，LOD0 包围盒应覆盖各级。

- 所有级共用顶点和属性数组，索引为绝对下标。按级、再按 section 展平索引。每级只保留该级引用的顶点。
- `LODSectionCounts=[2,1]`、`SectionIndexCounts=[300,150,90]`、`SectionMaterialIndices=[1,0,1]` 表示 LOD0 的两段分别使用材质槽 1、0，LOD1 的一段使用槽 1。计数单位为索引，每三个索引组成一个三角形。
- `ScreenSizes` 为空时沿用引擎快速构建默认值。显式配置时每级一个正数，首项为 1，之后严格递减。分段不完整、无效引用或空的几何段会返回空指针。
- 构建后立即调用 `AttachStaticMesh` 或通过 UPROPERTY 持有。一个变换生成普通组件，多个变换使用 ISM。多个 Actor 可以共用网格，最后一个引用解除后由 UE GC 回收。查询碰撞独立走 `AttachQueryMesh`。

## DDS 纹理

[RuntimeTextureLibrary](../Source/RuntimeAssets/Public/RuntimeTextureLibrary.h) 提供同步文件、内存和异步文件入口。解码器不依赖游戏、资源目录或第三方解包库。

### 使用方式

将完整 DDS 交给 `LoadDDS`、`LoadDDSFromBytes` 或 `BeginLoadDDS`。调用方持有成功返回的纹理，解除材质或控件引用后调用一次 `ReleaseTexture`。异步文件入口用 `FinishLoadDDS` 轮询，取消时用 `CancelLoadDDS`。

```csharp
var options = new FRuntimeTextureOptions { AllowCompressed = true };
var texture = URuntimeTextureLibrary.LoadDDSFromBytes(ddsBytes, options, out var info);
// On success, info.BlockCompressed reports the actual upload path.
```

- `AllowCompressed` 允许保留原始压缩块。实际路径由当前 RHI 的纹理采样、过滤、mip 能力和输入布局共同决定。可以用 `RuntimeTexture.AllowBC 0` 强制后续加载走回退，恢复用 `RuntimeTexture.AllowBC 1`。该开关影响所有支持的 BC 格式，已加载的纹理保持原样。
- `DiscardAfterUpload` 默认关闭。只为一次上传、可以从源文件重新创建的纹理启用。首次创建渲染资源时，UE 可接管各级 mip 的 BulkData 内存。之后不能再读取 CPU 像素或对原对象重复调用 `UpdateResource`，需要重新加载并替换引用。`info.DiscardedBytes` 统计首次提交后已不在 BulkData 中的字节数，不能用作 GPU 完成信号或进程内存降幅。
- `SourceMipBias` 表示调用方已裁掉的最高分辨率层数；可流送的压缩 DDS 接受 0 或 1，用于从源归档补回 Mip 0。`LoadStreamableDDS` 在完整 DDS 或跳过顶级 mip 的尾部上创建 UE 流送纹理，按 `Path/BaseOffset/Chunks/Skip` 从原归档按需读取缺失层；条件不满足时回退为普通上传。`GetRuntimeMipActivity` 返回仍由 RuntimeAssets 持有的流送纹理数、待完成请求数和当前驻留层总数；`stat RuntimeMips` / `RuntimeAssets.Mips` 可在编辑器查看驻留分布。
- 线性 DXGI `R16_FLOAT` DDS 按原精度上传为 `PF_R16F`，保留源 mip 链（仅在 RHI 支持采样/过滤/mip 时启用）。未压缩或需要转换的纹理由 `DdsReader`/CPU 路径处理。
- 直传需要完整二维图像、顶级宽高为 4 的倍数，且所需的 mip 数据完整。默认单级输入会生成 mip。只需第零级时设置 `TopMipOnly`，此时单级压缩纹理也可直传。裁剪、黑色遮罩等需要修改像素的操作走 CPU。第零级损坏则拒绝加载。
- BC1/2/3 为颜色路径。需要线性数据转为 sRGB 存储时设置 `EncodeLinear`。带透明像素的 BC1 会回退以保留透明度。
- 无符号 BC5 接受 `ATI2`、`BC5U` 和 DX10 的 `BC5_UNORM`。BC5 始终提供线性 RG，忽略 `EncodeLinear`，不带透明度。DX10 数组、立方体、体纹理、有符号和无类型 BC5 不在支持范围内。
- BC5 原生上传使用 `PF_BC5`。回退为线性 BGRA8，完整源 mip 逐级解码。只有裁剪、遮罩或缺少有效 mip 链时重新生成。两条路径都由材质解释 RG 的用途。法线材质可将 RG 映射到 [-1,1] 后重建 Z。不要依赖蓝色通道，也不要再次做 sRGB 校正。

文件异步入口在游戏线程获取能力快照，在工作线程准备纹理数据，回到游戏线程创建 UObject 和上传。内存入口同步执行。压缩直传省去逐像素展开，仍需拷贝压缩块到 UE 的 mip 存储。

## 回归

在编辑器运行 `Automation RunTests PalUnreal.RuntimeMesh.LODs`，检查多级顶点压缩、跨级材质槽、切换阈值、非法输入和旧单级入口。

在编辑器运行 `Automation RunTests PalUnreal.RuntimeTexture`。其中 `Decode` 保护颜色、透明度、裁剪和文件加载路径，`R16F` 检查线性半精度 mip 链，`BC5` 覆盖三种 DDS 头、设备回退、RG 选择器、裁剪、单级及异常 mip，`StreamChain` 验证流送 mip 读取与失败回退；并验证内存、同步文件和异步文件入口创建的线性纹理。验证实机支持时检查 `BlockCompressed` 和 GPU 资源视图，不根据设备名称推断。
