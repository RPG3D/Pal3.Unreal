// ---------------------------------------------------------------------------------------------
//  Copyright (c) 2021-2025, Jiaqi (0x7c13) Liu. All rights reserved.
//  See LICENSE file in the project root for license information.
// ---------------------------------------------------------------------------------------------

namespace Pal3.Core.DataReader.Mv3
{
    using System.Runtime.InteropServices;
    using Primitives;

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
        // UV seams and flat normals do not duplicate every animated position.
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
}
