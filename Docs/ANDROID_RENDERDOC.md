# Android Vulkan 截帧与复测

本流程在小米平板 Adreno 735 上用 RenderDoc 1.47、AGI 3.3.3 和 UE 5.9 Android Test 包验证。电脑负责控制工具、保存捕获和导出表格。捕获与图形回放均选择同一台 Android 设备。先退出游戏并确认可以重放现场，避免覆盖玩家的进度。AGI 和 RenderDoc 分开运行。

## 1. 准备设备

使用可调试的 arm64 APK。在 PowerShell 中指定已连接设备。替换示例序列号，先检查游戏是否已经在运行。

```powershell
$adb = "$env:ANDROID_HOME/platform-tools/adb.exe"
$rd = "C:/Program Files/RenderDoc"
& $adb devices -l
$serial = "替换为设备序列号"
$pkg = "com.YourCompany.SharpDemo"
$helper = "org.renderdoc.renderdoccmd.arm64"
$apk = "$rd/plugins/android/$helper.apk"
$layer = "libVkLayer_GLES_RenderDoc.so"
$work = Join-Path (Get-Location) "Saved/RenderDocAndroid"
New-Item -ItemType Directory -Force $work | Out-Null
& $adb -s $serial shell pidof $pkg
& $adb -s $serial shell run-as $pkg id
& $adb -s $serial shell pm path $helper
& $adb -s $serial forward --list
$keys = "enable_gpu_debug_layers","gpu_debug_app","gpu_debug_layer_app","gpu_debug_layers","gpu_debug_layers_gles"
foreach ($key in $keys) { "$key = " + (& $adb -s $serial shell settings get global $key) }
```

若已有工具在抓帧，先结束该次抓帧。记录上述设置和原有转发，退出后逐一核对。RenderDoc 的设备选择器可以自动安装配套应用，也可以在尚未安装时执行 `& $adb -s $serial install $apk`。手机如出现配套应用的存储授权页面，需要在设备上完成授权。确保电脑和配套 APK 是同一版。

## 2. 仅在系统找不到外部调试层时使用私有目录

本机 logcat 先出现 `Debug layer app 'org.renderdoc.renderdoccmd.arm64' not installed`，但 `pm path` 能找到它。Vulkan 列表仍指定了 `VK_LAYER_RENDERDOC_Capture`，加载器没有找到对应库，UE 随后弹出不支持 Vulkan 且没有 ES 3.1 的提示。正常启动游戏已支持 Vulkan，此时不用更改渲染后端。

