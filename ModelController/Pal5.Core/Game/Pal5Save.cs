namespace Pal5.Core.Game;

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Serialization;

// Save only at Lua handoffs. Never serialize a suspended VM, UE objects,
// terrain or animation resources. Positions and headings are in PAL units.
public sealed record Pal5Save(
    int Version, string Game, DateTime SavedUtc, int Map, int Progress,
    int Quest, int MainQuest, int Music, float MusicVolume, int Filter,
    int Weather, int WeatherCount, float WeatherSpeed, Vector3 Eye, Vector3 Look,
    Dictionary<int, int> Flags, Dictionary<int, int> Items,
    Pal5Save.Actor[] Players, Pal5Save.Actor[] Npcs, Pal5MapEvent[] Events, uint[] Executed, uint[] Includes)
{
    public sealed record Actor(int Id, int Model, Vector3 Position, Vector2 Facing, bool Visible,
        int Animation, int Npc = 0, int Appear = 0, Vector3 Formation = default, Dictionary<int, int>? RefItems = null,
        bool Disabled = false);

    // Null means a pre-roaming save. Empty is authoritative: e.g. a cleared area.
    public sealed record Monster(Actor Actor, Pal5Roamer State, float Speed,
        (Vector2 Point, float Wait)[]? Route, int Type, int Index, bool Forward, bool Active, float Wait,
        float AnimationSpeed = 1f)
    {
        internal bool Valid() => Actor is { Npc: > 0 } && State != null &&
            float.IsFinite(Actor.Position.LengthSquared()) && float.IsFinite(Actor.Facing.LengthSquared()) &&
            float.IsFinite(State.Spawn.LengthSquared()) && float.IsFinite(State.Anchor.LengthSquared()) &&
            float.IsFinite(State.Destination.LengthSquared()) && Enum.IsDefined(typeof(Pal5RoamMode), State.Mode) &&
            float.IsFinite(Speed) && Speed >= 0 && float.IsFinite(Wait) && Wait >= 0 &&
            AnimationSpeed is >= 0.05f and <= 10f &&
            (!Active || Route != null && Index >= 0 && Index < Route.Length) &&
            (Route == null || Route.All(p => float.IsFinite(p.Point.LengthSquared()) && float.IsFinite(p.Wait)));
    }
    public Monster[]? Monsters { get; init; }
    // Null predates scripted platform collision. Empty explicitly means none.
    public int[]? PlatformHandles { get; init; }

    /// <summary>Party-slot key of the controlled leader (p_id(n) bitmask).</summary>
    public int MainPlayer { get; init; } = 1;

    public string Serialize() => JsonSerializer.Serialize(this, Pal5SaveJson.Default.Pal5Save);

    public static Pal5Save Parse(Pal5GameData data, string text)
    {
        var value = JsonSerializer.Deserialize(text, Pal5SaveJson.Default.Pal5Save);
        if (value is not { Version: 1 or 2, Players.Length: > 0, Npcs: not null, Flags: not null,
                Items: not null, Events: not null, Executed: not null, Includes: not null } ||
            value.Game != data.Profile.GameId || data.Maps.Find(value.Map) == null ||
            value.Progress <= 0 || value.Flags.GetValueOrDefault(data.Profile.StoryFlag) != value.Progress ||
            !value.Players.Any(a => a is { Id: > 0, Visible: true }) ||
            value.Players.Concat(value.Npcs).Any(a => a == null || a.Model <= 0 ||
                !float.IsFinite(a.Position.LengthSquared()) || !float.IsFinite(a.Facing.LengthSquared())) ||
            value.Monsters?.Any(m => m == null || !m.Valid()) == true ||
            value.Events.Any(e => e.Script == 0 || e.Arguments is { Length: > 32 } || !(e.Radius > 0) ||
                !float.IsFinite(e.Radius) || !float.IsFinite(e.Center.LengthSquared())) ||
            !float.IsFinite(Vector3.DistanceSquared(value.Eye, value.Look)) ||
            !float.IsFinite(value.WeatherSpeed) || !float.IsFinite(value.MusicVolume))
            throw new InvalidDataException("存档损坏、版本不兼容或游戏不匹配。");
        // Deserialize into a new array, so the snapshot catalog and round-trip
        // checks see the same corrected party as a restored game.
        for (int i = 0; i < value.Players.Length; i++)
        {
            var actor = value.Players[i];
            int model = data.Config.PartyModel(actor.Id, actor.Model);
            if (model != actor.Model) value.Players[i] = actor with { Model = model };
        }
        return value;
    }

    /// <summary>Both old and current snapshots can be v2. Derive corrections from
    /// the input and map alone, leaving the caller's actors and script camera intact.</summary>
    public Pal5Save NormalizePositions(Pal5Scene scene)
    {
        if (scene.MapId != Map) throw new ArgumentException("Snapshot map mismatch", nameof(scene));
        bool deck = !scene.Name.StartsWith("sn_", StringComparison.OrdinalIgnoreCase) &&
            scene.IndoorFloor == null && scene.WalkGrid == null;
        var leader = Players.FirstOrDefault(p => p.Id == MainPlayer) ?? Players.MinBy(p => p.Id)!;
        static float DistanceXZ(Vector3 a, Vector3 b) =>
            (a.X - b.X) * (a.X - b.X) + (a.Z - b.Z) * (a.Z - b.Z);

        // A handoff may change the controlled slot before Lua positions the new
        // party. Require a unique former leader confirmed by the saved look target.
        Actor? previous = null;
        if (leader.Position == Vector3.Zero && DistanceXZ(Look, default) > 260 * 260)
        {
            foreach (var p in Players)
            {
                if (DistanceXZ(p.Position, p.Formation) < 0.01f) continue;
                if (previous != null || !p.Visible || p.Formation != default ||
                    DistanceXZ(p.Position, Look) > 100 * 100) { previous = null; break; }
                previous = p;
            }
        }
        if (!deck && previous == null) return this;

        Vector3 Ground(Vector3 p)
        {
            if (!deck || MathF.Abs(p.Y - scene.HeightAt(p.X, p.Z)) > 1.5f) return p;
            float floor = scene.ActorHeightAt(p.X, p.Z);
            return floor > p.Y + 2f ? p with { Y = floor } : p;
        }

        Vector3 anchor = Ground(previous?.Position ?? leader.Position);
        Vector3 PartyPosition(Actor member)
        {
            if (member.Id == leader.Id) return anchor;
            var p = member.Position;
            bool stranded = member.Formation.LengthSquared() > 0.01f &&
                DistanceXZ(p, member.Formation) < 0.01f && DistanceXZ(p, anchor) > 200 * 200;
            if (member != previous && !stranded) return Ground(p);
            var offset = member == previous
                ? Pal5ScriptContext.FreeFormationOffset(v => Players.Any(a => a.Id != leader.Id && a.Formation == v))
                : member.Formation;
            var target = anchor + offset;
            float floor = scene.ActorHeightAt(target.X, target.Z);
            target.Y = !deck || floor > scene.HeightAt(target.X, target.Z) + 2f ? floor : anchor.Y;
            return target;
        }

        Actor[] Normalize(Actor[] actors, bool party)
        {
            Actor[]? changed = null;
            for (int i = 0; i < actors.Length; i++)
            {
                var actor = actors[i];
                var position = party ? PartyPosition(actor) : Ground(actor.Position);
                if (position == actor.Position) continue;
                changed ??= (Actor[])actors.Clone();
                changed[i] = actor with { Position = position };
            }
            return changed ?? actors;
        }

        var players = Normalize(Players, true);
        var npcs = Normalize(Npcs, false);
        return players == Players && npcs == Npcs ? this : this with { Players = players, Npcs = npcs };
    }
}

