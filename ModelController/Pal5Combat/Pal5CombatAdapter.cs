using System.Numerics;
using Pal.Combat;
using Pal5.Core.Formats;
using Pal5.Core.Game;

namespace Pal5.Combat;

public sealed class Pal5PartyVitals
{
    public float Hp = -1f;
    public float Mp = -1f;
    public float Rage = -1f;
    public bool Initialized;

    public Pal5PartyVitals Clone() => new()
    {
        Hp = Hp, Mp = Mp, Rage = Rage, Initialized = Initialized,
    };
}

public sealed class Pal5CombatEncounter
{
    public required EncounterSetup Setup;
    public required Pal5TeamRow Team;
    public int TeamId;
    public uint BattleId;
    public bool IsBoss;
    public string Description = string.Empty;
    public int EndScript => Team.EndScript;
    public int FailScript => Team.FailScript;
}

/// <summary>
/// PAL5 data adapter: turns cdata/level/msdata/mstteam rows into the shared
/// Pal.Combat encounter definitions and keeps party vitals between fights.
/// </summary>
public sealed class Pal5CombatAdapter
{
    private sealed class AnimSet
    {
        public int Idle, Move, Light1, Light2, Light3, Heavy, Cast, Dodge, Guard, Parry, Hit, Death, Ultimate;
        public int EnemyNormal, EnemyRed, EnemyGold;
    }

    private readonly Pal5GameData _data;
    private readonly Dictionary<int, Pal5PartyVitals> _vitals = new();
    private Dictionary<int, Pal5PartyVitals>? _preBattle;
    private readonly Dictionary<uint, AnimSet> _animSets = new();

    public Pal5CombatTables Tables { get; }
    public IReadOnlyDictionary<int, Pal5PartyVitals> PartyVitals => _vitals;

    public Pal5CombatAdapter(Pal5GameData data)
    {
        _data = data;
        Tables = Pal5CombatTables.Load(data);
        Console.WriteLine($"[PAL5Combat] tables heroes={Tables.Heroes.Count} levels={Tables.Levels.Count} " +
                          $"monsters={Tables.Monsters.Count} teams={Tables.Teams.Count} " +
                          $"skills={Tables.Skills.Count} states={Tables.States.Count}");
    }

    public void ResetPartyVitals() => _vitals.Clear();

