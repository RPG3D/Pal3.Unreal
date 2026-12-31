using System.Numerics;
using Pal5.Core.Formats;
using Pal5.Core.Game;

namespace Pal5.Runtime;

public enum BattleAction { None, Attack, Skill, Dodge, Parry }
public enum BattlePhase { Idle, Run, Slash, Combo, Skill, Dodge, Parry, White, Red, Yellow, Hit, Broken, Dead }
public enum BattleEvent { None, Swing, Skill, Dodge, Parry, Evaded, Deflected, Hit, Hurt, Won, Lost, Relay, Exhausted, Whiff, Escaped }
public enum DefenseMiss { None, Early, Late, Unparryable }
public readonly record struct BattleInput(Vector2 Axis, BattleAction Action = BattleAction.None)
{
    // A render frame may deliver touch, keyboard and RC together, or there
    // may be more than one input frame before the next fixed step.
    public static BattleAction Prefer(BattleAction pending, BattleAction next) => next switch
    {
        BattleAction.Dodge or BattleAction.Parry => next,
        BattleAction.Skill when pending is not (BattleAction.Dodge or BattleAction.Parry) => next,
        _ => pending == BattleAction.None ? next : pending
    };
}

// Actors here are detached from the Lua cast. A fight never moves the saved
// party, changes an NPC handle, or fires a map trigger while dodging.
public sealed class BattleFighter
{
    public Pal5PlayerState Pose { get; }
    public string Name { get; }
    public BattleSkill Skill { get; }
    public string SkillName => Skill.Name;
    public BattleSkill? ActiveAttack { get; private set; }
    internal BattleAbilitySystem Abilities { get; }
    public int Health => Abilities.Attributes.Health;
    public int MaxHealth => Abilities.Attributes.MaxHealth;
    public bool IsBoss { get; init; }
    public bool Enraged => IsBoss && !Dead && Health * 2 <= MaxHealth;
    public float Radius { get; }
    public Vector2 Point => new(Pose.Position.X, Pose.Position.Z);
    public BattlePhase Phase { get; private set; }
    public bool Windup => !Impacted && ActiveAttack is { EnemyAttack: true };
    public float Time { get; private set; }
    public float Duration { get; private set; }
    public float Impact => ActiveAttack is { } a ? a.Impact + a.ExtraWindup : 0;
    public float Warning => Windup ? Math.Clamp(ActiveAttack!.AnimationTime(Time) / ActiveAttack.Impact, 0, 1) : 0;
    public bool DefenseWindow => Warning is >= BattleSkill.WindowStart and <= BattleSkill.WindowEnd;
    public bool Free => Phase is BattlePhase.Idle or BattlePhase.Run;
    public bool Dead => Health == 0;
    public bool HitByLastStrike { get; internal set; }
    internal bool Impacted { get; private set; }
    private readonly Pal5RoleIndex _index;
    private readonly int[] _clips;

    internal BattleFighter(Pal5RoleIndex index, int model, string name, Vector3 scale, int hp, float radius,
        BattleSkill? skill = null)
    {
        _index = index;
        Pose = new Pal5PlayerState { ModelId = model, Scale = scale };
        Name = name;
        Skill = skill ?? BattleSkill.Whirlwind;
        Abilities = new(hp);
        Radius = radius;
        _clips = ResolveClips(index, model, Skill);
        Set(BattlePhase.Idle);
    }

    // The field renderer prepares a shared skin before a battle exists.
    // Use the same per-model clip choices and fallbacks for both.
    public static int[] ResolveClips(Pal5RoleIndex index, int model, BattleSkill skill)
    {
        var clips = new int[Enum.GetValues(typeof(BattlePhase)).Length];
        int Pick(params int[] ids)
        {
            foreach (int id in ids)
                if (index.Animation((uint)model, id) != null) return id;
            return clips[0];
        }
        clips[0] = Pick(1, 2, 101, 200, 0);
        clips[(int)BattlePhase.Run] = Pick(202, 201, 3, 4);
        clips[(int)BattlePhase.Slash] = Pick(5, 105, 10);
        clips[(int)BattlePhase.Combo] = Pick(6, 106, 5);
        clips[(int)BattlePhase.Skill] = Pick(skill.Clip, 10, 110, 15, 5);
        clips[(int)BattlePhase.Dodge] = Pick(14, 3, 201);
        clips[(int)BattlePhase.Parry] = Pick(13, 113, 2);
        clips[(int)BattlePhase.White] = Pick(5, 105, 6);
        clips[(int)BattlePhase.Red] = Pick(6, 106, 5, 105);
        clips[(int)BattlePhase.Yellow] = Pick(15, 115, 6, 5);
        clips[(int)BattlePhase.Hit] = Pick(11, 111, 152);
        clips[(int)BattlePhase.Broken] = Pick(25, 11, 111);
        clips[(int)BattlePhase.Dead] = Pick(28, 128, 25, 11);
        return clips;
    }

