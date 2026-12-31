using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using Pal.Rendering;
using Pal4.Core.Formats;
using Pal4.Core.Game;
using Pal4.Rendering;
using Pal5.Core.Game;
using Pal5.Rendering;

internal static class ActorPlaybackChecks
{
    public static void Run(Action<bool, string> check)
    {
        var player = new Pal4AnimationPlayer("C01", name => name == "C03" ? null : 1f);
        Pal4Playback Tick(float dt, bool walk = false, bool run = false, Pal4PlayerAction? action = null)
        {
            if (!player.Tick(dt, walk, run, action, false, true, out var frame))
                throw new InvalidOperationException("Expected a pose");
            return frame;
        }
        check(Tick(0).Name == "C01" && Tick(0, run: true).Name == "C02", "Idle then missing run falls back to walk");
        var mid = Tick(.06f, run: true);
        check(mid.Previous == "C01" && mid.Weight == .5f && mid.Time == .06f, "Walk crossfade midpoint");
        var fallback = new Pal4AnimationPlayer("C01", name => name == "C03" ? null : 1f);
        fallback.Tick(0, true, false, null, false, true, out _);
        fallback.Tick(.2f, true, false, null, false, true, out _);
        check(fallback.Tick(.1f, false, true, null, false, true, out var walk) &&
            walk.Name == "C02" && walk.Time == .3f && walk.Previous == null, "Run fallback preserves the walk cycle");
        var reverse = Tick(0);
        check(reverse.Name == mid.Previous && reverse.Previous == mid.Name && reverse.Time == mid.PreviousTime &&
            reverse.PreviousTime == mid.Time && reverse.Weight == .5f, "Rapid reversal preserves both samples");
        check(!player.Tick(1, false, false, null, true, true, out _) && Tick(.06f).Previous == null,
            "Stationary screen fade freezes the transition clock");
        var hold = new Pal4PlayerAction("attack", -1);
        check(Tick(0, action: hold).Previous == null && Tick(1.2f, action: hold).Time == 1,
            "Script cuts immediately and negative repeats hold the final key");
        check(Tick(0, action: hold with { }).Time == 0, "A fresh identical action restarts playback");
        var once = new Pal4PlayerAction("attack", 1);
        Tick(0, action: once);
        check(!player.Tick(1.1f, true, false, once, false, false, out _) &&
            Tick(0, true, action: once).Name == "C02", "Hidden actions expire without uploads");

        var skeleton = new RwSkeleton([Frame(1, 1), Frame(-1, 0)], [1]);
        static DffFrame Frame(int parent, float x) =>
            new(new(1,0,0), new(0,1,0), new(0,0,1), new(x,0,0), parent, 0, []);
        static Pal4Animation Clip(float angle, float x) =>
            new(1, [[new(0, Quaternion.CreateFromAxisAngle(Vector3.UnitZ, angle), new(x,0,0))]]);
        var pose = new AnimationPose(Clip(MathF.PI / 2, 4), 0, Clip(0, 0), 0, .5f);
        skeleton.Evaluate(pose);
        var expected = new Vector3(2, 0, 0) + Vector3.Normalize(new Vector3(1, 1, 0));
        check(Vector3.Distance(skeleton.World(0).Translation, expected) < .00001f &&
            skeleton.SampleSocket(0, pose) == skeleton.World(0), "Local rotation blend preserves socket radius before hierarchy");

        int created = 0, removed = 0, placed = 0;
        bool Socket(int slot, Pal4Animation? clip, float time, out Matrix4x4 m)
        {
            m = skeleton.World(0);
            return slot == '1';
        }
        var props = new Pal5Attachments<object>(Socket, id => { created++; return id == 8 ? null : new(); },
            (_, _) => placed++, _ => removed++);
        var items = new Dictionary<int, int> { ['1'] = 3, ['2'] = 7 };
        props.Update(items, null, 0);
        props.Update(items, null, 1);
        items['1'] = 4;
        props.Update(items, null, 2);
        items['1'] = 8;
        props.Update(items, null, 3);
        props.Update(items, null, 4);
        props.Clear();
        check(placed == 3 && created == 3 && removed == 2 && props.Count == 0,
            "Sockets ignore missing markers, release replaced props and suppress failed retries");
    }

