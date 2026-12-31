# NullRHI 无窗口渲染回归

[DotNetPal.Cli](../View/Cli/DotNetPal.Cli/) 的 `nullrhi` 命令在纯 .NET 10 进程中加载场景，检查几何、材质参数、纹理、连续帧实例更新和卸载。无需图形设备、引擎编辑器或引擎绑定。它不启动 UE 的 `-NullRHI` 模式，也不输出屏幕像素。

## 无游戏数据的自检

从仓库根目录运行以下命令。

```powershell
dotnet run --project View/Cli/DotNetPal.Cli -c Release -- nullrhi --strict --budget 1 --repeat 2
dotnet run --project Tests/PalRendering.Tests -c Release
```

内置场景有两次提交，共用一个三角形和一张白图，着色参数不同。每轮应看到 `draws=2/2`、`ticks=2`、`textures=1` 和 `live=0`。第二次加载应重新提交纹理，并得到相同的内容摘要。

## 用真实地图建立本地基线

先设置对应的数据目录，或在命令中用 `--data` 显式传入。路径只用于打开本机资源。原版文件和本地报告都无需提交。

| 参数 | 环境变量 | 场景示例 | 首版范围 |
| --- | --- | --- | --- |
| `pal3` | `PAL3_DATA_PATH` | `m01/1` | 场景 POL 各材质段、顶点色、主纹理和烘焙 UV |
| `pal3a` | `PAL3A_DATA_PATH` | `m01/1` | 三外同类 POL |
| `pal4` | `PAL4_DATA_PATH` | `q01/Q01`、`q03/XN03Y`、`q08/Q08` | BSP、天空和实际选择的背景植被层 |
| `pal5` | `PAL5_DATA` | `14` | 地图 NOD 放置的静态 DFF 物件段 |
| `pal5q` | `PAL5Q_DATA` | `9999` | 五前传同类物件段 |

仙三和仙四也接受完整的归档内路径，如 `m01.cpk/1/1.POL` 和 `q03.cpk/XN03Y/XN03Y.bsp`。仙三可通过 `PAL3_CODEPAGE` 或 `PAL3A_CODEPAGE` 设置编码，默认 936。仙四可传入安装目录或 gamedata。仙五和五前传按地图编号加载。

```powershell
dotnet build View/Cli/DotNetPal.Cli -c Release
$cli = 'View/Cli/DotNetPal.Cli/bin/Release/net10.0/DotNetPal.Cli.dll'
$scenes = @('nullrhi', 'pal4', '--scene', 'q01/Q01', '--scene', 'q08/Q08', '--scene', 'q01/Q01', '--strict', '--repeat', '2')

# 建立本地基线
dotnet $cli @scenes --json build/nullrhi/baseline.json
if ($LASTEXITCODE -ne 0) { throw 'Baseline failed' }

# 在改动后复测。缩小每次提交预算不会改变内容摘要
dotnet $cli @scenes --budget 3 --expect build/nullrhi/baseline.json --json build/nullrhi/current.json
if ($LASTEXITCODE -ne 0) { throw 'Scene regression' }

# 第三个绘制段提交后取消，单独记录部分结果
dotnet $cli @scenes --budget 1 --cancel-after 3 --json build/nullrhi/cancel.json
if ($LASTEXITCODE -ne 0) { throw 'Cancellation check failed' }
```

- 默认只检查场景数据。加 `--textures` 后，按实际提交的漫反射和光照图名称解码并记录首级像素。加 `--strict` 会开启同一检查，并在缺图时返回失败。当前支持 DDS、TGA、BMP 及非交错的 8 位 RGB/RGBA PNG 输入。没有可用解码器的图像也会列入缺失清单，损坏的资源可能直接导致加载失败。
- `--budget N` 指定每个模拟 tick 最多提交几个绘制段，默认 64。`--cancel-after N` 在每个场景提交 N 段后停止，允许 0。这两项控制提交阶段，场景准备仍然先完成。tick 数无法换算为设备帧率。
- `--scene` 可以重复。`--repeat N` 重跑整个序列，每次都与首轮对应位置比较。`--expect FILE` 检查版本、游戏、纹理检查开关、场景顺序、统计值、包围盒、缺图清单、取消状态和摘要。比较时忽略预算造成的 tick 数差异。
- `--json FILE` 写入结构化报告，`--json -` 将 JSON 输出到标准输出。建议自动化直接调用已构建的 DLL，以免混入构建日志。加载过程出现异常时查看标准错误流。
- **退出码** 0 表示按配置完成，1 表示数据读取失败、严格模式缺图或回归不一致，2 表示无效参数或缺少数据目录配置。按要求提前取消也可以成功，报告的 `Cancelled` 字段说明是否仍有未提交的绘制段。

