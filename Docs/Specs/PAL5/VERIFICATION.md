# PAL5 Verification Spec

| 项 | 值 |
| --- | --- |
| 状态 | Active（试点） |
| 适用范围 | PAL5 / PAL5Q |
| 权威实现 | `Tools/verify-boundaries.ps1`、`Tools/sync-view-assets.ps1`、各 View 构建/导出脚本 |
| 最后更新 | 2026-12-23 |

## 1. 通用检查

每次修改共享代码、布局或 View 资源映射后运行：

```powershell
powershell -ExecutionPolicy Bypass -File Tools/verify-boundaries.ps1
powershell -ExecutionPolicy Bypass -File Tools/sync-view-assets.ps1
dotnet build DotNetPal.sln -c Debug
```

涉及 `ModelController` 的 `netstandard2.1` 兼容性（Unity）时，另外执行：

```powershell
powershell -ExecutionPolicy Bypass -File View/Unity/Tools/build-core.ps1 -Configuration Release
```

通过标准：边界检查无违规；同步脚本无未解释差异；CLI/测试与 Unity netstandard2.1 DLL 编译通过。Unity 的 C# 9 限制由编译器和 `View/Unity` 项目检查共同保证，禁止在 Unity 脚本中使用 C# 10+ 语法。

## 2. 渲染验证

### 2.1 合成阴影探针（Unity）

- 用临时外部脚本（不提交仓库）放置平面、接收体与带 alpha 的树/草/通用遮罩投影体，验证：
  - 三级联方向、深度与级联混合无断裂；
  - 树 `0.8`、草 `0.1`、通用 masked `0.4` 的阴影 alpha 裁剪；
  - 移动端/桌面分辨率下的 PCF 过渡。
- 通过标准：阴影方向与明暗端点在预期位置，无整屏黑/白、无深度反向。

### 2.2 固定地图截图（PAL5 地图 24）

Godot 调试查看器示例（数据目录通过 `PAL5_DATA` 指向本机原版安装目录，不写入仓库）：

```bash
PAL5_DATA="<PAL5 data root>" \
PAL5_GODOT_DEBUG_MAP=24 \
PAL5_GODOT_DEBUG_CAMERA=4573,654,4459,4563,622,4553 \
PAL5_GODOT_DEBUG_SHOT="<output png>" \
godot.windows.editor.x86_64.mono.console.exe --path View/Godot
```

Unity 使用 Play Mode 的对应地图/相机探针截图；Unreal 使用 PIE/真机同机位截图。截图输出放在临时目录或 `build/`，不提交仓库。

通过标准：树冠叶影清晰且方向/尺度与零售抓帧一致；草影存在且边缘阈值正确；地形/雾/天空无明显硬边或整体偏亮/偏暗。若存在已知差异，必须在 `CONFORMANCE.md` 维持 `⚠️` 并写明原因。

### 2.3 标题与 PAL5Q 特殊场景

- 分别进入 PAL5 与 PAL5Q 标题，确认标题入场遮罩、标题相机、加载遮罩正常，无黑屏停留。
- 验证切回启动器再进入不持续增长内存（参考 `View/Godot/Docs/PAL5_NOTES.md` 的清理路径）。

## 3. Android 构建与校验

### 3.1 Godot

```powershell
dotnet build View/Godot/DotNetPal.csproj -c Release
# 使用 View/Godot/export_presets.cfg 的 Android arm64/preset 导出 APK；
# 若本机无 release keystore，未签名包导出后使用 apksigner 以调试证书签名。
```

注意：Git Bash 调用 `apksigner.bat` 时不要让 MSYS 转换 `/flag`；可在 build-tools 目录内用 `cmd //c "apksigner.bat sign ..."`。

### 3.2 Unity

- 工程基线 `View/Unity/ProjectSettings/ProjectVersion.txt` 为 `6000.7.0b11`；本机若用 Unity 7.0 打开会升级项目设置/包版本，打包后必须还原所有非目标文件（`Packages/manifest.json`、`packages-lock.json`、`ProjectSettings/*`、`Assets/Settings/*`、`ProjectVersion.txt` 等）。
- 构建前先执行 `build-core.ps1 -Configuration Release` 生成 `netstandard2.1` MC DLL；Android 需保留 `Assets/link.xml` 与 Mono `I18N` DLL（`build-core.ps1` 会从 Unity 安装目录填充被忽略的 `Assets/Plugins/I18N`）。
- TMP Essential Resources 不提交。首次打开或包缓存缺少时，用 Unity CLI 预导入：

```bash
unity assets import "<unitypackage path>" --project-path View/Unity
```

然后运行 Android 构建（`PalAndroidBuild.Build`）；`PalBuildGuard` 会检查 TMP Settings 与 I18N。若包缓存 `com.unity.ugui@*` 为 7.0 且没有 `Package Resources/TMP Essential Resources.unitypackage`，先从已有的兼容 ugui 包复制该文件（仅本机缓存，不提交）。

- Unity 7 Editor 的独立 Play Mode 测试若出现 `No data is available for encoding 936`，是 Editor 运行时缺少 Mono I18N CP936；Android 玩家包通过 `Assets/Plugins/I18N` 提供，不应把临时 Editor GBK provider 注入脚本提交仓库。

