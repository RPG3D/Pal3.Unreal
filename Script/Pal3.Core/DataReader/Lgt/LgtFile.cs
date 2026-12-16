// ---------------------------------------------------------------------------------------------
//  Copyright (c) 2021-2025, Jiaqi (0x7c13) Liu. All rights reserved.
//  See LICENSE file in the project root for license information.
// ---------------------------------------------------------------------------------------------

namespace Pal3.Core.DataReader.Lgt
{
    using Primitives;
    using System.IO;

    [System.Serializable]
    public struct LightNode
    {
        public GameBoxMatrix4x4 GameBoxWorldMatrix;

        public GameBoxLightType LightType;
        public Color LightColor;
        public Color SpecularColor;
        public bool UseDiffuse;
        public bool UseAmbient;
        public float NearStart;
        public float NearEnd;
        public float FarStart;
        public float FarEnd;

        public GameBoxLightDecayType LightDecayType;
        public float DecayRadius;

        public GameBoxLightShapeType LightShapeType;
        public float Size;
        public float Falloff;
        public float AspectRatio;
    }

    public sealed class LgtFile
    {
        public LightNode[] LightNodes { get; }

        public LgtFile(LightNode[] lightNodes)
        {
            LightNodes = lightNodes;
        }
    }

    public sealed class LgtFileReader : IFileReader<LgtFile>
    {
        public LgtFile Read(GameBoxReader reader, int codepage)
        {
            const int recordBytes = 148;
            if (reader.Length - reader.Position < sizeof(int))
                throw new InvalidDataException("Missing LGT light count.");
            int count = reader.ReadInt32();
            if (count < 0 || count > (reader.Length - reader.Position) / recordBytes)
                throw new InvalidDataException($"Invalid LGT count {count} for {reader.Length} bytes.");

            var nodes = new LightNode[count];
            for (int i = 0; i < count; i++)
                nodes[i] = ReadLightNode(reader);
            return new LgtFile(nodes);
        }

        private static LightNode ReadLightNode(GameBoxReader reader)
        {
            GameBoxMatrix4x4 transformMatrix = new()
            {
                Xx = reader.ReadSingle(), Xy = reader.ReadSingle(), Xz = reader.ReadSingle(), Xw = reader.ReadSingle(),
                Yx = reader.ReadSingle(), Yy = reader.ReadSingle(), Yz = reader.ReadSingle(), Yw = reader.ReadSingle(),
                Zx = reader.ReadSingle(), Zy = reader.ReadSingle(), Zz = reader.ReadSingle(), Zw = reader.ReadSingle(),
                Tx = reader.ReadSingle(), Ty = reader.ReadSingle(), Tz = reader.ReadSingle(), Tw = reader.ReadSingle()
            };
            transformMatrix.Tw = 1f;

            LightNode lightNode = new()
            {
                GameBoxWorldMatrix = transformMatrix,
                LightType = (GameBoxLightType)reader.ReadInt32(),
                LightColor = reader.ReadColor(),
                SpecularColor = reader.ReadColor(),
                // GameBox writes two 32-bit BOOLs at 0x64 and 0x68.
                UseDiffuse = reader.ReadInt32() != 0,
                UseAmbient = reader.ReadInt32() != 0,
                NearStart = reader.ReadSingle(),
                NearEnd = reader.ReadSingle(),
                FarStart = reader.ReadSingle(),
                FarEnd = reader.ReadSingle(),
                LightDecayType = (GameBoxLightDecayType)reader.ReadInt32(),
                DecayRadius = reader.ReadSingle(),
                LightShapeType = (GameBoxLightShapeType)reader.ReadInt32(),
                Size = reader.ReadSingle(),
                Falloff = reader.ReadSingle(),
                AspectRatio = reader.ReadSingle()
            };

            return lightNode;
        }
    }
}