    internal void Use(BattleSkill attack)
    {
        Set(attack.Phase, attack.Duration + attack.ExtraWindup);
        ActiveAttack = attack;
    }

    internal void Set(BattlePhase phase, float duration = 0)
    {
        if (phase == Phase && Free && Pose.Animation >= 0) return;
        Phase = phase;
        Time = 0;
        Duration = duration;
        ActiveAttack = null;
        Impacted = false;
        Pose.Animation = _clips[(int)phase];
        Pose.AnimationTime = _index.Animation((uint)Pose.ModelId, Pose.Animation)?.Start ?? 0;
    }

    internal bool Advance(float dt)
    {
        Time += dt;
        if (_index.Animation((uint)Pose.ModelId, Pose.Animation) is { } clip && clip.End > clip.Start)
        {
            float span = clip.End - clip.Start;
            float progress = ActiveAttack is { } a ? a.AnimationTime(Time) / a.Duration : Free ? 0 : Time / Duration;
            Pose.AnimationTime = clip.Start + (Free ? Time * clip.Speed % span : Math.Min(progress, .999f) * span);
        }
        if (Dead) return false;
        if (Impact > 0 && !Impacted && Time >= Impact)
        {
            Impacted = true;
            return true;
        }
        if (!Free && Time >= Duration) Set(BattlePhase.Idle);
        return false;
    }
}

// Timings and HP are tuned for real-time encounters, not the turn-based formulas.
// Only one monster commits at once, so the displayed warning always identifies
// the next impact, even in the five-monkey encounter.
public sealed class Pal5Battle
{
    public Pal5Team Team { get; }
    public bool Practice { get; }
    private readonly List<BattleFighter> _party = [];
    private readonly Dictionary<int, Pal5PlayerState> _poses = new();
    private int _active;
    public BattleFighter Hero => _party[_active];
    public int Reserves => _party.Count - _active - 1;
    public IReadOnlyList<BattleFighter> Enemies { get; }
    public IReadOnlyDictionary<int, Pal5PlayerState> Poses => _poses;
    public BattleFighter Target { get; private set; }
    public BattleFighter? Threat => _attacker is { Windup: true } ? _attacker : null;
    public Vector2 Forward { get; private set; }
    private readonly BattleEffects _enemyCooldowns = new();
    public float SkillCooldown => Hero.Abilities.Effects[BattleEffect.SkillCooldown];
    public float RedCooldown => _enemyCooldowns[BattleEffect.RedCooldown];
    public float YellowCooldown => _enemyCooldowns[BattleEffect.YellowCooldown];
    public bool SkillRefreshed => Hero.Phase == BattlePhase.Skill && Hero.Abilities.Refreshed;
    public bool BossRefreshed => Threat?.Abilities.Refreshed == true;
    public const int MaxStamina = BattleAttributes.MaxStamina, DodgeCost = BattleAbilitySystem.DodgeCost;
    public int Stamina => Hero.Abilities.Attributes.Stamina;
    public float ParryCooldown => Hero.Abilities.Effects[BattleEffect.ParryLock];
    public bool CanParry => ParryCooldown == 0 && !(Defense == BattleAction.Parry && Threat != null);
    public bool Won { get; private set; }
    public bool Escaped { get; private set; }
    public Pal5NpcState? FieldMonster { get; }
    public bool CanEscape => !Team.Boss && (Practice || (FieldMonster != null ? Team.AllowsFieldEscape : Team.AllowsEscape));
    public const float ArenaRadius = 640, ChaseRadius = 280, EscapeDistance = 220;
    public float DistanceFromStart => Vector2.Distance(Hero.Point, Center);
    private Vector2 Center => new(_origin.X, _origin.Z);
    private float _away;
    public bool Defeated => Hero.Dead && Reserves == 0;
    public bool Over => Defeated || Won || Escaped;
    public bool CanAct => !Hero.Dead && !Over;
    public bool CanPursue => CanAct && Hero.Abilities.Effects.Has(BattleEffect.Pursuit) && (Hero.Free || Hero.Phase == BattlePhase.Dodge);
    public float EndTime { get; private set; }
    public int Remaining { get; private set; }
    public BattleEvent Feedback { get; private set; }
    public int Amount { get; private set; }
    public float FeedbackTime { get; private set; }
    public int Revision { get; private set; }
    public BattleAction Defense { get; private set; }
    public DefenseMiss Miss { get; private set; }
    public int DamageTaken { get; private set; }
    public float DamageAge { get; private set; }
    private readonly Pal5Scene _scene;
    private readonly Vector3 _origin;
    private readonly Vector2 _initialForward;
    private BattleFighter? _attacker;
    private float _delay, _buffer, _accumulator;
    private Vector2 _approachStart;
    private float _approachTime;
    private int _turn;
    private int _sequence;
    private Random _attackRandom = Pal.Compat.MathUtil.SharedRandom;
    private Random _cooldownRandom = Pal.Compat.MathUtil.SharedRandom;
    private Vector2 _roll;
    private bool _pursuing;
    private BattleAction _queued;
    private const float Step = 1f / 60;
    private float SpawnDistance => Team.Boss ? 148 : 118;