停止本次失败的启动后，从**同版本的 RenderDoc Android 配套 APK** 解出 `lib/arm64-v8a/libVkLayer_GLES_RenderDoc.so`。虽然名称中有 GLES，该库也提供 Vulkan 捕获层。通过 [Android 官方的外部图层调试方法](https://developer.android.com/ndk/guides/graphics/validation-layer) 把它暂放到可调试游戏的私有目录顶层。无需 root，不改游戏包、UE 插件或 AndroidManifest，不能放在 Download 或 Saved/Paks。

```powershell
$local = Join-Path $work $layer
$tmp = "/data/local/tmp/rd-" + [guid]::NewGuid().ToString("N") + ".so"
& $adb -s $serial shell run-as $pkg id
if ($LASTEXITCODE) { throw "Need a debuggable APK" }
& $adb -s $serial shell run-as $pkg test -e $layer
if ($LASTEXITCODE -eq 0) { throw "Game already has a layer. Do not overwrite." }
Add-Type -AssemblyName System.IO.Compression.FileSystem
$zip = [IO.Compression.ZipFile]::OpenRead($apk)
try {
    $entry = $zip.GetEntry("lib/arm64-v8a/$layer")
    [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $local, $true)
} finally { $zip.Dispose() }
$hash = (Get-FileHash $local).Hash
& $adb -s $serial push $local $tmp
if ($LASTEXITCODE) { throw "adb push failed" }
try {
    & $adb -s $serial shell "run-as $pkg cp $tmp ./$layer && run-as $pkg chmod 500 $layer"
    if ($LASTEXITCODE) { throw "Layer copy failed" }
    $actual = (& $adb -s $serial shell run-as $pkg sha256sum $layer).Split(" ")[0]
    if ($hash -ne $actual) { throw "Layer hash mismatch" }
} finally { & $adb -s $serial shell rm $tmp }
```

## 3. 捕获同一机位

1. 用桌面端 RenderDoc 选择 Android 设备并启动 Remote Server。目标选择 `com.YourCompany.SharpDemo/com.epicgames.unreal.SplashActivity`。如需文件命令，在 Android 启动参数中传 `--es cmdline -GameAutomation`。不要同时启用 AGI 的 GraphicsSpy。
2. 确认 logcat 中有 `Adding Vulkan frame capturer`。启动器执行 `host-select pal5`、`host-start`，等 `title=1 loading=0` 再执行 `title-skip`。每次确认当前对白后才发送一次 `advance`，停在方采薇的“云凡哥哥，这法子管用不管用啊？”（51416）。检查 `scene=kuangfengzhai`、`map=24`、`eye=4800,649,4680`、`look=4716,603,4651`、`loading=0`。在独立终端可用以下命令读取状态：

```powershell
$saved = "/sdcard/Android/data/$pkg/files/UnrealGame/SharpDemo/SharpDemo/Saved"
python tools/pal4_client.py --adb $adb --serial $serial --directory "$saved/Automation" --game pal5 status '""'
```

3. 在 Capture 窗口抓 1 帧。Android 可能注册多个 OpenGLES 窗口和一个 Vulkan 游戏窗口。触发后没有文件时，使用 Cycle Active Window 换到游戏窗口再抓。自动化的对应操作为 `TargetControl.CycleActiveWindow()` 和 `TriggerCapture(1)`，不要用原始触屏输入模拟。检查 Vulkan 日志、分辨率和捕获缩略图，排除系统界面。
4. 在目标窗口保存到本机，也可以从 logcat 的 `Written to disk:` 取得确切路径。这里的路径位于 `/sdcard/Android/media/<包名>/files/RenderDoc/`。先拉取和校验，保留本地原始帧与同机位状态。

```powershell
$gamePid = (& $adb -s $serial shell pidof $pkg).Split(" ")[0]
& $adb -s $serial logcat -d --pid=$gamePid | Select-String 'Written to disk:|Captured Vulkan frame'
# 将本次日志里的绝对路径赋给 $remoteFile，避免取到其他会话的帧
$localFile = Join-Path $work "frame.rdc"
& $adb -s $serial pull $remoteFile $localFile
if ($LASTEXITCODE) { throw "Capture transfer failed" }
if ((Get-FileHash $localFile).Hash -ne (& $adb -s $serial shell sha256sum $remoteFile).Split(" ")[0]) { throw "Capture hash mismatch" }
& "$rd/renderdoccmd.exe" thumb $localFile --out "$work/thumbnail.jpg"
```

## 4. 回放和指标

保持远程设备为同一台平板。在 RenderDoc 打开捕获，核对 Vulkan、场景颜色尺寸及主要纹理。脚本通过 `RemoteServer.CopyCaptureToRemote`、`RemoteServer.OpenCapture`、`ReplayController.FetchCounters` 读取计数器。结束后调用 `CloseCapture`、`ShutdownConnection`。RenderDoc 的 Android 脚本接口可能随版本变化。

- 以 Render Target、索引数、实例数、纹理尺寸、着色器和顶点缓冲偏移对齐绘制。两次抓帧的 Event ID 和 Resource ID 会变化。
- 分开记录 PS Invocations、Samples Passed 和 GPU Duration。片元调用数、通过深度测试的样本数、实际改色像素数和毫秒数含义不同。在分块移动 GPU 上，单个 Draw 的时间戳会因重放方式变化。至少重复回放，优先看稳定计数。
- 草主体写 GBuffer，边缘读草图集和阴影图并进行混合，运动矢量写 RG16。查看边缘片元着色器的 Disassembly，检查无效 alpha 分支是否在阴影读取前终止。使用 VS Output 比较 UV、根部、风动和投影面积。
- 完全退出 RenderDoc 图层后单独采 AGI。可使用 AGI 的 System Profiler 或用 `gapit devices -os Android` 启动设备 GPU producer，确认 `perfetto --query` 出现 `gpu.counters`，按本机描述符选择计数器。仅在相同相机、分辨率、电源模式、帧率设置下比较正常呈现帧率。Fragments Shaded / Second 需要除以对应的实际 FPS 才能估计每帧工作量。AGI 的回放计时不要替代实机帧时间。

## 5. 清理

先停止本次启动的游戏并关闭 RenderDoc 会话。核对 GPU 调试键、ADB forward 和设备前台。桌面工具异常退出时，如原值都是 null，且当前仍仅指向本游戏的 RenderDoc 层，可按下例恢复。原来有非空设置时逐项恢复原值，不要全局清除其他工具的配置。

```powershell
if ((& $adb -s $serial shell settings get global gpu_debug_app).Trim() -eq $pkg -and
    (& $adb -s $serial shell settings get global gpu_debug_layers).Trim() -eq 'VK_LAYER_RENDERDOC_Capture') {
    foreach ($key in $keys) { & $adb -s $serial shell settings delete global $key }
}
# 仅在第 2 步由自己放入且哈希仍匹配时移除
if ($hash -and (& $adb -s $serial shell run-as $pkg sha256sum $layer).Split(" ")[0] -eq $hash) {
    & $adb -s $serial shell run-as $pkg rm $layer
}
& $adb -s $serial forward --list
```

若出现本次新建的 `localabstract:renderdoc_*` 转发，按实际端口用 `adb -s <序列号> forward --remove tcp:<端口>` 删除。已验证本地副本后可清理设备上本次的捕获文件。重启游戏确认不再加载捕获层。不要把带有原版资源的 RDC、导出贴图或调试库加入 Git。
