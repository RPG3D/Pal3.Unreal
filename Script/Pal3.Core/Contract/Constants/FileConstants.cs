// ---------------------------------------------------------------------------------------------
//  Copyright (c) 2021-2025, Jiaqi (0x7c13) Liu. All rights reserved.
//  See LICENSE file in the project root for license information.
// ---------------------------------------------------------------------------------------------

namespace Pal3.Core.Contract.Constants
{
    using System.Collections.Generic;
    using System.IO;
    using DataReader.Cpk;
    using DataReader.Scn;

    public sealed class FileConstants(bool sideStory)
    {
        public const string SfxFolderName = "snd";
        public const string MovieFolderName = "movie";

        private string ACTOR_FOLDER_NAME => sideStory ? "role" : "ROLE";

        private static string EffectFolder(bool sideStory) => sideStory ? "effectscn" : "EffectScn";

        private string COMBAT_SCENE_FOLDER_NAME => sideStory ? "cbscene" : "cbScene";

        private const string SCENE_FOLDER_NAME = "scene";
        private const string EFFECT_FOLDER_NAME = "effect";
        private const string UI_FOLDER_NAME = "ui";
        private const string UI_LIBRARY_FOLDER_NAME = "UILib";
        private const string WORLD_MAP_FOLDER_NAME = "BigMap";
        private const string OBJECT_FOLDER_NAME = "object";
        private const string COMBAT_DATA_FOLDER_NAME = "cbdata";
        private const string CAPTION_FOLDER_NAME = "caption";
        private const string EMOJI_FOLDER_NAME = "EMOTE";
        private const string CURSOR_FOLDER_NAME = "cursor";
        private const string WEAPON_FOLDER_NAME = "weapon";
        private const string BASE_DATA_FOLDER_NAME = "basedata";
        private const string MUSIC_FOLDER_NAME = "music";
        private const string DATA_SCRIPT_FOLDER_NAME = "datascript";

        private const string BASE_DATA_CPK_FILE_NAME = "basedata.cpk";
        private const string MUSIC_CPK_FILE_NAME = "music.cpk";

        private const string SCN_CPK_FILE_NAME = "SCN.CPK";
        private const string SCE_CPK_FILE_NAME = "sce.cpk";

        public static readonly HashSet<string> MovieCpkFileNames = new()
        {
            "movie.cpk",
            "movie_end.cpk"
        };

        public readonly HashSet<string> SceneCpkFileNames = sideStory
            ? new ()
            {
                "m01.cpk", "m02.cpk", "m03.cpk", "m04.cpk", "m05.cpk", "m06.cpk", "m07.cpk", "m08.cpk", "m09.cpk",
                "m10.cpk", "m11.cpk", "m12.cpk", "m13.cpk", "m14.cpk", "m15.cpk", "m16.cpk", "m17.cpk", "m18.cpk", "m19.cpk",
                "m20.cpk", "m21.cpk",
                "q01.cpk", "q02_01.cpk", "q02_02.cpk", "q02_03.cpk", "q03.cpk", "q04.cpk", "q05.cpk", "q06.cpk", "q07.cpk", "q08.cpk", "q09.cpk",
                "q10.cpk", "q11.cpk",
                "y01.cpk"
            }
            : new ()
            {
                "M01.cpk", "M02.cpk", "M03.cpk", "M04.cpk", "M05.cpk", "M06.cpk", "m08.cpk", "M09.cpk",
                "m10.cpk", "m11.cpk", "M15.cpk", "M16.cpk", "M17.cpk", "M18.cpk", "M19.cpk",
                "M20.cpk", "M21.cpk", "M22.cpk", "M23.cpk", "M24.cpk", "M25.cpk", "M26.cpk",
                "Q01.cpk", "Q02.cpk", "Q03.cpk", "Q04.cpk", "Q05.cpk", "Q06.cpk", "Q07.cpk", "Q08.cpk", "Q09.cpk",
                "Q10.cpk", "Q11.cpk", "Q12.cpk", "Q13.cpk", "Q14.cpk", "Q15.cpk", "Q16.cpk", "Q17.cpk",
                "T01.cpk", "T02.cpk"
            };