    private Pal5Battle(Pal5ScriptContext context, Pal5Team team, Pal5PlayerState player,
        List<BattleFighter> enemies, BossBalance balance, bool practice, Pal5NpcState? fieldMonster, Pal5FollowCamera? camera)
    {
        _scene = context.Scene!;
        Team = team;
        Practice = practice;
        FieldMonster = fieldMonster;
        var index = context.Data.RoleIndex;
        // Lua hides the entire party during some encounters. Membership, not
        // visibility or the staged NPC cast, decides who may take over.
        int leader = context.MainPlayerId;
        var party = context.Players.Where(p => p.Key == leader ||
            (BitOperations.IsPow2(p.Key) && index.Find((uint)p.Value.ModelId) != null))
            .OrderBy(p => p.Key == leader ? 0 : p.Key).ToArray();
        int memberLife = balance.MemberLife(party.Length);
        foreach (var (slot, member) in party)
        {
            var role = context.Data.Config.PartyMember(slot);
            string name = role is { Name.Length: > 0 } ? role.Name : "主角";
            bool yurou = context.Data.Profile == Pal5Profile.Original && slot == 2;
            var ally = new BattleFighter(index, member.ModelId, name, member.Scale, memberLife, 12,
                yurou ? BattleSkill.SpiritSpin : BattleSkill.Whirlwind);
            if (yurou && role != null) ally.Pose.AttachItem('1', role.WeaponModel);
            _party.Add(ally);
        }
        Enemies = enemies;
        Target = enemies[0];
        for (int i = 0; i < enemies.Count; ++i) _poses.Add(i + 1, enemies[i].Pose);
        var staged = !practice && !player.Visible ? StagedStart(context, player) : null;
        if (staged.HasValue) (_origin, _initialForward) = staged.Value;
        else
        {
            var origin = player.Position;
            origin.Y = _scene.ActorHeightAt(origin.X, origin.Z);
            var toward = fieldMonster == null ? player.Facing :
                new Vector2(fieldMonster.Position.X - origin.X, fieldMonster.Position.Z - origin.Z);
            (_origin, _initialForward) = FindArena(origin, Direction(toward, Vector2.UnitY), camera);
        }
        Reset();
    }

    private (Vector3 Origin, Vector2 Facing)? StagedStart(Pal5ScriptContext context, Pal5PlayerState player)
    {
        // During a cutscene Lua may hide the party at the trigger and stage a
        // separate lead actor beside the enemy. Never move the saved party.
        Pal5NpcState? lead = null;
        foreach (var npc in context.Npcs.Values)
        {
            if (!npc.Visible || npc.Appear == 2 || npc.ModelId != player.ModelId) continue;
            if (lead != null) return null;
            lead = npc;
        }
        if (lead == null) return null;

        // A matching opponent confirms the confrontation and its direction.
        // Their scripted pose can be outside the walk grid or mid-charge.
        Pal5NpcState? opponent = null;
        float nearest = 320 * 320;
        foreach (var npc in context.Npcs.Values)
        {
            if (npc == lead || npc.Roamer != null || !npc.Visible || npc.Appear == 2 ||
                !Enemies.Any(e => e.Pose.ModelId == npc.ModelId)) continue;
            float distance = Vector3.DistanceSquared(lead.Position, npc.Position);
            if (distance < nearest) (opponent, nearest) = (npc, distance);
        }
        if (opponent == null) return null;

        var delta = opponent.Position - lead.Position;
        var facing = Direction(new(delta.X, delta.Z), Direction(lead.Facing, Vector2.UnitY));
        var start = lead.Position;
        // At low frame rates a dash can end one or more cells beyond the
        // walk boundary. Retrace the approach before applying collision.
        if (_scene.WalkGrid is { } grid)
        {
            for (float back = 0; !grid.Allows(new(start.X, start.Z)); back += 4)
            {
                if (back >= SpawnDistance) return null;
                start -= new Vector3(facing.X, 0, facing.Y) * 4;
            }
        }
        start.Y = _scene.ActorHeightAt(start.X, start.Z);
        // Leave space for both fighters even when the monster was posed
        // against a cliff. Use the same collision path as normal movement.
        float room = SpawnDistance + Enemies.Max(e => e.Radius);
        var ahead = _scene.MoveAndSlide(start, facing * room) - start;
        float clearance = Math.Max(0, Vector2.Dot(new(ahead.X, ahead.Z), facing));
        return (_scene.MoveAndSlide(start, -facing * Math.Max(0, room - clearance)), facing);
    }

