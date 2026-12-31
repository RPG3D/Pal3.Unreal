using System.Numerics;

namespace Pal.Combat;

public sealed class BattleResult
{
    public bool Win;
    public bool Escaped;
    public float Elapsed;
    public int PlayerAlive;
    public int EnemyAlive;
    public int EnemiesDefeated;
    public int TeamId;
    public uint BattleId;
}

/// <summary>
/// Deterministic, engine-independent real-time action combat simulation.
/// The host feeds a world-space input frame per tick and renders the emitted
/// events / polled combatant state. All ranges are PAL world units (XZ plane).
/// </summary>
public sealed class CombatSession
{
    private const float DefenseSoftness = 80f;
    private const int EnemyAttackTokenLimit = 2;

    private readonly Random _rng;
    private readonly List<Combatant> _combatants = new();
    private int _activePlayerId = -1;
    private bool _endedEmitted;
    private float _escapeHold;

    public EncounterSetup Setup { get; }
    public IReadOnlyList<Combatant> Combatants => _combatants;
    public bool Finished { get; private set; }
    public bool PlayerWon { get; private set; }
    public bool Escaped { get; private set; }
    public float Elapsed { get; private set; }
    public int? TargetId { get; private set; }
    public Combatant? ActivePlayer => _activePlayerId >= 0 && _activePlayerId < _combatants.Count
        ? _combatants[_activePlayerId] : null;

    public CombatSession(EncounterSetup setup)
    {
        Setup = setup;
        _rng = new Random(setup.Seed);
        foreach (CombatantSpawn spawn in setup.Spawns)
        {
            var c = new Combatant
            {
                Id = _combatants.Count,
                Def = spawn.Def,
                Position = spawn.Position,
                Facing = spawn.Facing.LengthSquared() > 1e-5f ? Vector2.Normalize(spawn.Facing) : new Vector2(0f, 1f),
            };
            c.ResetRuntime(spawn.Hp, spawn.Mp, spawn.Rage);
            _combatants.Add(c);
        }
        Combatant? first = _combatants.FirstOrDefault(c => c.IsPlayer && c.IsAlive);
        if (first != null)
        {
            first.IsControlled = true;
            _activePlayerId = first.Id;
        }
        AutoTarget();
    }

    public BattleResult GetResult()
    {
        int playerAlive = 0, enemyAlive = 0, defeated = 0;
        foreach (Combatant c in _combatants)
        {
            if (c.IsPlayer)
            {
                if (c.IsAlive) playerAlive++;
            }
            else
            {
                if (c.IsAlive) enemyAlive++;
                else defeated++;
            }
        }
        return new BattleResult
        {
            Win = PlayerWon,
            Escaped = Escaped,
            Elapsed = Elapsed,
            PlayerAlive = playerAlive,
            EnemyAlive = enemyAlive,
            EnemiesDefeated = defeated,
            TeamId = Setup.TeamId,
            BattleId = Setup.BattleId,
        };
    }

    public void Tick(float dt, in CombatInputFrame input, List<CombatEvent> events)
    {
        if (Finished) return;
        dt = Math.Clamp(dt, 0f, 0.05f);
        if (dt <= 0f) return;
        Elapsed += dt;

        foreach (Combatant c in _combatants) UpdateTimers(c, dt, events);

        Combatant? active = ActivePlayer;
        if (active == null || !active.IsAlive)
        {
            SwitchToNextAlive(events, emitEvent: false);
            active = ActivePlayer;
        }

        if (input.SwitchPressed && active is { IsAlive: true } &&
            active.State is (CombatActionState.Idle or CombatActionState.Move or CombatActionState.Guard))
        {
            SwitchToNextAlive(events, emitEvent: true);
            active = ActivePlayer;
        }

        if (input.LockOnPressed) CycleTarget();
        AutoTarget();

        int enemyAttackers = 0;
        foreach (Combatant c in _combatants)
            if (c.Team == CombatTeam.Enemy && c.State == CombatActionState.Attack) enemyAttackers++;

        foreach (Combatant c in _combatants)
        {
            if (!c.IsAlive) continue;
            if (c.IsControlled && ReferenceEquals(c, active))
                HandlePlayerInput(c, input, dt, events);
            else if (c.IsPlayer)
                UpdateAllyAi(c, dt, events);
            else
                UpdateEnemyAi(c, dt, enemyAttackers, events);
        }

        foreach (Combatant c in _combatants)
            if (c.IsAlive) UpdateAction(c, dt, events);

        Separate();
        CheckEncounterEnd(events);
        if (!Finished) CheckEscape(dt, events);
        AutoTarget();
    }

    // ---- timers -----------------------------------------------------------

