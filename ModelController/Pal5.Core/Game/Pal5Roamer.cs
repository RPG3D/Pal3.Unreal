namespace Pal5.Core.Game;

using System;
using System.Linq;
using System.Numerics;

public enum Pal5RoamMode { Idle, Wander, Chase, Return }

// The NPC handle is the one used by the map script. NpcId indexes msdata for
// these actors. Some scripted chases use a monster with no encounter teams.
public sealed record Pal5Roamer(Vector2 Spawn)
{
    public float Contact { get; set; } = 25;
    public float FightParam { get; set; }
    public float WanderRadius { get; set; }
    public float Sight { get; set; }
    public float ViewAngle { get; set; }
    public float Refresh { get; set; }
    public float RespawnIn { get; set; }
    public float Cooldown { get; set; }
    public Pal5RoamMode Mode { get; set; }
    public Vector2 Anchor { get; set; } = Spawn;
    public Vector2 Destination { get; set; } = Spawn;
    internal float Blocked, Wait;
    internal bool TestSpawn;
}

public sealed partial class Pal5ScriptContext
{
    private bool _hasRoamers;

    // Debug spawns use the same placement, animation and encounter rules as Lua.
    public int SpawnTestRoamers()
    {
        if (!CanExplore || !_players.TryGetValue(MainPlayerId, out var leader)) return 0;
        var forward = new Vector2(leader.Facing.X, leader.Facing.Y);
        forward = forward.LengthSquared() > .0001f ? Vector2.Normalize(forward) : Vector2.UnitY;
        var right = new Vector2(forward.Y, -forward.X);
        var center = new Vector2(leader.Position.X, leader.Position.Z);
        int handle = 900000, count = 0;
        foreach (var enemy in Data.Config.Enemies.Where(e => e.FieldTeams.Length > 0)
                     .OrderBy(e => e.Id is >= 5701 and <= 5703 ? 0 : 1).ThenBy(e => e.Id))
        {
            while (_npcs.ContainsKey(handle)) handle++;
            var offset = count == 0 ? forward * 125 : forward * 78 + right * (count == 1 ? 96 : -96);
            if (CreateMonster(enemy.Id, handle, center + offset)?.Roamer is not { } roamer) continue;
            roamer.TestSpawn = true;
            SetFightSpace(handle, 34, 0, 0);
            if (++count == 3) break;
        }
        return count;
    }

    internal void ImportMonsters(Pal5ScriptContext probe)
    {
        foreach (var npc in probe.Npcs.Values)
            if (npc.Roamer != null && _npcs.TryAdd(npc.Handle, npc)) _hasRoamers = true;
    }

    internal Pal5NpcState? CreateMonster(int template, int handle, Vector2 spawn)
    {
        if (Scene == null || Data.Config.Enemy(template) is not { } row ||
            Data.RoleIndex.Find((uint)row.ModelId) == null || !float.IsFinite(spawn.LengthSquared())) return null;
        if (_npcs.TryGetValue(handle, out var previous) && previous.Roamer == null) return null;
        var npc = new Pal5NpcState
        {
            Handle = handle, NpcId = template, ModelId = row.ModelId, Scale = row.Scale,
            Position = new(spawn.X, Scene.ActorHeightAt(spawn.X, spawn.Y), spawn.Y),
            Facing = Vector2.UnitY, Roamer = new(spawn),
            IdleAnimation = Data.RoleIndex.Animation((uint)row.ModelId, 200) != null ? 200 : 2
        };
        _npcs[handle] = npc;
        _hasRoamers = true;
        PlayAnimation(npc, npc.IdleAnimation);
        return npc;
    }

    internal void SetFightSpace(int handle, float contact, float param, float radius)
    {
        if (!_npcs.TryGetValue(handle, out var npc) || npc.Roamer is not { } m) return;
        m.Contact = Math.Max(0, contact);
        m.FightParam = param;
        m.WanderRadius = Math.Max(0, radius);
    }

    internal void SetViewSpace(int handle, float sight, float angle)
    {
        if (!_npcs.TryGetValue(handle, out var npc) || npc.Roamer is not { } m) return;
        m.Sight = Math.Max(0, sight);
        m.ViewAngle = Math.Clamp(angle, 0, 360);
    }

    internal void SetRefreshTime(int handle, float seconds)
    {
        if (_npcs.TryGetValue(handle, out var npc) && npc.Roamer is { } m) m.Refresh = Math.Max(0, seconds);
    }

    internal void DestroyMonster(int handle)
    {
        if (_npcs.TryGetValue(handle, out var npc) && npc.Roamer != null) NpcDestroy(handle);
    }

    internal void ClearMonsters()
    {
        if (!_hasRoamers) return;
        foreach (var npc in _npcs.Values.Where(n => n.Roamer != null).ToArray()) NpcDestroy(npc.Handle);
        _hasRoamers = false;
    }