    // A script can leave the party facing a cliff. Prefer a line with room
    // both for the approach and for the camera behind the player.
    private (Vector3, Vector2) FindArena(Vector3 origin, Vector2 preferred, Pal5FollowCamera? camera)
    {
        float best = float.MinValue;
        float clearance = 1;
        var start = origin;
        var axis = preferred;
        void Consider(Vector3 point, Vector2 v)
        {
            float Open(float distance)
            {
                Vector3 travel = _scene.MoveAndSlide(point, v * distance) - point;
                return Vector2.Dot(new(travel.X, travel.Z), v) * MathF.Sign(distance) - Math.Abs(travel.Y) * .5f;
            }
            float score = Open(135) + Open(-124) + 18 * Vector2.Dot(preferred, v) - Vector3.Distance(point, origin);
            float arm = 1;
            if (camera != null && FieldMonster != null)
            {
                var enemy = _scene.MoveAndSlide(point, v * SpawnDistance);
                var (eye, look) = CameraPose(point, enemy, v);
                arm = camera.Clearance(point, eye, look, _scene);
                score -= 220 * (1 - arm);
                score -= 140 * (1 - camera.Clearance(enemy, eye, look, _scene));
            }
            if (score > best) (best, start, axis, clearance) = (score, point, v, arm);
        }
        for (int i = 0; i < 12; ++i)
            Consider(origin, Vector2.Transform(preferred, Matrix3x2.CreateRotation(i * MathF.PI / 6)));
        // Directly under a canopy even a full rotation may leave the camera
        // inside leaves. Try nearby walkable ground for the detached duel only.
        if (clearance < .5f)
        {
            for (int i = 0; i < 8; ++i)
            {
                var v = Vector2.Transform(preferred, Matrix3x2.CreateRotation(i * MathF.PI / 4));
                var point = _scene.MoveAndSlide(origin, v * 85);
                if (Math.Abs(point.Y - origin.Y) > 30 || Vector3.DistanceSquared(point, origin) < 25 * 25) continue;
                var side = new Vector2(-v.Y, v.X);
                Consider(point, side);
                Consider(point, -side);
            }
        }
        return (start, axis);
    }

    public (Vector3 Eye, Vector3 Look) CameraPose() => CameraPose(Hero.Pose.Position, Target.Pose.Position, Forward);

    private (Vector3 Eye, Vector3 Look) CameraPose(Vector3 hero, Vector3 enemy, Vector2 forward)
    {
        var dir = new Vector3(forward.X, 0, forward.Y);
        bool duel = Enemies.Count == 1;
        var side = new Vector3(-dir.Z, 0, dir.X);
        var look = hero + dir * 39 + Vector3.UnitY * (duel ? 47 : 28);
        look.Y += Math.Clamp((enemy.Y - hero.Y) * .4f, -24, 24);
        var eye = hero - dir * (duel ? 178 : 183) + side * (duel ? 90 : 0)
            + Vector3.UnitY * (duel ? 126 : 148);
        eye.Y = Math.Max(eye.Y, _scene.HeightAt(eye.X, eye.Z) + 24);
        return (eye, look);
    }

    internal static Pal5Battle? Create(Pal5ScriptContext context, Pal5Team team, bool practice,
        Pal5NpcState? fieldMonster = null, Pal5FollowCamera? camera = null)
    {
        if (context.Scene == null || !context.Players.TryGetValue(context.MainPlayerId, out var player) ||
            player.ModelId <= 0 || team.Members.Length == 0) return null;
        List<BattleFighter> enemies = [];
        var balance = team.Boss
            ? BossBalance.From(team.Members.Select(id => context.Data.Config.Enemy(id)?.Hp ?? 0).ToArray())
            : default;
        foreach (int id in team.Members)
        {
            if (context.Data.Config.Enemy(id) is not { } row ||
                context.Data.RoleIndex.Find((uint)row.ModelId) == null) return null;
            int bossLife = balance.Life(row.Hp);
            int hp = bossLife > 0 ? bossLife : Math.Clamp((int)(MathF.Sqrt(Math.Max(1, row.Hp)) * 8), 66, team.Boss ? 720 : 240);
            float radius = Math.Clamp(row.Scale.X * (team.Boss && team.Members.Length == 1 ? 16 : 9), 12, 42);
            enemies.Add(new(context.Data.RoleIndex, row.ModelId, row.Name, row.Scale, hp, radius) { IsBoss = bossLife > 0 });
        }
        return new(context, team, player, enemies, balance, practice, fieldMonster, camera);
    }

