# PAL5 Audio / Video Spec

| 项 | 值 |
| --- | --- |
| 状态 | Active（试点） |
| 适用范围 | PAL5 / PAL5Q |
| 权威实现 | `ModelController/Pal5.Core/Game/Pal5GameData.cs`、`Pal5ScriptContext.cs`、`Pal5LuaDirector.cs`、各 View 音频/视频适配 |
| 证据来源 | `[MC]` 共享资源加载与三端实现；`[Approx]` 未完成的 Bink 视频路径 |
| 最后更新 | 2026-12-23 |

## 1. 音频契约

| ID | 级别 | 要求 | 证据 |
| --- | --- | --- | --- |
| `PAL5.AV.MUSIC.001` | 必须 | 背景音乐按音乐 id 从 `Config/Data` 配置表解析路径（`Music/...mp3`），读取原始字节后循环播放；同一时刻只有一个主 BGM 流。音量归一化支持 0–100 输入，默认增益约 0.5；`PlayMusic(id, volume[, fadeMs])` 支持淡入时长，`MusicFadeIn/Out(ms[, from, to])` 按起止音量淡变，省略起始值时从当前包络值继续，显式 0 从静音开始。异步加载时间不计入播放淡入时长。淡出只改变当前流音量并保留曲目状态，淡出到 0 后必须能由 `MusicFadeIn` 恢复同一流（如 `sleep_touch`/`player_sleep` 休息点）；切曲或停止（id ≤ 0）时再停止旧流，不得残留或重叠。 | `[MC]` `Pal5Audio.cs`、`Pal5AudioPlayback.cs`、`Pal5StoryScreen.cs` |
| `PAL5.AV.MUSIC.002` | 必须 | 战斗 BGM 按共享剧情/战斗规则切换（如战斗 BGM id `108` / `101`），战斗结束恢复进入战斗前的 `Context.MusicId`；演练/野外战斗不写回剧情音乐状态。 | `[MC]` `Docs/Godot/PAL5_NOTES.md`、`Pal5StoryController`/View 战斗会话 |
| `PAL5.AV.SFX.001` | 必须 | 音效/环境声/语音读取 WAV PCM（`PlayAudio(data, AudioType, Volume, LoopCount)`）；循环用 `LoopCount=-1`，单次用 1；语音文件位于 `Sound/speech`（语音 id 对应 WAV），混音不得压过主 BGM 导致对白不可闻。 | `[MC]` `Pal3AudioHelper.cpp`、`Pal5AudioPlayback.cs`、`Pal5Audio.cs` |
| `PAL5.AV.SFX.002` | 必须 | 战斗反馈音效 ID 由共享战斗规则定义（如预警 `1203/1206`，命中/技能 `504/518/510/511/596/595/597/501/514` 等）；View 按共享事件触发同一 ID 的音频，不自行更改 ID。 | `[MC]` `Pal5BattleRules.cs`、`View/Godot/Docs/PAL5_NOTES.md` |
| `PAL5.AV.LAUNCHER.001` | 建议 | 启动器随机 BGM 曲目池固定为 15 首：PAL5 `Music/map/{004,015,023,025,030,046,100}.mp3`（7 首）+ PAL5Q `Music/event/{gs01,gs02,gs14,gs16,gs18,gs19,gs31,gs32}.mp3`（8 首）；随机且尽量不重复，一曲结束再切下一曲，增益约 `-6 dB`；数据目录缺失时静默禁用。 | `[MC]` `LauncherMusic.cs`（Godot/Unity/Unreal） |

## 2. 视频契约

