namespace Pal5.Core.Game;

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text.Json;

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

    /// <summary>Party-slot key of the controlled leader (p_id(n) bitmask).</summary>
    public int MainPlayer { get; init; } = 1;

    private static readonly JsonSerializerOptions Json = new() { IncludeFields = true };
    public string Serialize() => JsonSerializer.Serialize(this, Json);

    public static Pal5Save Parse(Pal5GameData data, string text)
    {
        var value = JsonSerializer.Deserialize<Pal5Save>(text, Json);
        if (value is not { Version: 1 or 2, Players.Length: > 0, Npcs: not null, Flags: not null,
                Items: not null, Events: not null, Executed: not null, Includes: not null } ||
            value.Game != data.Profile.GameId || data.Maps.Find(value.Map) == null ||
            value.Progress <= 0 || value.Flags.GetValueOrDefault(data.Profile.StoryFlag) != value.Progress ||
            !value.Players.Any(a => a is { Id: > 0, Visible: true }) ||
            value.Players.Concat(value.Npcs).Any(a => a == null || a.Model <= 0 ||
                !float.IsFinite(a.Position.LengthSquared()) || !float.IsFinite(a.Facing.LengthSquared())) ||
            value.Events.Any(e => e.Script == 0 || e.Arguments is { Length: > 32 } || !(e.Radius > 0) ||
                !float.IsFinite(e.Radius) || !float.IsFinite(e.Center.LengthSquared())) ||
            !float.IsFinite(Vector3.DistanceSquared(value.Eye, value.Look)) ||
            !float.IsFinite(value.WeatherSpeed) || !float.IsFinite(value.MusicVolume))
            throw new InvalidDataException("存档损坏、版本不兼容或游戏不匹配。");
        return value;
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
            _npcs.Values.Select(n => new Pal5Save.Actor(n.Handle, n.ModelId, n.Position,
                n.Facing, n.Visible, n.MovingAnimation ? n.IdleAnimation : n.Animation, n.NpcId, n.Appear,
                RefItems: n.RefItems == null ? null : new(n.RefItems), Disabled: n.Disabled)).ToArray(),
            _events.ToArray(), executed.ToArray(), includes.ToArray())
        {
            MainPlayer = MainPlayerId,
        };
    }

    // v1 stored the trigger geometry but dropped the Lua arguments. Evaluate
    // the map entry on a disposable context with the saved flags, never on
    // the live party. Reuse the loaded geometry rather than opening it twice.
    internal Pal5ScriptContext LegacyMapProbe(Pal5Save save)
    {
        var probe = new Pal5ScriptContext(Data) { Scene = Scene };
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
        // Capture the effective event list, including conditional registrations.
        // Re-running the map entry could also repeat one-shot quest effects.
        foreach (var g in save.Events) MapAddEvent(g.Center.X, g.Center.Y, g.Radius, g.Script, g.Arguments);
        foreach (var p in save.Players)
        {
            var player = new Pal5PlayerState { ModelId = p.Model, Position = p.Position,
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
