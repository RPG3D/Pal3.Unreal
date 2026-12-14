using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Threading;
using Pal4.Core.Formats;

namespace Pal5.Core.Game;

[StructLayout(LayoutKind.Sequential)]
public readonly record struct Pal5SkinVertex(Vector3 Position, Vector3 Normal, Vector2 Uv,
    uint Bones, Vector4 Weights);

public sealed record Pal5ActorSkin(Pal5SkinVertex[] Vertices, int[] Indices, int[] SectionCounts,
    Vector4[] Rows, int FrameCount, int PaletteCount, float Radius, int ClipCount,
    IReadOnlyDictionary<int, int> Clips);

public sealed partial class Pal5ActorModel
{
    // The input geometry, hierarchy and inverse binds never change. In
    // particular, don't read the CPU sampler's mutable Positions or Normals.
    public Pal5ActorSkin? PrepareSkin(Pal5GameData data, uint modelId, IEnumerable<int> actions,
        int byteBudget, CancellationToken cancellation = default)
    {
        cancellation.ThrowIfCancellationRequested();
        if (_frames.Length is < 1 or > 256) return null;
        int vertexCount = _sections.Sum(s => s.Vertices.Length);
        // Soft edges replay the same indices with a second material. Both
        // draws read the same skinned vertices and animation palette.
        int indexCount = _sections.Sum(s => s.Triangles.Length * (s.Surface.SoftEdge ? 2 : 1));
        int geometryBytes = checked(vertexCount * Marshal.SizeOf<Pal5SkinVertex>() + indexCount * sizeof(int));
        if (geometryBytes >= byteBudget || vertexCount > 1 << 20 || indexCount > 3 << 20) return null;
        var vertices = new Pal5SkinVertex[vertexCount];
        var indices = new int[indexCount];
        var counts = new int[_sections.Count + _sections.Count(s => s.Surface.SoftEdge)];

        // A HAnim index alone is not a palette key: two geometries can
        // reference the same frame with different inverse binds. Don't upload
        // unused entries (some models contain eleven complete skin tables).
        var slots = new Dictionary<(int Frame, Matrix4x4 Bind), int>();
        var palette = new List<(int Frame, Matrix4x4 Bind)>();
        int Slot(int frame, Matrix4x4 bind)
        {
            if (slots.TryGetValue((frame, bind), out int slot)) return slot;
            slot = palette.Count;
            slots.Add((frame, bind), slot);
            palette.Add((frame, bind));
            return slot;
        }

        int next = 0, cursor = 0, draw = 0;
        for (int s = 0; s < _sections.Count; s++)
        {
            cancellation.ThrowIfCancellationRequested();
            var part = _sections[s];
            int count = part.Triangles.Length;
            counts[draw++] = count;
            if (count == 0 || count % 3 != 0) return null;
            foreach (int i in part.Triangles)
            {
                if ((uint)i >= part.Vertices.Length) return null;
                indices[cursor++] = next + i;
            }
            if (part.Surface.SoftEdge)
            {
                Array.Copy(indices, cursor - count, indices, cursor, count);
                cursor += count;
                counts[draw++] = count;
            }
            int attachment = part.AttachmentFrame;
            if (attachment >= _frames.Length) return null;
            int[] remap = new int[part.InverseBind.Length];
            Array.Fill(remap, -1);
            for (int i = 0; i < part.Vertices.Length; ++i)
            {
                var v = part.Vertices[i];
                Vector4 weights = v.Weights;
                uint bones = 0;
                if (attachment >= 0)
                {
                    // Unskinned props follow the frame, without an inverse bind.
                    bones = (uint)Slot(attachment, Matrix4x4.Identity);
                    weights = Vector4.UnitX;
                }
                else
                {
                    for (int k = 0; k < 4; ++k)
                    {
                        if (weights[k] <= 0) continue;
                        int bone = (byte)(v.Indices >> (8 * k));
                        if (bone >= remap.Length || _indexToFrame[bone] < 0) return null;
                        if (remap[bone] < 0) remap[bone] = Slot(_indexToFrame[bone], part.InverseBind[bone]);
                        bones |= (uint)remap[bone] << (8 * k);
                    }
                }
                if (palette.Count > 256) return null;
                vertices[next++] = new(v.Position, v.Normal, part.Uv[i], bones, weights);
            }
        }
        if (palette.Count == 0) return null;

        // RuntimeSkinPose.usf expects frame and palette tables followed by
        // tracks, key pairs and a clip directory. Track order differs from
        // palette order. Keep the original ANM times, including sub-clips.
        int maxRows = Math.Min(20 * 1024 * 1024, byteBudget - geometryBytes) / 16;
        var rows = new List<Vector4> { default };
        var translations = new float[_frames.Length];
        var stretch = new float[_frames.Length];
        var trackOf = new int[_frames.Length];
        Array.Fill(trackOf, -1);
        for (int i = 0; i < _trackFrames.Length; i++) trackOf[_trackFrames[i]] = i;
        for (int i = 0; i < _frames.Length; i++)
        {
            var m = _bindLocals[i];
            rows.Add(new(_frames[i].Parent, trackOf[i], 0, 0));
            Matrix(m);
            translations[i] = m.Translation.Length();
            stretch[i] = Stretch(m);
        }
        int paletteOffset = rows.Count;
        foreach (var (frame, bind) in palette)
        {
            rows.Add(new(frame, 0, 0, 0));
            Matrix(bind);
        }

        var headers = new List<Vector4> { new(-1, 0, 0, 0) };
        var clips = new Dictionary<int, int>();
        var byPath = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (int id in actions.Distinct())
        {
            cancellation.ThrowIfCancellationRequested();
            if (data.RoleIndex.AnimationPath(modelId, id) is not string path || byPath.ContainsKey(path)) continue;
            Pal4Animation clip;
            try
            {
                if (data.LoadAnimation(modelId, id, out _) is not { } bytes) continue;
                clip = Pal4Animation.Read(bytes);
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException) { continue; }
            var tracks = clip.Tracks;
            if (tracks.Count != _trackFrames.Length || tracks.Any(t => t.Count == 0) ||
                rows.Count + headers.Count + 1 + tracks.Count + tracks.Sum(t => 2L * t.Count) > maxRows) continue;

            byPath.Add(path, headers.Count);
            int start = rows.Count;
            headers.Add(new(start, clip.Duration, 0, 0));
            for (int i = 0; i < tracks.Count; i++) rows.Add(default);
            for (int i = 0; i < tracks.Count; ++i)
            {
                rows[start + i] = new(rows.Count, tracks[i].Count, 0, 0);
                int frame = _trackFrames[i];
                stretch[frame] = Math.Max(1, stretch[frame]);
                foreach (var key in tracks[i])
                {
                    var q = key.Rotation;
                    rows.Add(new(q.X, q.Y, q.Z, q.W));
                    rows.Add(new(key.Translation, key.Time));
                    translations[frame] = Math.Max(translations[frame], key.Translation.Length());
                }
            }
        }
        if (byPath.Count == 0) return null;
        foreach (var (key, binding) in data.RoleIndex.Animations)
            if (key.ModelId == modelId && byPath.TryGetValue(binding.Path, out int clip))
                clips.Add(key.AnimationId, clip);
        rows[0] = new(1, paletteOffset, rows.Count, 0);
        rows.AddRange(headers);

        // Bound every animation, including frames between keys. Each rotation
        // preserves length, and normalized skin weights form a convex sum.
        foreach (int frame in _frameOrder)
        {
            int parent = _frames[frame].Parent;
            if (parent < 0 || parent == frame) continue;
            translations[frame] = translations[parent] + stretch[parent] * translations[frame];
            stretch[frame] *= stretch[parent];
        }
        float radius = 1;
        foreach (var v in vertices)
        {
            if (v.Weights == Vector4.Zero) radius = Math.Max(radius, v.Position.Length());
            for (int k = 0; k < 4; k++)
            {
                if (v.Weights[k] <= 0) continue;
                var (frame, bind) = palette[(byte)(v.Bones >> (8 * k))];
                float distance = Vector3.Transform(v.Position, bind).Length();
                radius = Math.Max(radius, translations[frame] + stretch[frame] * distance);
            }
        }
        if (!float.IsFinite(radius)) return null;
        return new(vertices, indices, counts, rows.ToArray(), _frames.Length, palette.Count,
            radius * 1.001f, headers.Count, clips);

        void Matrix(Matrix4x4 m)
        {
            rows.Add(new(m.M11, m.M21, m.M31, m.M41));
            rows.Add(new(m.M12, m.M22, m.M32, m.M42));
            rows.Add(new(m.M13, m.M23, m.M33, m.M43));
        }
    }

    private static float Stretch(Matrix4x4 m)
    {
        // Bound the spectral norm using the row sums of the Gram matrix.
        Vector3 x = new(m.M11, m.M12, m.M13), y = new(m.M21, m.M22, m.M23), z = new(m.M31, m.M32, m.M33);
        float xy = Math.Abs(Vector3.Dot(x, y)), xz = Math.Abs(Vector3.Dot(x, z)), yz = Math.Abs(Vector3.Dot(y, z));
        return MathF.Sqrt(Math.Max(x.LengthSquared() + xy + xz,
            Math.Max(y.LengthSquared() + xy + yz, z.LengthSquared() + xz + yz)));
    }
}
