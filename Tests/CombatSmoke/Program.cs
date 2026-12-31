using System.Numerics;
using Pal.Combat;

static CombatantDef PlayerDef() => new()
{
    Name = "Hero", Team = CombatTeam.Player, ModelId = 1,
    MaxHp = 300, Attack = 40, Defense = 25, MoveSpeed = 210, Radius = 18,
    Moveset = new MovesetDef
    {
        Light1 = new ActionDef { Key = "light1", Windup = 0.15f, Active = 0.08f, Recovery = 0.20f, DamageMultiplier = 0.9f, QiDamage = 8f },
        Light2 = new ActionDef { Key = "light2", Windup = 0.15f, Active = 0.08f, Recovery = 0.20f, DamageMultiplier = 1.0f, QiDamage = 9f },
        Light3 = new ActionDef { Key = "light3", Windup = 0.18f, Active = 0.08f, Recovery = 0.25f, DamageMultiplier = 1.3f, QiDamage = 12f },
        Heavy = new ActionDef { Key = "heavy", Windup = 0.4f, Active = 0.1f, Recovery = 0.3f, DamageMultiplier = 1.8f, QiDamage = 22f, StaminaCost = 16f, BreakArmor = true },
        Skill1 = new ActionDef { Key = "skill1", Windup = 0.4f, Active = 0.1f, Recovery = 0.3f, DamageMultiplier = 2.2f, QiDamage = 16f, Range = 240f, Targeted = true, ManaCost = 20f, Cooldown = 6f },
        Skill2 = new ActionDef { Key = "skill2", Windup = 0.45f, Active = 0.1f, Recovery = 0.3f, DamageMultiplier = 2.5f, QiDamage = 26f, Range = 120f, Radial = true, RageCost = 25f, Cooldown = 7f },
        Ultimate = new ActionDef { Key = "ultimate", Windup = 0.3f, Active = 0.1f, Recovery = 0.4f, DamageMultiplier = 3f, QiDamage = 30f, Range = 130f, Radial = true, IsExecution = true, Cooldown = 2f },
        Dodge = new ActionDef { Key = "dodge", Windup = 0.04f, Active = 0.26f, Recovery = 0.14f, StaminaCost = 20f, InvulnStart = 0f, InvulnEnd = 0.44f, MoveSpeedMultiplier = 2.35f },
        Parry = new ActionDef { Key = "parry", Windup = 0.03f, Active = 0.24f, Recovery = 0.12f, ParryWindowStart = 0.02f, ParryWindowEnd = 0.27f },
    },
};

static CombatantDef EnemyDef(bool boss = false) => new()
{
    Name = boss ? "Boss" : "Enemy", Team = CombatTeam.Enemy, ModelId = 1501,
    MaxHp = boss ? 900 : 120, Attack = 30, Defense = 5, MoveSpeed = 170, Radius = 22, IsBoss = boss,
    NormalAttackWeight = 1f, RedAttackWeight = 0.3f, GoldAttackWeight = boss ? 0.2f : 0f,
    Moveset = new MovesetDef
    {
        Light1 = new ActionDef { Key = "enemy_normal", Windup = 0.5f, Active = 0.08f, Recovery = 0.45f, DamageMultiplier = 1f, QiDamage = 9f, Range = 62f, ArcDegrees = 110f },
        SpecialRed = new ActionDef { Key = "enemy_red", Windup = 0.7f, Active = 0.1f, Recovery = 0.5f, DamageMultiplier = 1.3f, QiDamage = 14f, Range = 70f, ArcDegrees = 120f, Grab = true, Telegraph = CombatTelegraph.Red },
        SpecialGold = new ActionDef { Key = "enemy_gold", Windup = 0.85f, Active = 0.1f, Recovery = 0.6f, DamageMultiplier = 1.6f, QiDamage = 22f, Range = 82f, ArcDegrees = 120f, Unblockable = true, Parryable = false, Telegraph = CombatTelegraph.Gold },
    },
};

static EncounterSetup Setup(bool boss = false)
{
    var setup = new EncounterSetup
    {
        ArenaCenter = Vector2.Zero, ArenaRadius = 460f, TeamId = 1, BattleId = 1, IsBoss = boss, Seed = 42,
    };
    setup.Spawns.Add(new CombatantSpawn { Def = PlayerDef(), Position = new Vector2(0, -50), Facing = new Vector2(0, 1) });
    setup.Spawns.Add(new CombatantSpawn { Def = EnemyDef(boss), Position = new Vector2(0, 20), Facing = new Vector2(0, -1) });
    return setup;
}