    public Pal5CombatEncounter BuildEncounter(Pal5ScriptContext context, int teamId, uint battleId,
        bool allowEscape = false)
    {
        _preBattle = new Dictionary<int, Pal5PartyVitals>();
        foreach ((int slot, Pal5PartyVitals vitals) in _vitals)
            _preBattle[slot] = vitals.Clone();

        if (!Tables.Teams.TryGetValue(teamId, out Pal5TeamRow? team))
        {
            team = new Pal5TeamRow { Id = teamId, Composition = "fallback", Monsters = new[] { 5501, 5501, 0, 0, 0 } };
        }

        int mainSlot = context.MainPlayerId;
        if (!context.Players.ContainsKey(mainSlot) && context.Players.Count > 0)
            mainSlot = context.Players.Keys.Min();
        Pal5PlayerState? leaderState = context.Players.GetValueOrDefault(mainSlot);
        Vector3 leaderPos = leaderState?.Position ?? Vector3.Zero;
        Vector2 leader = new(leaderPos.X, leaderPos.Z);
        Vector2 forward = leaderState != null && leaderState.Facing.LengthSquared() > 1e-4f
            ? Vector2.Normalize(leaderState.Facing) : new Vector2(0f, 1f);
        Vector2 right = new(forward.Y, -forward.X);

        Pal5Scene? scene = context.Scene;
        var setup = new EncounterSetup
        {
            ArenaCenter = leader + forward * 105f,
            ArenaRadius = 460f,
            TeamId = teamId,
            BattleId = battleId,
            BattleName = string.IsNullOrWhiteSpace(team.Composition) ? $"队伍 {teamId}" : team.Composition,
            IsBoss = team.BossFlag,
            MoveResolver = (from, to) => ClampMove(scene, from, to),
            Seed = unchecked(teamId * 7919 + (int)battleId * 104729 + 20261218),
        };

        // Party: visible members from the shared context, leader first.
        var partySlots = new List<int>();
        if (leaderState != null) partySlots.Add(mainSlot);
        foreach ((int slot, Pal5PlayerState state) in context.Players.OrderBy(pair => pair.Key))
        {
            if (slot == mainSlot || !state.Visible) continue;
            partySlots.Add(slot);
        }
        if (partySlots.Count == 0) partySlots.Add(1);

        Vector2[] companionOffsets =
        {
            new(0f, 0f), new(-58f, -38f), new(58f, -38f), new(0f, -76f),
        };
        for (int i = 0; i < partySlots.Count && i < 4; i++)
        {
            int slot = partySlots[i];
            Pal5PlayerState? state = context.Players.GetValueOrDefault(slot);
            CombatantDef def = BuildHeroDef(slot, state?.ModelId, out float startHp, out float startMp, out float startRage);
            Vector2 offset = companionOffsets[Math.Min(i, companionOffsets.Length - 1)];
            Vector2 desired = leader + right * offset.X + forward * offset.Y;
            Vector2 pos = PlaceSpawn(scene, leader, desired);
            var spawn = new CombatantSpawn
            {
                Def = def, Position = pos, Facing = forward, Hp = startHp, Mp = startMp, Rage = startRage,
            };
            setup.Spawns.Add(spawn);
        }

        // Enemies from mstteam row.
        var monsterIds = new List<int>();
        foreach (int id in team.Monsters)
            if (id > 0) monsterIds.Add(id);
        if (monsterIds.Count == 0) monsterIds.Add(5501);

        bool boss = team.BossFlag || (monsterIds.Count == 1 && IsLikelyBoss(monsterIds[0]));
        setup.IsBoss = boss;
        setup.AllowEscape = allowEscape && !boss;
        setup.EscapeRadius = 560f;
        setup.ArenaRadius = setup.AllowEscape ? 760f : 460f;
        int count = Math.Min(monsterIds.Count, 5);
        for (int i = 0; i < count; i++)
        {
            if (!Tables.Monsters.TryGetValue((uint)monsterIds[i], out Pal5MonsterRow? row))
            {
                row = new Pal5MonsterRow
                {
                    Id = monsterIds[i], Name = $"怪物#{monsterIds[i]}", ModelId = 1501, Level = 1,
                    Hp = 120f, PhysicalAttack = 20f, Defense = 4f, Speed = 30f,
                };
            }
            CombatantDef def = BuildMonsterDef(row, boss, i);
            float spread = count == 1 ? 0f : i - (count - 1) * 0.5f;
            float ox = boss ? (i - (count - 1) * 0.5f) * 110f : spread * 88f;
            float oz = (boss ? 195f : 180f) + (i % 2) * 46f;
            Vector2 desired = leader + forward * oz + right * ox;
            Vector2 pos = PlaceSpawn(scene, leader, desired);
            setup.Spawns.Add(new CombatantSpawn
            {
                Def = def, Position = pos, Facing = -forward,
            });
        }

        string description = $"{setup.BattleName}: party={partySlots.Count} enemies={count} boss={boss} " +
                             $"escape={setup.AllowEscape}";
        Console.WriteLine($"[PAL5Combat] build encounter team={teamId} battle={battleId} {description}");
        return new Pal5CombatEncounter
        {
            Setup = setup, Team = team, TeamId = teamId, BattleId = battleId,
            IsBoss = boss, Description = description,
        };
    }

    private bool IsLikelyBoss(int monsterId)
    {
        return Tables.Monsters.TryGetValue((uint)monsterId, out Pal5MonsterRow? row) && row.Level >= 10;
    }

