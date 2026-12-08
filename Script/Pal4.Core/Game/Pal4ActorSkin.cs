using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Threading;
using Pal4.Core.Formats;

namespace Pal4.Core.Game;

[StructLayout(LayoutKind.Sequential)]
public readonly record struct Pal4SkinVertex(Vector3 Position, Vector3 Normal, Vector2 Uv,
    uint Bones, Vector4 Weights);

public readonly record struct Pal4SkinClip(int Id, float Duration);

public sealed record Pal4ActorSkin(Pal4SkinVertex[] Vertices, int[] Indices, int[] SectionIndexCounts,
    Vector4[] AnimationData, int FrameCount, int BoneCount, float Radius,
    IReadOnlyDictionary<string, Pal4SkinClip> Clips);

public sealed partial class Pal4ActorModel
{
    public Pal4ActorSkin? PrepareSkin(IEnumerable<string> animations, Func<string, Pal4Animation?> readAnimation,
        int maximumBytes, CancellationToken cancellation = default)
    {
        cancellation.ThrowIfCancellationRequested();
        int bones = _skin.Length + _welded.Count;
        if (bones is < 1 or > 256 || _frames.Length > 256) return null;
        int clipBudget = maximumBytes / 16 - (1 + (_frames.Length + bones) * 4);
        if (clipBudget < 1) return null;

        // Row zero points to the frame table, bone table, and clip directory.
        // Frames and bones each have one metadata row followed by an affine matrix.
        var data = new List<Vector4> { default };
        var maxTranslation = new float[_frames.Length];
        var maxStretch = new float[_frames.Length];
        var trackByFrame = Enumerable.Repeat(-1, _frames.Length).ToArray();
        for (int track = 0; track < _trackFrames.Length; track++)
        {
            trackByFrame[_trackFrames[track]] = track;
        }

        for (int frame = 0; frame < _frames.Length; frame++)
        {
            var matrix = _bindLocals[frame];
            data.Add(new Vector4(_frames[frame].Parent, trackByFrame[frame], 0, 0));
            AddMatrix(matrix);
            maxTranslation[frame] = matrix.Translation.Length();
            maxStretch[frame] = StretchBound(matrix);
        }

        int boneStart = data.Count;
        for (int bone = 0; bone < bones; bone++)
        {
            data.Add(new Vector4(BoneFrame(bone), 0, 0, 0));
            AddMatrix(InverseBind(bone));
        }

        int staticRows = data.Count;
        var clipHeaders = new List<Vector4> { new(-1, 0, 0, 0) }; // Clip zero uses the DFF bind pose.
        var clips = new Dictionary<string, Pal4SkinClip>(StringComparer.OrdinalIgnoreCase);
        foreach (string name in animations.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            cancellation.ThrowIfCancellationRequested();
            int available = clipBudget - (data.Count - staticRows) - clipHeaders.Count - 1;
            if (available < _trackFrames.Length * 3) break;
            Pal4Animation? clip = readAnimation(name);
            if (clip == null) continue;
            var tracks = clip.Tracks;
            long keyRows = tracks.Sum(track => (long)track.Count * 2);
            if (keyRows + tracks.Count > available) continue;

            clips.Add(name, new Pal4SkinClip(clipHeaders.Count, clip.Duration));
            int trackStart = data.Count;
            clipHeaders.Add(new Vector4(trackStart, clip.Duration, 0, 0));
            for (int i = 0; i < tracks.Count; i++) data.Add(default);
            for (int i = 0; i < tracks.Count; i++)
            {
                var keys = tracks[i];
                data[trackStart + i] = new Vector4(data.Count, keys.Count, 0, 0);
                int frame = _trackFrames[i];
                maxStretch[frame] = Math.Max(1, maxStretch[frame]);
                foreach (AnmKey key in keys)
                {
                    data.Add(new Vector4(key.Rotation.X, key.Rotation.Y, key.Rotation.Z, key.Rotation.W));
                    data.Add(new Vector4(key.Translation, key.Time));
                    maxTranslation[frame] = Math.Max(maxTranslation[frame], key.Translation.Length());
                }
            }
        }

        data[0] = new Vector4(1, boneStart, data.Count, 0);
        data.AddRange(clipHeaders);

        // Each world transform is bounded by its ancestor transforms. A
        // weighted vertex lies within the largest of its influence bounds.
        foreach (int frame in _frameOrder)
        {
            int parent = _frames[frame].Parent;
            if (parent < 0 || parent == frame) continue;
            maxTranslation[frame] = maxTranslation[parent] + maxStretch[parent] * maxTranslation[frame];
            maxStretch[frame] *= maxStretch[parent];
        }

        var vertices = new List<Pal4SkinVertex>();
        var indices = new List<int>();
        var counts = new int[_sections.Count];
        float radius = 0;
        for (int sectionIndex = 0; sectionIndex < _sections.Count; sectionIndex++)
        {
            cancellation.ThrowIfCancellationRequested();
            Pal4ActorSection section = _sections[sectionIndex];
            int firstVertex = vertices.Count;
            counts[sectionIndex] = section.Triangles.Length;
            foreach (int index in section.Triangles) indices.Add(firstVertex + index);
            for (int i = 0; i < section.Positions.Length; i++)
            {
                ActorVertex vertex;
                if (sectionIndex < _vertices.Count)
                {
                    vertex = _vertices[sectionIndex][i];
                }
                else
                {
                    int weldedIndex = sectionIndex - _vertices.Count;
                    WeldedMesh welded = _welded[weldedIndex];
                    vertex = new ActorVertex(welded.Positions[i], welded.Normals[i],
                        (uint)(_skin.Length + weldedIndex), Vector4.UnitX);
                }

                vertices.Add(new Pal4SkinVertex(vertex.Position, vertex.Normal, section.Uv[i], vertex.Indices, vertex.Weights));
                if (vertex.Weights == Vector4.Zero) radius = Math.Max(radius, vertex.Position.Length());
                for (int k = 0; k < 4; k++)
                {
                    if (vertex.Weights[k] <= 0) continue;
                    int bone = (byte)(vertex.Indices >> (8 * k));
                    int frame = BoneFrame(bone);
                    float distance = Vector3.Transform(vertex.Position, InverseBind(bone)).Length();
                    radius = Math.Max(radius, maxTranslation[frame] + maxStretch[frame] * distance);
                }
            }
        }

        return new Pal4ActorSkin(vertices.ToArray(), indices.ToArray(), counts, data.ToArray(),
            _frames.Length, bones, radius * 1.001f, clips);

        int BoneFrame(int bone) => bone < _skin.Length ? _indexToFrame[bone] : _welded[bone - _skin.Length].Frame;
        Matrix4x4 InverseBind(int bone) => bone < _skin.Length ? _inverseBind[bone] : Matrix4x4.Identity;

        void AddMatrix(Matrix4x4 matrix)
        {
            data.Add(new Vector4(matrix.M11, matrix.M21, matrix.M31, matrix.M41));
            data.Add(new Vector4(matrix.M12, matrix.M22, matrix.M32, matrix.M42));
            data.Add(new Vector4(matrix.M13, matrix.M23, matrix.M33, matrix.M43));
        }
    }

    private static float StretchBound(Matrix4x4 matrix)
    {
        // Maximum absolute row sum of the Gram matrix bounds its largest
        // eigenvalue. This also preserves the tight scale bound of rotations.
        var x = new Vector3(matrix.M11, matrix.M12, matrix.M13);
        var y = new Vector3(matrix.M21, matrix.M22, matrix.M23);
        var z = new Vector3(matrix.M31, matrix.M32, matrix.M33);
        float xy = Math.Abs(Vector3.Dot(x, y));
        float xz = Math.Abs(Vector3.Dot(x, z));
        float yz = Math.Abs(Vector3.Dot(y, z));
        return MathF.Sqrt(Math.Max(x.LengthSquared() + xy + xz,
            Math.Max(y.LengthSquared() + xy + yz, z.LengthSquared() + xz + yz)));
    }
}