    public void Reset() => Reset(null);

    // A seed lets the CLI replay the same fight at different frame rates.
    public void Reset(int? seed)
    {
        foreach (var ally in _party) ally.Abilities.Reset();
        Forward = _initialForward;
        EnterHero(0, _origin, Forward);
        Remaining = Enemies.Count;
        for (int i = 0; i < Remaining; i++)
        {
            var e = Enemies[i];
            e.Abilities.Reset();
            e.HitByLastStrike = false;
            e.Set(BattlePhase.Idle);
            e.Pose.Visible = true;
            // Fan out on reachable ground; do not teleport through a wall.
            float angle = (i - (Remaining - 1) * .5f) * .46f;
            Vector2 ray = Vector2.Transform(Forward, Matrix3x2.CreateRotation(angle));
            Vector3 best = _origin;
            float score = -1;
            for (int k = 0; k < 12; k++)
            {
                float offset = (k % 2 == 0 ? 1 : -1) * ((k + 1) / 2) * MathF.PI / 6;
                var delta = Vector2.Transform(ray, Matrix3x2.CreateRotation(offset)) * SpawnDistance;
                Vector3 p = _scene.MoveAndSlide(_origin, delta);
                float gap = Vector3.Distance(p, _origin);
                for (int j = 0; j < i; j++) gap = Math.Min(gap, 3 * Vector3.Distance(p, Enemies[j].Pose.Position));
                if (gap > score) (score, best) = (gap, p);
                if (score > 100) break;
            }
            e.Pose.Position = best;
            e.Pose.Facing = Direction(Hero.Point - e.Point, -Forward);
        }
        Target = Enemies[Enemies.Count / 2];
        Hero.Pose.Facing = Direction(Target.Point - Hero.Point, Forward);
        _turn = Enemies.Count / 2;
        _attackRandom = seed.HasValue ? new Random(seed.Value) : Pal.Compat.MathUtil.SharedRandom;
        _cooldownRandom = seed.HasValue ? new Random(seed.Value ^ 0x5A17) : Pal.Compat.MathUtil.SharedRandom;
        _enemyCooldowns.Clear();
        _sequence = 0;
        _accumulator = EndTime = 0;
        Won = Escaped = false;
        Signal(BattleEvent.None);
    }

    private void EnterHero(int index, Vector3 position, Vector2 facing)
    {
        _active = index;
        _poses[0] = Hero.Pose;
        Hero.Pose.Position = position;
        Hero.Pose.Facing = facing;
        Hero.Set(BattlePhase.Idle);
        _queued = BattleAction.None;
        Defense = BattleAction.None;
        Miss = DefenseMiss.None;
        DamageTaken = 0;
        _attacker = null;
        _delay = .85f;
        _away = _buffer = 0;
        _pursuing = false;
    }

    public void Tick(float dt, BattleInput input)
    {
        if (!float.IsFinite(dt) || dt <= 0) return;
        var action = BattleInput.Prefer(_queued, input.Action);
        if (CanAct && action != _queued)
        {
            _queued = action;
            _buffer = CanPursue && action is (BattleAction.Attack or BattleAction.Skill) ? .32f : .18f;
        }
        _accumulator += Math.Min(dt, .25f);
        while (_accumulator >= Step)
        {
            _accumulator -= Step;
            Simulate(input.Axis);
        }
    }