    /// <summary>Write surviving HP/MP/rage back after a win (or escape); roll back on defeat.</summary>
    public void CommitResult(CombatSession session, bool win, bool escaped = false)
    {
        if (escaped)
        {
            WritePartyVitals(session);
            _preBattle = null;
            return;
        }
        if (!win)
        {
            if (_preBattle != null)
            {
                _vitals.Clear();
                foreach ((int slot, Pal5PartyVitals vitals) in _preBattle)
                    _vitals[slot] = vitals.Clone();
            }
            _preBattle = null;
            return;
        }
        WritePartyVitals(session);
        _preBattle = null;
    }

    private void WritePartyVitals(CombatSession session)
    {
        foreach (Combatant c in session.Combatants)
        {
            if (!c.IsPlayer) continue;
            int slot = c.Def.SourceId;
            _vitals[slot] = new Pal5PartyVitals
            {
                Hp = MathF.Max(1f, c.Hp),
                Mp = MathF.Max(0f, c.Mp),
                Rage = MathF.Max(0f, c.Rage),
                Initialized = true,
            };
        }
    }

    // ---- hero -------------------------------------------------------------

    private CombatantDef BuildHeroDef(int slot, int? stateModelId, out float hp, out float mp, out float rage)
    {
        Pal5HeroRow? hero = Tables.Heroes.GetValueOrDefault(slot);
        if (hero == null && stateModelId is > 0)
            hero = Tables.Heroes.Values.FirstOrDefault(h => h.ModelId == (uint)stateModelId);
        hero ??= new Pal5HeroRow
        {
            SlotId = slot, ModelId = stateModelId is > 0 ? (uint)stateModelId : (uint)slot,
            Name = $"角色{slot}", Level = 1, Str = 6, Con = 8, Spd = 6, Mag = 6, Luck = 3,
            InitialCrit = 10,
        };

        uint modelId = stateModelId is > 0 ? (uint)stateModelId : hero.ModelId;
        if (modelId == 0) modelId = hero.ModelId;
        int charIndex = Tables.HeroSlotToCharIndex.TryGetValue(slot, out int order) ? order - 1 : 0;
        int level = Math.Max(1, hero.Level);
        int str = hero.Str, con = hero.Con, spd = hero.Spd, mag = hero.Mag, luck = hero.Luck;
        Pal5LevelRow? levelRow = Tables.Levels.GetValueOrDefault(level);
        if (levelRow != null)
        {
            charIndex = Math.Clamp(charIndex, 0, 3);
            str = levelRow.Stats[charIndex, 0];
            con = levelRow.Stats[charIndex, 1];
            spd = levelRow.Stats[charIndex, 2];
            mag = levelRow.Stats[charIndex, 3];
            luck = levelRow.Stats[charIndex, 4];
        }
        _ = luck;

        float maxHp = 90f + con * 16f + mag * 3f + level * 10f;
        float attack = str * 4f + mag * 2f + level * 2f;
        float defense = con * 1.5f + mag * 1f + level * 2f;
        float crit = Math.Clamp(hero.InitialCrit / 100f, 0.05f, 0.35f);
        float moveSpeed = 190f + spd * 2f;
        AnimSet anims = GetAnimSet(modelId);

        _vitals.TryGetValue(slot, out Pal5PartyVitals? saved);
        if (saved is { Initialized: true })
        {
            hp = saved.Hp;
            mp = saved.Mp;
            rage = saved.Rage;
        }
        else
        {
            hp = mp = rage = -1f;
        }

        return new CombatantDef
        {
            SourceId = slot,
            Name = string.IsNullOrWhiteSpace(hero.Name) ? $"角色{slot}" : hero.Name,
            Team = CombatTeam.Player,
            ModelId = modelId,
            MaxHp = maxHp,
            Attack = attack,
            Defense = defense,
            MoveSpeed = moveSpeed,
            Radius = 18f,
            CritChance = crit,
            Moveset = BuildPlayerMoveset(anims),
        };
    }

