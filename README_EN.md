# SharpDemo = UE5 + UnrealSharp + OpenPAL3 + Pal3.Unity

[简体中文](README.md) | English

[Download the Android APK](https://github.com/RPG3D/Pal3.Unreal/releases)

SharpDemo tests the mobile port of [UnrealSharp](https://github.com/UnrealSharp/UnrealSharp). It recreates scenes and story sequences from five Sword and Fairy games in UE 5.9 using C#. These games exercise C# and C++ interop, managed assembly packaging, and the Mono and CoreCLR runtimes across platforms.

**Bring your own game data.** The APK and repository do not include the full game assets. Install the data for just the game you want to play, then select it in the launcher.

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

## Set up game data

### Android

Install the APK and copy the original game data into `/sdcard/Download/`, preserving the folder structure. When prompted on first launch, grant **All files access** in Android settings and return to the game.

| Game | Destination under Downloads | File to check inside that folder |
|---|---|---|
| Sword and Fairy 3 | `PAL3/` | `basedata/basedata.cpk` |
| Sword and Fairy 3 Gaiden | `PAL3A/` | `basedata/basedata.cpk` |
| Sword and Fairy 4 | `PAL4/gamedata/` | `script.cpk` |
| Sword and Fairy 5 | `PAL5/` | `Config/Data/MapInfo.ini` |
| Sword and Fairy 5 Prequel | `PAL5Q/` | `Config/Data/MapInfo.ini` |

Copy Sword and Fairy 5 and its prequel into separate folders. Keep the animation files in `flash/`. For example, the prequel's map configuration should be at `/sdcard/Download/PAL5Q/Config/Data/MapInfo.ini`.

### Windows and macOS

The launcher searches your Steam libraries. If it cannot find Sword and Fairy 3, its Gaiden, or Sword and Fairy 4, select the installation folder in the game. For Sword and Fairy 5 and its prequel, set `PAL5_DATA` and `PAL5Q_DATA` respectively to the installation folder containing `Config`.

### iOS and iPadOS

Original game data lives in one shared folder under **Files › On My iPad** (for example `Downloads`), with one subfolder per game laid out like Android's `/sdcard/Download/` (see the table above). On first use open **Data Folder** in the SharpDemo launcher and choose that shared folder; the grant is stored as a bookmark. The shared folder belongs to no app, so uninstalling SharpDemo keeps the data and the Godot build can be granted the same folder.

When copying from a computer, put the data under SharpDemo's `Documents/<GAME>` first (`Documents/PAL5` and `Documents/PAL5Q` for Sword and Fairy 5 and its prequel), then tap **Import App Data** in the launcher's Data Folder panel to move it into the shared folder. Do not uninstall the app before the import finishes. Existing per-game bookmarks and data under `Documents/` remain supported as fallbacks.

### Copy from a computer to a mobile device

The copy scripts support `pal3`, `pal3a`, and `pal4`. The `all` option covers only these three games. The scripts look for Steam installations and skip files of the same size at the destination. Android requires ADB. iOS requires Python and pymobiledevice3.

| Destination | Windows | macOS |
|---|---|---|
| Android · Sword and Fairy 3 | `CopyGameDataToMobile.bat android pal3` | `./CopyGameDataToMobile.sh android pal3` |
| iOS · Sword and Fairy 4 | `CopyGameDataToMobile.bat ios pal4` | `./CopyGameDataToMobile.sh ios pal4` |

## Development

[Pal3.Unity](https://github.com/0x7c13/Pal3.Unity) provided C# gameplay code and a working reference for Sword and Fairy 3 and its Gaiden. OpenPAL3 helped us interpret the original assets and scripts. Story and save logic stay separate from UE rendering and input. All five games share menu, dialogue, and notification components.

C# catches type and API errors at compile time. Visual Studio, Rider, and VS Code support debugging. UnrealSharp generates bindings at build time and calls native functions through `delegate* unmanaged` to reduce interop overhead.

1. Run `git submodule update --init --recursive` from the repository root.
2. Install the .NET 10 SDK and open `SharpDemo.uproject` with a source build of UE 5.9.
3. On Windows, associate the project with your local engine build and update `ANDROID_HOME` and `NDKROOT` in `BuildAndroid.bat` to match your SDK and NDK paths. Run `BuildAndroid.bat Test` to generate `ArchivedBuilds/Android/SharpDemo-Android-Test-arm64.apk`.

The editor and mobile builds default to Mono. Packaged Win64 games default to CoreCLR. See the [build and project notes](Docs/MANAGED_GAME_MODULES.md).

powered by UnrealEngine  UnrealSharp  OpenPAL3  PAL3.Unity