    private void Simulate(Vector2 axis)
    {
        FeedbackTime += Step;
        DamageAge += Step;
        if (Hero.Dead && !Defeated)
        {
            Hero.Advance(Step);
            if (Hero.Time >= Hero.Duration)
            {
                EnterHero(_active + 1, Hero.Pose.Position, Direction(Target.Point - Hero.Point, Forward));
                Signal(BattleEvent.Relay);
            }
            return;
        }
        if (Over)
        {
            EndTime += Step;
            // Finish the winning pose and its effects without resolving any
            // more impacts, movement, inputs or ability timers.
            Hero.Advance(Step);
            foreach (var e in Enemies) if (e.Dead) e.Advance(Step);
            return;
        }
        Hero.Abilities.Advance(Step);
        _enemyCooldowns.Advance(Step);
        foreach (var enemy in Enemies) enemy.Abilities.Advance(Step);
        Target = _attacker is { Dead: false } ? _attacker : Nearest();
        var dir = Direction(Target.Point - Hero.Point, Forward);
        float angle = MathF.Atan2(Forward.X * dir.Y - Forward.Y * dir.X, Vector2.Dot(Forward, dir));
        Forward = Vector2.Transform(Forward, Matrix3x2.CreateRotation(Math.Clamp(angle, -Step * 3, Step * 3)));
        if (axis.LengthSquared() > 1) axis = Vector2.Normalize(axis);
        var move = new Vector2(-Forward.Y, Forward.X) * axis.X + Forward * axis.Y;
        // Defense commits before Advance can cross the impact frame. Set
        // clears the pending attack, but never rolls back an earlier Strike.
        HandleInput(move);
        if (Hero.Phase == BattlePhase.Dodge && Hero.Time < .32f)
            Move(Hero, _roll * (245 * Step));
        else if (Hero.Free)
        {
            Hero.Set(move.LengthSquared() > .01f ? BattlePhase.Run : BattlePhase.Idle);
            Hero.Pose.Facing = Direction(move, dir);
            Move(Hero, move * (134 * Step));
        }
        else if (!Hero.Impacted && Hero.ActiveAttack is { Area: not BattleArea.All })
        {
            float distance = Vector2.Distance(Target.Point, Hero.Point) - Target.Radius - Hero.Radius;
            if (distance > 6) Move(Hero, Hero.Pose.Facing * Math.Min(distance - 6, (_pursuing ? 340 : 174) * Step));
        }
        if (Hero.Advance(Step)) Strike();
        if (Won) return;
        EnemyTurn();
        foreach (var e in Enemies)
        {
            if (e.Advance(Step) && !Hero.Dead) Impact(e);
            if (e.Dead && e.Time > .9f) e.Pose.Visible = false;
        }
        Separate();
        if (CanEscape && !Hero.Dead) CheckRetreat();
    }

    private void CheckRetreat()
    {
        // A monster at the leash cannot initiate a strike past this radius.
        // Don't leave a band where ranged attacks are safe indefinitely.
        float fromStart = Vector2.DistanceSquared(Hero.Point, Center);
        foreach (var enemy in Enemies)
        {
            if (enemy.Dead) continue;
            float limit = ChaseRadius + AttackDistance(enemy);
            if (enemy.Windup || (fromStart <= limit * limit &&
                Vector2.DistanceSquared(Hero.Point, enemy.Point) <= EscapeDistance * EscapeDistance))
            {
                _away = 0;
                return;
            }
        }
        _away += Step;
        if (_away < .5f) return;
        Escaped = true;
        _attacker = null;
        Hero.Set(BattlePhase.Idle);
        Signal(BattleEvent.Escaped);
    }

    private void HandleInput(Vector2 move)
    {
        if (_queued == BattleAction.None) return;
        if ((_buffer -= Step) < 0) { _queued = BattleAction.None; return; }
        // Only attacks may wait in the buffer. A defensive tap is judged at
        // the displayed progress before advancing the next fixed step.
        var action = _queued;
        if (action is BattleAction.Dodge or BattleAction.Parry) _queued = BattleAction.None;
        // A timed dodge can flow into an attack as soon as the roll stops moving.
        bool canAttack = Hero.Free || (CanPursue && Hero.Time >= .32f);
        bool canDefend = Hero.Free || Hero.ActiveAttack != null;
        if (!canDefend && action is (BattleAction.Dodge or BattleAction.Parry)) return;
        var toTarget = Direction(Target.Point - Hero.Point, Forward);
        if (action == BattleAction.Dodge)
        {
            if (!Hero.Abilities.TryCommit(BattlePhase.Dodge, _cooldownRandom))
            {
                Signal(BattleEvent.Exhausted);
                return;
            }
            CommitDefense(action);
            _roll = Direction(move, -toTarget);
            Hero.Pose.Facing = -_roll;
            Hero.Set(BattlePhase.Dodge, .50f);
            Signal(BattleEvent.Dodge);
        }
        else if (action == BattleAction.Parry && CanParry && Hero.Abilities.TryCommit(BattlePhase.Parry, _cooldownRandom))
        {
            // A whiff starts the penalty now. A committed parry resolves at impact.
            bool committed = CommitDefense(action);
            if (!committed) Hero.Abilities.MissParry();
            Hero.Pose.Facing = toTarget;
            Hero.Set(BattlePhase.Parry, .46f);
            Signal(committed ? BattleEvent.Parry : BattleEvent.Whiff);
        }
        else if (canAttack && action is (BattleAction.Attack or BattleAction.Skill))
        {
            var attack = action == BattleAction.Skill ? Hero.Skill : Hero.Abilities.BasicAttack;
            bool pursuit = CanPursue;
            if (!Hero.Abilities.TryCommit(attack.Phase, _cooldownRandom)) return;
            _pursuing = pursuit;
            Hero.Pose.Facing = toTarget;
            Hero.Use(attack);
            Signal(action == BattleAction.Skill ? BattleEvent.Skill : BattleEvent.Swing);
        }
        else return;
        _queued = BattleAction.None;
    }