    private MovesetDef BuildPlayerMoveset(AnimSet a)
    {
        return new MovesetDef
        {
            Light1 = new ActionDef
            {
                Key = "light1", AnimId = a.Light1, Windup = 0.16f, Active = 0.10f, Recovery = 0.24f,
                DamageMultiplier = 0.9f, QiDamage = 8f, Range = 62f, ArcDegrees = 110f, Lunge = 18f, RageGain = 4f,
            },
            Light2 = new ActionDef
            {
                Key = "light2", AnimId = a.Light2, Windup = 0.15f, Active = 0.10f, Recovery = 0.25f,
                DamageMultiplier = 1.0f, QiDamage = 9f, Range = 62f, ArcDegrees = 110f, Lunge = 16f, RageGain = 4f,
            },
            Light3 = new ActionDef
            {
                Key = "light3", AnimId = a.Light3, Windup = 0.19f, Active = 0.12f, Recovery = 0.33f,
                DamageMultiplier = 1.30f, QiDamage = 13f, Range = 68f, ArcDegrees = 130f, Lunge = 24f,
                BreakArmor = true, RageGain = 5f,
            },
            Heavy = new ActionDef
            {
                Key = "heavy", AnimId = a.Heavy, Windup = 0.42f, Active = 0.14f, Recovery = 0.36f,
                DamageMultiplier = 1.85f, QiDamage = 22f, Range = 76f, ArcDegrees = 110f, Lunge = 30f,
                StaminaCost = 16f, BreakArmor = true, GuardStaminaDamage = 28f, RageGain = 6f,
            },
            Skill1 = new ActionDef
            {
                Key = "skill1", AnimId = a.Cast, Windup = 0.42f, Active = 0.10f, Recovery = 0.36f,
                DamageMultiplier = 2.2f, QiDamage = 16f, Range = 260f, Targeted = true,
                ManaCost = 20f, Cooldown = 6f, RageGain = 5f,
            },
            Skill2 = new ActionDef
            {
                Key = "skill2", AnimId = a.Cast, Windup = 0.48f, Active = 0.14f, Recovery = 0.40f,
                DamageMultiplier = 2.5f, QiDamage = 26f, Range = 125f, Radial = true,
                RageCost = 25f, Cooldown = 7f, BreakArmor = true, RageGain = 2f,
            },
            Ultimate = new ActionDef
            {
                Key = "ultimate", AnimId = a.Ultimate, Windup = 0.32f, Active = 0.12f, Recovery = 0.45f,
                DamageMultiplier = 3f, QiDamage = 30f, Range = 130f, Radial = true, IsExecution = true,
                Cooldown = 2f, BreakArmor = true, SuperArmor = true, RageGain = 10f,
            },
            Dodge = new ActionDef
            {
                Key = "dodge", AnimId = a.Dodge, Windup = 0.04f, Active = 0.26f, Recovery = 0.14f,
                StaminaCost = 20f, InvulnStart = 0f, InvulnEnd = 0.44f, MoveSpeedMultiplier = 2.35f,
            },
            Parry = new ActionDef
            {
                Key = "parry", AnimId = a.Parry, Windup = 0.03f, Active = 0.24f, Recovery = 0.12f,
                ParryWindowStart = 0.02f, ParryWindowEnd = 0.27f,
            },
            Guard = new ActionDef { Key = "guard", AnimId = a.Guard, HoldState = true },
            IdleAnimId = a.Idle,
            MoveAnimId = a.Move,
            HitAnimId = a.Hit,
            DeathAnimId = a.Death,
            StaggerAnimId = a.Hit,
        };
    }

    // ---- enemy ------------------------------------------------------------

