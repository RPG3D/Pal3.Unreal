// ---------------------------------------------------------------------------------------------
//  Copyright (c) 2021-2025, Jiaqi (0x7c13) Liu. All rights reserved.
//  See LICENSE file in the project root for license information.
// ---------------------------------------------------------------------------------------------

namespace Pal3.Core.DataReader.Ini
{
    using Primitives;
    using System;
    using System.IO;
    using System.Collections.Generic;

    public struct FiveElementsFormationConfig
    {
        public GameBoxVector3 CenterGameBoxPosition;
        public float GameBoxRadius;
    }

    public sealed class CombatConfigFile
    {
        public GameBoxVector3[] ActorGameBoxPositions { get; }

        public FiveElementsFormationConfig AllyFormationConfig { get; }

        public FiveElementsFormationConfig EnemyFormationConfig { get; }

        public int[] LevelExperienceTable { get; }

        public CombatConfigFile(GameBoxVector3[] actorGameBoxPositions,
            FiveElementsFormationConfig allyFormationConfig,
            FiveElementsFormationConfig enemyFormationConfig,
            int[] levelExperienceTable)
        {
            ActorGameBoxPositions = actorGameBoxPositions;
            AllyFormationConfig = allyFormationConfig;
            EnemyFormationConfig = enemyFormationConfig;
            LevelExperienceTable = levelExperienceTable;
        }
    }

    public sealed class CombatConfigFileReader : IFileReader<CombatConfigFile>
    {
        private const string ROLE_POSITION_SECTION_HEADER_PREFIX = "RolePos";
        private const string FIVE_ELEMENTS_FORMATION_SECTION_HEADER_SUFFIX = "FiveLineup";
        private const string LEVEL_SECTION_HEADER = "Level";

        public CombatConfigFile Read(GameBoxReader reader, int codepage)
        {
            return Read(reader.ReadBytes(checked((int)(reader.Length - reader.Position))), codepage);
        }

        public CombatConfigFile Read(byte[] data, int codepage)
        {
            GameBoxVector3[] actorGameBoxPositions = new GameBoxVector3[10];
            FiveElementsFormationConfig allyFormationConfig = default;
            FiveElementsFormationConfig enemyFormationConfig = default;
            int[] levelExperienceTable = new int[100];

            foreach (var section in GameIni.Read(data, codepage))
            {
                if (section.Name.Equals(ROLE_POSITION_SECTION_HEADER_PREFIX,
                        StringComparison.OrdinalIgnoreCase))
                {
                    for (int i = 0; i < 10; i++)
                    {
                        actorGameBoxPositions[i] = new GameBoxVector3(
                            section.Number($"Role{i}-x"), 0f, section.Number($"Role{i}-z"));
                    }
                }

                if (section.Name.EndsWith(FIVE_ELEMENTS_FORMATION_SECTION_HEADER_SUFFIX))
                {
                    FiveElementsFormationConfig config = new()
                    {
                        CenterGameBoxPosition = new GameBoxVector3(section.Number("x"), section.Number("y"), section.Number("z")),
                        GameBoxRadius = section.Number("radius"),
                    };

                    if (section.Name.StartsWith("Enemy"))
                    {
                        enemyFormationConfig = config;
                    }
                    else
                    {
                        allyFormationConfig = config;
                    }
                }

                if (section.Name.Equals(LEVEL_SECTION_HEADER, StringComparison.OrdinalIgnoreCase))
                {
                    for (int i = 1; i <= 99; i++)
                    {
                        levelExperienceTable[i] = section.Integer(i.ToString(System.Globalization.CultureInfo.InvariantCulture));
                    }
                }
            }

            return new CombatConfigFile(actorGameBoxPositions,
                allyFormationConfig,
                enemyFormationConfig,
                levelExperienceTable);
        }
    }

    public struct CombatCameraConfig
    {
        public float GameBoxPositionX;
        public float GameBoxPositionY;
        public float GameBoxPositionZ;

        public float Yaw;
        public float Pitch;
        public float Roll;
    }

    public sealed class CombatCameraConfigFile
    {
        public CombatCameraConfig[] DefaultCamConfigs { get; }

        public CombatCameraConfigFile(CombatCameraConfig[] defaultCamConfigs)
        {
            DefaultCamConfigs = defaultCamConfigs;
        }
    }

    public sealed class CombatCameraConfigFileReader : IFileReader<CombatCameraConfigFile>
    {
        private const string DEFAULT_CAM_SECTION_HEADER_PREFIX = "DefaultCam";
        private const int DEFAULT_CODEPAGE = 936;

        public CombatCameraConfigFile Read(GameBoxReader reader, int _)
        {
            return Read(reader.ReadBytes(checked((int)(reader.Length - reader.Position))), DEFAULT_CODEPAGE);
        }

        public CombatCameraConfigFile Read(byte[] data, int _)
        {
            List<CombatCameraConfig> defaultCamConfigs = new();
            foreach (var section in GameIni.Read(data, DEFAULT_CODEPAGE))
            {
                if (section.Name.StartsWith(DEFAULT_CAM_SECTION_HEADER_PREFIX))
                {
                    defaultCamConfigs.Add(new CombatCameraConfig()
                    {
                        GameBoxPositionX = section.Number("x"),
                        GameBoxPositionY = section.Number("y"),
                        GameBoxPositionZ = section.Number("z"),
                        Yaw = section.Number("yaw"),
                        Pitch = section.Number("pitch"),
                        Roll = section.Number("roll"),
                    });
                }
            }

            return new CombatCameraConfigFile(defaultCamConfigs.ToArray());
        }
    }
}
