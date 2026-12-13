# SharpDemo = UE5 + UnrealSharp + OpenPAL3 + Pal3.Unity

[简体中文](README.md) | English

[Download the Android APK](https://github.com/RPG3D/Pal3.Unreal/releases)

SharpDemo accompanies the UnrealSharp mobile port. It uses real gameplay to test C# bindings to UE5, managed packaging, and the Mono and mobile CoreCLR runtimes. The launcher includes Sword and Fairy 3, Sword and Fairy 3 Gaiden, Sword and Fairy 4, Sword and Fairy 5, and Sword and Fairy 5 Prequel. Availability varies by platform. [Upstream UnrealSharp](https://github.com/UnrealSharp/UnrealSharp)

## Android gameplay (Mono JIT)

| Sword and Fairy 3 | Sword and Fairy 3 Gaiden |
|:---:|:---:|
| <a href="Docs/images/pal3-android-2x.png"><img src="Docs/images/pal3-android-2x-thumb.jpg" width="400" alt="Sword and Fairy 3 gameplay on Android"></a> | <a href="Docs/images/pal3a-android-2x.png"><img src="Docs/images/pal3a-android-2x-thumb.jpg" width="400" alt="Sword and Fairy 3 Gaiden gameplay on Android"></a> |

## iPad gameplay (Mono interpreter)

| Sword and Fairy 4 · Chenzhou | Sword and Fairy 4 · Forbidden Grounds |
|:---:|:---:|
| <a href="Docs/images/pal4-chenzhou-ipad.png"><img src="Docs/images/pal4-chenzhou-ipad-thumb.jpg" width="400" alt="Sword and Fairy 4 dialogue in Chenzhou on iPad"></a> | <a href="Docs/images/pal4-ice-sanctum-ipad.png"><img src="Docs/images/pal4-ice-sanctum-ipad-thumb.jpg" width="400" alt="Sword and Fairy 4 on iPad: Xuanxiao encased in ice at the Qionghua Sect's forbidden grounds"></a> |

## Windows gameplay

| Sword and Fairy 5 · Kuangfeng Village | Sword and Fairy 5 Prequel · Mingzhou |
|:---:|:---:|
| <a href="Docs/images/pal5-kuangfengzhai-win64.png"><img src="Docs/images/pal5-kuangfengzhai-win64.png" width="400" alt="The waterwheel and waterfall in Kuangfeng Village"></a> | <a href="Docs/images/pal5q-mingzhou-win64.png"><img src="Docs/images/pal5q-mingzhou-win64.png" width="400" alt="The street leading to the temple fair in Mingzhou"></a> |

## Why UnrealSharp and Pal3.Unity

C# catches type and API errors at build time, with debugging support in Visual Studio, Rider, and VS Code. The .NET JIT compiles IL to machine code. UnrealSharp generates bindings at build time and invokes native entry points through `delegate* unmanaged`, reducing interop overhead.

Pal3.Unity provides a working Unity reference and a layered codebase suited to reusing C# gameplay. Its RPG workflows exercise maps, scripts, animation, media, UI, and saves. [Upstream Pal3.Unity](https://github.com/0x7c13/Pal3.Unity)

## Play with your original game data

- **Windows and macOS** check the main Steam library and any additional libraries. If discovery finds no valid data, choose the original game directory in the app.
- **Android** reads `PAL3`, `PAL3A`, `PAL4/gamedata`, `PAL5`, and `PAL5Q` from Downloads.
- **iOS** reads `PAL3`, `PAL3A`, and `PAL4/gamedata` from the app's Documents directory. You can also use the in-game folder picker. Sword and Fairy 5 Prequel is currently unavailable on iOS.

Copy game data (files whose destination size already matches are skipped):

Windows:

```bat
CopyGameDataToMobile.bat
CopyGameDataToMobile.bat android all
CopyGameDataToMobile.bat ios pal4
```

macOS:

```bash
./CopyGameDataToMobile.sh
./CopyGameDataToMobile.sh android all
./CopyGameDataToMobile.sh ios pal4
```

Copying to iOS on Windows requires Python + pymobiledevice3; optional PAL4 MP4s live in `Saved/Movies/PAL4-movies`. The older `CopyGameDataToAndroid.bat` / `CopyGameDataToIOS.*` entries still work.

## Development

Initialize the Git submodules, then open `SharpDemo.uproject` with a matching UE 5.9 source build and .NET 10. The editor and mobile packages default to Mono, and packaged Win64 games default to CoreCLR. Use `BuildAndroid.bat` on Windows to package an APK. [Build and project details](Docs/MANAGED_GAME_MODULES.md)

powered by UnrealEngine  UnrealSharp  OpenPAL3  PAL3.Unity