static CombatantDef TypedEnemy(bool red) => new()
{
    Name = red ? "RedEnemy" : "GoldEnemy", Team = CombatTeam.Enemy, ModelId = 1501,
    MaxHp = 300, Attack = 30, Defense = 5, MoveSpeed = 120, Radius = 22,
    NormalAttackWeight = 0f, RedAttackWeight = red ? 1f : 0f, GoldAttackWeight = red ? 0f : 1f,
    Moveset = new MovesetDef
    {
        Light1 = new ActionDef { Key = "fallback", Windup = 0.5f, Active = 0.08f, Recovery = 0.4f, DamageMultiplier = 0.5f, QiDamage = 5f, Range = 58f, ArcDegrees = 110f },
        SpecialRed = red ? new ActionDef
        {
            Key = "enemy_red", Windup = 0.55f, Active = 0.08f, Recovery = 0.45f, DamageMultiplier = 1.2f,
            QiDamage = 12f, Range = 62f, ArcDegrees = 120f, Grab = true, Parryable = true,
            Telegraph = CombatTelegraph.Red,
        } : null,
        SpecialGold = red ? null : new ActionDef
        {
            Key = "enemy_gold", Windup = 0.7f, Active = 0.08f, Recovery = 0.45f, DamageMultiplier = 1.5f,
            QiDamage = 16f, Range = 400f, ArcDegrees = 120f, Unblockable = true, Parryable = false,
            Telegraph = CombatTelegraph.Gold, BreakArmor = true,
        },
    },
};

static EncounterSetup TypedSetup(bool red)
{
    var setup = new EncounterSetup
    {
        ArenaCenter = Vector2.Zero, ArenaRadius = 460f, TeamId = 9, Seed = 11,
    };
    setup.Spawns.Add(new CombatantSpawn { Def = PlayerDef(), Position = new Vector2(0, -50), Facing = new Vector2(0, 1) });
    setup.Spawns.Add(new CombatantSpawn { Def = TypedEnemy(red), Position = new Vector2(0, 20), Facing = new Vector2(0, -1) });
    return setup;
}

static void Run(string name, Action test)
{
    try
    {
        test();
        Console.WriteLine($"[PASS] {name}");
    }
    catch (Exception error)
    {
        Console.WriteLine($"[FAIL] {name}: {error.Message}");
        Environment.ExitCode = 1;
    }
}

static void Assert(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}

Run("light combo damages and eventually wins", () =>
{
    var session = new CombatSession(Setup());
    var events = new List<CombatEvent>();
    Combatant enemy = session.Combatants[1];
    Combatant player = session.Combatants[0];
    for (int i = 0; i < 60 * 30 && !session.Finished; i++)
    {
        CombatInputFrame input = default;
        if (i % 18 == 0) input.LightPressed = true;
        // Keep close to the enemy.
        Vector2 delta = enemy.Position - player.Position;
        if (delta.Length() > 55f) input.Move = Vector2.Normalize(delta);
        events.Clear();
        session.Tick(1f / 60f, input, events);
    }
    Assert(session.Finished && session.PlayerWon, "player should win auto-attack test");
    Assert(session.GetResult().EnemiesDefeated == 1, "one enemy defeated");
});

Run("parry negates damage and staggers attacker", () =>
{
    var session = new CombatSession(Setup());
    var events = new List<CombatEvent>();
    Combatant player = session.Combatants[0];
    Combatant enemy = session.Combatants[1];
    bool parried = false;
    float enemyQiBefore = enemy.Qi;
    // Wait until enemy starts an attack, then parry just before windup ends.
    for (int i = 0; i < 60 * 6 && !parried; i++)
    {
        CombatInputFrame input = default;
        if (enemy.State == CombatActionState.Attack && enemy.CurrentActionElapsed() is float e)
        {
            float windup = enemy.CurrentAction!.Windup;
            if (e > windup - 0.1f && e < windup + 0.05f) input.ParryPressed = true;
        }
        events.Clear();
        session.Tick(1f / 60f, input, events);
        parried = events.Any(x => x.Type == CombatEventType.Parried);
    }
    Assert(parried, "parry event should fire");
    Assert(enemy.Qi < enemyQiBefore, "parry reduces attacker Qi");
    Assert(player.Hp == player.MaxHp, "parry prevents damage");
});

Run("guard reduces damage and drains stamina", () =>
{
    var session = new CombatSession(Setup());
    var events = new List<CombatEvent>();
    Combatant player = session.Combatants[0];
    float hpBefore = player.Hp;
    bool guarded = false;
    for (int i = 0; i < 60 * 6 && !guarded; i++)
    {
        CombatInputFrame input = new() { GuardHeld = true };
        events.Clear();
        session.Tick(1f / 60f, input, events);
        guarded = events.Any(x => x.Type == CombatEventType.Guarded);
    }
    Assert(guarded, "guard event should fire");
    Assert(player.Hp < hpBefore && player.Hp > hpBefore - 25f, "guarded damage should be small");
    Assert(player.Stamina < 100f, "guard drains stamina");
});

