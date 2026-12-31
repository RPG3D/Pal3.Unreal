namespace Pal5.Runtime;

// Timed effects refresh rather than stack. Each fighter has a local set.
// All enemies share a separate set for special attack cooldowns.
internal enum BattleEffect { SkillCooldown, RedCooldown, YellowCooldown, ParryLock, Vulnerable, Evasion, Pursuit, Combo }

internal sealed class BattleEffects
{
    private readonly float[] _seconds = new float[Enum.GetValues(typeof(BattleEffect)).Length];
    public float this[BattleEffect effect] => _seconds[(int)effect];
    public bool Has(BattleEffect effect) => this[effect] > 0;
    public void Apply(BattleEffect effect, float seconds) => _seconds[(int)effect] = seconds;
    public void Remove(BattleEffect effect) => _seconds[(int)effect] = 0;
    public void Clear() => Array.Clear(_seconds, 0, _seconds.Length);

    public void Advance(float dt)
    {
        for (int i = 0; i < _seconds.Length; i++)
            _seconds[i] = _seconds[i] <= dt + .00001f ? 0 : _seconds[i] - dt;
    }
}

internal sealed class BattleAttributes(int maxHealth)
{
    public const int MaxStamina = 100;
    private const int StaminaPerSecond = 10;
    public int MaxHealth { get; } = maxHealth;
    public int Health { get; private set; } = maxHealth;
    public int Stamina { get; private set; } = MaxStamina;
    private float _recovery;

    public void Reset()
    {
        Health = MaxHealth;
        Stamina = MaxStamina;
        _recovery = 0;
    }

    public void Recover(float dt)
    {
        if (Stamina >= MaxStamina || Health == 0) return;
        _recovery += dt * StaminaPerSecond;
        int points = (int)_recovery;
        Stamina = Math.Min(MaxStamina, Stamina + points);
        _recovery = Stamina == MaxStamina ? 0 : _recovery - points;
    }

    public bool TrySpend(int cost)
    {
        if (Stamina < cost) return false;
        Stamina -= cost;
        return true;
    }

    public int TakeDamage(int amount)
    {
        int loss = Math.Min(Health, amount);
        Health -= loss;
        return loss;
    }
}

// Small, engine-independent GAS subset: validate and pay once at action start,
// apply cooldown effects, then resolve passive triggers and on-hit modifiers.
internal sealed class BattleAbilitySystem(int health)
{
    public const int DodgeCost = 20;
    private const int RefreshPercent = 5;
    public BattleAttributes Attributes { get; } = new(health);
    public BattleEffects Effects { get; } = new();
    public bool Refreshed { get; private set; }
    public BattleSkill BasicAttack => Effects.Has(BattleEffect.Combo) ? BattleSkill.Combo : BattleSkill.Slash;

    private readonly record struct Cost(BattleEffect? Cooldown = null, float Seconds = 0, int Stamina = 0);
    private static Cost CostOf(BattlePhase phase) => phase switch
    {
        BattlePhase.Skill => new(BattleEffect.SkillCooldown, 4),
        BattlePhase.Red => new(BattleEffect.RedCooldown, 4),
        BattlePhase.Yellow => new(BattleEffect.YellowCooldown, 8),
        BattlePhase.Dodge => new(Stamina: DodgeCost),
        BattlePhase.Parry => new(BattleEffect.ParryLock),
        _ => default
    };

    public void Reset()
    {
        Effects.Clear();
        Attributes.Reset();
        Refreshed = false;
    }

    public void Advance(float dt)
    {
        Effects.Advance(dt);
        Attributes.Recover(dt);
    }

    public bool TryCommit(BattlePhase phase, Random random, BattleEffects? shared = null, bool canRefresh = true)
    {
        var cost = CostOf(phase);
        var cooldowns = shared ?? Effects;
        if (cost.Cooldown is { } gate && cooldowns.Has(gate)) return false;
        if (!Attributes.TrySpend(cost.Stamina)) return false;

        Refreshed = false;
        // Parry checks its penalty here, but only a miss applies it. No roll
        // on failed activation, basic attacks, defensive actions or later hits.
        if (cost.Cooldown is { } tag && cost.Seconds > 0)
        {
            cooldowns.Apply(tag, cost.Seconds);
            if (canRefresh && random.Next(100) < RefreshPercent)
            {
                cooldowns.Remove(tag);
                Refreshed = true;
            }
        }
        Effects.Remove(BattleEffect.Pursuit);
        if (phase == BattlePhase.Slash) Effects.Apply(BattleEffect.Combo, 1.04f);
        if (phase == BattlePhase.Combo) Effects.Remove(BattleEffect.Combo);
        return true;
    }

    public BattleSkill CommitEnemyAttack(BattleEffects team, Random attacks, Random passives, bool boss)
    {
        var attack = attacks.Next(100) switch
        {
            < 15 => BattleSkill.Yellow,
            < 50 => BattleSkill.Red,
            _ => BattleSkill.White
        };
        if (TryCommit(attack.Phase, passives, team, boss)) return attack;
        // A blocked roll always yields a basic attack. Never reroll into another special.
        Refreshed = false;
        return BattleSkill.White;
    }

    public void MissParry() => Effects.Apply(BattleEffect.ParryLock, 1);
    public void ArmEvasion(float duration) => Effects.Apply(BattleEffect.Evasion, duration);

    public bool TryEvade()
    {
        if (!Effects.Has(BattleEffect.Evasion)) return false;
        Effects.Remove(BattleEffect.Evasion);
        Effects.Apply(BattleEffect.Pursuit, .8f);
        return true;
    }

    public void OnDeflect(BattleAbilitySystem attacker)
    {
        Effects.Remove(BattleEffect.ParryLock);
        attacker.Effects.Apply(BattleEffect.Vulnerable, 1.32f);
    }

    public int TakeDamage(int damage)
    {
        Effects.Remove(BattleEffect.Pursuit);
        return Attributes.TakeDamage(Effects.Has(BattleEffect.Vulnerable) ? damage * 2 : damage);
    }
}
