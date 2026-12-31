// ---------------------------------------------------------------------------------------------
//  Copyright (c) 2021-2025, Jiaqi (0x7c13) Liu. All rights reserved.
//  See LICENSE file in the project root for license information.
// ---------------------------------------------------------------------------------------------

namespace Pal3.Core.DataReader.Mv3
{
    using System.Runtime.InteropServices;
    using Primitives;
    using System.Collections.Generic;
    using System.IO;
    using Utilities;

    public struct Mv3AnimationEvent
    {
        public uint GameBoxTick;
        public string Name; // 16 chars max
    }

    public struct Mv3TagFrame
    {
        public uint GameBoxTick;
        public GameBoxVector3 GameBoxPosition;
        public GameBoxQuaternion GameBoxRotation;
        public float[][] Scale; // 3x3
    }

    public struct Mv3TagNode
    {
        public string Name; // 64 chars max
        public Mv3TagFrame[] TagFrames;
        public float FlipScale;
    }

    public struct Mv3IndexBuffer
    {
        public ushort[] TriangleIndex; // 3
        public ushort[] TexCoordIndex; // 3
    }

    public struct Mv3Attribute
    {
        public int MaterialId;
        public Mv3IndexBuffer[] IndexBuffers;
        public int[] Commands;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 2)]
    public struct Mv3Vert
    {
        public short X;
        public short Y;
        public short Z;
        public ushort N;
    }

    public struct Mv3Mesh
    {
        public string Name; // 64 chars max
        public GameBoxVector3 GameBoxBoundsMin;
        public GameBoxVector3 GameBoxBoundsMax;
        public Mv3Attribute[] Attributes;
        public GameBoxVector3[] GameBoxNormals;
        public int[] GameBoxTriangles;
        public GameBoxVector2[] Uvs;
        // Frame-major source vertices. Render corners index into each frame so
        // UV seams do not duplicate every animated position.
        public Mv3Vert[] FrameVertices;
        public uint[] FrameTicks;
        public int SourceVertexCount;
        public int[] VertexIndices;
        public int[] UsedSourceIndices;
    }

    /// <summary>
    /// MV3 (.mv3) file model
    /// </summary>
    public sealed class Mv3File
    {
        public uint TotalGameBoxTicks { get; }
        public Mv3AnimationEvent[] AnimationEvents { get; }
        public Mv3TagNode[] TagNodes { get; }
        public Mv3Mesh[] Meshes { get; }
        public GameBoxMaterial[] Materials { get; }

        public Mv3File(uint totalGameBoxTicks,
            Mv3AnimationEvent[] animationEvents,
            Mv3TagNode[] tagNodes,
            Mv3Mesh[] meshes,
            GameBoxMaterial[] materials)
        {
            TotalGameBoxTicks = totalGameBoxTicks;
            AnimationEvents = animationEvents;
            TagNodes = tagNodes;
            Meshes = meshes;
            Materials = materials;
        }
    }

    public sealed class Mv3FileReader : IFileReader<Mv3File>
    {
        public Mv3File Read(GameBoxReader reader, int codepage)
        {
            char[] header = reader.ReadChars(4);
            string headerStr = new string(header[..^1]);

            if (headerStr != "MV3")
            {
                throw new InvalidDataException("Invalid MV3(.mv3) file: header != MV3");
            }

            int version = reader.ReadInt32();
            if (version != 100)
            {
                throw new InvalidDataException("Invalid MV3(.mv3) file: version != 100");
            }

            uint duration = reader.ReadUInt32();
            int numberOfMaterials = reader.ReadInt32();
            int numberOfTagNodes = reader.ReadInt32();
            int numberOfMeshes = reader.ReadInt32();
            int numberOfAnimationEvents = reader.ReadInt32();

            if (numberOfMeshes == 0 || numberOfMaterials == 0)
            {
                throw new InvalidDataException("Invalid MV3(.mv3) file: missing mesh or material info");
            }

            Mv3AnimationEvent[] animationEvents = new Mv3AnimationEvent[numberOfAnimationEvents];
            for (int i = 0; i < numberOfAnimationEvents; i++)
            {
                animationEvents[i] = ReadAnimationEvent(reader, codepage);
            }

            Mv3TagNode[] tagNodes = new Mv3TagNode[numberOfTagNodes];
            for (int i = 0; i < numberOfTagNodes; i++)
            {
                tagNodes[i] = ReadTagNode(reader, codepage);
            }

            GameBoxMaterial[] materials = new GameBoxMaterial[numberOfMaterials];
            for (int i = 0; i < numberOfMaterials; i++)
            {
                materials[i] = ReadMaterial(reader, codepage);
            }

            Mv3Mesh[] meshes = new Mv3Mesh[numberOfMeshes];
            for (int i = 0; i < numberOfMeshes; i++)
            {
                meshes[i] = ReadMesh(reader, codepage);
            }

            return new Mv3File(duration,
                animationEvents,
                tagNodes,
                meshes,
                materials);
        }

        private static Mv3Mesh ReadMesh(GameBoxReader reader, int codepage)
        {
            string name = reader.ReadString(64, codepage);
            int numberOfVertices = reader.ReadInt32();

            GameBoxVector3 gameBoxBoundsMin = reader.ReadGameBoxVector3();
            GameBoxVector3 gameBoxBoundsMax = reader.ReadGameBoxVector3();

            int numberOfFrames = reader.ReadInt32();
            if (numberOfFrames <= 0 || numberOfVertices < 0)
                throw new InvalidDataException("Invalid MV3 vertex frame count.");
            uint[] frameTicks = new uint[numberOfFrames];
            Mv3Vert[] frameVertices = new Mv3Vert[checked(numberOfFrames * numberOfVertices)];
            for (int i = 0; i < numberOfFrames; i++)
            {
                frameTicks[i] = reader.ReadUInt32();
                for (int j = 0; j < numberOfVertices; j++)
                {
                    frameVertices[i * numberOfVertices + j] = new Mv3Vert()
                    {
                        X = reader.ReadInt16(),
                        Y = reader.ReadInt16(),
                        Z = reader.ReadInt16(),
                        N = reader.ReadUInt16()
                    };
                }
            }

            int numberOfTexCoords = reader.ReadInt32();
            GameBoxVector2[] texCoords = numberOfTexCoords == 0 ?
                new GameBoxVector2[] { new (0f, 0f) } :
                reader.ReadGameBoxVector2s(numberOfTexCoords);

            int numberOfAttributes = reader.ReadInt32();
            Mv3Attribute[] attributes = new Mv3Attribute[numberOfAttributes];
            for (int i = 0; i < numberOfAttributes; i++)
            {
                int materialId = reader.ReadInt32();
                int numberOfTriangles = reader.ReadInt32();

                Mv3IndexBuffer[] triangles = new Mv3IndexBuffer[numberOfTriangles];
                for (int j = 0; j < numberOfTriangles; j++)
                {
                    triangles[j] = new Mv3IndexBuffer()
                    {
                        TriangleIndex = new []{ reader.ReadUInt16(), reader.ReadUInt16(), reader.ReadUInt16()},
                        TexCoordIndex = new []{ reader.ReadUInt16(), reader.ReadUInt16(), reader.ReadUInt16()}
                    };
                }

                int numberOfCommands = reader.ReadInt32();
                int[] commands = new int[numberOfCommands];
                for (int j = 0; j < numberOfCommands; j++)
                {
                    commands[j] = reader.ReadInt32();
                }

                attributes[i] = new Mv3Attribute()
                {
                    MaterialId = materialId,
                    IndexBuffers = triangles,
                    Commands = commands,
                };
            }

            return GetMv3Mesh(name, gameBoxBoundsMin, gameBoxBoundsMax, attributes,
                frameTicks, frameVertices, numberOfVertices, texCoords);
        }

        private static Mv3Mesh GetMv3Mesh(string name,
            GameBoxVector3 gameBoxBoundsMin,
            GameBoxVector3 gameBoxBoundsMax,
            Mv3Attribute[] attributes,
            uint[] frameTicks,
            Mv3Vert[] frameVertices,
            int sourceVertexCount,
            GameBoxVector2[] texCoords)
        {
            int cornerCount = attributes[0].IndexBuffers.Length * 3;
            int[] triangles = new int[cornerCount];
            int[] vertexIndices = new int[cornerCount];
            GameBoxVector2[] uvs = new GameBoxVector2[cornerCount];
            GameBoxVector3[] firstPose = new GameBoxVector3[sourceVertexCount];
            var usedSources = new bool[sourceVertexCount];

            int triangleIndex = 0;

            foreach (Mv3IndexBuffer indexBuffer in attributes[0].IndexBuffers)
            {
                for (int j = 0; j < 3; j++)
                {
                    int sourceIndex = indexBuffer.TriangleIndex[j];
                    if (sourceIndex >= sourceVertexCount)
                        throw new InvalidDataException("Invalid MV3 vertex frame index.");
                    vertexIndices[triangleIndex] = sourceIndex;
                    usedSources[sourceIndex] = true;
                    uvs[triangleIndex] = texCoords[indexBuffer.TexCoordIndex[j]];
                    triangles[triangleIndex] = triangleIndex;
                    triangleIndex++;
                }
            }

            var usedSourceIndices = new List<int>(sourceVertexCount);
            for (int i = 0; i < sourceVertexCount; i++)
            {
                if (!usedSources[i]) continue;
                usedSourceIndices.Add(i);
                Mv3Vert vertex = frameVertices[i];
                firstPose[i] = new GameBoxVector3(vertex.X, vertex.Y, vertex.Z);
            }

            // Accumulate by original MV3 index before splitting corners for UVs. Coincident
            // vertices with different source indices still retain their authored hard edges.
            var sourceNormals = CoreUtility.CalculateNormals(firstPose, vertexIndices, areaWeighted: true);
            var normals = new GameBoxVector3[cornerCount];
            for (int i = 0; i < cornerCount; i++) normals[i] = sourceNormals[vertexIndices[i]];

            return new Mv3Mesh
            {
                Name = name,
                GameBoxBoundsMin = gameBoxBoundsMin,
                GameBoxBoundsMax = gameBoxBoundsMax,
                Attributes = attributes,
                GameBoxTriangles = triangles,
                Uvs = uvs,
                GameBoxNormals = normals,
                FrameVertices = frameVertices,
                FrameTicks = frameTicks,
                SourceVertexCount = sourceVertexCount,
                VertexIndices = vertexIndices,
                UsedSourceIndices = usedSourceIndices.ToArray(),
            };
        }

        private static Mv3TagNode ReadTagNode(GameBoxReader reader, int codepage)
        {
            string nodeName = reader.ReadString(64, codepage);
            float flipScale = reader.ReadSingle();
            int numberOfFrames = reader.ReadInt32();

            Mv3TagFrame[] tagFrames = new Mv3TagFrame[numberOfFrames];
            for (int i = 0; i < numberOfFrames; i++)
            {
                tagFrames[i] = ReadTagFrame(reader);
            }

            return new Mv3TagNode()
            {
                Name = nodeName,
                TagFrames = tagFrames,
                FlipScale = flipScale
            };
        }

        private static Mv3TagFrame ReadTagFrame(GameBoxReader reader)
        {
            uint gameBoxTick = reader.ReadUInt32();
            GameBoxVector3 gameBoxPosition = reader.ReadGameBoxVector3();

            GameBoxQuaternion gameBoxRotation = new()
            {
                X = reader.ReadSingle(),
                Y = reader.ReadSingle(),
                Z = reader.ReadSingle(),
                W = reader.ReadSingle(),
            };

            float[][] scale =
            {
                new [] {reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle()},
                new [] {reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle()},
                new [] {reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle()},
            };

            return new Mv3TagFrame()
            {
                GameBoxTick = gameBoxTick,
                GameBoxPosition = gameBoxPosition,
                GameBoxRotation = gameBoxRotation,
                Scale = scale,
            };
        }

        private static Mv3AnimationEvent ReadAnimationEvent(GameBoxReader reader, int codepage)
        {
            return new Mv3AnimationEvent()
            {
                GameBoxTick = reader.ReadUInt32(),
                Name = reader.ReadString(16, codepage),
            };
        }

        private static GameBoxMaterial ReadMaterial(GameBoxReader reader, int codepage)
        {
            GameBoxMaterial material = new ()
            {
                Diffuse = reader.ReadColor(),
                Ambient = reader.ReadColor(),
                Specular = reader.ReadColor(),
                Emissive = reader.ReadColor(),
                SpecularPower = reader.ReadSingle()
            };

            List<string> textureNames = new ();
            for (int i = 0; i < 4; i++)
            {
                string textureName;
                int length = reader.ReadInt32();

                if (length == 0)
                {
                    if (i > 0) continue;
                    textureName = string.Empty; // Use default white texture
                }
                else
                {
                    textureName = reader.ReadString(length, codepage);
                }

                textureNames.Add(textureName);
            }

            material.TextureFileNames = textureNames.ToArray();

            return material;
        }
    }
}