## 连续帧与实例更新

不指定 `--frames` 时保留原来的单次资源提交和报告格式。下面的内置场景会在 8 帧内覆盖创建、合并同帧写入、静止、隐藏、重新显示、删除和复用同一绘制资源。

```powershell
dotnet run --project View/Cli/DotNetPal.Cli -c Release -- nullrhi --frames 8 --fps 60 --strict --repeat 2
```

用同一台机器上的仙四资源做连续帧对照时，可以先跑上面的构建命令设置 `$cli`，再执行以下命令。

```powershell
$sequence = @('nullrhi', 'pal4', '--scene', 'q01/Q01', '--scene', 'q08/Q08', '--scene', 'q01/Q01',
              '--frames', '120', '--fps', '60', '--repeat', '2', '--strict')
dotnet $cli @sequence --json build/nullrhi/frames.json
if ($LASTEXITCODE -ne 0) { throw 'Playback failed' }
dotnet $cli @sequence --budget 3 --expect build/nullrhi/frames.json
if ($LASTEXITCODE -ne 0) { throw 'Playback regression' }
```

- `--frames N` 只在全部绘制资源提交完后运行，帧号从 0 开始。第 0 帧采样初始姿态，其余帧每次推进 `1 / fps` 秒。`--fps` 默认 60，必须配合 `--frames`。两个参数都接受正整数。
- `Ticks` 表示加载期间的模拟调度次数。`Playback.Frames` 记录加载完成后的独立帧序列。若在上传过程中取消，报告中不会出现 `Playback`。
- 每帧记录 `Created`、`Transforms`、`Visibility`、`Destroyed`、`Live` 和 `Visible`。创建时包含初始变换与显隐，两个更新计数只统计后续变更。同一实例在一帧里同时移动和隐藏只提交一次，两项计数各加一。
- 顶层 `Fingerprint` 仍表示资源提交。逐帧 `Fingerprint` 只覆盖该帧的实例变更，静止帧的变更摘要相同。`--expect` 逐帧比较，资源和播放速率一致时报告首个不同的帧号。要比较完整运动过程，须保留整个序列。
- `Playback.IdleFrames` 是没有任何实例更新的帧数，`Unloaded` 是结束时集中销毁的实例数。实例与纹理各自报告 `LiveAfterUnload`。两个数字检查模拟资源的收支，无法反映驱动释放显存的时刻。

仙四开启连续帧后会额外加载区块的 GOB 物件及刚体动画，所以绘制段数量与静态模式不同。静态 GOB 的朝向和缩放保存在网格中，实例负责平移和浮台相对偏航。带 ANM 的物件按原子段共享局部网格，实例负责完整姿态。命令行按区块初始显隐和 ANM 时钟运行，未启动剧情 VM 或模拟玩家踩上机关。主机里的实际浮台位姿和拾取显隐来自游戏会话。仙三场景 CVD 和仙五的刚体转轮也可以驱动连续帧。没有活动物件的地图适合检查空闲帧是否产生冗余提交。

### 仙三和仙五动态回归

```powershell
dotnet $cli nullrhi pal3 --scene m01/1 --scene m17/4 --frames 120 --strict --repeat 2 --json build/nullrhi/pal3.json
dotnet $cli nullrhi pal3a --scene m11.cpk/5/_F.CVD --frames 240 --strict
dotnet $cli nullrhi pal5 --scene 24 --scene 129 --frames 120 --strict --repeat 2 --json build/nullrhi/pal5.json
```

仙三及三外在连续帧模式自动查找与 POL 同名的场景 CVD。没有同名文件时保持静态。显式选择归档里的单个 `.cvd` 可单独检查机关，按正常速度正放一次并停在末帧。该入口只使用模型自身坐标，不模拟机关脚本和玩家操作。