    private void UpdateTimers(Combatant c, float dt, List<CombatEvent> events)
    {
        c.Skill1Cooldown = MathF.Max(0f, c.Skill1Cooldown - dt);
        c.Skill2Cooldown = MathF.Max(0f, c.Skill2Cooldown - dt);
        c.UltimateCooldown = MathF.Max(0f, c.UltimateCooldown - dt);
        c.AiCooldown = MathF.Max(0f, c.AiCooldown - dt);
        c.RedCooldown = MathF.Max(0f, c.RedCooldown - dt);
        c.GoldCooldown = MathF.Max(0f, c.GoldCooldown - dt);
        c.ComboWindow = MathF.Max(0f, c.ComboWindow - dt);
        if (c.ComboWindow <= 0f && c.State is (CombatActionState.Idle or CombatActionState.Move))
            c.ComboStep = 0;
        if (c.InvulnTimer > 0f) c.InvulnTimer = MathF.Max(0f, c.InvulnTimer - dt);
        if (c.StaminaRegenDelay > 0f) c.StaminaRegenDelay -= dt;
        else c.Stamina = MathF.Min(c.MaxStamina, c.Stamina + 24f * dt);
        c.Mp = MathF.Min(c.MaxMp, c.Mp + 1.5f * dt);

        if (c.State == CombatActionState.HitStun)
        {
            c.StunTimer -= dt;
            if (c.StunTimer <= 0f)
            {
                c.State = CombatActionState.Idle;
                c.CurrentAction = null;
                c.CurrentActionKey = null;
                c.ActionElapsed = 0f;
                c.HitDone = false;
            }
        }
        else if (c.State == CombatActionState.Staggered)
        {
            c.StaggerTimer -= dt;
            if (c.StaggerTimer <= 0f) EndStagger(c, events);
        }
        else if (c.State == CombatActionState.Guard && c.Stamina <= 0f)
        {
            EndGuard(c, events);
        }
    }

    // ---- player input -----------------------------------------------------

    private void HandlePlayerInput(Combatant c, in CombatInputFrame input, float dt, List<CombatEvent> events)
    {
        if (c.State is (CombatActionState.HitStun or CombatActionState.Staggered or
            CombatActionState.Executing or CombatActionState.Dead)) return;

        bool canAct = c.CanAct || (c.State == CombatActionState.Attack && c.InRecovery);
        if (canAct)
        {
            if (input.DodgePressed && TryDodge(c, input, events)) return;
            if (input.ParryPressed && TryParry(c, events)) return;
            if (input.UltimatePressed && TryExecute(c, events)) return;
            if (input.Skill2Pressed && TrySkill(c, c.Def.Moveset.Skill2, events)) return;
            if (input.Skill1Pressed && TrySkill(c, c.Def.Moveset.Skill1, events)) return;
            if (input.HeavyPressed && TryHeavy(c, events)) return;
            if (input.LightPressed && TryLight(c, events)) return;
        }

        if (input.GuardHeld && c.Stamina > 0f &&
            c.State is (CombatActionState.Idle or CombatActionState.Move or CombatActionState.Guard))
        {
            if (c.State != CombatActionState.Guard)
            {
                FaceForAttack(c, 100f);
                StartAction(c, c.Def.Moveset.Guard, "guard", CombatActionState.Guard, events);
            }
        }
        else if (c.State == CombatActionState.Guard && !input.GuardHeld)
        {
            EndGuard(c, events);
        }

        if (c.State is (CombatActionState.Idle or CombatActionState.Move or CombatActionState.Guard))
        {
            Vector2 move = input.Move;
            if (move.LengthSquared() > 1e-5f)
            {
                if (move.Length() > 1f) move = Vector2.Normalize(move);
                float speed = c.Def.MoveSpeed * (c.State == CombatActionState.Guard ? 0.42f : 1f);
                MoveActor(c, move * speed * dt);
                FaceDir(c, move);
                if (c.State == CombatActionState.Idle) c.State = CombatActionState.Move;
            }
            else if (c.State == CombatActionState.Move)
            {
                c.State = CombatActionState.Idle;
            }
        }
    }

    private bool TryDodge(Combatant c, in CombatInputFrame input, List<CombatEvent> events)
    {
        ActionDef action = c.Def.Moveset.Dodge;
        if (c.Stamina < action.StaminaCost) return false;
        Vector2 dir;
        if (input.Move.LengthSquared() > 1e-4f) dir = Vector2.Normalize(input.Move);
        else
        {
            Combatant? target = FindOpponentTarget(c, c.IsPlayer ? TargetId ?? c.TargetId : c.TargetId);
            dir = target != null ? SafeNormalize(c.Position - target.Position, -c.Facing) : -c.Facing;
        }
        if (c.State == CombatActionState.Guard) ClearGuard(c);
        c.Stamina = MathF.Max(0f, c.Stamina - action.StaminaCost);
        c.StaminaRegenDelay = 0.75f;
        c.ActionDirection = dir;
        FaceDir(c, dir);
        StartAction(c, action, action.Key, CombatActionState.Dodge, events, chargeCosts: false);
        return true;
    }

    private bool TryParry(Combatant c, List<CombatEvent> events)
    {
        if (c.Stamina <= 0f) return false;
        if (c.State is CombatActionState.Guard) ClearGuard(c);
        FaceForAttack(c, 140f);
        StartAction(c, c.Def.Moveset.Parry, c.Def.Moveset.Parry.Key, CombatActionState.Parry, events);
        return true;
    }

