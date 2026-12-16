// ---------------------------------------------------------------------------------------------
//  Copyright (c) 2021-2025, Jiaqi (0x7c13) Liu. All rights reserved.
//  See LICENSE file in the project root for license information.
// ---------------------------------------------------------------------------------------------

namespace Pal3.Game.Settings
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using Constants;

    // UE owns graphics preferences. These values live for one game session.
    public sealed class GameSettings(string gameDataFolderPath)
    {
        public string GameDataFolderPath { get; internal set; } = gameDataFolderPath;
        public Language Language { get; } = Language.SimplifiedChinese;
        public bool IsRealtimeLightingAndShadowsEnabled { get; } = true;
        public bool IsTurnBasedCombatEnabled { get; } = false;
        public float MusicVolume { get; private set; } = 0.5f;
        public float SfxVolume { get; private set; } = 0.5f;
        internal event Action<float>? MusicVolumeChanged;

        public void SetMusicVolume(float value)
        {
            if (float.IsNaN(value)) return;
            value = Math.Clamp(value, 0f, 1f);
            if (value == MusicVolume) return;
            MusicVolume = value;
            MusicVolumeChanged?.Invoke(value);
        }

        public void SetSfxVolume(float value)
        {
            if (!float.IsNaN(value)) SfxVolume = Math.Clamp(value, 0f, 1f);
        }

        private static bool IsMobile => UnrealSharp.Engine.UGameplayStatics.PlatformName is "Android" or "IOS";

        public IEnumerable<string> GetGameDataFolderSearchLocations()
        {
            // Use game data folder path if it is not empty
            // GameDataFolderPath is either set by the user or the last
            // successfully loaded game data folder path
            if (!string.IsNullOrEmpty(GameDataFolderPath))
            {
                yield return GameDataFolderPath;
            }

            // Try current executable directory on Windows and Linux
            if (!IsMobile)
            {
                DirectoryInfo directoryInfo = new DirectoryInfo(Environment.CurrentDirectory).Parent;
                if (directoryInfo != null)
                {
                    yield return directoryInfo.FullName + Path.DirectorySeparatorChar;
                }
            }

            // Streaming assets path
            yield return Path.Combine(AppContext.BaseDirectory, "StreamingAssets") +
                         Path.DirectorySeparatorChar +
                         GameConstants.AppName +
                         Path.DirectorySeparatorChar;

            // Persistent data path
            yield return UnrealSharp.SharpDemo.UProjectStorageLibrary.ResolveWritableSavedDirectory() +
                         Path.DirectorySeparatorChar +
                         GameConstants.AppName +
                         Path.DirectorySeparatorChar;
        }
    }
}
