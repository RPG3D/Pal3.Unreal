using System.Numerics;
using Pal5.Core.Formats;
using Pal5.Core.Game;

namespace Pal5.Runtime;

public enum BattleAction { None, Attack, Skill, Dodge, Parry }
public enum BattlePhase { Idle, Run, Slash, Combo, Skill, Dodge, Parry, White, Red, Yellow, Hit, Broken, Dead }
public enum BattleEvent { None, Swing, Skill, Dodge, Parry, Evaded, Deflected, Hit, Hurt, Won, Lost }
public readonly record struct BattleInput(Vector2 Axis, BattleAction Action = BattleAction.None);

// Actors here are detached from the Lua cast. A fight never moves the saved
// party, changes an NPC handle, or fires a map trigger while dodging.
public sealed class BattleFighter
{
    public Pal5PlayerState Pose { get; }
    public string Name { get; }
    public int Health { get; internal set; }
    public int MaxHealth { get; }
    public float Radius { get; }
    public Vector2 Point => new(Pose.Position.X, Pose.Position.Z);
    public BattlePhase Phase { get; private set; }
    public bool Windup => !Impacted && Phase is BattlePhase.White or BattlePhase.Red or BattlePhase.Yellow;
    public float Time { get; private set; }
    public float Duration { get; private set; }
    public float Impact { get; private set; }
    public float Warning => Windup ? Math.Clamp(Time / Impact, 0, 1) : 0;
    public bool Free => Phase is BattlePhase.Idle or BattlePhase.Run;
    public bool Dead => Health == 0;
    internal bool Impacted { get; private set; }
    private readonly Pal5RoleIndex _index;
    private readonly int[] _clips = new int[Enum.GetValues<BattlePhase>().Length];

    internal BattleFighter(Pal5RoleIndex index, int model, string name, Vector3 scale, int hp, float radius)
    {
        _index = index;
        Pose = new Pal5PlayerState { ModelId = model, Scale = scale };
        Name = name;
        Health = MaxHealth = hp;
        Radius = radius;
        int Pick(params int[] ids)
        {
            foreach (int id in ids)
                if (index.Animation((uint)model, id) != null) return id;
            return _clips[0];
        }
        _clips[0] = Pick(1, 2, 101, 200, 0);
        _clips[(int)BattlePhase.Run] = Pick(202, 201, 3, 4);
        _clips[(int)BattlePhase.Slash] = Pick(5, 105, 10);
        _clips[(int)BattlePhase.Combo] = Pick(6, 106, 5);
        _clips[(int)BattlePhase.Skill] = Pick(10, 110, 15, 5);
        _clips[(int)BattlePhase.Dodge] = Pick(14, 3, 201);
        _clips[(int)BattlePhase.Parry] = Pick(13, 113, 2);
        _clips[(int)BattlePhase.White] = Pick(5, 105, 6);
        _clips[(int)BattlePhase.Red] = Pick(6, 106, 5, 105);
        _clips[(int)BattlePhase.Yellow] = Pick(15, 115, 6, 5);
        _clips[(int)BattlePhase.Hit] = Pick(11, 111, 152);
        _clips[(int)BattlePhase.Broken] = Pick(25, 11, 111);
        _clips[(int)BattlePhase.Dead] = Pick(28, 128, 25, 11);
        Set(BattlePhase.Idle);
    }