        #region Platform specific file names and paths

        public static readonly string BaseDataCpkFileRelativePath =
            $"{BASE_DATA_FOLDER_NAME}{Path.DirectorySeparatorChar}{BASE_DATA_CPK_FILE_NAME}";

        public static readonly string MusicCpkFileRelativePath =
            $"{MUSIC_FOLDER_NAME}{Path.DirectorySeparatorChar}{MUSIC_CPK_FILE_NAME}";

        public static readonly string ScnCpkFileRelativePath = $"{SCENE_FOLDER_NAME}{Path.DirectorySeparatorChar}{SCN_CPK_FILE_NAME}";
        public static readonly string SceCpkFileRelativePath = $"{SCENE_FOLDER_NAME}{Path.DirectorySeparatorChar}{SCE_CPK_FILE_NAME}";

        public static string GetSceneCpkFileRelativePath(string sceneCpkFileName)
        {
            return $"{SCENE_FOLDER_NAME}{Path.DirectorySeparatorChar}{sceneCpkFileName}";
        }

        public static string GetMovieCpkFileRelativePath(string movieCpkFileName)
        {
            return $"{MovieFolderName}{Path.DirectorySeparatorChar}{movieCpkFileName}";
        }

        #endregion

        #region CPK file system virtual file names and paths

        private const char DIR_SEPARATOR = CpkConstants.DirectorySeparatorChar;

        public static readonly string DataScriptFolderVirtualPath =
            $"{BASE_DATA_CPK_FILE_NAME}{DIR_SEPARATOR}{DATA_SCRIPT_FOLDER_NAME}{DIR_SEPARATOR}";

        public static readonly string BaseDataRoot = $"{BASE_DATA_CPK_FILE_NAME}{DIR_SEPARATOR}";

        public static readonly string EffectFolderVirtualPath =
            $"{BASE_DATA_CPK_FILE_NAME}{DIR_SEPARATOR}{EFFECT_FOLDER_NAME}{DIR_SEPARATOR}";

        private static string EffectPath(bool sideStory) =>
            $"{BASE_DATA_CPK_FILE_NAME}{DIR_SEPARATOR}{EffectFolder(sideStory)}{DIR_SEPARATOR}";
        public readonly string EffectScnFolderVirtualPath = EffectPath(sideStory);

        public static readonly string UIFolderVirtualPath =
            $"{BASE_DATA_CPK_FILE_NAME}{DIR_SEPARATOR}{UI_FOLDER_NAME}{DIR_SEPARATOR}";

        public static readonly string UISceneFolderVirtualPath =
            $"{UIFolderVirtualPath}{SCENE_FOLDER_NAME}{DIR_SEPARATOR}";

        public static readonly string UILibFolderVirtualPath =
            $"{UIFolderVirtualPath}{UI_LIBRARY_FOLDER_NAME}{DIR_SEPARATOR}";

        public static readonly string EmojiSpriteSheetFolderVirtualPath =
            $"{UIFolderVirtualPath}{EMOJI_FOLDER_NAME}{DIR_SEPARATOR}";

        public static readonly string CursorSpriteFolderVirtualPath =
            $"{UIFolderVirtualPath}{CURSOR_FOLDER_NAME}{DIR_SEPARATOR}";

        public static readonly string CaptionFolderVirtualPath =
            $"{BASE_DATA_CPK_FILE_NAME}{DIR_SEPARATOR}{CAPTION_FOLDER_NAME}{DIR_SEPARATOR}";

        public static readonly string CombatDataFolderVirtualPath =
            $"{BASE_DATA_CPK_FILE_NAME}{DIR_SEPARATOR}{COMBAT_DATA_FOLDER_NAME}{DIR_SEPARATOR}";

        public string CombatSceneFolderVirtualPath =>
            $"{BASE_DATA_CPK_FILE_NAME}{DIR_SEPARATOR}{COMBAT_SCENE_FOLDER_NAME}{DIR_SEPARATOR}";

        public readonly string[] SkyBoxTexturePathFormat = BuildSkyBoxPaths(sideStory);