每帧报告中的 `Positions`、`Normals`、`Uvs` 分别统计发生更新的网格段数。它们可以重叠，计数单位不是顶点或字节。内容摘要包含实际变化的数组。仙五的刚体转轮复用局部网格，每个已绑定绘制段记录变换。

本机以 60 Hz 连续采样 120 帧，每个场景重复两轮。下表为单轮累计计数。首帧创建时的初始上传不计为后续通道更新。

| 游戏 / 场景 | 位置 | 法线 | UV | 实例变换 |
| --- | ---: | ---: | ---: | ---: |
| 仙三 m01/1 | 0 | 0 | 238 | 0 |
| 仙三 m17/4 | 119 | 2 | 119 | 0 |
| 三外 m01/1 | 0 | 0 | 119 | 0 |
| 仙五 24 或 129 | 0 | 0 | 0 | 476 |

使用同一套本机资源重新建立连续帧基线。旧的纯静态模式仍可复用原有的回归文件。设置好 `PAL3_DATA_PATH`、`PAL3A_DATA_PATH` 和 `PAL5_DATA` 后还可以运行批量 CVD 读取及转轮参考轨迹检查。

```powershell
dotnet run --project Tests/PalRendering.Tests -c Release -- --installed-motion
```

### 仙四连续帧实测

以下结果来自 Windows 本机资源，开启 `--frames 120 --fps 60 --strict --repeat 2`。表中数字按一轮计算，各样本两轮一致，未解析纹理及卸载后剩余实例均为 0。

| 仙四区块 | 首帧实例 | 后续累计变换 | 静止帧 |
| --- | ---: | ---: | ---: |
| Q01 | 93 | 1,933 | 0 |
| Q02 | 323 | 4,402 | 0 |
| Q08 | 67 | 654 | 0 |
| M15 / 2 | 148 | 327 | 0 |
| Q03 / XN03Y | 9 | 0 | 119 |

修改基线中帧号 18 的变换计数后，回归返回 1 并报告该帧。预算从 64 改为 3 时结果保持一致。自动化样本和日志留在本机，使用者可以用自己的游戏版本重新建立基线。

## 角色与材质回归

默认合成测试覆盖动作重复、走跑回退、反向过渡、挂件替换、UV 分段与序列跳帧。NullRHI 为有 UV 动画的绘制段记录时长和一圈内八个等距采样值。摘要可以检测几何不变时的滚动差异。带动画的旧地图基线需要重新生成。

```powershell
dotnet run --project Tests/PalRendering.Tests -c Release
# 需要 PAL4_DATA_PATH 和 PAL5_DATA，只有材质检查时只需前者
dotnet run --project Tests/PalRendering.Tests -c Release -- --installed-actors --installed-materials
```

[角色检查](../Tests/PalRendering.Tests/ActorPlaybackChecks.cs) 在五种权重下重建仙四四位主角的蒙皮与武器顶点，并从仙五角色索引选择四个带动作的模型验证矩阵与挂点。本机样本共比较仙四 126,685 个和仙五 19,728 个顶点位置，最大差值为零，另核对 27 个挂点。这里比较的是 CPU 蒙皮与 C# 按纹理布局重建的结果，不含 GPU 缓冲区读回。

[材质检查](../Tests/PalRendering.Tests/MaterialPlaybackChecks.cs) 对照 Q01 的两段瀑布以及 Q06Q 和 Q09 的水面序列。完整字典扫描见[仙四动态材质调查](PAL4_DYNAMIC_MATERIALS.md)。

## 仙五地形回归

`--terrain` 为仙五和前传追加地形测试，默认命令保留已有的静态物件基线。地形在物件前提交，回放会相应调整动态转轮的资源编号。启用此选项后请单独建立基线。

```powershell
dotnet build View/Cli/DotNetPal.Cli -c Release
$cli = 'View/Cli/DotNetPal.Cli/bin/Release/net10.0/DotNetPal.Cli.dll'
$run = @('nullrhi','pal5','--scene','24','--terrain','--strict','--frames','30','--repeat','2')
dotnet $cli @run --json build/nullrhi/terrain.json
dotnet $cli @run --budget 3 --expect build/nullrhi/terrain.json
dotnet $cli nullrhi pal5q --scene 9999 --terrain --strict --repeat 2
dotnet run --project Tests/PalRendering.Tests -c Release -- --installed-terrain
```