    private bool TryHeavy(Combatant c, List<CombatEvent> events)
    {
        ActionDef action = c.Def.Moveset.Heavy;
        if (!c.CanAct) return false;
        if (c.Stamina < action.StaminaCost) return false;
        if (c.State == CombatActionState.Guard) ClearGuard(c);
        FaceForAttack(c, action.Range + 90f);
        c.Stamina = MathF.Max(0f, c.Stamina - action.StaminaCost);
        c.StaminaRegenDelay = 0.85f;
        StartAction(c, action, action.Key, CombatActionState.Attack, events, chargeCosts: false);
        return true;
    }

    private bool TryLight(Combatant c, List<CombatEvent> events)
    {
        MovesetDef ms = c.Def.Moveset;
        if (c.State == CombatActionState.Attack && c.InRecovery &&
            c.CurrentActionKey is "light1" or "light2")
        {
            int step = c.ComboStep;
            ActionDef next = step == 1 ? ms.Light2 : ms.Light3;
            if (step is not (1 or 2)) return false;
            FaceForAttack(c, next.Range + 70f);
            StartAction(c, next, next.Key, CombatActionState.Attack, events);
            c.ComboStep = step == 1 ? 2 : 0;
            c.ComboWindow = 0.75f;
            return true;
        }
        if (!c.CanAct) return false;
        if (c.State == CombatActionState.Guard) ClearGuard(c);
        int chain = c.ComboWindow > 0f ? c.ComboStep : 0;
        ActionDef first = chain == 1 ? ms.Light2 : chain == 2 ? ms.Light3 : ms.Light1;
        FaceForAttack(c, first.Range + 70f);
        StartAction(c, first, first.Key, CombatActionState.Attack, events);
        c.ComboWindow = 0.75f;
        c.ComboStep = first.Key == "light3" ? 0 : chain + 1;
        return true;
    }

    private bool TrySkill(Combatant c, ActionDef action, List<CombatEvent> events)
    {
        if (!c.CanAct) return false;
        if (c.State == CombatActionState.Guard) ClearGuard(c);
        float cooldown = action.Key switch
        {
            "skill1" => c.Skill1Cooldown,
            "skill2" => c.Skill2Cooldown,
            _ => 0f,
        };
        if (cooldown > 0f) return false;
        if (c.Mp < action.ManaCost || c.Rage < action.RageCost) return false;
        if (action.Targeted)
        {
            Combatant? target = FindOpponentTarget(c, TargetId ?? c.TargetId);
            if (target == null || Vector2.Distance(c.Position, target.Position) > action.Range + target.Radius)
                return false;
            FaceDir(c, target.Position - c.Position);
            if (c.Team == CombatTeam.Enemy) c.TargetId = target.Id;
        }
        else
        {
            FaceForAttack(c, action.Range + 80f);
        }
        StartAction(c, action, action.Key, CombatActionState.Attack, events);
        if (action.Key == "skill1") c.Skill1Cooldown = action.Cooldown;
        else if (action.Key == "skill2") c.Skill2Cooldown = action.Cooldown;
        return true;
    }

    private bool TryExecute(Combatant c, List<CombatEvent> events)
    {
        if (!c.CanAct) return false;
        if (c.UltimateCooldown > 0f) return false;
        Combatant? target = null;
        float best = float.MaxValue;
        foreach (Combatant other in _combatants)
        {
            if (other.Team == c.Team || !other.IsAlive || other.State != CombatActionState.Staggered) continue;
            float d = Vector2.Distance(c.Position, other.Position);
            if (d > 125f + other.Radius || d >= best) continue;
            target = other;
            best = d;
        }
        if (target == null) return false;
        if (c.State == CombatActionState.Guard) ClearGuard(c);
        ActionDef action = c.Def.Moveset.Ultimate;
        FaceDir(c, target.Position - c.Position);
        TargetId = c.IsPlayer ? target.Id : TargetId;
        c.CurrentAction = action;
        c.CurrentActionKey = action.Key;
        c.State = CombatActionState.Executing;
        c.ActionElapsed = 0f;
        c.HitDone = true;
        c.InvulnTimer = 0.85f;
        c.UltimateCooldown = action.Cooldown;
        c.ComboStep = 0;
        c.ComboWindow = 0f;
        events.Add(new CombatEvent
        {
            Type = CombatEventType.ActionStarted, ActorId = c.Id, AnimId = action.AnimId,
            Text = action.Key, Value = action.Duration,
        });
        events.Add(new CombatEvent
        {
            Type = CombatEventType.Executed, ActorId = c.Id, TargetId = target.Id,
            Value = 0f, Position = target.Position,
        });
        ApplyIncoming(c, target, action, events);
        if (target.IsAlive)
        {
            target.State = CombatActionState.HitStun;
            target.StunTimer = 1.0f;
            target.StaggerTimer = 0f;
            target.Qi = MathF.Max(1f, target.MaxQi * 0.35f);
            target.CurrentAction = null;
            target.CurrentActionKey = null;
            target.ActionElapsed = 0f;
            target.ComboStep = 0;
            target.HitDone = false;
        }
        return true;
    }

    // ---- AI ---------------------------------------------------------------