        private static string[] BuildSkyBoxPaths(bool sideStory)
        {
            string prefix = EffectPath(sideStory) + "skybox" + DIR_SEPARATOR + "{0:00}" + DIR_SEPARATOR + "{0:00}_";
            return new[] { prefix + "lf.tga", prefix + "fr.tga", prefix + "rt.tga",
                           prefix + "bk.tga", prefix + "up.tga", prefix + "dn.tga" };
        }

        public static readonly string SystemSceFileVirtualPath = $"{BASE_DATA_CPK_FILE_NAME}{DIR_SEPARATOR}init.sce";

        public static readonly string WorldMapSceFileVirtualPath = $"{UIFolderVirtualPath}{WORLD_MAP_FOLDER_NAME}{DIR_SEPARATOR}BigMap.sce";

        public static string GetWeaponModelFileVirtualPath(string weaponName)
        {
            return $"{BASE_DATA_CPK_FILE_NAME}{DIR_SEPARATOR}" +
                   $"{WEAPON_FOLDER_NAME}{DIR_SEPARATOR}{weaponName}{DIR_SEPARATOR}{weaponName}.pol";
        }

        public static string GetGameItemModelFileVirtualPath(string itemName)
        {
            return $"{BASE_DATA_CPK_FILE_NAME}{DIR_SEPARATOR}item" +
                   $"{DIR_SEPARATOR}{itemName}{DIR_SEPARATOR}{itemName}.pol";
        }

        public static string GetGameObjectModelFileVirtualPath(string objectFileName)
        {
            return $"{BASE_DATA_CPK_FILE_NAME}{DIR_SEPARATOR}{OBJECT_FOLDER_NAME}" +
                   CpkConstants.DirectorySeparatorChar + objectFileName;
        }

        public static string GetGameObjectModelFileVirtualPath(ScnSceneInfo sceneInfo, string objectName)
        {
            return $"{sceneInfo.CityName}{CpkConstants.FileExtension}{DIR_SEPARATOR}" +
                   $"{sceneInfo.Model}{DIR_SEPARATOR}{objectName}";
        }

        public static string GetMusicFileVirtualPath(string musicName)
        {
            var separator = CpkConstants.DirectorySeparatorChar;
            return $"{MUSIC_CPK_FILE_NAME}{separator}" +
                   $"{MUSIC_FOLDER_NAME}{separator}{musicName}.mp3";
        }

        public string GetActorFolderVirtualPath(string actorName)
        {
            return $"{BASE_DATA_CPK_FILE_NAME}{DIR_SEPARATOR}" +
                   $"{ACTOR_FOLDER_NAME}{DIR_SEPARATOR}{actorName}{DIR_SEPARATOR}";
        }

        public string GetNavFileVirtualPath(string sceneCityName, string modelName)
        {
            return sideStory
                ? $"{SCN_CPK_FILE_NAME}{DIR_SEPARATOR}SCN{DIR_SEPARATOR}" +
                              $"{sceneCityName}{DIR_SEPARATOR}{modelName}{DIR_SEPARATOR}{modelName}.nav"
                : $"{sceneCityName}{CpkConstants.FileExtension}{DIR_SEPARATOR}" +
                              $"{modelName}{DIR_SEPARATOR}{modelName}.nav";
        }

        public string GetScnFileVirtualPath(string sceneCityName, string sceneName)
        {
            return sideStory
                ? $"{SCN_CPK_FILE_NAME}{DIR_SEPARATOR}SCN{DIR_SEPARATOR}" +
                              $"{sceneCityName}{DIR_SEPARATOR}{sceneCityName}_{sceneName}.scn"
                : $"{sceneCityName}{CpkConstants.FileExtension}{DIR_SEPARATOR}{sceneName}.scn";
        }

        public string GetSceneSceFileVirtualPath(string sceneCityName)
        {
            return sideStory
                ? $"{SCE_CPK_FILE_NAME}{DIR_SEPARATOR}Sce{DIR_SEPARATOR}{sceneCityName}.sce"
                : $"{sceneCityName}{CpkConstants.FileExtension}{DIR_SEPARATOR}{sceneCityName}.sce";
        }

        #endregion

        public string GetActorFolderName()
        {
            return ACTOR_FOLDER_NAME;
        }
    }
}
