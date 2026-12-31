using System.Numerics;

namespace Pal.Combat;

public enum CombatTeam
{
    Player = 0,
    Enemy = 1,
}

public enum CombatActionState
{
    Idle,
    Move,
    Attack,
    Dodge,
    Guard,
    Parry,
    HitStun,
    Staggered,
    Executing,
    Dead,
}

public enum CombatTelegraph
{
    None = 0,
    Normal = 1,
    /// <summary>Red: parryable grab/heavy; cannot be guarded.</summary>
    Red = 2,
    /// <summary>Yellow/gold (黄光): unblockable and unparryable; must dodge.</summary>
    Gold = 3,
}

public enum CombatEventType
{
    ActionStarted = 0,
    ActionEnded,
    Damage,
    Heal,
    Parried,
    Guarded,
    Dodged,
    StaminaBroken,
    QiBroken,
    QiRecovered,
    Executed,
    UnitDied,
    Telegraph,
    Banner,
    SwitchActive,
    EncounterEnded,
}

public sealed class ActionDef
{
    /// <summary>Stable action key shared with the view (light1, light2, heavy, skill1...).</summary>
    public string Key = "light1";
    public float Windup = 0.18f;
    public float Active = 0.10f;
    public float Recovery = 0.25f;
    public float DamageMultiplier = 1f;
    public float QiDamage = 8f;
    /// <summary>Melee reach in PAL world units (not including the target radius).</summary>
    public float Range = 62f;
    public float ArcDegrees = 120f;
    /// <summary>Hits all around the actor, ignoring the facing cone.</summary>
    public bool Radial;
    /// <summary>Hits the current target directly if within Range (magic / projectile-lite).</summary>
    public bool Targeted;
    /// <summary>Parryable by a timed parry.</summary>
    public bool Parryable = true;
    /// <summary>Gold attack: neither guard nor parry works.</summary>
    public bool Unblockable;
    /// <summary>Red attack: parry works, guard does not.</summary>
    public bool Grab;
    public bool BreakArmor;
    public bool SuperArmor;
    public bool IsExecution;
    public CombatTelegraph Telegraph = CombatTelegraph.Normal;
    public float StaminaCost;
    public float ManaCost;
    public float RageCost;
    public float RageGain = 4f;
    public float Cooldown;
    public float Lunge;
    public float GuardStaminaDamage = 14f;
    public float InvulnStart = -1f;
    public float InvulnEnd = -1f;
    public float ParryWindowStart = -1f;
    public float ParryWindowEnd = -1f;
    public float MoveSpeedMultiplier = 1f;
    public bool HoldState;
    public int AnimId = -1;

    public float Duration => Windup + Active + Recovery;

    public ActionDef Clone() => (ActionDef)MemberwiseClone();

    public ActionDef With(string key, int animId, float windup, float active, float recovery)
    {
        ActionDef copy = Clone();
        copy.Key = key;
        copy.AnimId = animId;
        copy.Windup = windup;
        copy.Active = active;
        copy.Recovery = recovery;
        return copy;
    }
}