    private void UpdateAllyAi(Combatant c, float dt, List<CombatEvent> events)
    {
        if (c.State is (CombatActionState.Attack or CombatActionState.Dodge or CombatActionState.Parry or
            CombatActionState.HitStun or CombatActionState.Staggered or CombatActionState.Executing)) return;

        Combatant? target = FindOpponentTarget(c, TargetId ?? -1) ?? FindNearestOpponent(c);
        if (target == null)
        {
            if (c.State == CombatActionState.Move) c.State = CombatActionState.Idle;
            return;
        }
        c.TargetId = target.Id;
        Vector2 delta = target.Position - c.Position;
        float dist = delta.Length();
        float desired = 58f + target.Radius;
        if (dist > desired)
        {
            Vector2 dir = SafeNormalize(delta, c.Facing);
            MoveActor(c, dir * c.Def.MoveSpeed * 0.92f * dt);
            FaceDir(c, dir);
            c.State = CombatActionState.Move;
            return;
        }
        if (c.State == CombatActionState.Move) c.State = CombatActionState.Idle;
        FaceDir(c, delta);
        if (c.AiCooldown > 0f) return;

        ActionDef? skill = c.Def.Moveset.Skill1;
        if (skill != null && c.Skill1Cooldown <= 0f && c.Mp >= skill.ManaCost &&
            dist <= skill.Range + target.Radius && _rng.NextDouble() < 0.35)
        {
            StartAction(c, skill, skill.Key, CombatActionState.Attack, events);
            c.Skill1Cooldown = skill.Cooldown;
            c.AiCooldown = 1.8f;
            return;
        }
        ActionDef light = c.Def.Moveset.Light1;
        StartAction(c, light, light.Key, CombatActionState.Attack, events);
        c.AiCooldown = 1.15f + (float)_rng.NextDouble() * 0.45f;
    }

    private void UpdateEnemyAi(Combatant c, float dt, int enemyAttackers, List<CombatEvent> events)
    {
        if (c.State is (CombatActionState.Attack or CombatActionState.HitStun or
            CombatActionState.Staggered or CombatActionState.Dead)) return;

        Combatant? target = FindNearestPlayer(c);
        if (target == null)
        {
            if (c.State == CombatActionState.Move) c.State = CombatActionState.Idle;
            return;
        }
        c.TargetId = target.Id;
        Vector2 delta = target.Position - c.Position;
        float dist = delta.Length();
        float desired = 56f + target.Radius + c.Radius * 0.2f;
        if (dist > desired)
        {
            Vector2 dir = SafeNormalize(delta, c.Facing);
            MoveActor(c, dir * c.Def.MoveSpeed * dt);
            FaceDir(c, dir);
            c.State = CombatActionState.Move;
            return;
        }
        if (c.State == CombatActionState.Move) c.State = CombatActionState.Idle;
        FaceDir(c, delta);
        if (c.AiCooldown > 0f) return;
        if (enemyAttackers >= EnemyAttackTokenLimit) return;

        MovesetDef ms = c.Def.Moveset;
        ActionDef action = PickEnemyAction(c, ms);
        c.AiAttackCount++;
        StartAction(c, action, action.Key, CombatActionState.Attack, events);
        c.AiCooldown = action.Telegraph == CombatTelegraph.Gold ? 2.5f
            : action.Telegraph == CombatTelegraph.Red ? 2.1f : 1.3f + (float)_rng.NextDouble() * 0.8f;
    }

    private ActionDef PickEnemyAction(Combatant c, MovesetDef ms)
    {
        bool canRed = ms.SpecialRed != null && c.RedCooldown <= 0f;
        bool canGold = ms.SpecialGold != null && c.GoldCooldown <= 0f;
        float normalWeight = MathF.Max(0f, c.Def.NormalAttackWeight);
        float redWeight = canRed ? MathF.Max(0f, c.Def.RedAttackWeight) : 0f;
        float goldWeight = canGold ? MathF.Max(0f, c.Def.GoldAttackWeight) : 0f;
        float total = normalWeight + redWeight + goldWeight;
        if (total <= 0f) return ms.Light1;
        double roll = _rng.NextDouble() * total;
        if (roll < goldWeight && ms.SpecialGold != null)
        {
            c.GoldCooldown = c.IsBoss ? 4.0f : 4.8f;
            return ms.SpecialGold;
        }
        roll -= goldWeight;
        if (roll < redWeight && ms.SpecialRed != null)
        {
            c.RedCooldown = c.IsBoss ? 2.2f : 2.7f;
            return ms.SpecialRed;
        }
        return ms.Light1;
    }

    private Combatant? FindNearestOpponent(Combatant c)
    {
        Combatant? best = null;
        float bestDist = float.MaxValue;
        foreach (Combatant other in _combatants)
        {
            if (other.Team == c.Team || !other.IsAlive) continue;
            float d = Vector2.DistanceSquared(c.Position, other.Position);
            if (d >= bestDist) continue;
            best = other;
            bestDist = d;
        }
        return best;
    }

    private Combatant? FindOpponentTarget(Combatant c, int preferredId)
    {
        if (preferredId >= 0 && preferredId < _combatants.Count)
        {
            Combatant preferred = _combatants[preferredId];
            if (preferred.Team != c.Team && preferred.IsAlive) return preferred;
        }
        return null;
    }

