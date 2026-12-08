# SharpDemo = UE5 + UnrealSharp + Pal3.Unity

[简体中文](README.md) | English

[Download the Android APK](https://github.com/RPG3D/Pal3.Unreal/releases)

SharpDemo accompanies the UnrealSharp mobile port. It uses real gameplay to test C# bindings to UE5, managed packaging, and the Mono and mobile CoreCLR runtimes. The launcher offers Sword and Fairy 3, its Gaiden expansion, and Sword and Fairy 4. [Upstream UnrealSharp](https://github.com/UnrealSharp/UnrealSharp)

## Android gameplay

| Sword and Fairy 3 | Sword and Fairy 3 Gaiden |
|:---:|:---:|
| <a href="Docs/images/pal3-android-2x.png"><img src="Docs/images/pal3-android-2x-thumb.jpg" width="400" alt="Sword and Fairy 3 gameplay on Android"></a> | <a href="Docs/images/pal3a-android-2x.png"><img src="Docs/images/pal3a-android-2x-thumb.jpg" width="400" alt="Sword and Fairy 3 Gaiden gameplay on Android"></a> |
| **Sword and Fairy 4 · Chenzhou** | **Sword and Fairy 4 · Forbidden Grounds** |
| <a href="Docs/images/pal4-android-2x.png"><img src="Docs/images/pal4-android-2x-thumb.jpg" width="400" alt="Sword and Fairy 4 dialogue in Chenzhou"></a> | <a href="Docs/images/pal4-ice-sanctum-android-2x.png"><img src="Docs/images/pal4-ice-sanctum-android-2x-thumb.jpg" width="400" alt="Sword and Fairy 4: Xuanxiao encased in ice at the Qionghua Sect's forbidden grounds"></a> |

## Why UnrealSharp and Pal3.Unity

C# catches type and API errors at build time, with debugging support in Visual Studio, Rider, and VS Code. The .NET JIT compiles IL to machine code. UnrealSharp generates bindings at build time and invokes native entry points through `delegate* unmanaged`, reducing interop overhead.

Pal3.Unity provides a working Unity reference and a layered codebase suited to reusing C# gameplay. Its RPG workflows exercise maps, scripts, animation, media, UI, and saves. [Upstream Pal3.Unity](https://github.com/0x7c13/Pal3.Unity)

## Play with your original game data

- **Windows and macOS** check the main Steam library and any additional libraries. If discovery finds no valid data, choose the original game directory in the app.
- **Android** reads from `PAL3`, `PAL3A`, or `PAL4/gamedata` under Downloads. On Windows, `CopyGameDataToAndroid.bat all` copies the data to a connected device. Grant file access when prompted.
- **iOS** uses the in-game folder picker to select original data stored locally on the device.

## Development

Initialize the Git submodules, then open `SharpDemo.uproject` with a matching UE 5.9 source build and .NET 10. The editor and mobile packages default to Mono, and packaged Win64 games default to CoreCLR. Use `BuildAndroid.bat` on Windows to package an APK. [Build and project details](Docs/MANAGED_GAME_MODULES.md)

powered by UnrealEngine  UnrealSharp  OpenPAL3  PAL3.Unity
