# Pal3.Unreal Android/iOS v0.0.4 Test

Android arm64 Test APK + iOS Test IPA（UE 5.9 / Mono 运行时）。本版主要新增《仙剑奇侠传四》(PAL4) 主线支持，并带来 PAL3/PAL3A 摇杆、表现设置、视频窗口与同进程切换改进。

本次更新：
- PAL4 主线可玩：序章/青鸾峰、太平村、巢湖、女萝岩、墓室等剧情与场景；世界地图旅行、结局返回、剧情点与主线自动化、原生存档与读档界面。
- PAL4 画面与音频：BGM/语音/音效、过场动画、水面/湖泊、特效、动态阴影、GPU 角色蒙皮与精灵实例化、LOD 与性能优化。
- PAL4 移动端表现设置：渲染倍率、抗锯齿、动态/移动阴影、目标帧率、摇杆显隐。
- PAL3/PAL3A 摇杆采用 PAL4 的浮动起点机制（按下点即环心，浮环+拇指点，松手隐藏），并沿左右扩大响应区（320→480 水平带）。
- PAL3/PAL3A 新增「表现设置」：音乐/音效音量、移动渲染倍率、抗锯齿、动态阴影、移动阴影投影、目标帧率、摇杆显隐。
- PAL3/PAL3A 过场视频改为完整帧 + 黑边，不再拉伸裁剪画面边缘。
- PAL3/PAL3A 菜单新增「返回游戏列表」：PAL3/PAL3A/PAL4 可在同一进程内切换，无需重启应用；返回时重载当前地图清理旧场景。
- iOS 打包/签名/安装流程可用；PAL4 的 Bink 1 开场 CG 在 iOS 通过预转 MP4（`<PAL4 根>/movies`）播放。
- 新增 `CopyGameDataToMobile.bat/.sh`。默认逐台同步 Android 和 iOS 设备，跳过缺少工具或设备的平台。两端均跳过大小一致的文件，Android 支持 PAL4 MP4，macOS 的 Android 复制可在重试时清理断连遗留的暂存文件。
- 自动启动后也能返回游戏列表。切换游戏时，表现设置会读取引擎当前的动态阴影状态。
- Android 调试签名与 Windows 版本统一（同一 `debug.keystore`），Mac/Windows APK 可互相覆盖升级。
- 修复桌面编辑器数据目录选择、iOS `NoSharedPCHs` 头文件、clang 不可达 return，以及 Test 配置的 UGP weak 符号链接问题。

验证范围：
- 开发构建已在 iPad 上验证 PAL4 开场 CG、Q01 场景、PAL3A 摇杆和表现设置，以及返回列表切换游戏。
- 托管编译和 138 项现有检查通过。同步脚本已验证多设备选择、断连重试及 PowerShell 帮助参数。
- Test 发布包的安装验证、完整剧情通关、移动 CoreCLR、Shipping/R8 和长时间运行未覆盖。

安装与数据：
- Android 包名 `com.YourCompany.SharpDemo`，arm64-v8a，minSdk 26 / targetSdk 36。
- 将自备原版数据放入 `Download/PAL3`、`Download/PAL3A`、`Download/PAL4/gamedata`；PAL4 如需开场 CG，可在 `Download/PAL4/movies` 放入预转 MP4。
- Android APK 使用 Test 配置和调试签名，版本号为 `0.0.4`。若已安装版本使用旧 Mac 签名，请先备份存档再卸载旧版。
- iOS IPA 使用 Test 配置和 Apple Development 签名。安装到其他设备前，请用自己的证书和包含目标设备的 provisioning profile 重新签名。游戏数据放在应用 Documents 下的 `PAL3`、`PAL3A` 或 `PAL4/gamedata`。

English changelog
- PAL4 mainline is playable: prologue/Qingluan Peak, Taiping Village, Chaohu, Nüluo Cliff and the tomb, plus world-map travel, ending return, story checkpoints/mainline automation, native saves and load UI.
- PAL4 presentation: BGM/voice/SFX, cutscenes, water/lake rendering, effects, dynamic shadows, GPU character skinning/sprite instancing, LOD and performance work; mobile presentation settings (render scale, AA, shadows, frame cap, stick visibility).
- PAL3/PAL3A now use PAL4's floating-origin touch stick (press point becomes the ring center; ring + thumb appear while held) with a wider horizontal activation band (320→480).
- PAL3/PAL3A presentation menu: music/SFX volume, mobile render scale, AA, dynamic/inset shadows, frame cap and stick visibility.
- PAL3/PAL3A cutscene windows now show the complete frame with letterboxing instead of cropping the edges.
- PAL3/PAL3A menu adds "Back to Game List"; PAL3/PAL3A/PAL4 can switch in one process without restarting (the current map is reloaded to clear the previous scene).
- iOS packaging/signing works; PAL4 Bink 1 opening CGs play on iOS via pre-converted MP4s in `<PAL4 root>/movies`.
- Added `CopyGameDataToMobile.bat/.sh` to sync each connected Android/iOS device. They skip unavailable platforms and files whose sizes already match. Android can copy optional PAL4 MP4s, and Android retries on macOS clean up staging files left by a disconnect.
- Returning to the game list works after autostart. Presentation settings read the engine's current dynamic shadow state when switching games.
- Android debug signing is shared with the Windows build (same `debug.keystore`), so Mac/Windows APKs can overwrite each other.
- Fixed the desktop editor data-folder picker, iOS `NoSharedPCHs` headers, clang unreachable-return errors, and the Test-config UGP weak-symbol link failure.

Development builds were tested on iPad for PAL4 opening videos and Q01, PAL3A touch sticks and presentation settings, and in-process game switching. The managed build and 138 existing checks passed. The copy scripts were tested for multiple devices, retry after disconnect, and PowerShell help flags.

The Android APK is debug-signed, uses the Test configuration, and reports version `0.0.4`. Put original data in `Download/PAL3`, `Download/PAL3A`, or `Download/PAL4/gamedata`. Optional PAL4 MP4s go in `Download/PAL4/movies`. If upgrading from an older Mac-signed APK, back up your saves before uninstalling it.

The Test IPA uses Apple Development signing. To install it on another device, re-sign it with your own certificate and a provisioning profile that includes that device. Use the corresponding PAL3, PAL3A, or PAL4 data directories under the app's Documents folder.