    private Combatant? FindNearestPlayer(Combatant enemy)
    {
        Combatant? best = null;
        float bestScore = float.MaxValue;
        foreach (Combatant other in _combatants)
        {
            if (!other.IsPlayer || !other.IsAlive) continue;
            float score = Vector2.Distance(enemy.Position, other.Position);
            if (other.IsControlled) score -= 35f;
            if (score >= bestScore) continue;
            best = other;
            bestScore = score;
        }
        return best;
    }

    // ---- actions / hits ---------------------------------------------------

    private void StartAction(Combatant c, ActionDef action, string key, CombatActionState state,
        List<CombatEvent> events, bool chargeCosts = true)
    {
        if (chargeCosts)
        {
            if (action.ManaCost > 0f) c.Mp = MathF.Max(0f, c.Mp - action.ManaCost);
            if (action.RageCost > 0f) c.Rage = MathF.Max(0f, c.Rage - action.RageCost);
        }
        c.CurrentAction = action;
        c.CurrentActionKey = key;
        c.State = state;
        c.ActionElapsed = 0f;
        c.HitDone = false;
        events.Add(new CombatEvent
        {
            Type = CombatEventType.ActionStarted, ActorId = c.Id, AnimId = action.AnimId,
            Text = key, Value = action.Duration, Flag = state == CombatActionState.Guard,
        });
        if (c.Team == CombatTeam.Enemy && action.Telegraph != CombatTelegraph.None)
        {
            events.Add(new CombatEvent
            {
                Type = CombatEventType.Telegraph, ActorId = c.Id, Telegraph = action.Telegraph,
                Value = action.Windup, Text = action.Key, Position = c.Position,
            });
        }
    }

    private void UpdateAction(Combatant c, float dt, List<CombatEvent> events)
    {
        if (c.State is not (CombatActionState.Attack or CombatActionState.Dodge or
            CombatActionState.Parry or CombatActionState.Executing)) return;
        ActionDef? action = c.CurrentAction;
        if (action == null)
        {
            c.State = CombatActionState.Idle;
            return;
        }
        c.ActionElapsed += dt;

        if (c.State == CombatActionState.Attack)
        {
            if (c.ActionElapsed <= action.Windup && action.Lunge != 0f)
                MoveActor(c, c.Facing * (action.Lunge * dt / MathF.Max(0.01f, action.Windup)));
            if (!c.HitDone && c.ActionElapsed >= action.Windup)
            {
                c.HitDone = true;
                ResolveActionHit(c, action, events);
            }
        }
        else if (c.State == CombatActionState.Dodge)
        {
            if (c.ActionElapsed <= action.Windup + action.Active)
                MoveActor(c, c.ActionDirection * (c.Def.MoveSpeed * action.MoveSpeedMultiplier * dt));
        }

        if (c.ActionElapsed < action.Duration) return;

        string key = c.CurrentActionKey ?? action.Key;
        events.Add(new CombatEvent
        {
            Type = CombatEventType.ActionEnded, ActorId = c.Id, AnimId = action.AnimId, Text = key,
        });
        bool wasLight = c.State == CombatActionState.Attack && key is "light1" or "light2" or "light3";
        c.CurrentAction = null;
        c.CurrentActionKey = null;
        c.ActionElapsed = 0f;
        c.HitDone = false;
        if (c.State == CombatActionState.Executing) c.InvulnTimer = MathF.Max(c.InvulnTimer, 0.1f);
        c.State = CombatActionState.Idle;
        if (wasLight)
        {
            if (c.ComboStep >= 3) c.ComboStep = 0;
            c.ComboWindow = MathF.Max(c.ComboWindow, 0.4f);
        }
    }

    private void ResolveActionHit(Combatant actor, ActionDef action, List<CombatEvent> events)
    {
        if (action.Targeted)
        {
            Combatant? target = FindOpponentTarget(actor, actor.IsPlayer ? TargetId ?? actor.TargetId : actor.TargetId)
                ?? FindNearestOpponent(actor);
            if (target == null) return;
            if (Vector2.Distance(actor.Position, target.Position) > action.Range + target.Radius) return;
            ApplyIncoming(actor, target, action, events);
            return;
        }

        float cosHalfArc = MathF.Cos(MathF.Min(180f, action.ArcDegrees) * 0.5f * MathF.PI / 180f);
        foreach (Combatant target in _combatants)
        {
            if (target.Team == actor.Team || !target.IsAlive) continue;
            Vector2 delta = target.Position - actor.Position;
            float dist = delta.Length();
            if (dist > action.Range + target.Radius) continue;
            if (!action.Radial && dist > 0.01f)
            {
                float dot = Vector2.Dot(delta / dist, actor.Facing);
                if (dot < cosHalfArc) continue;
            }
            ApplyIncoming(actor, target, action, events);
        }
    }

