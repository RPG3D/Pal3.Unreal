# SharpDemo · Testing UnrealSharp on Mobile

[简体中文](README.md) | English

**SharpDemo focuses on bringing [UnrealSharp](https://github.com/UnrealSharp/UnrealSharp) to Android and iOS so developers can run C# gameplay code on mobile devices.** We use UE 5.9 to test .NET runtime startup, calls between C# and UE, managed assembly packaging, debugging and performance profiling on real devices.

**Gameplay comes from DotNetPal.** SharpDemo develops and tests UnrealSharp on mobile. The five Sword and Fairy games exercise startup, rendering, input, interop, hot reload and packaging on real devices.

## Project and updates

Open [PalUnreal.uproject](View/Unreal/PalUnreal.uproject) in UE. Use [DotNetPal.sln](DotNetPal.sln) for the engine-independent C# projects, CLI and tests. The workspace follows DotNetPal's folder layout. Imports include ModelController, shared views, CLI and Unreal. They exclude Godot and Unity frontends and Gujian 3 directories. Shared helpers may still mention excluded titles.

Run from the checkout root with Python 3.10+ and Git. The default source is a sibling checkout named DotNetPal. Use `--source PATH` to choose another local checkout.

```powershell
python Tools/sync-dotnetpal.py
python Tools/sync-dotnetpal.py --apply
python Tools/sync-dotnetpal.py --check
```

Review the preview before applying. The script reads tracked working files including edits, plus the mobile restore props. It tracks imported paths and checksums in [the export manifest](Tools/dotnetpal-files.txt). When `--apply` changes files or the manifest, it appends the full DotNetPal HEAD hash to [the sync history](Tools/dotnetpal-sync-history.txt). A trailing `dirty` indicates uncommitted changes within the import scope. A conflicting local change stops the import before writing. Maintain UnrealSharp separately in [the UE plugin directory](View/Unreal/Plugins/UnrealSharp). See [AGENTS.md](AGENTS.md) for ownership and validation.

[UnrealSharp mobile branch](https://github.com/RPG3D/UnrealSharp/tree/Mobile20261231) · [Download the Android APK (UE build, filename starts with `Pal3.Unreal-`)](https://github.com/RPG3D/Pal3.Unreal/releases)

## Why UnrealSharp and C#?

- **Catch API changes at compile time.** UnrealSharp generates strongly typed C# bindings for UE classes, properties and methods. When a C++ method signature changes, rebuilding the bindings lets the compiler flag affected calls. In dynamically typed Lua or JavaScript, these errors often surface only when the script runs.
- **Use mature development tools.** Build with the .NET SDK, then use Visual Studio, Rider or VS Code with a C# extension to find references, refactor across projects, set breakpoints and inspect call stacks. Embedding Lua or QuickJS in UE typically requires additional debugger integration in the host.
- **Keep frequent calls inexpensive.** UnrealSharp generates UE API bindings at build time. C# calls exported C++ functions directly through `delegate* unmanaged` function pointers, reducing dynamic lookup and dispatch overhead when updating characters, cameras and UI every frame.
- **Run the same C# code across platforms.** Mono’s JIT compiles the intermediate language (IL) produced by the C# compiler into machine code on Android. On iOS, Mono can interpret the same IL.
- **Reuse gameplay code across engines with MVC.** The Model manages game data and state. The Controller handles story progression, combat resolution, saving and loading. The View connects to the engine’s rendering, audio, input and UI APIs. Since Unity and Godot also support C#, a port can reuse the Model and Controller and focus on adapting the View.

## What we test

| Environment | Default runtime | Main checks |
|---|---|---|
| Android | Mono JIT | Load managed assemblies, run C# gameplay code and call native UE APIs on ARM64 devices |
| iOS / iPadOS | Mono interpreter | Run the same C# gameplay code without JIT compilation |
| UE Editor | Mono JIT | Debug C# code, test hot reload and reproduce issues seen on devices |
| Packaged Win64 game | CoreCLR | Compare runtime behavior on desktop and mobile |

Mobile CoreCLR support is also under development and requires separate builds and testing. See the [build and project notes](Docs/MANAGED_GAME_MODULES.md) for runtime selection, packaging and hot reload.

## Why Sword and Fairy?

A single map change exercises C# asset loading, C++ mesh and texture creation, UI updates and cleanup of objects from the previous map. Story checkpoints let us revisit the same scene to compare visuals, load times and memory use across platforms.

SharpDemo began as a port of [Pal3.Unity](https://github.com/0x7c13/Pal3.Unity), which provided C# gameplay code and a working Unity reference for Sword and Fairy 3 and its Gaiden. [OpenPAL3](https://github.com/dontpanic92/OpenPAL3) helped us interpret the original asset formats and scripts. All five games share menu, dialogue and notification components in UE.

## Android gameplay (Mono JIT)

| Sword and Fairy 3 | Sword and Fairy 3 Gaiden |
|:---:|:---:|
| <a href="Docs/images/pal3-android-2x.png"><img src="Docs/images/pal3-android-2x-thumb.jpg" width="400" alt="Sword and Fairy 3 gameplay on Android"></a> | <a href="Docs/images/pal3a-android-2x.png"><img src="Docs/images/pal3a-android-2x-thumb.jpg" width="400" alt="Sword and Fairy 3 Gaiden gameplay on Android"></a> |

| Sword and Fairy 5 · Yuanti Peak | Sword and Fairy 5 Prequel · Mingzhou |
|:---:|:---:|
| <a href="Docs/images/pal5-yuanti-android.png"><img src="Docs/images/pal5-yuanti-android-thumb.jpg" width="400" alt="Tang Yurou plays the flute for Jiang Yunfan on Yuanti Peak"></a> | <a href="Docs/images/pal5q-mingzhou-android.png"><img src="Docs/images/pal5q-mingzhou-android-thumb.jpg" width="400" alt="Xia demands to know Xie Cangxing’s name at the Mingzhou temple fair."></a> |

## iPad gameplay (Mono interpreter)

| Sword and Fairy 4 · Chenzhou | Sword and Fairy 4 · Forbidden Grounds |
|:---:|:---:|
| <a href="Docs/images/pal4-chenzhou-ipad.png"><img src="Docs/images/pal4-chenzhou-ipad-thumb.jpg" width="400" alt="Sword and Fairy 4 dialogue in Chenzhou on iPad"></a> | <a href="Docs/images/pal4-ice-sanctum-ipad.png"><img src="Docs/images/pal4-ice-sanctum-ipad-thumb.jpg" width="400" alt="Sword and Fairy 4 on iPad: Xuanxiao encased in ice at the Qionghua Sect's forbidden grounds"></a> |

## DotNetPal mobile screenshots

Select a thumbnail to open the full image. These screenshots come from the Unreal and Godot versions of DotNetPal. Gujian 3 appears here for preview only. SharpDemo runs and packages the five Sword and Fairy games.

| Launcher · Moonlight<br>Unreal · iPad | Launcher · Rain<br>Godot · iPad |
|:---:|:---:|
| <a href="Docs/images/01-Unreal-Home.png"><img src="Docs/images/01-Unreal-Home-thumb.jpg" width="400" alt="Moonlight on the lake beside the six-game menu"></a> | <a href="Docs/images/02-Godot-Home.png"><img src="Docs/images/02-Godot-Home-thumb.jpg" width="400" alt="Rain falls around the lantern-lit pavilion"></a> |

| Sword and Fairy 3 · Yuzhou<br>Godot · iPad | Sword and Fairy 3 Gaiden · Inner Shushan<br>Godot · iPad |
|:---:|:---:|
| <a href="Docs/images/03-iPad-Godot-PAL3-Yuzhou.png"><img src="Docs/images/03-iPad-Godot-PAL3-Yuzhou-thumb.jpg" width="400" alt="Jing Tian outside Yong’an Pawnshop"></a> | <a href="Docs/images/04-iPad-Godot-PAL3A-Lishushan.png"><img src="Docs/images/04-iPad-Godot-PAL3A-Lishushan-thumb.jpg" width="400" alt="Nangong Huang arrives in Inner Shushan"></a> |

| Sword and Fairy 4 · Qingluan Peak<br>Unreal · iPad | Sword and Fairy 4 · Illusory Realm<br>Godot · iPad |
|:---:|:---:|
| <a href="Docs/images/05-iPad-Unreal-PAL4-Qingluan.png"><img src="Docs/images/05-iPad-Unreal-PAL4-Qingluan-thumb.jpg" width="400" alt="Yun Tianhe by the stone steps on Qingluan Peak"></a> | <a href="Docs/images/06-iPad-Godot-PAL4-Huanming.png"><img src="Docs/images/06-iPad-Godot-PAL4-Huanming-thumb.jpg" width="400" alt="Yun Tianhe on a bridge lined with violet crystals"></a> |

| Sword and Fairy 5 · Mount Cangmu<br>Godot · Android | Sword and Fairy 5 Prequel · Siyun Cliff<br>Godot · iPad |
|:---:|:---:|
| <a href="Docs/images/07-Android-Godot-PAL5-Cangmu.png"><img src="Docs/images/07-Android-Godot-PAL5-Cangmu-thumb.jpg" width="400" alt="Butterflies in a shaft of sunlight ahead of Jiang Yunfan"></a> | <a href="Docs/images/08-iPad-Godot-PAL5Q-Siyun.png"><img src="Docs/images/08-iPad-Godot-PAL5Q-Siyun-thumb.jpg" width="400" alt="Xiahou Jinxuan and his companions on the trail at Siyun Cliff"></a> |

| Gujian 3 · Guangmingye<br>Unreal · iPad | Gujian 3 · Baimengze<br>Unreal · Android |
|:---:|:---:|
| <a href="Docs/images/09-iPad-Unreal-Gujian3-Guangmingye.png"><img src="Docs/images/09-iPad-Unreal-Gujian3-Guangmingye-thumb.jpg" width="400" alt="Xuan Ge orders the warriors back to the city amid golden grass"></a> | <a href="Docs/images/10-Android-Unreal-Gujian3-Baimengze.png"><img src="Docs/images/10-Android-Unreal-Gujian3-Baimengze-thumb.jpg" width="400" alt="Yun Wuyue speaks to Beiluo by the water"></a> |

## Run the demo

**Bring your own licensed copy of the game you want to try.** Neither the APK nor the repository includes the full game assets. You only need data for one game.

- **Android / iOS** — Open **Install Help** in the launcher, select **Copy** and paste the prompt into an AI assistant on your computer. Follow its instructions to transfer the data and grant access.
- **Windows / macOS** — The launcher searches your Steam libraries. If it cannot find the game, select the installation folder for Sword and Fairy 3, its Gaiden or Sword and Fairy 4. For Sword and Fairy 5 or its prequel, set `PAL5_DATA` or `PAL5Q_DATA` respectively to the game folder containing `Config/Data/MapInfo.ini`.

powered by UnrealEngine  UnrealSharp  OpenPAL3  PAL3.Unity
