using System.Numerics;

namespace Pal.Combat;

/// <summary>Mutable runtime state for one combatant. Simulation owns all fields.</summary>
public sealed class Combatant
{
    public int Id;
    public CombatantDef Def = null!;

    public CombatTeam Team => Def.Team;
    public bool IsPlayer => Team == CombatTeam.Player;
    public bool IsBoss => Def.IsBoss;
    public float Radius => Def.Radius;

    /// <summary>XZ position in PAL world units (Y is supplied by the view).</summary>
    public Vector2 Position;
    /// <summary>XZ unit facing (X = world X, Y = world Z).</summary>
    public Vector2 Facing = new(0f, 1f);

    public float MaxHp;
    public float Hp;
    public float MaxMp;
    public float Mp;
    public float MaxRage = 100f;
    public float Rage;
    public float MaxQi;
    public float Qi;
    public float MaxStamina = 100f;
    public float Stamina = 100f;

    public CombatActionState State = CombatActionState.Idle;
    public ActionDef? CurrentAction;
    public string? CurrentActionKey;
    public float ActionElapsed;
    public bool HitDone;
    public Vector2 ActionDirection;
    public bool IsControlled;

    public int ComboStep;
    public float ComboWindow;

    public float StunTimer;
    public float StaggerTimer;
    public float InvulnTimer;
    public float StaminaRegenDelay;

    public float Skill1Cooldown;
    public float Skill2Cooldown;
    public float UltimateCooldown;

    public float AiCooldown;
    public float RedCooldown;
    public float GoldCooldown;
    public int AiAttackCount;
    public int TargetId = -1;

    public float ActionDuration => CurrentAction?.Duration ?? 0f;
    public float ActionProgress => CurrentAction == null
        ? 0f
        : Math.Clamp(ActionElapsed / MathF.Max(0.001f, CurrentAction.Duration), 0f, 1f);

    public bool IsAlive => State != CombatActionState.Dead && Hp > 0f;
    public bool IsStaggered => State == CombatActionState.Staggered;
    public float DamageTakenMultiplier => State == CombatActionState.Staggered ? 1.5f : 1f;

    public bool IsInvulnerable
    {
        get
        {
            if (InvulnTimer > 0f) return true;
            if (State != CombatActionState.Dodge || CurrentAction is not { } action) return false;
            return action.InvulnStart >= 0f &&
                   ActionElapsed >= action.InvulnStart && ActionElapsed <= action.InvulnEnd;
        }
    }

    public bool InParryWindow
    {
        get
        {
            if (State != CombatActionState.Parry || CurrentAction is not { } action) return false;
            return action.ParryWindowStart >= 0f &&
                   ActionElapsed >= action.ParryWindowStart && ActionElapsed <= action.ParryWindowEnd;
        }
    }

    public bool IsGuarding => State == CombatActionState.Guard && Stamina > 0f;
    public bool InRecovery => State == CombatActionState.Attack && CurrentAction is { } action &&
                              ActionElapsed >= action.Windup + action.Active;
    public bool CanAct => State is CombatActionState.Idle or CombatActionState.Move or CombatActionState.Guard;

    public void ResetRuntime(float hp = -1f, float mp = -1f, float rage = -1f)
    {
        MaxHp = Def.MaxHp;
        Hp = hp > 0f ? MathF.Min(hp, MaxHp) : MaxHp;
        MaxMp = MathF.Max(20f, 20f + Def.Attack * 0.15f);
        Mp = mp >= 0f ? MathF.Min(mp, MaxMp) : MaxMp;
        Rage = Math.Clamp(rage >= 0f ? rage : 20f, 0f, MaxRage);
        MaxQi = MathF.Max(40f, 45f + MaxHp * 0.12f);
        Qi = MaxQi;
        MaxStamina = 100f;
        Stamina = MaxStamina;
        State = CombatActionState.Idle;
        CurrentAction = null;
        CurrentActionKey = null;
        ActionElapsed = 0f;
        HitDone = false;
        ComboStep = 0;
        ComboWindow = 0f;
        StunTimer = 0f;
        StaggerTimer = 0f;
        InvulnTimer = 0f;
        StaminaRegenDelay = 0f;
        Skill1Cooldown = 0f;
        Skill2Cooldown = 0f;
        UltimateCooldown = 0f;
        AiCooldown = 0.8f;
        RedCooldown = 0f;
        GoldCooldown = 0f;
        AiAttackCount = 0;
        TargetId = -1;
    }
}