Run("stagger into execution", () =>
{
    var session = new CombatSession(Setup());
    var events = new List<CombatEvent>();
    Combatant player = session.Combatants[0];
    Combatant enemy = session.Combatants[1];
    enemy.Qi = 10f;
    bool stagger = false, executed = false;
    for (int i = 0; i < 60 * 8 && !executed; i++)
    {
        CombatInputFrame input = default;
        if (!stagger)
        {
            Vector2 delta = enemy.Position - player.Position;
            if (delta.Length() > 55f) input.Move = Vector2.Normalize(delta);
            if (i % 15 == 0) input.LightPressed = true;
        }
        else input.UltimatePressed = true;
        events.Clear();
        session.Tick(1f / 60f, input, events);
        if (events.Any(x => x.Type == CombatEventType.QiBroken)) { stagger = true; }
        if (events.Any(x => x.Type == CombatEventType.Executed)) executed = true;
    }
    Assert(stagger, "enemy should reach 气竭");
    Assert(executed, "execution should trigger on staggered enemy");
});

Run("enemy AI runs and player can lose", () =>
{
    var session = new CombatSession(Setup(true));
    var events = new List<CombatEvent>();
    for (int i = 0; i < 60 * 60 && !session.Finished; i++)
    {
        events.Clear();
        session.Tick(1f / 60f, default, events);
    }
    Assert(session.Finished, "session should finish when player stands still");
    Assert(!session.PlayerWon, "idle player should lose to boss");
});

Run("small roamer can disengage by distance, boss cannot", () =>
{
    EncounterSetup Make(bool allow) {
        var setup = new EncounterSetup
        {
            ArenaCenter = Vector2.Zero, ArenaRadius = allow ? 760f : 460f,
            AllowEscape = allow, EscapeRadius = 120f, TeamId = 7, Seed = 7,
        };
        setup.Spawns.Add(new CombatantSpawn { Def = PlayerDef(), Position = Vector2.Zero, Facing = new Vector2(1, 0) });
        setup.Spawns.Add(new CombatantSpawn { Def = EnemyDef(allow == false), Position = new Vector2(900, 0), Facing = new Vector2(-1, 0) });
        return setup;
    }
    var roamer = new CombatSession(Make(true));
    var events = new List<CombatEvent>();
    for (int i = 0; i < 60 * 3 && !roamer.Finished; i++)
    {
        events.Clear();
        roamer.Tick(1f / 60f, new CombatInputFrame { Move = new Vector2(1, 0) }, events);
    }
    Assert(roamer.Finished && roamer.Escaped && !roamer.PlayerWon, "small roamer fight should escape by distance");
    Assert(events.Any(x => x.Type == CombatEventType.EncounterEnded && x.Text == "脱离战斗") || roamer.GetResult().Escaped, "escape result set");

    var boss = new CombatSession(Make(false));
    events.Clear();
    for (int i = 0; i < 60 * 3 && !boss.Finished; i++)
    {
        events.Clear();
        boss.Tick(1f / 60f, new CombatInputFrame { Move = new Vector2(1, 0) }, events);
    }
    Assert(!boss.Finished || !boss.Escaped, "boss fight cannot be escaped");
});

Run("walkable resolver bounds combat movement", () =>
{
    var setup = Setup();
    setup.Spawns[1].Position = new Vector2(400, 200);
    setup.MoveResolver = (from, to) =>
    {
        var next = to;
        if (next.X > 50f) next.X = 50f;
        return next;
    };
    var session = new CombatSession(setup);
    var events = new List<CombatEvent>();
    for (int i = 0; i < 120; i++)
    {
        events.Clear();
        session.Tick(1f / 60f, new CombatInputFrame { Move = new Vector2(1, 0) }, events);
    }
    Assert(session.Combatants[0].Position.X <= 50.01f,
        $"movement resolver should stop player at walkable edge, got {session.Combatants[0].Position.X}");
});

