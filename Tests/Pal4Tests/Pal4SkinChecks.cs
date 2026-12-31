using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using Pal4.Core.Formats;
using Pal4.Core.Game;

internal static class Pal4SkinChecks
{
    public static void Run(Action<bool, string> check)
    {
        check(Marshal.SizeOf<Pal4SkinVertex>() == 52, "runtime skin matches the native 52-byte vertex layout");
        string? root = Environment.GetEnvironmentVariable("PAL4_DATA_PATH");
        if (string.IsNullOrEmpty(root)) return;
        if (Directory.Exists(Path.Combine(root, "gamedata"))) root = Path.Combine(root, "gamedata");

        using var actor = new Pal4ActorAssets(Path.Combine(root, "PALActor.cpk"), "101");
        using var weapon = new Pal4WeaponAssets(Path.Combine(root, "palweapon.cpk"), "WTA");
        using var dialogueNpc = new Pal4ActorAssets(Path.Combine(root, "PALActor.cpk"), "310");
        float? headAnchor = dialogueNpc.Model.HeadAnchorHeight;
        dialogueNpc.Model.Sample(dialogueNpc.GetAnimation("C01"), 0);
        float idleTop = dialogueNpc.Model.Sections.SelectMany(section => section.Positions).Max(position => position.Y);
        var npcSkin = dialogueNpc.Model.PrepareSkin(dialogueNpc.AnimationNames(), dialogueNpc.ReadAnimation, 20 * 1024 * 1024);
        check(headAnchor is float height && MathF.Abs(height - idleTop) < 1f &&
              npcSkin != null && npcSkin.Radius > height + 50f && dialogueNpc.Model.HeadAnchorHeight == headAnchor,
            "NPC dialogue anchor stays near the head when GPU skinning has larger culling bounds");

        var model = actor.Model;
        int body = model.Sections.Count;
        weapon.Weapon.Attach(model, "hook_LHWeapon", false, false);
        string[] names = actor.AnimationNames().ToArray();
        const int budget = 20 * 1024 * 1024;
        var timer = Stopwatch.StartNew();
        var skin = model.PrepareSkin(new[] { "C01", "C02", "C03" }.Concat(names), actor.ReadAnimation, budget);
        check(skin != null && names.Contains("C01", StringComparer.OrdinalIgnoreCase) && names.Length > 3 &&
              skin.Clips.Count == names.Length,
            "runtime skin discovers original ANM clips in the actor archive");
        if (skin == null) return;
        Console.WriteLine($"PAL4 skin 101: {skin.Clips.Count}/{names.Length} clips, {skin.AnimationData.Length * 16 / 1024} KiB, {timer.Elapsed.TotalMilliseconds:F1} ms");
        check(model.Sections.Count > body && skin.BoneCount == model.BoneCount + model.Sections.Count - body &&
              skin.SectionIndexCounts.Sum() == skin.Indices.Length && skin.AnimationData.Length * 16 <= budget,
            "runtime skin includes body and hand attachment geometry within the GPU budget");
        check(skin.Clips.TryGetValue("C01", out var idle) && skin.Clips.TryGetValue("C02", out var walk) &&
              idle.Id != walk.Id && skin.Clips.ContainsKey("C03"),
            "common locomotion clips get independent GPU animation IDs");

        float largestPositionError = 0;
        float largestNormalError = 0;
        bool bounded = true;
        foreach (string name in new[] { "C01", "C02", "C03" }.Concat(names.TakeLast(3)).Distinct())
        {
            if (!skin.Clips.TryGetValue(name, out var clip)) continue;
            var original = actor.GetAnimation(name)!;
            foreach (float ratio in new[] { 0f, 0.173f, 0.673f, 1f })
            {
                float time = ratio * clip.Duration;
                model.Sample(original, time);
                Compare(clip.Id, time);
            }
        }
        model.Sample(null, 0);
        Compare(0, 0);
        check(largestPositionError < 0.001f && largestNormalError < 0.001f,
            $"packed source keys match CPU skin at arbitrary times including held end poses and attachments (position {largestPositionError:g4}, normal {largestNormalError:g4})");
        check(bounded, "animated body and weapon positions stay inside the conservative render bounds");
        var bindOnly = model.PrepareSkin(["C01"], actor.ReadAnimation, (2 + (skin.FrameCount + skin.BoneCount) * 4) * 16);
        check(bindOnly is { Clips.Count: 0 } && bindOnly.AnimationData[^1].X == -1,
            "insufficient budget leaves the original clip eligible for CPU fallback");
        using var cancellation = new CancellationTokenSource();
        int reads = 0;
        bool cancelled = false;
        try
        {
            model.PrepareSkin(["C01", "C02"], name =>
            {
                reads++;
                var clip = actor.ReadAnimation(name);
                cancellation.Cancel();
                return clip;
            }, budget, cancellation.Token);
        }
        catch (OperationCanceledException)
        {
            cancelled = true;
        }
        check(cancelled && reads == 1, "runtime skin preparation stops reading clips after scene cancellation");

        void Compare(int id, float time)
        {
            Matrix4x4[] matrices = EvaluatePose(skin, id, time);
            int vertexIndex = 0;
            foreach (var section in model.Sections)
            {
                for (int i = 0; i < section.Positions.Length; i++)
                {
                    var vertex = skin.Vertices[vertexIndex++];
                    Vector3 position = vertex.Position;
                    Vector3 normal = vertex.Normal;
                    if (vertex.Weights != Vector4.Zero)
                    {
                        position = default;
                        normal = default;
                        for (int k = 0; k < 4; k++)
                        {
                            float weight = vertex.Weights[k];
                            if (weight <= 0) continue;
                            Matrix4x4 matrix = matrices[(byte)(vertex.Bones >> (k * 8))];
                            position += weight * Vector3.Transform(vertex.Position, matrix);
                            normal += weight * Vector3.TransformNormal(vertex.Normal, matrix);
                        }
                        normal = normal.LengthSquared() > 1e-8f ? Vector3.Normalize(normal) : vertex.Normal;
                    }

                    largestPositionError = Math.Max(largestPositionError, Vector3.Distance(position, section.Positions[i]));
                    largestNormalError = Math.Max(largestNormalError, Vector3.Distance(normal, section.Normals[i]));
                    bounded &= position.Length() <= skin.Radius;
                }
            }
        }
    }