### 3.3 Unreal（官方安装版 UE 5.9 注意）

```powershell
powershell -ExecutionPolicy Bypass -File View/Unreal/Tools/PackageGame.ps1 `
  -EngineRoot "<UE root>" -Platform Android -Configuration Development `
  -Architecture arm64 -ArchiveDirectory "<output dir>"
```

- 官方安装版引擎只提供 `Development` / `DebugGame` / `Shipping` 的 Android 预编译引擎库，UBT 明确拒绝 `Test`：`Targets cannot be built in the Test configuration with this engine distribution.`。因此 Android 调试包使用 `Development`（功能与旧 Test 调试包最接近；不要伪造 Test 标签）。
- 官方安装版可能缺少 `Engine/Source/ThirdParty/dr_libs/dr_libs/lib/Android/arm64-v8a/libdr_libs_mp3-Android-Shipping.a`，链接会报 `FMP3Decoder` 未定义符号。使用 NDK 27.2 为 arm64 编译该静态库（实现 `dr_libs_mp3decoder.h` 的 `FMP3Decoder` 接口，`FMP3Decoder::Decode` 调用 `drmp3dec_decode_frame` 输出 float PCM）并放入引擎 ThirdParty 对应目录；补齐后需使 UBT makefile 失效（例如移走 `Intermediate/Build/Android/a/PalUnreal/<Config>/Makefile.bin`），否则旧 makefile 仍不会把新库加入链接。
- 该静态库属于本机引擎/ThirdParty 补齐物，不提交仓库。

### 3.4 APK 验收

```bash
aapt2 dump badging <apk> | grep -E "package:|native-code"
apksigner verify --print-certs <apk>
sha256sum <apk>
adb -s <device> install -r <apk>
```

通过标准：包名/版本/仅 `arm64-v8a` 原生库符合预期；签名校验通过；APK 可覆盖安装；启动进入启动器并成功加载本机 PAL5 数据进入标题/读档；日志无致命异常。安装到平板与 K80 Pro 等设备时记录设备序列号/型号与结果，不把设备地址写入仓库。

## 4. 音频/输入/性能验证

- 音频：验证启动器随机 BGM、剧情切图淡入淡出、战斗 BGM 切换/恢复、对话语音与战斗音效；Godot/Unity/Unreal 各至少一次完整链路。
- 输入：见 `INPUT.md` 的桌面/触屏/三指 HUD 验证项。
- 性能：按 `Docs/PERFORMANCE_PROFILE.md` 打开 `F3`/三指 HUD，采集基础/完整模式；Android 真机确认 `Process max`/`Physics max` 为 250 ms 窗口最大值，内存行显示 C# heap / RAM 等。

## 5. 验证记录（当前阶段）

| 日期 | 项目 | 结果 |
| --- | --- | --- |
| 2026-12-23 | Godot Debug 构建 + 地图 24 固定相机截图 | 通过（`dotnet build View/Godot/DotNetPal.csproj -c Debug` 0 错误；草/树显示空间与草影 0.1 在调试查看器可见） |
| 2026-12-23 | Unity Play Mode 合成阴影探针 + 地图 24 截图 | 通过（3 级联/3×3 PCF/alpha 阈值/显示空间端点公式验证；桌面 Play Mode 截图叶影改善） |
| 2026-12-23 | Godot Android Release APK | 通过（`PalGodot-Android-Release-arm64.apk`，64,473,617 字节，调试证书签名，sha256 `b715a86b…`；已安装 K80 Pro） |
| 2026-12-23 | Unity Android Release APK | 通过（修复 CP936 后 `PalUnity-Android.apk`，62,126,841 字节，IL2CPP Release，调试证书签名，sha256 `17f40ce6…`；已安装 K80 Pro，PAL5 日志确认 `loaded pal5 data ... maps=159` 并成功建立标题场景） |
| 2026-12-23 | Unity 7/IL2CPP 代码页修复 | 通过（此前五个游戏均报 `System.NotSupportedException: No data is available for encoding 936`；改为在 `TextEncodingCompat` 显式注册 Mono `I18N` `EncodingProvider` 后，K80 真机 PAL5 标题加载成功，无 CP936 异常） |
| 2026-12-23 | Unreal Android Development APK | 通过（`PalUnreal-arm64.apk` / `PalUnreal-Android-Development-arm64.apk`，259,555,728 字节，Cook 0 error + Gradle assembleDebug 成功，调试证书签名，sha256 `d4475a4c…`；已安装 K80 Pro。官方引擎不支持 Test，故为 Development） |
| 2026-12-23 | Unreal grass/tree display-space 材质重生成 | 通过（`make_pal5_materials.py` 保存 `M_Pal5Grass`/`M_Pal5GrassEdge`/`M_Pal5Tree`；`-AllowCommandletRendering` 重编译 exit 0、0 error；待 PIE/真机视觉对比） |
| 2026-12-23 | 三端 APK 真机安装 | K80 Pro 已装齐最新 Godot/Unity/Unreal 三端并确认包名；平板离线，待重新开启无线调试后补装 |