    private void ApplyIncoming(Combatant attacker, Combatant target, ActionDef action, List<CombatEvent> events)
    {
        if (!target.IsAlive) return;

        if (target.IsInvulnerable)
        {
            if (target.State == CombatActionState.Dodge)
            {
                events.Add(new CombatEvent
                {
                    Type = CombatEventType.Dodged, ActorId = target.Id, TargetId = attacker.Id,
                    Position = target.Position,
                });
            }
            return;
        }

        if (target.InParryWindow && action.Parryable && !action.Unblockable)
        {
            float qiDamage = action.QiDamage * 2.2f + 16f;
            attacker.Qi -= qiDamage;
            target.Rage = MathF.Min(target.MaxRage, target.Rage + 12f);
            target.Stamina = MathF.Max(0f, target.Stamina - 5f);
            target.StaminaRegenDelay = 0.5f;
            target.State = CombatActionState.Idle;
            target.CurrentAction = null;
            target.CurrentActionKey = null;
            target.ActionElapsed = 0f;
            target.ComboStep = 0;
            target.ComboWindow = 0.45f;
            Interrupt(attacker, 0.55f, events);
            events.Add(new CombatEvent
            {
                Type = CombatEventType.Parried, ActorId = target.Id, TargetId = attacker.Id,
                Value = qiDamage, Position = target.Position,
            });
            if (attacker.IsAlive && attacker.Qi <= 0f && attacker.State != CombatActionState.Staggered)
                EnterStagger(attacker, events);
            return;
        }

        if (target.IsGuarding && !action.Unblockable && !action.Grab)
        {
            float guarded = ComputeDamage(attacker, target, action, out bool guardCrit) * 0.2f;
            target.Hp -= guarded;
            target.Stamina -= action.GuardStaminaDamage;
            target.StaminaRegenDelay = 0.9f;
            target.Qi -= action.QiDamage * 0.25f;
            events.Add(new CombatEvent
            {
                Type = CombatEventType.Guarded, ActorId = target.Id, TargetId = attacker.Id,
                Value = guarded, Flag = guardCrit, Position = target.Position,
            });
            events.Add(new CombatEvent
            {
                Type = CombatEventType.Damage, ActorId = attacker.Id, TargetId = target.Id,
                Value = guarded, Flag = guardCrit, Text = "guard", Position = target.Position,
            });
            if (target.Hp <= 0f)
            {
                Die(target, events);
                return;
            }
            if (target.Qi <= 0f && target.State != CombatActionState.Staggered)
                EnterStagger(target, events);
            if (target.Stamina <= 0f && target.State != CombatActionState.Staggered)
            {
                target.Stamina = 0f;
                Interrupt(target, 1.1f, events);
                events.Add(new CombatEvent
                {
                    Type = CombatEventType.StaminaBroken, ActorId = target.Id, TargetId = attacker.Id,
                    Position = target.Position,
                });
            }
            return;
        }

        float damage = ComputeDamage(attacker, target, action, out bool crit);
        target.Hp -= damage;
        target.Qi -= action.QiDamage;
        attacker.Rage = MathF.Min(attacker.MaxRage, attacker.Rage + action.RageGain);
        if (target.IsPlayer) target.Rage = MathF.Min(target.MaxRage, target.Rage + 2f);

        events.Add(new CombatEvent
        {
            Type = CombatEventType.Damage, ActorId = attacker.Id, TargetId = target.Id,
            Value = damage, Flag = crit, Text = action.Key, Position = target.Position,
        });

        if (target.Hp <= 0f)
        {
            Die(target, events);
            return;
        }

        if (target.Qi <= 0f && target.State != CombatActionState.Staggered)
            EnterStagger(target, events);

        if (target.State == CombatActionState.Staggered) return;
        if (target.State is (CombatActionState.Idle or CombatActionState.Move or
            CombatActionState.Guard or CombatActionState.Parry))
        {
            Interrupt(target, 0.20f, events);
        }
        else if (target.State == CombatActionState.Attack &&
                 target.CurrentAction is { SuperArmor: false } &&
                 !target.IsBoss && action.BreakArmor)
        {
            Interrupt(target, 0.28f, events);
        }
    }

    private float ComputeDamage(Combatant attacker, Combatant target, ActionDef action, out bool crit)
    {
        float raw = action.IsExecution
            ? target.MaxHp * 0.28f + attacker.Def.Attack * 1.5f
            : attacker.Def.Attack * action.DamageMultiplier;
        float def = MathF.Max(0f, target.Def.Defense);
        float mitigation = Math.Clamp(1f - def / (def + DefenseSoftness), 0.12f, 1f);
        crit = !action.IsExecution && _rng.NextDouble() < attacker.Def.CritChance;
        float damage = raw * mitigation * (crit ? 1.5f : 1f) * target.DamageTakenMultiplier;
        return MathF.Max(1f, damage);
    }

    private void EnterStagger(Combatant c, List<CombatEvent> events)
    {
        if (!c.IsAlive) return;
        c.State = CombatActionState.Staggered;
        c.StaggerTimer = c.IsBoss ? 3.3f : 2.5f;
        c.Qi = 0f;
        c.CurrentAction = null;
        c.CurrentActionKey = null;
        c.ActionElapsed = 0f;
        c.HitDone = false;
        c.ComboStep = 0;
        c.ComboWindow = 0f;
        if (c.Team == CombatTeam.Enemy) TargetId = c.Id;
        events.Add(new CombatEvent
        {
            Type = CombatEventType.QiBroken, ActorId = c.Id, Value = c.StaggerTimer, Position = c.Position,
        });
        events.Add(new CombatEvent
        {
            Type = CombatEventType.Banner, ActorId = c.Id, Text = c.IsBoss ? "气竭 · 处决!" : "气竭!",
            Position = c.Position,
        });
    }

