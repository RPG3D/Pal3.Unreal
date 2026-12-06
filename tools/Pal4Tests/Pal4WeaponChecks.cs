using System.Numerics;
using Pal4.Core.Game;

internal static class Pal4WeaponChecks
{
    public static void Run(Action<bool, string> check)
    {
        string? root = Environment.GetEnvironmentVariable("PAL4_DATA_PATH");
        if (string.IsNullOrEmpty(root)) return;
        if (Directory.Exists(Path.Combine(root, "gamedata"))) root = Path.Combine(root, "gamedata");

        string actorArchive = Path.Combine(root, "PALActor.cpk");
        string weaponArchive = Path.Combine(root, "palweapon.cpk");

        // Every party model carries the hand hook the original weapon setup
        // expects; NPC models carry only hook_ef_* markers (weapons are baked
        // into their skinned mesh instead).
        using (var tianhe = new Pal4ActorAssets(actorArchive, "101"))
        {
            check(tianhe.Model.TryGetHookFrame("hook_LHWeapon", out _),
                "Yun Tianhe exposes the left hand weapon hook");
        }

        using (var linsha = new Pal4ActorAssets(actorArchive, "103"))
        {
            check(linsha.Model.TryGetHookFrame("hook_RHWeapon", out _) &&
                linsha.Model.TryGetHookFrame("hook_LHWeapon", out _),
                "Han Linsha exposes both hand weapon hooks");
        }

        using (var mengli = new Pal4ActorAssets(actorArchive, "106"))
        {
            check(mengli.Model.TryGetHookFrame("hook_LHWeapon", out _),
                "Liu Mengli exposes the left hand weapon hook");
        }

        using (var ziying = new Pal4ActorAssets(actorArchive, "105"))
        {
            check(ziying.Model.TryGetHookFrame("hook_RHWeapon", out int frame),
                "Murong Ziying exposes the right hand weapon hook");
            Apply(ziying, weaponArchive, "WT05", "hook_RHWeapon", rightHand: true, linsha: false,
                check, "Ziying");
        }

        using (var tianhe = new Pal4ActorAssets(actorArchive, "101"))
        {
            Apply(tianhe, weaponArchive, "WTA", "hook_LHWeapon", rightHand: false, linsha: false,
                check, "Tianhe");
        }

        using (var linsha = new Pal4ActorAssets(actorArchive, "103"))
        {
            using var weapons = new Pal4WeaponAssets(weaponArchive, "WL01");
            int right = weapons.Weapon.Attach(linsha.Model, "hook_RHWeapon", true, true).Count;
            int left = weapons.Weapon.Attach(linsha.Model, "hook_LHWeapon", false, true).Count;
            linsha.Model.Sample(linsha.GetAnimation("C01"), 0);
            check(right > 0 && left > 0 && Finite(linsha.Model.Sections),
                "Linsha's twin blades weld to both hands");
        }

        using (var mengli = new Pal4ActorAssets(actorArchive, "106"))
        {
            Apply(mengli, weaponArchive, "WM01", "hook_LHWeapon", rightHand: false, linsha: false,
                check, "Mengli");
        }
    }

    private static void Apply(Pal4ActorAssets actor, string weaponArchive, string model, string hook,
        bool rightHand, bool linsha, Action<bool, string> check, string label)
    {
        using var weapons = new Pal4WeaponAssets(weaponArchive, model);
        var sections = weapons.Weapon.Attach(actor.Model, hook, rightHand, linsha);
        actor.Model.Sample(actor.GetAnimation("C01"), 0);
        if (!actor.Model.TryGetHookFrame(hook, out int frame))
        {
            check(false, $"{label} lost its {hook} frame after attaching {model}");
            return;
        }

        Vector3 hand = actor.Model.GetFrameWorld(frame).Translation;
        Vector3 minimum = new(float.PositiveInfinity);
        Vector3 maximum = new(float.NegativeInfinity);
        Vector3 sum = Vector3.Zero;
        int count = 0;
        foreach (var attachment in sections)
        {
            foreach (Vector3 position in attachment.Section.Positions)
            {
                if (!float.IsFinite(position.X) || !float.IsFinite(position.Y) || !float.IsFinite(position.Z))
                {
                    check(false, $"{label} weapon {model} contains a non-finite vertex");
                    return;
                }

                minimum = Vector3.Min(minimum, position);
                maximum = Vector3.Max(maximum, position);
                sum += position;
                count++;
            }
        }

        check(count > 0 && Vector3.Distance(sum / count, hand) < 150f,
            $"{label} weapon {model} lands on the {hook} frame");
        float extent = (maximum - minimum).Length();
        check(extent > 20f && extent < 200f,
            $"{label} weapon {model} keeps a plausible size ({extent:0.#})");
    }

    private static bool Finite(IReadOnlyList<Pal4ActorSection> sections)
    {
        foreach (Pal4ActorSection section in sections)
        {
            foreach (Vector3 position in section.Positions)
            {
                if (!float.IsFinite(position.X) || !float.IsFinite(position.Y) || !float.IsFinite(position.Z))
                {
                    return false;
                }
            }
        }

        return true;
    }
}