    internal void Set(BattlePhase phase, float duration = 0, float impact = 0)
    {
        if (phase == Phase && Free && Pose.Animation >= 0) return;
        Phase = phase;
        Time = 0;
        Duration = duration;
        Impact = impact;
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
            Pose.AnimationTime = clip.Start + (Free ? Time * clip.Speed % span
                : Math.Min(Time / Duration, 0.999f) * span);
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
    public BattleFighter Hero { get; }
    public IReadOnlyList<BattleFighter> Enemies { get; }
    public IReadOnlyDictionary<int, Pal5PlayerState> Poses { get; }
    public BattleFighter Target { get; private set; }
    public BattleFighter? Threat => _attacker is { Windup: true } ? _attacker : null;
    public Vector2 Forward { get; private set; }
    public float SkillCooldown { get; private set; }
    public float DodgeCooldown { get; private set; }
    public float ParryCooldown { get; private set; }
    public bool Won { get; private set; }
    public bool Over => Hero.Dead || Won;
    public float EndTime { get; private set; }
    public int Remaining { get; private set; }
    public BattleEvent Feedback { get; private set; }
    public int Amount { get; private set; }
    public float FeedbackTime { get; private set; }
    public int Revision { get; private set; }
    private readonly Pal5Scene _scene;
    private readonly Vector3 _origin;
    private readonly Vector2 _initialForward;
    private BattleFighter? _attacker;
    private float _delay, _combo, _buffer, _accumulator;
    private int _turn;
    private Random _attackRandom = Random.Shared;
    private Vector2 _roll;
    private BattleAction _queued;
    private const float Step = 1f / 60;
    private float SpawnDistance => Team.Boss ? 148 : 118;

    private Pal5Battle(Pal5ScriptContext context, Pal5Team team, Pal5PlayerState player,
        List<BattleFighter> enemies, bool practice)
    {
        _scene = context.Scene!;
        Team = team;
        Practice = practice;
        var index = context.Data.RoleIndex;
        string name = context.Data.Config.NpcName(BitOperations.Log2((uint)context.MainPlayerId) + 1) ?? "主角";
        Hero = new(index, player.ModelId, name, player.Scale, 100, 12);
        Enemies = enemies;
        Target = enemies[0];
        var poses = new Dictionary<int, Pal5PlayerState> { [0] = Hero.Pose };
        for (int i = 0; i < enemies.Count; ++i) poses.Add(i + 1, enemies[i].Pose);
        Poses = poses;
        var staged = !practice && !player.Visible ? StagedStart(context, player) : null;
        _origin = staged?.Origin ?? player.Position;
        if (!staged.HasValue) _origin.Y = _scene.ActorHeightAt(_origin.X, _origin.Z);
        _initialForward = staged?.Facing ?? FindArenaAxis(Direction(player.Facing, Vector2.UnitY));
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
            if (npc == lead || !npc.Visible || npc.Appear == 2 ||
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
    private Vector2 FindArenaAxis(Vector2 preferred)
    {
        float best = float.MinValue;
        var axis = preferred;
        for (int i = 0; i < 12; ++i)
        {
            var v = Vector2.Transform(preferred, Matrix3x2.CreateRotation(i * MathF.PI / 6));
            float Open(float distance)
            {
                Vector3 travel = _scene.MoveAndSlide(_origin, v * distance) - _origin;
                return Vector2.Dot(new(travel.X, travel.Z), v) * MathF.Sign(distance) - Math.Abs(travel.Y) * .5f;
            }
            float score = Open(135) + Open(-124) + 18 * Vector2.Dot(preferred, v);
            if (score > best) (best, axis) = (score, v);
        }
        return axis;
    }

    internal static Pal5Battle? Create(Pal5ScriptContext context, Pal5Team team, bool practice)
    {
        if (context.Scene == null || !context.Players.TryGetValue(context.MainPlayerId, out var player) ||
            player.ModelId <= 0 || team.Members.Length == 0) return null;
        List<BattleFighter> enemies = [];
        foreach (int id in team.Members)
        {
            if (context.Data.Config.Enemy(id) is not { } row ||
                context.Data.RoleIndex.Find((uint)row.ModelId) == null) return null;
            int hp = Math.Clamp((int)(MathF.Sqrt(Math.Max(1, row.Hp)) * 8), 66, team.Boss ? 720 : 240);
            float radius = Math.Clamp(row.Scale.X * (team.Boss && team.Members.Length == 1 ? 16 : 9), 12, 42);
            enemies.Add(new(context.Data.RoleIndex, row.ModelId, row.Name, row.Scale, hp, radius));
        }
        return new(context, team, player, enemies, practice);
    }

    public void Reset() => Reset(null);

    // A seed lets the CLI replay the same fight at different frame rates.
    public void Reset(int? seed)
    {
        Hero.Pose.Position = _origin;
        Hero.Health = Hero.MaxHealth;
        Hero.Set(BattlePhase.Idle);
        Hero.Pose.Facing = Forward = _initialForward;
        Remaining = Enemies.Count;
        for (int i = 0; i < Remaining; i++)
        {
            var e = Enemies[i];
            e.Health = e.MaxHealth;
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
        _queued = BattleAction.None;
        _turn = Enemies.Count / 2;
        _attackRandom = seed.HasValue ? new Random(seed.Value) : Random.Shared;
        _attacker = null;
        _delay = .85f;
        _buffer = _combo = _accumulator = EndTime = FeedbackTime = 0;
        DodgeCooldown = ParryCooldown = SkillCooldown = 0;
        Won = false;
        Signal(BattleEvent.None);
    }

    public void Tick(float dt, BattleInput input)
    {
        if (!float.IsFinite(dt) || dt <= 0) return;
        // A held basic attack must not crowd out a queued defensive tap.
        if (input.Action != BattleAction.None && (input.Action != BattleAction.Attack || _queued == BattleAction.None))
        {
            _queued = input.Action;
            _buffer = .18f;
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
        if (Over)
        {
            EndTime += Step;
            if (Hero.Dead) Hero.Advance(Step);
            foreach (var e in Enemies) if (e.Dead) e.Advance(Step);
            return;
        }
        SkillCooldown = Math.Max(0, SkillCooldown - Step);
        ParryCooldown = Math.Max(0, ParryCooldown - Step);
        DodgeCooldown = Math.Max(0, DodgeCooldown - Step);
        _combo -= Step;
        Target = _attacker is { Dead: false } ? _attacker : Nearest();
        var dir = Direction(Target.Point - Hero.Point, Forward);
        float angle = MathF.Atan2(Forward.X * dir.Y - Forward.Y * dir.X, Vector2.Dot(Forward, dir));
        Forward = Vector2.Transform(Forward, Matrix3x2.CreateRotation(Math.Clamp(angle, -Step * 3, Step * 3)));
        if (axis.LengthSquared() > 1) axis = Vector2.Normalize(axis);
        var move = new Vector2(-Forward.Y, Forward.X) * axis.X + Forward * axis.Y;
        HandleInput(move);
        if (Hero.Phase == BattlePhase.Dodge && Hero.Time < .32f)
            Move(Hero, _roll * (245 * Step));
        else if (Hero.Free)
        {
            Hero.Set(move.LengthSquared() > .01f ? BattlePhase.Run : BattlePhase.Idle);
            Hero.Pose.Facing = Direction(move, dir);
            Move(Hero, move * (134 * Step));
        }
        else if (!Hero.Impacted && Hero.Phase is BattlePhase.Slash or BattlePhase.Combo or BattlePhase.Skill)
        {
            float distance = Vector2.Distance(Target.Point, Hero.Point) - Target.Radius - Hero.Radius;
            if (distance > 6) Move(Hero, Hero.Pose.Facing * Math.Min(distance - 6, 174 * Step));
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
    }

    private void HandleInput(Vector2 move)
    {
        if (_queued == BattleAction.None) return;
        if ((_buffer -= Step) < 0) { _queued = BattleAction.None; return; }
        bool canCancel = Hero.Free || Hero.Phase is BattlePhase.Slash or BattlePhase.Combo or BattlePhase.Skill;
        if (!canCancel) return;
        var toTarget = Direction(Target.Point - Hero.Point, Forward);
        if (_queued == BattleAction.Dodge && DodgeCooldown <= 0)
        {
            _roll = Direction(move, -toTarget);
            Hero.Pose.Facing = -_roll;
            Hero.Set(BattlePhase.Dodge, .50f);
            DodgeCooldown = .76f;
            Signal(BattleEvent.Dodge);
        }
        else if (_queued == BattleAction.Parry && ParryCooldown <= 0)
        {
            Hero.Pose.Facing = toTarget;
            Hero.Set(BattlePhase.Parry, .46f);
            ParryCooldown = .60f;
            Signal(BattleEvent.Parry);
        }
        else if (_queued == BattleAction.Skill && SkillCooldown <= 0 && Hero.Free)
        {
            Hero.Pose.Facing = toTarget;
            Hero.Set(BattlePhase.Skill, .86f, .39f);
            SkillCooldown = 4;
            Signal(BattleEvent.Skill);
        }
        else if (_queued == BattleAction.Attack && Hero.Free)
        {
            bool second = _combo > 0;
            _combo = second ? 0 : 1.04f;
            Hero.Pose.Facing = toTarget;
            Hero.Set(second ? BattlePhase.Combo : BattlePhase.Slash, second ? .54f : .45f, .21f);
            Signal(BattleEvent.Swing);
        }
        else return;
        _queued = BattleAction.None;
    }

    private void Strike()
    {
        bool skill = Hero.Phase == BattlePhase.Skill;
        int sum = 0;
        foreach (var e in Enemies)
        {
            if (e.Dead) continue;
            var delta = e.Point - Hero.Point;
            if (delta.Length() > e.Radius + (skill ? 111 : 58) ||
                (!skill && Vector2.Dot(Direction(delta, Hero.Pose.Facing), Hero.Pose.Facing) < .32f)) continue;
            int damage = skill ? 58 : Hero.Phase == BattlePhase.Combo ? 28 : 20;
            if (e.Phase == BattlePhase.Broken) damage *= 2;
            damage = Math.Min(e.Health, damage);
            e.Health -= damage;
            sum += damage;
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

    private void EnemyTurn()
    {
        _delay -= Step;
        if (_attacker is { Dead: true }) _attacker = null;
        if (_attacker == null && _delay <= 0)
        {
            for (int i = 0; i < Enemies.Count; ++i)
            {
                var candidate = Enemies[_turn++ % Enemies.Count];
                if (candidate.Free) { _attacker = candidate; break; }
            }
        }
        foreach (var e in Enemies)
        {
            if (e.Dead || !e.Free) continue;
            var delta = Hero.Point - e.Point;
            e.Pose.Facing = Direction(delta, e.Pose.Facing);
            float reach = e.Radius + 45;
            if (e == _attacker && delta.Length() <= reach)
            {
                // Roll once when the attack starts, never while approaching or telegraphing.
                BattlePhase kind = _attackRandom.Next(100) switch
                {
                    < 15 => BattlePhase.Yellow,
                    < 50 => BattlePhase.Red,
                    _ => BattlePhase.White
                };
                float windup = kind switch { BattlePhase.Yellow => .96f, BattlePhase.Red => .62f, _ => .78f };
                e.Set(kind, windup + .61f, windup);
                continue;
            }
            float remaining = delta.Length() - (e == _attacker ? reach - 4 : reach + 26);
            e.Set(remaining > 1 ? BattlePhase.Run : BattlePhase.Idle);
            if (remaining > 1) Move(e, e.Pose.Facing * Math.Min(remaining, Step * (e == _attacker ? 110 : 70)));
        }
    }

    private void Impact(BattleFighter e)
    {
        _attacker = null;
        _delay = Team.Boss ? .80f : .92f;
        if (Hero.Phase == BattlePhase.Dodge && Hero.Time < .40f)
        {
            Signal(BattleEvent.Evaded);
            return;
        }
        var delta = Hero.Point - e.Point;
        if (delta.Length() > e.Radius + (e.Phase == BattlePhase.Yellow ? 101 : 72) ||
            (e.Phase != BattlePhase.Yellow && Vector2.Dot(Direction(delta, e.Pose.Facing), e.Pose.Facing) < .25f)) return;
        if (Hero.Phase == BattlePhase.Parry && Hero.Time < .28f && e.Phase != BattlePhase.Yellow)
        {
            e.Set(BattlePhase.Broken, 1.32f);
            Hero.Set(BattlePhase.Idle);
            Signal(BattleEvent.Deflected);
            return;
        }
        int damage = Math.Min(Hero.Health, e.Phase switch { BattlePhase.Yellow => 27, BattlePhase.Red => 22, _ => 15 });
        Hero.Health -= damage;
        Hero.Set(Hero.Dead ? BattlePhase.Dead : BattlePhase.Hit, Hero.Dead ? .9f : .23f);
        Signal(Hero.Dead ? BattleEvent.Lost : BattleEvent.Hurt, damage);
    }

    private void Move(BattleFighter f, Vector2 delta)
    {
        if (delta == Vector2.Zero) return;
        var offset = f.Point - new Vector2(_origin.X, _origin.Z) + delta;
        if (offset.LengthSquared() > 320 * 320) delta += Vector2.Normalize(offset) * 320 - offset;
        f.Pose.Position = _scene.MoveAndSlide(f.Pose.Position, delta);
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
        Feedback = kind;
        Amount = amount;
        FeedbackTime = 0;
        Revision++;
    }
}
