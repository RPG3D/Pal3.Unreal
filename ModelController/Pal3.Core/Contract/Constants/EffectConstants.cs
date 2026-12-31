// ---------------------------------------------------------------------------------------------
//  Copyright (c) 2021-2025, Jiaqi (0x7c13) Liu. All rights reserved.
//  See LICENSE file in the project root for license information.
// ---------------------------------------------------------------------------------------------

namespace Pal3.Core.Contract.Constants
{
    using System.Collections.Generic;
    using DataReader.Cpk;
    using Enums;

    public sealed class EffectConstants(bool sideStory, FileConstants files)
    {
        public const int AnimatedFireEffectFrameCount = 16;

        public const int AnimatedFireEffectFrameRate = 12;

        private const char DIR_SEPARATOR = CpkConstants.DirectorySeparatorChar;

        // Local GameBox units. The ID-to-holder mapping differs between PAL3 and PAL3A.
        public readonly record struct FireLayout(float Width, float Height, float Base, float GlowSize, float GlowCenter);
        private static readonly FireLayout Torch = new(28, 40, 0, 34, 16);
        private static readonly FireLayout Candle = new(12, 16, 27, 24, 32);
        private static readonly FireLayout Lamp = new(10, 12, 9, 30, 13);

        public readonly Dictionary<FireEffectType, (string TexturePathFormat, string ModelPath, FireLayout Layout)> FireEffectInfo = sideStory
            ? new()
                {
                    {FireEffectType.Type1, new (
                        files.EffectScnFolderVirtualPath + "Fire4" + DIR_SEPARATOR + "{0:00}.tga",
                        "", Torch) },
                    {FireEffectType.Type2, new (
                        files.EffectScnFolderVirtualPath + "Fire1" + DIR_SEPARATOR + "torch{0:00}.tga",
                        "", Torch) },
                    {FireEffectType.Type3, new (
                        files.EffectScnFolderVirtualPath + "Candle" + DIR_SEPARATOR + "{0:000}.tga",
                        $"{files.EffectScnFolderVirtualPath}Lamp{DIR_SEPARATOR}lamp.pol", Lamp) },
                    {FireEffectType.Type4, new (
                        files.EffectScnFolderVirtualPath + "Candle" + DIR_SEPARATOR + "{0:000}.tga",
                        $"{files.EffectScnFolderVirtualPath}Candle{DIR_SEPARATOR}candle.pol", Candle) },
                    {FireEffectType.Type5, new (
                        files.EffectScnFolderVirtualPath + "Fire2" + DIR_SEPARATOR + "{0:00}.tga",
                        "", Torch) },
                    {FireEffectType.Type6, new (
                        files.EffectScnFolderVirtualPath + "Candle" + DIR_SEPARATOR + "{0:000}.tga",
                        "", Candle with { Base = 0, GlowCenter = Candle.GlowCenter - Candle.Base }) },
                }
            : new()
                {
                    {FireEffectType.Type1, new (
                        files.EffectScnFolderVirtualPath + "Fire1" + DIR_SEPARATOR + "torch{0:00}.tga",
                        "", Torch) },
                    {FireEffectType.Type2, new (
                        files.EffectScnFolderVirtualPath + "Fire2" + DIR_SEPARATOR + "{0:00}.tga",
                        "", Torch) },
                    {FireEffectType.Type3, new (
                        files.EffectScnFolderVirtualPath + "Candle" + DIR_SEPARATOR + "{0:000}.tga",
                        $"{files.EffectScnFolderVirtualPath}Candle{DIR_SEPARATOR}candle.pol", Candle) },
                    {FireEffectType.Type4, new (
                        files.EffectScnFolderVirtualPath + "Fire4" + DIR_SEPARATOR + "{0:00}.tga",
                        "", Torch) },
                    {FireEffectType.Type5, new (
                        files.EffectScnFolderVirtualPath + "Candle" + DIR_SEPARATOR + "{0:000}.tga",
                        $"{files.EffectScnFolderVirtualPath}Lamp{DIR_SEPARATOR}lamp.pol", Lamp) },
                };