public sealed class MovesetDef
{
    public ActionDef Light1 = new() { Key = "light1", Windup = 0.16f, Active = 0.10f, Recovery = 0.24f, DamageMultiplier = 0.9f, QiDamage = 7f, Lunge = 20f };
    public ActionDef Light2 = new() { Key = "light2", Windup = 0.14f, Active = 0.10f, Recovery = 0.26f, DamageMultiplier = 1.0f, QiDamage = 8f, Lunge = 18f };
    public ActionDef Light3 = new() { Key = "light3", Windup = 0.20f, Active = 0.12f, Recovery = 0.34f, DamageMultiplier = 1.35f, QiDamage = 12f, Lunge = 26f, BreakArmor = true };
    public ActionDef Heavy = new() { Key = "heavy", Windup = 0.44f, Active = 0.14f, Recovery = 0.36f, DamageMultiplier = 1.85f, QiDamage = 22f, Lunge = 34f, StaminaCost = 16f, BreakArmor = true, GuardStaminaDamage = 28f };
    public ActionDef Skill1 = new() { Key = "skill1", Windup = 0.42f, Active = 0.10f, Recovery = 0.36f, DamageMultiplier = 2.2f, QiDamage = 16f, Range = 240f, Targeted = true, ManaCost = 20f, Cooldown = 6f, Telegraph = CombatTelegraph.Normal };
    public ActionDef Skill2 = new() { Key = "skill2", Windup = 0.50f, Active = 0.14f, Recovery = 0.40f, DamageMultiplier = 2.5f, QiDamage = 26f, Range = 120f, Radial = true, RageCost = 25f, Cooldown = 7f, BreakArmor = true };
    public ActionDef Ultimate = new() { Key = "ultimate", Windup = 0.36f, Active = 0.12f, Recovery = 0.50f, DamageMultiplier = 3.0f, QiDamage = 32f, Range = 130f, Radial = true, IsExecution = true, RageGain = 10f, Cooldown = 2f, BreakArmor = true, SuperArmor = true };
    public ActionDef Dodge = new() { Key = "dodge", Windup = 0.04f, Active = 0.26f, Recovery = 0.14f, StaminaCost = 20f, InvulnStart = 0f, InvulnEnd = 0.44f, MoveSpeedMultiplier = 2.35f };
    public ActionDef Parry = new() { Key = "parry", Windup = 0.03f, Active = 0.24f, Recovery = 0.12f, StaminaCost = 0f, ParryWindowStart = 0.02f, ParryWindowEnd = 0.27f };
    public ActionDef Guard = new() { Key = "guard", HoldState = true };

    /// <summary>Enemy red/gold specials; null means the enemy uses normal attacks only.</summary>
    public ActionDef? SpecialRed;
    public ActionDef? SpecialGold;

    public int IdleAnimId = -1;
    public int MoveAnimId = -1;
    public int HitAnimId = -1;
    public int DeathAnimId = -1;
    public int StaggerAnimId = -1;
}

public sealed class CombatantDef
{
    public int SourceId;
    public string Name = string.Empty;
    public CombatTeam Team;
    public uint ModelId;
    public float MaxHp = 100f;
    public float Attack = 20f;
    public float Defense = 10f;
    public float MoveSpeed = 200f;
    public float Radius = 18f;
    public float CritChance = 0.1f;
    public bool IsBoss;
    public float Scale = 1f;
    // AI attack-type weights (普攻 / 红光 / 黄光).
    public float NormalAttackWeight = 1f;
    public float RedAttackWeight = 0.35f;
    public float GoldAttackWeight = 0.18f;
    public MovesetDef Moveset = new();
}

public sealed class CombatantSpawn
{
    public required CombatantDef Def;
    public Vector2 Position;
    public Vector2 Facing = new(0f, 1f);
    public float Hp = -1f;
    public float Mp = -1f;
    public float Rage = -1f;
}

public sealed class EncounterSetup
{
    public List<CombatantSpawn> Spawns { get; } = new();
    public Vector2 ArenaCenter;
    public float ArenaRadius = 460f;
    public int TeamId;
    public uint BattleId;
    public string BattleName = string.Empty;
    public bool IsBoss;
    /// <summary>Small roaming-monster fights: the player may run past EscapeRadius to disengage.</summary>
    public bool AllowEscape;
    public float EscapeRadius = 560f;
    /// <summary>Optional game-provided walkable-area resolver: (from, desiredTo) -> allowed XZ.</summary>
    public Func<Vector2, Vector2, Vector2>? MoveResolver;
    public int Seed = 20261218;
}

/// <summary>Engine-neutral frame input for the controlled hero.</summary>
public struct CombatInputFrame
{
    /// <summary>World-space XZ direction (X = world X, Y = world Z), length 0..1.</summary>
    public Vector2 Move;
    public bool LightPressed;
    public bool HeavyPressed;
    public bool DodgePressed;
    public bool ParryPressed;
    public bool Skill1Pressed;
    public bool Skill2Pressed;
    public bool UltimatePressed;
    public bool SwitchPressed;
    public bool LockOnPressed;
    public bool GuardHeld;
}

/// <summary>One-shot event emitted by the simulation for presentation/HUD.</summary>
public struct CombatEvent
{
    public CombatEventType Type;
    public int ActorId;
    public int TargetId;
    public float Value;
    public bool Flag;
    public string Text;
    public int AnimId;
    public CombatTelegraph Telegraph;
    public Vector2 Position;
}