    private static Matrix4x4[] EvaluatePose(Pal4ActorSkin skin, int id, float time)
    {
        Vector4[] rows = skin.AnimationData;
        int frameStart = (int)rows[0].X;
        int boneStart = (int)rows[0].Y;
        int clipTrackStart = (int)rows[(int)rows[0].Z + id].X;
        var locals = new Matrix4x4[skin.FrameCount];
        for (int f = 0; f < locals.Length; f++)
        {
            int offset = frameStart + f * 4;
            int track = (int)rows[offset].Y;
            locals[f] = ReadMatrix(offset + 1);
            if (clipTrackStart < 0 || track < 0) continue;
            Vector4 header = rows[clipTrackStart + track];
            var keys = new List<AnmKey>();
            for (int row = (int)header.X; row < (int)header.X + 2 * (int)header.Y; row += 2)
            {
                Vector4 rotation = rows[row];
                Vector4 translation = rows[row + 1];
                keys.Add(new AnmKey(translation.W, new Quaternion(rotation.X, rotation.Y, rotation.Z, rotation.W),
                    new Vector3(translation.X, translation.Y, translation.Z)));
            }
            locals[f] = new Pal4Animation(0, [keys]).Sample(0, time);
        }
        var bones = new Matrix4x4[skin.BoneCount];
        for (int bone = 0; bone < bones.Length; bone++)
        {
            int offset = boneStart + bone * 4;
            int frame = (int)rows[offset].X;
            Matrix4x4 world = locals[frame];
            int parent = (int)rows[frameStart + frame * 4].X;
            for (int depth = 0; depth < locals.Length && parent >= 0 && parent != frame; depth++)
            {
                frame = parent;
                world *= locals[frame];
                parent = (int)rows[frameStart + frame * 4].X;
            }
            bones[bone] = ReadMatrix(offset + 1) * world;
        }
        return bones;

        Matrix4x4 ReadMatrix(int offset)
        {
            Vector4 x = rows[offset];
            Vector4 y = rows[offset + 1];
            Vector4 z = rows[offset + 2];
            return new Matrix4x4(x.X, y.X, z.X, 0, x.Y, y.Y, z.Y, 0,
                x.Z, y.Z, z.Z, 0, x.W, y.W, z.W, 1);
        }
    }
}