    private CombatantDef BuildMonsterDef(Pal5MonsterRow row, bool boss, int index)
    {
        float rawHp = MathF.Max(20f, row.Hp);
        float maxHp = boss
            ? Math.Clamp(110f + rawHp * 0.24f, 180f, 2100f)
            : Math.Clamp(40f + rawHp * 0.28f, 45f, 1900f);
        float attack = MathF.Max(8f, row.PhysicalAttack * 0.9f + row.Level * 0.35f);
        if (boss) attack *= 1.05f;
        float defense = MathF.Max(0f, row.Defense);
        float speed = Math.Clamp(150f + row.Speed * 1.1f, 135f, 230f);
        if (boss) speed = Math.Clamp(speed * 0.85f, 130f, 200f);
        float crit = Math.Clamp(row.CritRate / 100f, 0.05f, 0.4f);
        AnimSet anims = GetAnimSet(row.ModelId);
        bool elite = boss;
        return new CombatantDef
        {
            SourceId = row.Id,
            Name = string.IsNullOrWhiteSpace(row.Name) ? $"怪物#{row.Id}" : row.Name,
            Team = CombatTeam.Enemy,
            ModelId = row.ModelId,
            Scale = MathF.Max(0.1f, row.UniformScale),
            MaxHp = maxHp,
            Attack = attack,
            Defense = defense,
            MoveSpeed = speed,
            Radius = boss ? 42f : 26f,
            CritChance = crit,
            IsBoss = elite,
            NormalAttackWeight = 1f,
            RedAttackWeight = boss ? 0.45f : 0.35f,
            GoldAttackWeight = boss ? 0.40f : 0.20f,
            Moveset = BuildEnemyMoveset(anims, elite),
        };
    }

    private MovesetDef BuildEnemyMoveset(AnimSet a, bool boss)
    {
        var normal = new ActionDef
        {
            Key = "enemy_normal", AnimId = a.EnemyNormal, Windup = 0.55f, Active = 0.10f, Recovery = 0.50f,
            DamageMultiplier = 1.0f, QiDamage = 9f, Range = 58f, ArcDegrees = 110f, Lunge = 14f,
            Telegraph = CombatTelegraph.Normal, RageGain = 0f,
        };
        var red = new ActionDef
        {
            Key = "enemy_red", AnimId = a.EnemyRed, Windup = 0.72f, Active = 0.10f, Recovery = 0.52f,
            DamageMultiplier = 1.25f, QiDamage = 14f, Range = 66f, ArcDegrees = 120f, Lunge = 16f,
            Grab = true, Parryable = true, Telegraph = CombatTelegraph.Red, RageGain = 0f,
        };
        // 黄光(金)攻击：所有敌人都会，Boss 稍微更强；只能闪避，不可卸势/格挡。
        var gold = new ActionDef
        {
            Key = "enemy_gold", AnimId = a.EnemyGold,
            Windup = boss ? 0.88f : 0.82f, Active = 0.10f, Recovery = boss ? 0.58f : 0.55f,
            DamageMultiplier = boss ? 1.55f : 1.35f, QiDamage = boss ? 20f : 15f,
            Range = boss ? 76f : 70f, ArcDegrees = 120f, Lunge = 18f,
            Unblockable = true, Parryable = false, Telegraph = CombatTelegraph.Gold,
            BreakArmor = true, RageGain = 0f,
        };
        return new MovesetDef
        {
            Light1 = normal,
            Heavy = normal.Clone(),
            Light2 = red,
            Light3 = red.Clone(),
            Skill1 = normal.Clone(),
            Skill2 = normal.Clone(),
            Ultimate = normal.Clone(),
            Dodge = new ActionDef { Key = "dodge", AnimId = a.Dodge },
            Parry = new ActionDef { Key = "parry", AnimId = a.Parry },
            Guard = new ActionDef { Key = "guard", AnimId = a.Guard },
            SpecialRed = red,
            SpecialGold = gold,
            IdleAnimId = a.Idle,
            MoveAnimId = a.Move,
            HitAnimId = a.Hit,
            DeathAnimId = a.Death,
            StaggerAnimId = a.Hit,
        };
    }

    // ---- animation mapping ------------------------------------------------