网格、四个有序图层和权重图内容标识参与摘要。加 `--textures` 后验证图层贴图和生成的权重字节。空槽使用默认材质，不当作缺失贴图。非空槽找不到资源时由 `--strict` 报错。同一场景中相同的权重图只计入一次。

| 本机样本 | 可见地形块 | 不同权重图 | 含物件的绘制段 | 纹理 |
| --- | ---: | ---: | ---: | ---: |
| 仙五 24 狂风寨 | 255 | 111 | 940 | 230 |
| 五前 9999 | 1,024 | 183 | 1,581 | 274 |

地图 24、129 和 9999 在每次 64 与 3 个绘制段的上传预算下均完成两轮严格回放，未解析的纹理和卸载残留为零。`--installed-terrain` 对 24 和 9999 的每个顶点、每个权重像素进行独立对照。这些结果验证提交数据，未覆盖最终着色、光照和草木遮挡。

## 植被与环境回归

`--environment` 在仙四、仙五及前传报告里增加场景光照、天空标识与高度、雾的作用范围及颜色。仙四使用预烘焙光照，方向光强度记为零。`--vegetation` 适用于仙五与前传，自动启用环境记录。仙四的背景植被已经由 BSP 场景计划选择，无需该开关。没有传新参数的旧基线仍可复用。

```powershell
dotnet build View/Cli/DotNetPal.Cli -c Release
$cli = 'View/Cli/DotNetPal.Cli/bin/Release/net10.0/DotNetPal.Cli.dll'
$run = @('nullrhi','pal5','--scene','24','--scene','14','--scene','24',
         '--terrain','--vegetation','--strict','--frames','60','--camera','4509,0,4587')
dotnet $cli @run --json build/nullrhi/forest.json
dotnet $cli @run --budget 3 --expect build/nullrhi/forest.json
dotnet $cli @run --cancel-after 258 --json build/nullrhi/partial.json
dotnet $cli nullrhi pal5q --scene 9999 --terrain --vegetation --strict --repeat 2
dotnet $cli nullrhi pal4 --scene q08/Q08 --environment --strict
dotnet run --project Tests/PalRendering.Tests -c Release -- --installed-terrain --installed-vegetation
```

- `Frame.Environment` 保存共享环境快照，参与指纹及基线比较。关掉雾后与有雾基线对比会返回 1 并提示 `scene environment`。
- `Frame.VegetationDraws` 统计已提交的植被绘制段，包含同一草网格的实心与边缘两次提交。树冠的风参数和相对偏移通过额外顶点通道参与指纹。检查覆盖几何、材质输入和相机遮挡，GPU 随时间摆动的实际画面仍需单独检查。
- 即使不传 `--textures`，草丛仍需读取图集像素确定透明区域。相机与植被共同启用时共用树冠中心，避免遮挡体重复登记。
- 只有环境记录、没有可提交静态几何的地图仍会报 `No static geometry`。需要测试无雾地图时可以使用仙五 101 或五前 104。

三端实测数量、装载取消与已知边界见[植被与环境](VEGETATION_ENVIRONMENT.md)。

## 相机轨迹回归

```powershell
dotnet build View/Cli/DotNetPal.Cli -c Release
$cli = 'View/Cli/DotNetPal.Cli/bin/Release/net10.0/DotNetPal.Cli.dll'
dotnet $cli nullrhi --frames 31 --camera 0,0,0 --aspect 9:16 --json -
$probe = @('nullrhi', 'pal4', '--scene', 'q08/Q08', '--camera', '-110.7667,-232.7568,465.1006',
           '--frames', '180', '--fps', '60', '--aspect', '21:9', '--repeat', '2')
dotnet $cli @probe --json build/nullrhi/q08-camera.json
dotnet $cli @probe --budget 3 --expect build/nullrhi/q08-camera.json
dotnet $cli nullrhi pal5 --scene 24 --camera 4509,0,4587 --frames 180 --repeat 2
```

