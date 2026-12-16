// ---------------------------------------------------------------------------------------------
//  Copyright (c) 2021-2025, Jiaqi (0x7c13) Liu. All rights reserved.
//  See LICENSE file in the project root for license information.
// ---------------------------------------------------------------------------------------------

namespace Pal3.Core.DataReader.Ini
{
    using System;
    using System.Collections.Generic;
    using System.IO;

    public struct BoneActor
    {
        public string MeshFileName;
        public string MaterialFileName;
        public string? EffectFileName;
    }

    public struct ActorAction
    {
        public string ActionName;
        public string ActionFileName;
    }

    public struct BoneMaterial
    {
        public string MaterialName;
        public string MaterialFileName;
        public string? EffectFileName;
    }

    public abstract class ActorActionConfig
    {
        protected ActorActionConfig(ActorAction[] actorActions)
        {
            ActorActions = actorActions;
        }

        public ActorAction[] ActorActions { get; }
    }

    public sealed class Mv3ActionConfig : ActorActionConfig
    {
        public Mv3ActionConfig(ActorAction[] actorActions) : base(actorActions)
        {
        }
    }

    public sealed class MovActionConfig : ActorActionConfig
    {
        public MovActionConfig(BoneActor actor,
            ActorAction[] actorActions,
            BoneMaterial[] boneMaterials) : base(actorActions)
        {
            Actor = actor;
            BoneMaterials = boneMaterials;
        }

        public BoneActor Actor { get; }
        public BoneMaterial[] BoneMaterials { get; }
    }

    public sealed class MovConfigFileReader : IFileReader<MovActionConfig>
    {
        private const string ACTOR_SECTION_HEADER = "actor";
        private const string ACTION_SECTION_HEADER_PREFIX = "action_";
        private const string MATERIAL_SECTION_HEADER_PREFIX = "material_";
        private const string PROPERTY_NAME = "name";
        private const string PROPERTY_FILE = "file";
        private const string PROPERTY_EFFECT = "effect";
        private const string PROPERTY_MESH = "mesh";
        private const string PROPERTY_MATERIAL = "material";

        public MovActionConfig Read(GameBoxReader reader, int codepage)
        {
            return Read(reader.ReadBytes(checked((int)(reader.Length - reader.Position))), codepage);
        }

        public MovActionConfig Read(byte[] data, int codepage)
        {
            BoneActor? actor = null;
            List<ActorAction> actions = new ();
            List<BoneMaterial> materials = new ();

            foreach (var section in GameIni.Read(data, codepage))
            {
                if (string.Equals(section.Name, ACTOR_SECTION_HEADER, StringComparison.Ordinal))
                {
                    actor = new BoneActor()
                    {
                        MeshFileName = section[PROPERTY_MESH],
                        MaterialFileName = section[PROPERTY_MATERIAL],
                        EffectFileName = section.Optional(PROPERTY_EFFECT),
                    };
                }

                if (section.Name.StartsWith(ACTION_SECTION_HEADER_PREFIX))
                {
                    actions.Add(new ActorAction()
                    {
                        ActionName = section[PROPERTY_NAME],
                        ActionFileName = section[PROPERTY_FILE],
                    });
                }

                if (section.Name.StartsWith(MATERIAL_SECTION_HEADER_PREFIX))
                {
                    materials.Add(new BoneMaterial()
                    {
                        MaterialName = section[PROPERTY_NAME],
                        MaterialFileName = section[PROPERTY_FILE],
                        EffectFileName = section.Optional(PROPERTY_EFFECT),
                    });
                }
            }

            if (actor == null) throw new InvalidDataException("Actor section is missing in MOV config");

            return new MovActionConfig(actor.Value, actions.ToArray(), materials.ToArray());
        }
    }

    public sealed class Mv3ConfigFileReader : IFileReader<Mv3ActionConfig>
    {
        private const string ACTION_SECTION_HEADER_PREFIX = "action_";

        private const string PROPERTY_NAME = "name";
        private const string PROPERTY_FILE = "file";

        public Mv3ActionConfig Read(GameBoxReader reader, int codepage)
        {
            return Read(reader.ReadBytes(checked((int)(reader.Length - reader.Position))), codepage);
        }

        public Mv3ActionConfig Read(byte[] data, int codepage)
        {
            List<ActorAction> actions = new();
            foreach (var section in GameIni.Read(data, codepage))
            {
                if (section.Name.StartsWith(ACTION_SECTION_HEADER_PREFIX))
                {
                    actions.Add(new ActorAction()
                    {
                        ActionName = section[PROPERTY_NAME],
                        ActionFileName = section[PROPERTY_FILE],
                    });
                }
            }

            return new Mv3ActionConfig(actions.ToArray());
        }
    }
}