    private AnimSet GetAnimSet(uint modelId)
    {
        if (_animSets.TryGetValue(modelId, out AnimSet? cached)) return cached;
        var set = new AnimSet
        {
            Idle = PickAnim(modelId, 200, 1, 101, 2, 0),
            Move = PickAnim(modelId, 201, 3, 103, 202, 200),
            Light1 = PickAnim(modelId, 5, 105, 10, 110, 200),
            Light2 = PickAnim(modelId, 6, 106, 10, 110, 5, 200),
            Light3 = PickAnim(modelId, 10, 110, 151, 6, 5, 200),
            Heavy = PickAnim(modelId, 10, 110, 5, 105, 200),
            Cast = PickAnim(modelId, 15, 115, 5, 105, 200),
            Dodge = PickAnim(modelId, 14, 3, 236, 251, 201, 200),
            Guard = PickAnim(modelId, 13, 113, 2, 200),
            Parry = PickAnim(modelId, 13, 113, 2, 200),
            Hit = PickAnim(modelId, 11, 111, 152, 200),
            Death = PickAnim(modelId, 28, 128, 25, 200),
            Ultimate = PickAnim(modelId, 300, 29, 330, 10, 110, 5, 200),
            EnemyNormal = PickAnim(modelId, 5, 105, 10, 110, 200),
            EnemyRed = PickAnim(modelId, 6, 106, 15, 115, 5, 200),
            EnemyGold = PickAnim(modelId, 15, 115, 6, 106, 5, 200),
        };
        _animSets[modelId] = set;
        return set;
    }

    private int PickAnim(uint modelId, params int[] candidates)
    {
        foreach (int id in candidates)
            if (_data.RoleIndex.Animation(modelId, id) != null) return id;
        int fallback = -1;
        foreach (((uint ModelId, int AnimationId) key, _) in _data.RoleIndex.Animations)
        {
            if (key.ModelId != modelId) continue;
            if (key.AnimationId == 200) return 200;
            fallback = key.AnimationId;
        }
        return fallback;
    }

    /// <summary>
    /// Resolve a combat step against the original map's walk grid / CTR
    /// collision and terrain steps via the shared Pal5Scene.MoveAndSlide.
    /// </summary>
    private static Vector2 ClampMove(Pal5Scene? scene, Vector2 from, Vector2 desired)
    {
        if (scene == null) return desired;
        Vector2 delta = desired - from;
        if (delta.LengthSquared() < 1e-6f) return from;
        float y = scene.ActorHeightAt(from.X, from.Y);
        Vector3 moved = scene.MoveAndSlide(new Vector3(from.X, y, from.Y), delta);
        return new Vector2(moved.X, moved.Z);
    }

    private static Vector2 PlaceSpawn(Pal5Scene? scene, Vector2 anchor, Vector2 desired)
    {
        if (scene == null) return desired;
        Vector2 direct = ClampMove(scene, anchor, desired);
        if (Vector2.Distance(direct, desired) <= 14f) return direct;
        Vector2 delta = desired - anchor;
        float distance = delta.Length();
        if (distance < 1f) return anchor;
        Vector2 direction = delta / distance;
        // If the authored slot is inside a wall, fan out around the leader and
        // pick the closest reachable spot.
        for (int ring = 0; ring < 3; ring++)
        {
            float scale = 1f - ring * 0.22f;
            for (int step = 1; step <= 8; step++)
            {
                float sign = (step & 1) == 1 ? 1f : -1f;
                float angle = sign * ((step + 1) / 2) * MathF.PI / 5f;
                float cos = MathF.Cos(angle), sin = MathF.Sin(angle);
                Vector2 rotated = new(direction.X * cos - direction.Y * sin,
                    direction.X * sin + direction.Y * cos);
                Vector2 candidate = anchor + rotated * (MathF.Min(distance, 170f) * scale);
                Vector2 attempt = ClampMove(scene, anchor, candidate);
                if (Vector2.Distance(attempt, candidate) <= 14f &&
                    Vector2.Distance(attempt, anchor) > 16f) return attempt;
            }
        }
        return anchor;
    }
}