| ID | 级别 | 要求 | 证据 |
| --- | --- | --- | --- |
| `PAL5.AV.MOVIE.001` | 必须 | 脚本 `camera.PlayCg(movieId)` 通过 `Pal5ScriptContext.PlayCg` 发出 `MovieRequested` 并将 `MoviePlaying=true`，Lua 侧 `__pal5_movie_playing()` 等待结束；片源路径为 `Movie/<id>.bik`（`Pal5GameData.LoadMovie`）。无论 View 是否能播放视频，都必须在无法播放时调用 `Context.EndMovie()`，避免脚本永久等待。 | `[MC]` `Pal5GameData.cs`、`Pal5ScriptContext.cs`、`Pal5LuaDirector.cs` |
| `PAL5.AV.MOVIE.002` | 建议 | Godot/Unity 当前默认跳过 PAL5 Bink 视频并记录日志；Unreal 在设置 `PAL5_PLAY_CG=1` 时使用 `Pal5MoviePlayback` 可选播放（开场 CG 约 136 MiB，Bink 1，需 opt-in 转换），未开启或失败时同样结束电影状态。 | `[MC]` `Pal5StorySession.cs`、`Pal5StoryScreen.cs`、`APal5Driver.cs`、`Pal5MoviePlayback.cs` |

## 3. 各端解码路径

| 端 | MP3 | WAV | 备注 |
| --- | --- | --- | --- |
| Godot | `AudioStreamMP3 { Data = bytes, Loop = ... }`（内存字节） | `AudioStreamWav.LoadFromBuffer`，必要时设置 `LoopMode`/`LoopEnd` | 无需临时文件；`Pal5Audio.cs` 按扩展名与 ID3/frame 魔数自动识别 |
| Unity | 写入 `Application.temporaryCachePath` 临时文件，经 `UnityWebRequestMultimedia.GetAudioClip(..., AudioType.MPEG)` 读取 | `AudioType.WAV` 同路径读取 | 读取完成并创建 `AudioClip` 后删除临时文件/请求；不要依赖 `System.Text.Encoding.CodePages` |
| Unreal | 引擎 `dr_libs` 的 `FMP3Decoder` 解码为 PCM（`Pal3AudioHelper.cpp` `DecodeMp3`），交给 `ISoundGenerator` 播放 | `DecodeWav` 解析 RIFF PCM/float 并转换 | 不依赖平台媒体播放器；Android 需要 `dr_libs` 静态库，见 `VERIFICATION.md` 的构建注意 |

## 4. 资源与安全

- 原版 MP3/WAV/Bink 文件、音乐配置表不从仓库读取或提交；只通过本机数据目录在运行时加载。
- 日志可打印资源 id/路径/字节数用于诊断，但不得打印密钥或大段二进制内容。
- 临时音频文件使用随机/GUID 名称并在加载后清理，避免长期残留占用存储。

## 5. 验证方法

- 启动器：开启 PAL5 / PAL5Q 数据后观察随机 BGM 是否在 15 首池中切换，无数据时不报错。
- 标题/剧情：切图时 BGM 淡出淡入，战斗后恢复原曲；同一时刻无重叠 BGM。
- 休息点：在司云崖等地图与休息点交互时，交互音效期间 BGM 淡出到 0，等待结束后的 `MusicFadeIn` 恢复同一首 BGM（`Context.MusicId` 不被清空）。
- 战斗：触发普攻/技能/卸势/预警/胜负，核对对应音效 ID。
- 视频：在 Godot/Unity 播放含 `PlayCg` 的脚本不卡死；Unreal 分别测试默认跳过与 `PAL5_PLAY_CG=1`。

## 6. 开放问题

| ID | 问题 | 当前处理 | 下一步 |
| --- | --- | --- | --- |
| `PAL5.AV.MOVIE.O01` | Godot/Unity 尚未实现 Bink 1 视频解码 | `[Open]`，当前明确跳过并 `EndMovie` | 评估复用 Unreal/Godot 已有 Bink 渲染路径或共享纯 C# Bink 解码 |
| `PAL5.AV.SFX.O01` | 三端混音上限/语音与 BGM ducking 曲线未完全统一 | `[Approx]` | 真机对比对白清晰度并补共享音量包络规范 |

## 本地回归

在仓库根目录执行 `dotnet run --project View/Unreal/Tools/Pal5AudioChecks -- "$PAL5_DATA"`。测试加载本机游戏数据，使用模拟的 Unreal 音频接口调用实际适配器，检查部分音量淡出、静音保持、原句柄恢复及停止。混音器的实际播放位置仍需在 Unreal 真机或编辑器中确认。