        public readonly Dictionary<int, string> EffectSfxInfo = sideStory
            ? new()
            {
                { 91,  "WD156" },
                { 170, "WD155" },
                { 171, "WD163" },
                { 172, "WD189" },
                { 173, "WD189" },
                { 174, "WD308" },
                { 175, "WD051" },
                { 176, "WD051" },
                { 177, "WD159" },
                { 178, "WD032" },
                { 179, "WD497" },
                { 181, "WD018" },
                { 182, "WD018" },
                { 189, "WD035" },
                { 198, "WD018" },
                { 209, "WD309" },
                { 211, "WD002" },
                { 230, "WD342" },
                { 254, "WD163" },
                { 257, "WD008" },
                { 258, "WD165" },
                { 259, "WD163" },
                { 281, "WD159" },
                { 283, "WD018" },
                { 285, "WD422" },
                { 290, "WD418" },
                { 299, "WD150" },
                { 322, "WD163" },
                { 323, "WD189" },
                { 328, "WD532" },
                { 388, "WD165" },
                { 389, "WD165" },
                { 397, "WD459" },
                { 408, "WD459" },
            }
            : new()
            {
                { 251, "wd163" },
                { 252, "wd160" },
                { 254, "wd163" },
                { 255, "wd155" },
                { 256, "wd008" },
                { 257, "wd001" },
                { 261, "wd163" },
                { 264, "wd160" },
                { 266, "wd160" },
                { 276, "wd150" },
                { 278, "wd150" },
                { 297, "wd141" },
                { 341, "wd160" },
                { 457, "wd141" },
                { 458, "wd140" },
            };
    }

    public static class ActorEmojiConstants
    {
        public static readonly Dictionary<ActorEmojiType, (int Width, int Height, int Frames)> TextureInfo = new()
        {
            { ActorEmojiType.Sleepy,      (38,  54,  6) },
            { ActorEmojiType.Shock,       (25,  57, 10) },
            { ActorEmojiType.Doubt,       (31,  43, 10) },
            { ActorEmojiType.Anger,       (82,  51,  3) },
            { ActorEmojiType.Happy,       (54,  32,  2) },
            { ActorEmojiType.Heart,       (31,  41,  4) },
            { ActorEmojiType.Sweat,       (16, 111,  7) },
            { ActorEmojiType.Bother,      (64,  46,  3) },
            { ActorEmojiType.Anxious,     (54,  32,  2) },
            { ActorEmojiType.Cry,         (49,  40,  8) },
            { ActorEmojiType.Dizzy,       (70,  42,  6) },
            { ActorEmojiType.Speechless,  (64,  46,  4) },
        };

        public static readonly Dictionary<ActorEmojiType, int> AnimationLoopCountInfo = new()
        {
            { ActorEmojiType.Sleepy,      3 },
            { ActorEmojiType.Shock,       1 },
            { ActorEmojiType.Doubt,       1 },
            { ActorEmojiType.Anger,       3 },
            { ActorEmojiType.Happy,       3 },
            { ActorEmojiType.Heart,       3 },
            { ActorEmojiType.Sweat,       1 },
            { ActorEmojiType.Bother,      3 },
            { ActorEmojiType.Anxious,     3 },
            { ActorEmojiType.Cry,         1 },
            { ActorEmojiType.Dizzy,       3 },
            { ActorEmojiType.Speechless,  3 },
        };

        public static readonly Dictionary<ActorEmojiType, string> EmojiSfxInfo = new()
        {
            { ActorEmojiType.Sleepy,      "we06" },
            { ActorEmojiType.Shock,       "" },
            { ActorEmojiType.Doubt,       "" },
            { ActorEmojiType.Anger,       "" },
            { ActorEmojiType.Happy,       "" },
            { ActorEmojiType.Heart,       "" },
            { ActorEmojiType.Sweat,       "" },
            { ActorEmojiType.Bother,      "" },
            { ActorEmojiType.Anxious,     "" },
            { ActorEmojiType.Cry,         "" },
            { ActorEmojiType.Dizzy,       "we05" },
        };
    }
}