- `--camera X,Y,Z` 指定固定的角色脚下坐标，使用各代共享渲染坐标和地图单位，要求同时指定 `--frames`。`--aspect W:H` 默认 16:9。多个场景共用同一输入坐标，每次加载独立初始化遮挡历史。
- [CLI](../View/Cli/DotNetPal.Cli/CameraProbe.cs) 每秒转动 30°。仙三和三外以室外预设起步，仙四读取天空和区块碰撞，仙五和五前使用地形高度、场景碰撞与植被索引。此输入不启动剧情虚拟机或战斗，也不替用户寻找可行走位置。原点未必位于地图内。
- `Playback.Frames[i].Camera` 记录 [CameraFrame](CAMERA.md) 的视点、目标、前向、上方向、滚转以及水平和垂直视野、画幅。它参与每帧的 `Fingerprint`。改变相机不会修改资源上传摘要，`IdleFrames` 仍只统计没有实例变化的帧。未传入 `--camera` 时省略该字段并保持旧指纹。
- `--expect` 会定位首个不同帧，帧号从 0 开始。建议固定数据、坐标、画幅和运行环境。不同平台上浮点运算的微小差异也会影响精确摘要。

## 哪些数据参与验证

```mermaid
flowchart LR
    Files["游戏数据 / 合成样本"] --> Input["CLI 场景选择和资源解析"]
    Input --> Sources["Pal3.Rendering / Pal4.Rendering / Pal5.Rendering"]
    Sources --> Plan["Pal.Rendering · RenderScene"]
    Plan --> Cursor["RenderUpload · 分步与取消"]
    Cursor --> Null["Pal.Rendering.NullRhi"]
    Null --> Report["JSON / 基线比较 / 退出码"]
    Sources --> Camera["CameraFrame · 可选逐帧镜头"]
    Camera --> Null
    Sources --> Native["Godot、Unity、UE 的原生缓冲区"]
```

[NullRHI 后端](../View/Cli/Pal.Rendering.NullRhi/) 只引用 `Pal.Rendering`。游戏数据从 [CLI 装配入口](../View/Cli/DotNetPal.Cli/SceneSources.cs) 传入。仙四直接使用真实客户端的静态场景计划。仙三和仙五通过 `IMeshSource` 读取同一套几何，CLI 固化为快照，图形后端可以直接填充原生缓冲区。

摘要覆盖提交顺序、层边界、网格复用关系、顶点、索引、可选顶点色、表面名称、亮度、颜色、天空标记、逻辑材质类型及提供的流速。开启纹理检查后再纳入尺寸、采样标记和实际解码的 RGBA 字节。使用相同数据版本与同一摘要格式建立本地基线。首版按当前运行平台的结构体字节序写入几何。

`Draws` 表示逻辑绘制段数。`Meshes` 按快照引用去重，`Vertices` 和 `Triangles` 按提交累加。原生引擎可再做合批和实例化。`TextureBytes` 只统计读取的 RGBA 首级数据。`LiveAfterUnload` 只检查模拟纹理句柄的收支，无法证明驱动已释放显存。

## 本机实测

Windows 本地资源以 `--strict` 运行，再改用 `--budget 1` 逐段与首轮基线比较。以下样本均匹配，缺图和卸载后模拟纹理句柄均为 0。

| 游戏 / 场景 | 绘制段 | 顶点 | 三角形 | 成功读取的纹理 |
| --- | ---: | ---: | ---: | ---: |
| 仙三 m01/1 | 2,078 | 204,366 | 31,788 | 2,058 |
| 三外 m01/1 | 483 | 105,298 | 17,849 | 492 |
| 仙四 q01/Q01 | 65 | 67,010 | 44,820 | 61 |
| 仙四 q08/Q08 | 54 | 67,942 | 63,319 | 37 |
| 仙五 14 | 440 | 117,493 | 159,002 | 46 |
| 五前传 9999 | 557 | 456,389 | 314,654 | 85 |

另测仙四 Q01 → Q08 → Q01 连续两轮、改变提交预算、提交前取消与提交三段后取消。用取消四段的结果对照三段基线返回 1。无效预算返回 2。

场景中的角色骨骼动画、粒子、动态水面和完整的摄像机可见性尚未覆盖。仙五草木通道由 `--vegetation` 单独启用。材质参数是共享层的逻辑输入，原生着色器编译、深度与混合、色调映射和最终像素仍需由图形后端验证。
