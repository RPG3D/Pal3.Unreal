using System.Numerics;

namespace Pal5.Runtime;

public enum BattleArea { Front, Around, All }

// Immutable definitions shared by every encounter. No per-cast state, UI or engine handles.
public sealed record BattleSkill(string Name, BattlePhase Phase, float Impact, float Duration,
    int Damage, BattleArea Area, float Reach, int Clip = 0, bool CanParry = true)
{
    internal static readonly BattleSkill Slash = new("普攻", BattlePhase.Slash, .21f, .45f, 20, BattleArea.Front, 58);
    internal static readonly BattleSkill Combo = new("连击", BattlePhase.Combo, .21f, .54f, 28, BattleArea.Front, 58);
    public static readonly BattleSkill Whirlwind = new("回风斩", BattlePhase.Skill, .39f, .86f, 58, BattleArea.Around, 111, 10);
    // skill.xml 71: 2.2 times the basic hit. Clip 29 has only 174 tracks for the 183-bone model.
    public static readonly BattleSkill SpiritSpin = new("御灵旋", BattlePhase.Skill, .51f, 1, 44, BattleArea.All, 0, 33);

    internal static readonly BattleSkill White = new("普攻", BattlePhase.White, .78f, 1.39f, 15, BattleArea.Front, 72);
    internal static readonly BattleSkill Red = new("重击", BattlePhase.Red, .62f, 1.23f, 22, BattleArea.Front, 72);
    internal static readonly BattleSkill Yellow = new("黄招", BattlePhase.Yellow, .96f, 1.57f, 27, BattleArea.Around, 101, CanParry: false);

    public bool EnemyAttack => Phase is BattlePhase.White or BattlePhase.Red or BattlePhase.Yellow;
    public const float WindowStart = .60f, WindowEnd = .90f;
    private const float MinimumWindow = .35f;
    internal float ExtraWindup => EnemyAttack ? Math.Max(0, MinimumWindow - (WindowEnd - WindowStart) * Impact) : 0;

    // Stretch just the highlighted part of the attack. Both the bar and the
    // ANM use this clock. Input, movement, status timers and RC stay in game time.
    internal float AnimationTime(float elapsed) => elapsed - ExtraWindup *
        Math.Clamp((elapsed - WindowStart * Impact) / MinimumWindow, 0, 1);

    internal bool Covers(BattleFighter source, BattleFighter victim)
    {
        if (Area == BattleArea.All) return true;
        float reach = Reach + (EnemyAttack ? source.Radius : victim.Radius);
        var delta = victim.Point - source.Point;
        if (delta.LengthSquared() > reach * reach) return false;
        return Area == BattleArea.Around || delta.LengthSquared() <= .0001f ||
            Vector2.Dot(Vector2.Normalize(delta), source.Pose.Facing) >= (EnemyAttack ? .25f : .32f);
    }
}

// The retail challenge flag also covers ordinary opening waves. Only scale
// substantial opponents, sharing the budget between comparable co-bosses.
internal readonly record struct BossBalance(int Peak, float Budget, float Weight)
{
    public static BossBalance From(int[] hp)
    {
        int peak = hp.Max();
        if (peak < 4000) return default;
        float weight = 0;
        foreach (int value in hp)
            if (value >= peak * .5f) weight += (float)value / peak;
        float budget = Math.Min(5600, 3200 + 425 * (MathF.Log(peak / 4000f) / MathF.Log(2f)));
        return new(peak, budget, MathF.Sqrt(weight));
    }

    public int Life(int hp) => Peak > 0 && hp >= Peak * .5f ? (int)MathF.Round(Budget / Weight * hp / Peak) : 0;

    // No flasks or equipment yet. Keep at least one point of party health
    // per 18 points of encounter budget, rounded up to tens per member.
    public int MemberLife(int members) => Math.Max(100, 10 * (int)MathF.Ceiling(Budget / (180f * members)));
}
