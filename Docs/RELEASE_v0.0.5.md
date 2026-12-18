# Pal3.Unreal v0.0.5 Test

本次新增《仙剑奇侠传五》和《仙剑奇侠传五前传》。从狂风寨的水车到明州的庙会，现在可以在同一个 Android 应用里体验五款《仙剑》的剧情。

## 选择 Android 版本

| 版本 | 安装包 | 说明 |
|---|---|---|
| **UE v0.0.5 Test（推荐）** | `Pal3.Unreal-Android-v0.0.5-Test-arm64.apk` | 适合体验剧情，支持 arm64-v8a |
| **Godot v0.0.1 实验预览** | `DotNetPal-Android-v0.0.1-Debug.apk` | 用于体验跨引擎移植，支持 arm64-v8a 和 x86_64 |

**Godot 版的画面还原仍有较多问题，目前优化优先级很低。** 两个版本可以同时安装，共用下载目录中的原版数据，存档各自独立。Godot 沿用已有 Debug 包，系统显示的应用版本为 `0.1`。

## UE 版游戏与画面

- **仙剑五与前传**　支持角色移动、队友跟随、NPC 交互、剧情选择、地图事件和存读档。前传对白按原版脚本显示角色头像和表情。当前以剧情体验为主，战斗按剧情流程跳过。
- **剧情点直达**　仙五收录 139 个剧情点，前传收录 198 个。想重温唐雨柔吹笛的片段，可以从仙五的「伏魔猿采草凤鸣·一」进入猿啼峰，继续这段剧情。
- **仙剑三与问情篇**　结合原版场景光源与烘焙光照贴图，改善昼夜明暗、室内灯光和角色受光。修正角色身上沿三角形边缘出现的明暗接缝，恢复部分 NPC 的原版对白。
- **仙剑四**　改用 UE 运行时静态网格构建场景，优化贴图加载，保留粒子特效的半透明层次。
- **操作与界面**　五款游戏统一了对白、菜单和富文本提示。默认开启自动对话，无语音的台词约 3 秒后翻页。自动存档成功时，游戏 Logo 会短暂亮起或缩放。

## 性能与跨引擎复用

- 仙三与问情篇沿用 GPU 顶点动画，在加载时合并适合的光照贴图。仙五与前传使用 GPU 骨骼蒙皮，分帧构建场景，减少重复的贴图加载。支持 BC 压缩格式的设备可直接上传兼容的 DDS 贴图。
- 按 MVC 拆分玩法逻辑与引擎表现。仙三和问情篇共用一套 C# 代码。Godot 项目 DotNetPal 已直接复用剧情、交互、存读档和菜单逻辑，缩短了移植和同步更新的时间。

## Android 安装

安装所选 APK，自备正版 PC 游戏数据。只需复制想玩的游戏，保留原有目录结构。

| 游戏 | 设备上的数据目录 |
|---|---|
| 仙剑三 / 问情篇 | `Download/PAL3` / `Download/PAL3A` |
| 仙剑四 | `Download/PAL4/gamedata` |
| 仙剑五 / 前传 | `Download/PAL5` / `Download/PAL5Q` |

UE 版游戏列表新增 **安装帮助**。可以把里面的提示词复制给电脑上的 AI 助手，协助查找 Steam 游戏、增量复制并检查文件。首次进入游戏时，请按系统提示授予文件访问权限。

## English summary

**UE v0.0.5 Test is recommended for story play.** It adds Sword and Fairy 5 and its prequel, with 139 and 198 story checkpoints respectively. You can explore, interact with NPCs, make dialogue choices and save your progress. The UE version skips combat for now.

The update improves lighting in Sword and Fairy 3 and its Gaiden, updates scene rendering in Sword and Fairy 4, and adds GPU skinning for both new games. The MVC refactor lets the Godot project reuse C# gameplay code from the UE version.

**Godot v0.0.1 is an experimental preview.** Many visual differences remain, and improving visual fidelity is currently a very low priority. Android shows version `0.1` for this existing Debug build. Both apps can share the same original PC game data and keep separate saves.

Bring your own PC game data. Open **Install Help** in the UE launcher for a prompt you can give an AI assistant on your computer.
