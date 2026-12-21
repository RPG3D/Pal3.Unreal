using System.Numerics;
using Pal3.Core.DataReader.Mv3;

namespace Pal3.Runtime;

/// <summary>
/// PAL3 MV3 frame interpolation in canonical <see cref="Navigation.SceneUnits"/> space
/// (Y-up metres). Raw MV3 positions are scaled by 1270 units/m and X is negated;
/// views with different native axes (e.g. Godot right-handed X mirror) convert
/// only at their rendering boundary.
/// </summary>
public static class Mv3Pose
{
    /// <summary>Raw MV3 vertex units per metre.</summary>
    public const float UnitsPerMetre = 1270f;

    public static void Sample(in Mv3Mesh mesh, int frameA, int frameB, float alpha, Vector3[] destination)
    {
        int offsetA = frameA * mesh.SourceVertexCount;
        int offsetB = frameB * mesh.SourceVertexCount;
        for (int i = 0; i < destination.Length; ++i)
            destination[i] = SampleVertex(mesh.FrameVertices, mesh.VertexIndices[i], offsetA, offsetB, alpha);
    }

    public static Vector3 SampleVertex(Mv3Vert[] frames, int sourceIndex, int offsetA, int offsetB, float alpha)
    {
        return Vector3.Lerp(ToScenePosition(frames[offsetA + sourceIndex]), ToScenePosition(frames[offsetB + sourceIndex]), alpha);
    }

    private static Vector3 ToScenePosition(Mv3Vert vertex)
    {
        const float Scale = UnitsPerMetre;
        // Match the CPU renderer's coordinate conversion and interpolation order.
        return new Vector3(-(float)vertex.X / Scale, (float)vertex.Y / Scale, (float)vertex.Z / Scale);
    }
}