    // Only the exploration controller advances encounters. Lua can continue
    // moving its own actors while combat, menus and dialogue gate detection.
    public Pal5NpcState? UpdateRoamers(float dt)
    {
        if (!_hasRoamers || !CanExplore || Scene == null || WideScreen || dt <= 0) return null;
        dt = Math.Min(.1f, dt);
        var player = _players[MainPlayerId].Position;
        var point = new Vector2(player.X, player.Z);
        Pal5NpcState? nearest = null;
        float best = float.MaxValue;
        foreach (var npc in _npcs.Values)
        {
            if (npc.Roamer is not { } m) continue;
            if (m.RespawnIn > 0)
            {
                m.RespawnIn = Math.Max(0, m.RespawnIn - dt);
                if (m.RespawnIn > 0) continue;
                npc.Visible = true;
                RestoreRoute(npc, m);
            }
            if (!npc.Visible || npc.Disabled || npc.Appear == 2 || (npc.MoveTarget.HasValue && !npc.PatrolActive) ||
                Data.Config.Enemy(npc.NpcId) is not { FieldTeams.Length: > 0 }) continue;
            m.Cooldown = Math.Max(0, m.Cooldown - dt);
            Vector2 here = new(npc.Position.X, npc.Position.Z), delta = point - here;
            float distance = delta.Length();
            bool sameFloor = Math.Abs(player.Y - npc.Position.Y) <= 45;
            if (m.Cooldown == 0 && sameFloor && m.Mode != Pal5RoamMode.Return)
            {
                if (m.Contact > 0 && distance <= m.Contact && distance < best)
                {
                    var end = Scene.MoveAndSlide(player, -delta);
                    if (Vector2.DistanceSquared(here, new(end.X, end.Z)) < 4)
                    {
                        nearest = npc;
                        best = distance;
                        continue;
                    }
                }
                if (m.Contact > 0 && m.Mode != Pal5RoamMode.Chase && distance <= m.Sight && m.ViewAngle > 0 &&
                    Vector2.Dot(delta, npc.Facing) >= distance * MathF.Cos(m.ViewAngle * MathF.PI / 360))
                {
                    m.Anchor = npc.PatrolActive ? here : m.Spawn;
                    npc.MoveTarget = null;
                    m.Mode = Pal5RoamMode.Chase;
                    m.Blocked = 0;
                }
            }
            if (m.Mode == Pal5RoamMode.Chase)
            {
                if (sameFloor && Vector2.Distance(point, m.Anchor) <= Math.Max(280, m.Sight * 2))
                {
                    StepMonster(npc, m, point, here, dt, true);
                    if (m.Blocked <= 1) continue;
                }
                m.Mode = Pal5RoamMode.Return;
                m.Blocked = 0;
            }
            if (m.Mode == Pal5RoamMode.Return)
            {
                if (StepMonster(npc, m, m.Anchor, here, dt, false)) RestoreRoute(npc, m);
                continue;
            }
            if (npc.PatrolActive || npc.MoveTarget != null || m.WanderRadius <= 0) continue;
            if (m.Mode == Pal5RoamMode.Idle)
            {
                m.Wait -= dt;
                if (m.Wait > 0) continue;
                float angle = Pal.Compat.MathUtil.SharedRandom.NextSingle() * (MathF.PI * 2f);
                m.Destination = m.Spawn + new Vector2(MathF.Cos(angle), MathF.Sin(angle)) * m.WanderRadius;
                m.Mode = Pal5RoamMode.Wander;
            }
            if (StepMonster(npc, m, m.Destination, here, dt, false))
            {
                m.Mode = Pal5RoamMode.Idle;
                m.Wait = 1 + Pal.Compat.MathUtil.SharedRandom.NextSingle() * 2;
                m.Blocked = 0;
                PlayAnimation(npc, npc.IdleAnimation);
            }
        }
        return nearest;
    }

    // Returns true on arrival or a blocked path. Reuse the player's terrain
    // and wall checks rather than walking through obstacles to reach a target.
    private bool StepMonster(Pal5NpcState npc, Pal5Roamer m, Vector2 goal, Vector2 here, float dt, bool run)
    {
        Vector2 delta = goal - here;
        float length = delta.Length();
        if (length < 1) return true;
        npc.Facing = delta / length;
        int animation = run ? 202 : 201;
        if (npc.Animation != animation) PlayAnimation(npc, animation, moving: true);
        var next = Scene!.MoveAndSlide(npc.Position, npc.Facing * Math.Min(length, NpcMoveSpeedUnits(npc, run) * dt));
        m.Blocked = Vector2.DistanceSquared(here, new(next.X, next.Z)) < .01f ? m.Blocked + dt : 0;
        npc.Position = next;
        return m.Blocked > 1 || Vector2.DistanceSquared(goal, new(next.X, next.Z)) < 1;
    }

    private void RestoreRoute(Pal5NpcState npc, Pal5Roamer m)
    {
        npc.Position = new(m.Anchor.X, Scene!.ActorHeightAt(m.Anchor.X, m.Anchor.Y), m.Anchor.Y);
        m.Mode = Pal5RoamMode.Idle;
        m.Cooldown = 2;
        m.Blocked = 0;
        if (npc.PatrolActive) StartPatrolLeg(npc);
        else PlayAnimation(npc, npc.IdleAnimation);
    }

    public void EndFieldEncounter(Pal5NpcState npc, bool won)
    {
        if (npc.Roamer is not { } m || !_npcs.TryGetValue(npc.Handle, out var live) || live != npc) return;
        // Nearby pack members were frozen at contact during the fight. Send
        // them back as well so they cannot chain fights on top of the player.
        foreach (var other in _npcs.Values)
            if (other.Roamer is { Mode: Pal5RoamMode.Chase } chasing)
            {
                chasing.Mode = Pal5RoamMode.Return;
                chasing.Blocked = 0;
            }
        if (won && m.Refresh <= 0) { NpcDestroy(npc.Handle); return; }
        npc.MoveTarget = null;
        m.Blocked = 0;
        if (won)
        {
            npc.Visible = false;
            m.Mode = Pal5RoamMode.Idle;
            m.RespawnIn = m.Refresh;
            m.Anchor = m.Spawn;
        }
        else m.Mode = Pal5RoamMode.Return;
    }
}
