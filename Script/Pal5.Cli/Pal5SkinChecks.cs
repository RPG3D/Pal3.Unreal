using System.Numerics;
using System.Runtime.InteropServices;
using Pal4.Core.Formats;
using Pal5.Core.Game;

namespace Pal5.Cli;

internal static class Pal5SkinChecks
{
    public static void Check(Pal5GameData data, uint id, params int[] actions)
    {
        var model = Pal5ActorModel.Read(data.LoadModel(id, out _)!);
        const int budget = 12 * 1024 * 1024;
        var skin = model.PrepareSkin(data, id, actions, budget)
            ?? throw new InvalidDataException($"GPU skin preparation failed for {id}");
        if (Marshal.SizeOf<Pal5SkinVertex>() != 52 || skin.SectionCounts.Sum() != skin.Indices.Length ||
            model.PrepareSkin(data, id, actions, 1) != null)
            throw new InvalidDataException($"Invalid skin layout or budget for {id}");

        // Masked and blended draws must consume the same indices, without
        // duplicating the vertices or shifting the next material's range.
        int draw = 0, index = 0;
        foreach (var section in model.Sections)
        {
            int count = section.Triangles.Length;
            if (skin.SectionCounts[draw++] != count) throw new InvalidDataException($"Skin section {id}");
            index += count;
            if (!section.Surface.SoftEdge) continue;
            if (skin.SectionCounts[draw++] != count ||
                !skin.Indices.AsSpan(index, count).SequenceEqual(skin.Indices.AsSpan(index - count, count)))
                throw new InvalidDataException($"Skin fringe {id}");
            index += count;
        }
        if (draw != skin.SectionCounts.Length || index != skin.Indices.Length)
            throw new InvalidDataException($"Unmatched skin materials {id}");

        Compare(null, 0, 0);
        foreach (int action in actions)
        {
            var clip = Pal4Animation.Read(data.LoadAnimation(id, action, out _)!);
            foreach (float t in new[] { 0, clip.Duration * 0.37f, clip.Duration })
                Compare(clip, skin.Clips[action], t);
        }

        void Compare(Pal4Animation? clip, int slot, float time)
        {
            model.Sample(clip, time);
            Matrix4x4[] palette = Evaluate(skin, slot, time);
            int cursor = 0;
            foreach (var section in model.Sections)
            foreach (Vector3 expected in section.Positions)
            {
                var v = skin.Vertices[cursor++];
                Vector3 position = v.Weights == Vector4.Zero ? v.Position : Vector3.Zero;
                for (int k = 0; k < 4; k++)
                {
                    if (v.Weights[k] > 0)
                        position += v.Weights[k] * Vector3.Transform(v.Position, palette[(byte)(v.Bones >> (8 * k))]);
                }
                if (!(Vector3.Distance(expected, position) < 0.01f && position.Length() <= skin.Radius))
                    throw new InvalidDataException($"GPU layout mismatch {id} clip={slot} t={time} vertex={cursor - 1}");
            }
        }
    }

    // Read back the packed tables following RuntimeSkinPose.usf independently
    // of the model's internal frame/slot mapping. No GPU required.
    internal static Matrix4x4[] Evaluate(Pal5ActorSkin skin, int clip, float time)
    {
        var rows = skin.Rows;
        int tracks = (int)rows[(int)rows[0].Z + clip].X;
        var local = new Matrix4x4[skin.FrameCount];
        int Frame(int frame) => (int)rows[0].X + 4 * frame;
        for (int i = 0; i < local.Length; i++)
        {
            int offset = Frame(i);
            int track = (int)rows[offset].Y;
            local[i] = Matrix(offset + 1);
            if (tracks < 0 || track < 0) continue;
            var header = rows[tracks + track];
            var keys = new List<AnmKey>();
            for (int j = 0; j < (int)header.Y; j++)
            {
                int key = (int)header.X + j * 2;
                var q = rows[key];
                var t = rows[key + 1];
                keys.Add(new(t.W, new(q.X, q.Y, q.Z, q.W), new(t.X, t.Y, t.Z)));
            }
            local[i] = new Pal4Animation(0, [keys]).Sample(0, time);
        }
        var result = new Matrix4x4[skin.PaletteCount];
        for (int i = 0; i < result.Length; i++)
        {
            int offset = (int)rows[0].Y + i * 4;
            int frame = (int)rows[offset].X;
            var world = local[frame];
            for (int depth = 0; depth < local.Length; depth++)
            {
                int parent = (int)rows[Frame(frame)].X;
                if (parent < 0 || parent == frame) break;
                world *= local[parent];
                frame = parent;
            }
            result[i] = Matrix(offset + 1) * world;
        }
        return result;

        Matrix4x4 Matrix(int offset)
        {
            var x = rows[offset];
            var y = rows[offset + 1];
            var z = rows[offset + 2];
            return new(x.X, y.X, z.X, 0, x.Y, y.Y, z.Y, 0, x.Z, y.Z, z.Z, 0, x.W, y.W, z.W, 1);
        }
    }
}