    private void EndStagger(Combatant c, List<CombatEvent> events)
    {
        if (!c.IsAlive) return;
        c.Qi = c.MaxQi * (c.IsBoss ? 0.55f : 0.65f);
        c.State = CombatActionState.Idle;
        c.StaggerTimer = 0f;
        c.InvulnTimer = MathF.Max(c.InvulnTimer, c.IsBoss ? 0.8f : 0.15f);
        events.Add(new CombatEvent
        {
            Type = CombatEventType.QiRecovered, ActorId = c.Id, Value = c.Qi, Position = c.Position,
        });
    }

    private void Interrupt(Combatant c, float stunSeconds, List<CombatEvent> events)
    {
        if (!c.IsAlive) return;
        if (c.CurrentAction != null)
        {
            events.Add(new CombatEvent
            {
                Type = CombatEventType.ActionEnded, ActorId = c.Id, AnimId = c.CurrentAction.AnimId,
                Text = c.CurrentActionKey ?? c.CurrentAction.Key,
            });
        }
        c.CurrentAction = null;
        c.CurrentActionKey = null;
        c.ActionElapsed = 0f;
        c.HitDone = false;
        c.ComboStep = 0;
        c.ComboWindow = 0f;
        c.State = CombatActionState.HitStun;
        c.StunTimer = MathF.Max(0.05f, stunSeconds);
    }

    private void Die(Combatant c, List<CombatEvent> events)
    {
        if (c.State == CombatActionState.Dead) return;
        c.Hp = 0f;
        c.State = CombatActionState.Dead;
        c.CurrentAction = null;
        c.CurrentActionKey = null;
        c.ActionElapsed = 0f;
        c.HitDone = false;
        c.ComboStep = 0;
        c.ComboWindow = 0f;
        events.Add(new CombatEvent
        {
            Type = CombatEventType.UnitDied, ActorId = c.Id, Position = c.Position, Text = c.Def.Name,
        });
        if (TargetId == c.Id) TargetId = null;
    }

    private void ClearGuard(Combatant c)
    {
        if (c.CurrentAction != null && c.CurrentAction.HoldState)
        {
            c.CurrentAction = null;
            c.CurrentActionKey = null;
            c.ActionElapsed = 0f;
        }
    }

    private void EndGuard(Combatant c, List<CombatEvent> events)
    {
        if (c.State != CombatActionState.Guard) return;
        events.Add(new CombatEvent
        {
            Type = CombatEventType.ActionEnded, ActorId = c.Id,
            AnimId = c.CurrentAction?.AnimId ?? -1, Text = "guard",
        });
        ClearGuard(c);
        c.State = CombatActionState.Idle;
        c.HitDone = false;
    }

    // ---- targeting / movement --------------------------------------------

    private void AutoTarget()
    {
        if (TargetId is int id && id >= 0 && id < _combatants.Count &&
            _combatants[id].Team == CombatTeam.Enemy && _combatants[id].IsAlive) return;
        TargetId = null;
        Combatant? origin = ActivePlayer ?? _combatants.FirstOrDefault(c => c.IsPlayer && c.IsAlive);
        if (origin == null) return;
        Combatant? best = FindNearestOpponent(origin);
        if (best != null) TargetId = best.Id;
    }

    private void CycleTarget()
    {
        List<Combatant> enemies = _combatants.Where(c => c.Team == CombatTeam.Enemy && c.IsAlive)
            .OrderBy(c => c.Id).ToList();
        if (enemies.Count == 0)
        {
            TargetId = null;
            return;
        }
        int index = TargetId is int id ? enemies.FindIndex(c => c.Id == id) : -1;
        TargetId = enemies[(index + 1) % enemies.Count].Id;
    }

    private void SwitchToNextAlive(List<CombatEvent> events, bool emitEvent)
    {
        List<Combatant> players = _combatants.Where(c => c.IsPlayer && c.IsAlive).ToList();
        if (players.Count == 0)
        {
            if (ActivePlayer is { } dying)
            {
                dying.IsControlled = false;
                if (dying.State == CombatActionState.Guard) EndGuard(dying, events);
            }
            _activePlayerId = -1;
            return;
        }
        int index = players.FindIndex(c => c.Id == _activePlayerId);
        Combatant next = players[(index + 1) % players.Count];
        if (index >= 0 && ReferenceEquals(players[index], next) && players.Count == 1)
        {
            next.IsControlled = true;
            _activePlayerId = next.Id;
            return;
        }
        if (ActivePlayer is { } previous)
        {
            previous.IsControlled = false;
            if (previous.State == CombatActionState.Guard) EndGuard(previous, events);
        }
        next.IsControlled = true;
        _activePlayerId = next.Id;
        if (emitEvent)
        {
            events.Add(new CombatEvent
            {
                Type = CombatEventType.SwitchActive, ActorId = next.Id, Text = next.Def.Name,
                Position = next.Position,
            });
        }
    }