    private void Strike()
    {
        var attack = Hero.ActiveAttack!;
        int sum = 0;
        foreach (var e in Enemies)
        {
            e.HitByLastStrike = false;
            if (e.Dead || !attack.Covers(Hero, e)) continue;
            e.HitByLastStrike = true;
            sum += e.Abilities.TakeDamage(attack.Damage);
            if (e.Dead)
            {
                e.Set(BattlePhase.Dead, .8f);
                --Remaining;
            }
            else if (e.Free) e.Set(BattlePhase.Hit, .17f);
        }
        Won = Remaining == 0;
        if (sum > 0) Signal(Won ? BattleEvent.Won : BattleEvent.Hit, sum);
    }

    private static float AttackDistance(BattleFighter enemy) => enemy.Radius + 45;

    private void AssignAttacker()
    {
        if (_attacker is { Dead: true }) _attacker = null;
        if (_delay > 0 || _attacker is { Windup: true }) return;

        // A wall or another monster can block the current approach. Ignore
        // small separation jitter, and never transfer a telegraphed attack.
        if (_attacker is { } current)
        {
            if (Remaining <= 1) return;
            _approachTime += Step;
            if (_approachTime < .75f) return;
            // Compare both positions to the same target point. A player
            // running away can increase the gap even during a healthy chase.
            float distance = Vector2.Distance(current.Point, Hero.Point);
            if (distance <= AttackDistance(current) || Vector2.Distance(_approachStart, Hero.Point) - distance > 4)
            {
                _approachStart = current.Point;
                _approachTime = 0;
                return;
            }
            _attacker = null;
        }

        // Keep round-robin order within each group: in reach first, then
        // approaching. The cursor advances only for the selected fighter.
        int pick = -1;
        for (int i = 0; i < Enemies.Count; ++i)
        {
            int index = (_turn + i) % Enemies.Count;
            var candidate = Enemies[index];
            if (!candidate.Free || candidate.Dead) continue;
            if (pick < 0) pick = index;
            if (Vector2.Distance(candidate.Point, Hero.Point) > AttackDistance(candidate)) continue;
            pick = index;
            break;
        }
        if (pick < 0) return;
        Target = _attacker = Enemies[pick];
        _turn = (pick + 1) % Enemies.Count;
        _approachStart = _attacker.Point;
        _approachTime = 0;
    }

    private void EnemyTurn()
    {
        _delay -= Step;
        AssignAttacker();
        foreach (var e in Enemies)
        {
            if (e.Dead || !e.Free) continue;
            var delta = Hero.Point - e.Point;
            e.Pose.Facing = Direction(delta, e.Pose.Facing);
            float reach = AttackDistance(e);
            if (e == _attacker && delta.Length() <= reach)
            {
                // Roll once when the attack starts, never while approaching or telegraphing.
                Defense = BattleAction.None;
                Miss = DefenseMiss.None;
                e.Use(e.Abilities.CommitEnemyAttack(_enemyCooldowns, _attackRandom, _cooldownRandom, e.IsBoss));
                continue;
            }
            float remaining = delta.Length() - (e == _attacker ? reach - 4 : reach + 26);
            e.Set(remaining > 1 ? BattlePhase.Run : BattlePhase.Idle);
            if (remaining > 1) Move(e, e.Pose.Facing * Math.Min(remaining, Step * (e == _attacker ? 110 : 70)));
        }
    }

    private bool CommitDefense(BattleAction action)
    {
        if (Threat is not { } enemy) return false;
        // A roll may cross into the hit volume after the button press. Cover
        // the pending strike through its impact tick, regardless of direction.
        if (action == BattleAction.Dodge && enemy.DefenseWindow)
            Hero.Abilities.ArmEvasion(enemy.Impact - enemy.Time + Step);
        else if (!enemy.ActiveAttack!.Covers(enemy, Hero)) return false;
        if (Defense == BattleAction.Parry && action == BattleAction.Dodge)
            Hero.Abilities.MissParry();
        Defense = action;
        Miss = action == BattleAction.Parry && !enemy.ActiveAttack!.CanParry ? DefenseMiss.Unparryable :
            enemy.DefenseWindow ? DefenseMiss.None :
            enemy.Warning < BattleSkill.WindowStart ? DefenseMiss.Early : DefenseMiss.Late;
        return true;
    }