Run("crowding AI does not shove controlled player", () =>
{
    var setup = new EncounterSetup { ArenaCenter = Vector2.Zero, ArenaRadius = 460f, TeamId = 2, Seed = 3 };
    setup.Spawns.Add(new CombatantSpawn { Def = PlayerDef(), Position = Vector2.Zero });
    setup.Spawns.Add(new CombatantSpawn { Def = EnemyDef(), Position = new Vector2(0, 5) });
    setup.Spawns.Add(new CombatantSpawn { Def = EnemyDef(), Position = new Vector2(5, 0) });
    var session = new CombatSession(setup);
    var events = new List<CombatEvent>();
    Vector2 start = session.Combatants[0].Position;
    for (int i = 0; i < 30; i++)
    {
        events.Clear();
        session.Tick(1f / 60f, default, events);
    }
    Assert(Vector2.Distance(session.Combatants[0].Position, start) < 0.01f,
        "crowding enemies should not push the controlled hero");
});

Run("red attack: parry succeeds, guard fails", () =>
{
    var session = new CombatSession(TypedSetup(true));
    var events = new List<CombatEvent>();
    Combatant player = session.Combatants[0];
    Combatant enemy = session.Combatants[1];
    bool parried = false;
    for (int i = 0; i < 60 * 6 && !parried; i++)
    {
        CombatInputFrame input = default;
        if (enemy.State == CombatActionState.Attack && enemy.CurrentAction != null)
        {
            float windup = enemy.CurrentAction.Windup;
            if (enemy.ActionElapsed > windup - 0.10f && enemy.ActionElapsed < windup + 0.05f)
                input.ParryPressed = true;
        }
        events.Clear();
        session.Tick(1f / 60f, input, events);
        parried = events.Any(x => x.Type == CombatEventType.Parried);
    }
    Assert(parried && player.Hp == player.MaxHp, "red attack should be parryable");

    var guardSession = new CombatSession(TypedSetup(true));
    events.Clear();
    Combatant guardPlayer = guardSession.Combatants[0];
    bool guarded = false, damaged = false;
    for (int i = 0; i < 60 * 4 && !damaged; i++)
    {
        events.Clear();
        guardSession.Tick(1f / 60f, new CombatInputFrame { GuardHeld = true }, events);
        guarded |= events.Any(x => x.Type == CombatEventType.Guarded);
        damaged = events.Any(x => x.Type == CombatEventType.Damage && x.TargetId == guardPlayer.Id);
    }
    Assert(damaged && !guarded && guardPlayer.Hp < guardPlayer.MaxHp, "red attack should bypass guard");
});

Run("yellow attack: parry fails, full-dodge succeeds", () =>
{
    var parrySession = new CombatSession(TypedSetup(false));
    var events = new List<CombatEvent>();
    Combatant p1 = parrySession.Combatants[0];
    Combatant e1 = parrySession.Combatants[1];
    bool parried = false, p1Damaged = false;
    for (int i = 0; i < 60 * 5 && !p1Damaged; i++)
    {
        CombatInputFrame input = default;
        if (e1.State == CombatActionState.Attack && e1.CurrentAction != null)
        {
            float windup = e1.CurrentAction.Windup;
            if (e1.ActionElapsed > windup - 0.10f && e1.ActionElapsed < windup + 0.05f)
                input.ParryPressed = true;
        }
        events.Clear();
        parrySession.Tick(1f / 60f, input, events);
        parried |= events.Any(x => x.Type == CombatEventType.Parried);
        p1Damaged |= events.Any(x => x.Type == CombatEventType.Damage && x.TargetId == p1.Id);
    }
    Assert(!parried && p1Damaged && p1.Hp < p1.MaxHp, "yellow attack should NOT be parryable");

    var dodgeSession = new CombatSession(TypedSetup(false));
    events.Clear();
    Combatant p2 = dodgeSession.Combatants[0];
    Combatant e2 = dodgeSession.Combatants[1];
    bool dodged = false, usedDodge = false;
    for (int i = 0; i < 60 * 5 && !dodged; i++)
    {
        CombatInputFrame input = default;
        if (!usedDodge && e2.State == CombatActionState.Attack && e2.CurrentAction != null)
        {
            float windup = e2.CurrentAction.Windup;
            // Press early (0.32-0.40s before hit): full-dodge i-frames must cover it.
            if (e2.ActionElapsed > windup - 0.40f && e2.ActionElapsed < windup - 0.32f)
            {
                input.DodgePressed = true;
                usedDodge = true;
            }
        }
        events.Clear();
        dodgeSession.Tick(1f / 60f, input, events);
        dodged |= events.Any(x => x.Type == CombatEventType.Dodged && x.ActorId == p2.Id);
    }
    Assert(dodged && p2.Hp == p2.MaxHp, "full dodge i-frames should avoid yellow attack");
});

Console.WriteLine("smoke tests done");

static class Ext
{
    public static float? CurrentActionElapsed(this Combatant c) => c.CurrentAction != null ? c.ActionElapsed : null;
}