public sealed partial class Pal5ScriptContext
{
    public bool CanSave => CanExplore && !WideScreen && _playerMoveTarget == null &&
        _players.TryGetValue(MainPlayerId, out var leader) && leader.Visible && Scene != null;

    internal Pal5Save Capture(IEnumerable<uint> executed, IEnumerable<uint> includes)
    {
        if (!CanSave) throw new InvalidOperationException("请在自由移动时存档。");
        return new Pal5Save(2, Data.Profile.GameId, DateTime.UtcNow, Scene!.MapId, StoryProgress,
            QuestId, _mainQuestId, MusicId, MusicVolume, FilterTextureId, WeatherType, WeatherCount,
            WeatherSpeed, CameraEye, CameraLook, new(_flags), new(_items),
            _players.Select(pair => new Pal5Save.Actor(pair.Key, pair.Value.ModelId, pair.Value.Position,
                pair.Value.Facing, pair.Value.Visible, pair.Value.IdleAnimation,
                Formation: pair.Value.FormationOffset)).ToArray(),
            _npcs.Values.Where(n => n.Roamer == null).Select(n => new Pal5Save.Actor(n.Handle, n.ModelId, n.Position,
                n.Facing, n.Visible, n.MovingAnimation ? n.IdleAnimation : n.Animation, n.NpcId, n.Appear,
                RefItems: n.RefItems == null ? null : new(n.RefItems), Disabled: n.Disabled)).ToArray(),
            _events.ToArray(), executed.ToArray(), includes.ToArray())
        {
            MainPlayer = MainPlayerId,
            PlatformHandles = Scene.Platforms.Keys.ToArray(),
            Monsters = _npcs.Values.Where(n => n.Roamer is { TestSpawn: false }).Select(n => new Pal5Save.Monster(
                new(n.Handle, n.ModelId, n.Position, n.Facing, n.Visible, n.IdleAnimation,
                    n.NpcId, n.Appear, Disabled: n.Disabled), n.Roamer! with { }, n.Speed,
                n.PatrolPoints?.ToArray(), n.PatrolType, n.PatrolIndex, n.PatrolForward,
                n.PatrolActive, n.PatrolWait, n.AnimationSpeed)).ToArray()
        };
    }