    private void FaceForAttack(Combatant c, float range)
    {
        Combatant? target = c.IsPlayer
            ? FindOpponentTarget(c, TargetId ?? c.TargetId)
            : FindOpponentTarget(c, c.TargetId);
        if (target == null && c.IsPlayer) target = FindNearestOpponent(c);
        if (target != null && Vector2.Distance(c.Position, target.Position) <= range + 240f)
        {
            Vector2 delta = target.Position - c.Position;
            FaceDir(c, delta);
            if (c.IsPlayer) TargetId = target.Id;
            else c.TargetId = target.Id;
            return;
        }
        if (c.State == CombatActionState.Move) FaceDir(c, c.Facing);
    }

    private static void FaceDir(Combatant c, Vector2 dir)
    {
        if (dir.LengthSquared() > 1e-6f) c.Facing = Vector2.Normalize(dir);
    }

    private static Vector2 SafeNormalize(Vector2 value, Vector2 fallback)
    {
        if (value.LengthSquared() > 1e-6f) return Vector2.Normalize(value);
        if (fallback.LengthSquared() > 1e-6f) return Vector2.Normalize(fallback);
        return new Vector2(0f, 1f);
    }

    private void MoveActor(Combatant c, Vector2 delta)
    {
        Vector2 current = c.Position;
        Vector2 desired = current + delta;
        if (Setup.MoveResolver is { } resolve)
        {
            Vector2 resolved = resolve(current, desired);
            if (!float.IsFinite(resolved.X) || !float.IsFinite(resolved.Y)) return;
            float maxStep = MathF.Max(delta.Length() * 1.5f + 6f, 10f);
            if (Vector2.DistanceSquared(resolved, current) > maxStep * maxStep) return;
            c.Position = resolved;
        }
        else
        {
            c.Position = desired;
        }
        ClampToArena(c);
    }

    private void ClampToArena(Combatant c)
    {
        Vector2 rel = c.Position - Setup.ArenaCenter;
        float max = MathF.Max(20f, Setup.ArenaRadius - c.Radius);
        if (rel.LengthSquared() <= max * max) return;
        c.Position = Setup.ArenaCenter + Vector2.Normalize(rel) * max;
    }

    private void Separate()
    {
        for (int i = 0; i < _combatants.Count; i++)
        {
            Combatant a = _combatants[i];
            if (!a.IsAlive) continue;
            for (int j = i + 1; j < _combatants.Count; j++)
            {
                Combatant b = _combatants[j];
                if (!b.IsAlive) continue;
                Vector2 delta = b.Position - a.Position;
                float min = a.Radius + b.Radius;
                float distSq = delta.LengthSquared();
                if (distSq >= min * min) continue;
                Vector2 dir = distSq > 1e-4f ? delta / MathF.Sqrt(distSq) : new Vector2(1f, 0f);
                float overlap = min - MathF.Sqrt(distSq);
                float push = overlap * 0.5f;
                // Never shove the player-controlled character around; only AI
                // bodies yield when they crowd the active hero.
                if (a.IsControlled && !b.IsControlled)
                {
                    MoveActor(b, dir * overlap);
                }
                else if (b.IsControlled && !a.IsControlled)
                {
                    MoveActor(a, -dir * overlap);
                }
                else
                {
                    MoveActor(a, -dir * push);
                    MoveActor(b, dir * push);
                }
            }
        }
    }

    private void CheckEscape(float dt, List<CombatEvent> events)
    {
        if (!Setup.AllowEscape)
        {
            _escapeHold = 0f;
            return;
        }
        Combatant? active = ActivePlayer;
        if (active == null || !active.IsAlive)
        {
            _escapeHold = 0f;
            return;
        }
        float distance = Vector2.Distance(active.Position, Setup.ArenaCenter);
        if (distance <= Setup.EscapeRadius)
        {
            _escapeHold = 0f;
            return;
        }
        _escapeHold += dt;
        if (_escapeHold < 0.45f || Finished) return;
        Finished = true;
        PlayerWon = false;
        Escaped = true;
        _endedEmitted = true;
        events.Add(new CombatEvent
        {
            Type = CombatEventType.EncounterEnded, Value = 0.5f, Flag = false, Text = "脱离战斗",
        });
        events.Add(new CombatEvent
        {
            Type = CombatEventType.Banner, Value = 0.5f, Flag = false, Text = "脱离战斗",
        });
    }

    private void CheckEncounterEnd(List<CombatEvent> events)
    {
        if (Finished) return;
        bool anyPlayer = false, anyEnemy = false;
        foreach (Combatant c in _combatants)
        {
            if (!c.IsAlive) continue;
            if (c.IsPlayer) anyPlayer = true;
            else anyEnemy = true;
        }
        if (anyPlayer && anyEnemy) return;
        Finished = true;
        PlayerWon = anyPlayer && !anyEnemy;
        if (!_endedEmitted)
        {
            _endedEmitted = true;
            events.Add(new CombatEvent
            {
                Type = CombatEventType.EncounterEnded, Value = PlayerWon ? 1f : 0f,
                Flag = PlayerWon, Text = PlayerWon ? "战斗胜利" : "战斗失败",
            });
            events.Add(new CombatEvent
            {
                Type = CombatEventType.Banner, Value = PlayerWon ? 1f : 0f,
                Text = PlayerWon ? "战斗胜利" : "战斗失败",
            });
        }
    }
}