    public static void Installed(Action<bool, string> check)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var root = Environment.GetEnvironmentVariable("PAL4_DATA_PATH")!;
        if (Directory.Exists(Path.Combine(root, "gamedata"))) root = Path.Combine(root, "gamedata");
        var path = Path.Combine(root, "PALActor.cpk");
        using var catalog = new Pal4ActorCatalog(path, msg => throw new InvalidDataException(msg));
        foreach (string id in new[] { "101", "103", "105", "106" })
        {
            using var actor = new Pal4ActorAssets(path, id);
            var slots = Pal4DefaultEquipment.WeaponsFor(id);
            using var weapon = new Pal4WeaponAssets(Path.Combine(root, "palweapon.cpk"), slots[0].Model);
            foreach (var slot in slots)
                weapon.Weapon.Attach(actor.Model, slot.Hook, slot.RightHand, Pal4DefaultEquipment.IsLinsha(id));
            var gpu = catalog.GetGpuModel(id)!;
            var a = actor.GetAnimation("C01")!;
            var b = actor.GetAnimation("C02")!;
            int vertices = 0;
            float worst = 0;
            foreach (float weight in new[] { 0, .25f, .5f, .75f, 1 })
            {
                var pose = new AnimationPose(b, b.Duration * .3f, a, a.Duration * .7f, weight);
                actor.Model.Sample(pose);
                gpu.Evaluate(pose);
                for (int i = 0; i < gpu.Sections.Count; i++)
                {
                    var part = gpu.Sections[i];
                    worst = Math.Max(worst, Compare(gpu, part.Section.Positions, part.PackedIndices, part.Weights,
                        part.MatrixBase, part.Skinned, actor.Model.Sections[i].Positions, ref vertices));
                }
            }
            check(worst < .001f && gpu.Sections.Count - gpu.BodySectionCount >= slots.Count,
                $"PAL4 {id} skin and weapons: {vertices} vertices, max error {worst}");
        }

        var data = Pal5GameData.Load(Environment.GetEnvironmentVariable("PAL5_DATA")!);
        int sockets = 0;
        int tested = 0;
        foreach (var group in data.RoleIndex.Animations.Keys.GroupBy(k => k.ModelId).OrderBy(g => g.Key))
        {
            uint id = group.Key;
            if (data.LoadModel(id, out _) is not { } bytes) continue;
            var cpu = Pal5ActorModel.Read(bytes);
            var gpu = Pal5GpuActorModel.Read(bytes);
            var animation = group.Select(k => data.LoadAnimation(id, k.AnimationId, out _))
                .Where(b => b != null).Select(b => Pal4Animation.Read(b!))
                .First(c => c.Tracks.Count == cpu.BoneCount && c.Duration > 0);
            float time = animation.Duration * .4f;
            cpu.Sample(animation, time);
            gpu.Evaluate(animation, time);
            int vertices = 0;
            float worst = 0;
            for (int i = 0; i < gpu.Sections.Count; i++)
            {
                var part = gpu.Sections[i];
                worst = Math.Max(worst, Compare(gpu, part.Section.Positions, part.PackedIndices, part.Weights,
                    part.MatrixBase, part.Skinned, cpu.Sections[i].Positions, ref vertices));
            }
            for (int slot = 32; slot < 127; slot++)
                if (cpu.TrySocket(slot, animation, time, out var expected))
                {
                    if (!gpu.TrySocket(slot, animation, time, out var actual) || expected != actual)
                        throw new InvalidDataException($"PAL5 socket {id}/{slot}");
                    sockets++;
                }
            check(worst < .001f && vertices > 0, $"PAL5 {id}: {vertices} vertices, max error {worst}");
            if (++tested == 4) break;
        }
        check(tested == 4 && sockets > 0, $"PAL5 sampled {sockets} socket transforms");
    }

    private static float Compare(MatrixPalette palette, Vector3[] bind, uint[] indices, Vector4[] weights,
        int start, bool skinned, Vector3[] expected, ref int count)
    {
        var matrices = MemoryMarshal.Cast<float, Matrix4x4>(palette.PackedMatrices.AsSpan())[start..];
        float worst = 0;
        for (int i = 0; i < bind.Length; i++)
        {
            Vector3 position = skinned ? bind[i] : Vector3.Transform(bind[i], matrices[0]);
            if (skinned && weights[i] != Vector4.Zero)
            {
                position = Vector3.Zero;
                for (int j = 0; j < 4; j++)
                    if (weights[i][j] > 0)
                        position += weights[i][j] * Vector3.Transform(bind[i], matrices[(byte)(indices[i] >> (8 * j))]);
            }
            worst = Math.Max(worst, Vector3.Distance(expected[i], position));
            count++;
        }
        return worst;
    }
}
