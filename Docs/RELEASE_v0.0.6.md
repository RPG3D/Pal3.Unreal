# Pal3.Unreal v0.0.6 · Android

**《仙剑奇侠传五》和《仙剑奇侠传五前传》新增即时战斗 Demo。** 想直接试手感，进入可自由移动的剧情点，打开游戏菜单，选择「战斗演练」。结束切磋后会回到原位置，剧情进度不变。

## 下载

| 安装包 | 适合 |
| --- | --- |
| [UE v0.0.6 Test](https://github.com/RPG3D/Pal3.Unreal/releases/download/v0.0.6/Pal3.Unreal-Android-v0.0.6-Test-arm64.apk) | 推荐体验剧情、野外遭遇和战斗演练 |
| [Godot v0.0.2 Preview（Release 构建）](https://github.com/RPG3D/Pal3.Unreal/releases/download/v0.0.6/DotNetPal-Android-v0.0.2-Release-arm64.apk) | 体验另一套渲染实现和跨引擎共用的剧情、战斗逻辑 |

本次仅提供 Android ARM64。两个应用可以共存，共用正版 PC 游戏数据，存档独立。Godot 是实验预览，部分场景、材质和特效仍有差异。Godot 使用 Release 模板，保留性能面板，系统显示版本为 `0.1`。两款 APK 均沿用上一版的 Android 调试证书签名。Godot 版缺少 Android 主题图标资源，开启桌面主题图标时可能仍显示普通图标。

## 仙五战斗怎么玩

- **看预警，选时机。** 敌人血条下方的两个圆点标出防御时机。白招和红招可卸势或闪避，黄招只能闪避。卸势成功可打出破绽，闪避成功后可接普攻追击。
- **切换攻守。** 闪避、卸势能打断正在释放的招式。姜云凡可用「回风斩」近身，唐雨柔可用「御灵旋」攻击全体。当前角色倒下时，能出战的队友会自动接战。
- **走进野外。** UE 版在猿啼峰、凝翠甸等场景加入巡逻、追击和遭遇战。部分小怪可拉开距离脱战，剧情 Boss 需在场内完成战斗。

战斗仍处于演示阶段，尚未接入完整的战利品和成长系统。UE 自动剧情模式依然跳过战斗。

## 其他改进

- **前传剧情点** 修复跨地图交接后落在路边无法移动的问题，校正寒晶岛和司云崖的起点。司云崖结局场景中，角色会站在祭坛表面。此前卡住的旧存档可从对应剧情点重新进入。
- **UE** 修正前传从夏侯府进入明州时大型 NPC 批次集中加载的问题。退出标题、结束会话和切换存档时，释放旧 Lua 剧情上下文持有的场景与回调。仙五和前传在允许自由转镜头时使用 Q / E，F 与附近目标交互。
- **Godot** 改善仙五和前传的软阴影、光线散射、战斗特效和前传标题动画。贴图上传后释放解码像素，减少大地图的内存占用。仙四加入 GPU 蒙皮，改善剧情镜头中的角色显示、水面动画和对白头像。移动端四指轻触可切换性能面板。

## 安装

自备正版 PC 游戏数据，只需复制想玩的游戏，保留原有目录结构。首次启动按系统提示授予文件访问权限。UE 版游戏列表中的「安装帮助」提供可复制的操作提示。

| 游戏 | Android 设备目录 |
| --- | --- |
| 仙剑三 / 问情篇 | `Download/PAL3` / `Download/PAL3A` |
| 仙剑四 | `Download/PAL4/gamedata` |
| 仙剑五 / 前传 | `Download/PAL5` / `Download/PAL5Q` |

## English summary

Sword and Fairy 5 and its prequel now feature a real-time combat demo. Try Battle Practice from the in-game menu during free exploration. Deflect white or red attacks between the two markers, dodge yellow attacks, and follow up during an opening. A teammate can take over when the active character falls.

The UE build also adds field encounters and improves scene loading and cleanup. The experimental Godot preview improves shadows, light scattering, texture memory use, and Sword and Fairy 4 character rendering. The Godot Release build retains the performance overlay and displays version `0.1` in Android. Visual differences remain. Both apps use the same debug signing certificate as in the previous release. Both APKs are for Android ARM64 and require your own PC game data. The two apps can share that data and keep separate saves.

[SHA-256 校验文件](https://github.com/RPG3D/Pal3.Unreal/releases/download/v0.0.6/SHA256SUMS.txt)