    // v1 stored the trigger geometry but dropped the Lua arguments. Evaluate
    // the map entry on a disposable context with the saved flags, never on
    // the live party. Reuse the loaded geometry rather than opening it twice.
    internal Pal5ScriptContext LegacyMapProbe(Pal5Save save)
    {
        var probe = new Pal5ScriptContext(Data) { Scene = Scene?.ForMapProbe() };
        probe.Restore(save);
        probe.ResetMapEvents();
        return probe;
    }

    internal void RecoverEventArguments(Pal5ScriptContext probe)
    {
        for (int i = 0; i < _events.Count; i++)
        {
            var saved = _events[i];
            if (saved.Arguments != null) continue;
            foreach (var original in probe._events)
            {
                if (saved.Script != original.Script || saved.Center != original.Center ||
                    saved.Radius != original.Radius || original.Arguments == null) continue;
                _events[i] = saved with { Arguments = original.Arguments };
                break;
            }
        }
    }

    internal void Restore(Pal5Save save)
    {
        foreach (var pair in save.Flags) _flags.Add(pair.Key, pair.Value);
        foreach (var pair in save.Items) _items.Add(pair.Key, pair.Value);
        LoadScene(save.Map);
        save = save.NormalizePositions(Scene!);
        // Capture the effective event list, including conditional registrations.
        // Re-running the map entry could also repeat one-shot quest effects.
        foreach (var g in save.Events) MapAddEvent(g.Center.X, g.Center.Y, g.Radius, g.Script, g.Arguments);
        foreach (var p in save.Players)
        {
            var player = new Pal5PlayerState { ModelId = Data.Config.PartyModel(p.Id, p.Model), Position = p.Position,
                Facing = p.Facing, Visible = p.Visible, FormationOffset = p.Formation };
            _players.Add(p.Id, player);
            PlayAnimation(player, player.IdleAnimation);
        }
        _mainPlayer = _players.ContainsKey(save.MainPlayer) ? save.MainPlayer : _players.Keys.Min();
        foreach (var n in save.Npcs)
        {
            NpcCreateFloat(n.Npc, n.Id, n.Position.X, n.Position.Y, n.Position.Z);
            var npc = _npcs[n.Id];
            npc.Facing = n.Facing;
            npc.Visible = n.Visible;
            npc.Disabled = n.Disabled;
            npc.Appear = n.Appear;
            if (n.RefItems != null) npc.RefItems = new(n.RefItems);
            PlayAnimation(npc, n.Animation);
        }
        if (save.PlatformHandles != null)
            foreach (int handle in save.PlatformHandles) NpcSetCollisionType(handle, 2);
        if (save.Monsters != null)
        {
            foreach (var saved in save.Monsters)
            {
                var a = saved.Actor;
                if (CreateMonster(a.Npc, a.Id, saved.State.Spawn) is not { } npc) continue;
                npc.Roamer = saved.State with { Cooldown = Math.Max(1.5f, saved.State.Cooldown) };
                npc.Position = a.Position;
                npc.Facing = a.Facing;
                npc.Visible = a.Visible;
                npc.Appear = a.Appear;
                npc.Disabled = a.Disabled;
                npc.Speed = saved.Speed;
                npc.AnimationSpeed = saved.AnimationSpeed;
                npc.PatrolPoints = saved.Route?.ToList();
                npc.PatrolConfigured = saved.Route != null;
                npc.PatrolType = saved.Type;
                npc.PatrolIndex = saved.Index;
                npc.PatrolForward = saved.Forward;
                npc.PatrolActive = saved.Active;
                npc.PatrolWait = saved.Wait;
                if (saved.Active && saved.Wait <= 0 && saved.State.Mode == Pal5RoamMode.Idle) StartPatrolLeg(npc);
            }
        }
        QuestId = save.Quest;
        _mainQuestId = save.MainQuest;
        MusicId = save.Music;
        MusicVolume = save.MusicVolume;
        FilterTextureId = save.Filter;
        WeatherType = save.Weather;
        WeatherCount = save.WeatherCount;
        WeatherSpeed = save.WeatherSpeed;
        SetCameraPose(save.Eye, save.Look);
        PlayerControl(1);
        MarkFinished();
        if (!CanSave) throw new InvalidDataException("无法恢复当前地图的操作或事件。");
    }
}

// Include Vector2/3 and ValueTuple fields in the existing save format on NativeAOT.
[JsonSourceGenerationOptions(IncludeFields = true, GenerationMode = JsonSourceGenerationMode.Metadata)]
[JsonSerializable(typeof(Pal5Save))]
internal partial class Pal5SaveJson : JsonSerializerContext { }