    private void Impact(BattleFighter e)
    {
        _attacker = null;
        _delay = Team.Boss ? .80f : .92f;
        if (e.IsBoss)
        {
            // Leave a punish window after a pair, then use triples after half HP.
            if (++_sequence >= (e.Enraged ? 3 : 2))
            {
                _sequence = 0;
                _delay = 1.65f;
            }
            else _delay = e.Enraged ? .65f : .95f;
        }
        // Walking out of reach still works. Once committed in range, the tap
        // decides this attack, independent of roll distance or animation length.
        var attack = e.ActiveAttack!;
        if (Defense == BattleAction.None && !attack.Covers(e, Hero)) return;
        if (Defense == BattleAction.Dodge && Hero.Abilities.TryEvade())
        {
            Signal(BattleEvent.Evaded);
            return;
        }
        if (Defense == BattleAction.Parry && Miss == DefenseMiss.None)
        {
            Hero.Abilities.OnDeflect(e.Abilities);
            e.Set(BattlePhase.Broken, e.Abilities.Effects[BattleEffect.Vulnerable]);
            Hero.Set(BattlePhase.Idle);
            Signal(BattleEvent.Deflected);
            return;
        }
        if (Defense == BattleAction.Parry) Hero.Abilities.MissParry();
        int damage = Hero.Abilities.TakeDamage(attack.Damage);
        DamageTaken = damage;
        DamageAge = 0;
        Hero.Set(Hero.Dead ? BattlePhase.Dead : BattlePhase.Hit, Hero.Dead ? .9f : .23f);
        Signal(Defeated ? BattleEvent.Lost : BattleEvent.Hurt, damage);
    }

    private void Move(BattleFighter f, Vector2 delta)
    {
        if (delta == Vector2.Zero) return;
        float limit = CanEscape ? (f == Hero ? float.PositiveInfinity : ChaseRadius) : ArenaRadius;
        var offset = f.Point - Center + delta;
        if (offset.LengthSquared() > limit * limit) delta += Vector2.Normalize(offset) * limit - offset;
        var next = _scene.MoveAndSlide(f.Pose.Position, delta);
        // Sliding along a wall can redirect the clamped step out of the arena.
        if (Vector2.DistanceSquared(new(next.X, next.Z), Center) <= limit * limit + 1)
            f.Pose.Position = next;
    }

    private void Separate()
    {
        for (int i = 0; i < Enemies.Count; ++i)
        {
            var e = Enemies[i];
            if (e.Dead) continue;
            for (int j = -1; j < i; j++)
            {
                var other = j < 0 ? Hero : Enemies[j];
                if (other.Dead) continue;
                var delta = e.Point - other.Point;
                float overlap = e.Radius + other.Radius - delta.Length();
                if (overlap <= 0) continue;
                var push = Direction(delta, e.Pose.Facing) * overlap;
                Move(e, j < 0 ? push : push * .5f);
                if (j >= 0) Move(other, -push * .5f);
            }
        }
    }

    private BattleFighter Nearest()
    {
        // Keep the current target on small distance changes between neighbours.
        BattleFighter? best = Target.Dead ? null : Target;
        float distance = best == null ? float.MaxValue : Vector2.DistanceSquared(best.Point, Hero.Point) * .70f;
        foreach (var e in Enemies)
        {
            if (e.Dead) continue;
            float d = Vector2.DistanceSquared(e.Point, Hero.Point);
            if (d < distance) (best, distance) = (e, d);
        }
        return best ?? Target;
    }

    private static Vector2 Direction(Vector2 v, Vector2 fallback) =>
        v.LengthSquared() > .0001f ? Vector2.Normalize(v) : fallback;

    private void Signal(BattleEvent kind, int amount = 0)
    {
        // The view polls once per frame. Starting a buffered counterattack can
        // occur in the very same Tick as the parry and must not mask its cue.
        if (FeedbackTime < .20f && Feedback is (BattleEvent.Deflected or BattleEvent.Evaded) &&
            kind is (BattleEvent.Swing or BattleEvent.Skill or BattleEvent.Parry or BattleEvent.Dodge)) return;
        Feedback = kind;
        Amount = amount;
        FeedbackTime = 0;
        Revision++;
    }
}
