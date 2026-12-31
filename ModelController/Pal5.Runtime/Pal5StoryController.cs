using System.Numerics;
using Pal5.Core.Formats;
using Pal5.Core.Game;

namespace Pal5.Runtime;

/// <summary>PAL5 uses a 5×4 grid. The prequel supplies an explicit atlas rectangle instead.</summary>
public readonly record struct Pal5DialogInfo(int Revision, string? Text, string Speaker,
    string? PortraitSheet, int PortraitIndex, bool Right)
{
    public Pal5UvFrame? PortraitRegion { get; init; }
}

public readonly record struct Pal5HudInfo(string? QuestHint, int InteractHandle);

/// <summary>Device-independent intent for one frame. Drag is a displacement, not a rate.</summary>
public readonly record struct Pal5ExplorationInput(
    Vector2 Movement, Vector2 Stick = default, float Turn = 0, float CameraStick = 0,
    float DragPixels = 0, bool InteractNearest = false, int? Target = null, bool Practice = false)
{
    public static bool IsTap(float dx, float dy, double seconds) =>
        seconds is >= 0 and <= .7 && dx * dx + dy * dy <= 28f * 28f;
}

public readonly record struct Pal5ExplorationResult(uint? Script, int? InteractedNpc = null,
    bool Automatic = false, bool StartedBattle = false);

/// <summary>One live gameplay session. The host owns rendering and decides when simulation can run.</summary>
public sealed class Pal5StoryController : IDisposable
{
    private readonly HashSet<uint> _started = [1, 7001];
    private uint? _pending;
    private float _delay;
    private (int Map, int Progress)? _autoSaved;
    private Pal5DialogState? _line;
    private Pal5DialogState? _displayLine;
    private Pal5NpcState? _displaySpeaker;
    private Pal5DialogInfo _dialog = new(0, null, "", null, 0, false);
    private float _readTime, _afterVoice;
    private bool _hadVoice;
    private float _encounterGrace;

    public Pal5LuaDirector Director { get; private set; }
    public Pal5ScriptContext Context => Director.Context;
    public Pal5GameData Data => Context.Data;
    private Pal5SaveSlots? _saves;
    public Pal5SaveSlots Saves => _saves ?? throw new ObjectDisposedException(nameof(Pal5StoryController));
    public bool AutoDialogue { get; set; } = true;
    public bool AutoStory { get; private set; }
    public float DialogSeconds { get; set; }
    public bool CanSave => Battle == null && Director.Error == null && Context.CanSave;
    public bool CanControl => Battle == null && !AutoStory && Director.Error == null && Context.CanExplore;
    public bool CanTurnCamera => CanControl && Context.Trail == null;
    public bool InteractiveBattles { get; set; }
    public Pal5Battle? Battle { get; private set; }

    public Pal5StoryController(Pal5GameData data, IPal5SaveFiles files)
    {
        _saves = new(data, files);
        Director = new Pal5LuaDirector(new Pal5ScriptContext(data));
        Director.BeginBattle = BeginBattle;
    }

    private bool BeginBattle(Pal5Team team)
    {
        if (!InteractiveBattles || AutoStory) return false;
        Battle = Pal5Battle.Create(Context, team, practice: false);
        return Battle != null;
    }

    public bool CanPractice => InteractiveBattles && CanControl && CanSave;

    public bool Practice(int teamId = 502)
    {
        if (!CanPractice || Data.Config.BattleTeam(teamId) is not { } team) return false;
        Battle = Pal5Battle.Create(Context, team, practice: true);
        if (Battle != null) Context.PlayerStop();
        return Battle != null;
    }

    public void UpdateBattle(float dt, BattleInput input)
    {
        if (Battle is not { } battle) return;
        battle.Tick(dt, input);
        if (battle.Won && battle.EndTime >= .95f || battle.Escaped && battle.EndTime >= .5f) LeaveBattle();
    }

    public bool LeaveBattle(bool skip = false)
    {
        if (Battle is not { } battle) return false;
        if (battle.FieldMonster is { } monster)
        {
            // A field encounter does not suspend a Lua battle.Begin. Resume
            // exploration directly and run only a real outcome's callback.
            if (!skip && !battle.Won && !battle.Escaped && !(battle.Defeated && battle.Team.Defeat > 0)) return false;
            Context.EndFieldEncounter(monster, battle.Won);
            if (battle.Escaped) Context.PlayerSetPos(battle.Hero.Point.X, battle.Hero.Point.Y);
            _encounterGrace = 3;
            uint next = battle.Won ? battle.Team.Victory : battle.Defeated ? battle.Team.Defeat : 0;
            if (next != 0 && Data.Scripts.Find(next) != null) Director.StartScript(next);
            else Context.SnapFollowCamera();
        }
        else if (!battle.Practice && battle.Escaped)
        {
            Context.PlayerSetPos(battle.Hero.Point.X, battle.Hero.Point.Y);
            Director.EscapeBattle();
        }
        else if (!battle.Practice)
        {
            if (!skip && !battle.Won && !(battle.Defeated && battle.Team.Defeat > 0)) return false;
            Director.ResolveBattle(skip || battle.Won);
        }
        Battle = null;
        return true;
    }

    // Construct the new Lua context before retiring any part of the live one.
    // The host rebinds audio and starts the scene upload only after success.
    public void Restore(Pal5Save save)
    {
        if (save.Game != Data.Profile.GameId)
            throw new InvalidDataException("存档与当前游戏不匹配。");
        var ready = Pal5LuaDirector.FromSave(Data, save);
        ready.Context.AutoChoose = false;
        ready.Context.ChoiceSelector = null;
        Director.Dispose();
        Director = ready;
        Director.BeginBattle = BeginBattle;
        Battle = null;
        _encounterGrace = 1.5f;
        _started.Clear();
        _pending = null;
        AutoStory = false;
        _line = null;
        _displayLine = null;
        _displaySpeaker = null;
        _dialog = new(_dialog.Revision + 1, null, "", null, 0, false);
        _autoSaved = (save.Map, save.Progress);
    }

    public void Dispose()
    {
        _saves = null;
        Battle = null;
        _line = _displayLine = null;
        _displaySpeaker = null;
        _dialog = default;
        Director.Dispose();
    }

    /// <returns>True only when this call wrote slot zero.</returns>
    public bool AutoSave()
    {
        if (AutoStory || !CanSave || Context.Scene is not { } scene) return false;
        var key = (scene.MapId, Context.StoryProgress);
        if (_autoSaved == key) return false;
        _autoSaved = key; // Do not retry a failed disk write every frame.
        Saves.Write(0, Director.CaptureSave());
        return true;
    }

    public void SetAutoStory(bool enabled)
    {
        if (enabled && CanControl) Context.PlayerStop();
        AutoStory = enabled;
        _pending = null;
    }

    /// <summary>Run once per ready exploration frame, including frames with no input.
    /// One handoff per frame: practice, interaction, map trigger, then field encounter.</summary>
    public Pal5ExplorationResult TickExploration(Pal5ExplorationInput input, float dt,
        Pal5FollowCamera? camera = null)
    {
        if (!float.IsFinite(dt) || dt <= 0) return default;
        if (AutoStory) return new(AdvanceStory(dt), Automatic: true);
        if (!CanControl) return default;
        if (input.Practice && Practice()) return new(null, StartedBattle: true);
        int target = input.InteractNearest ? NearestInteractable() : -1;
        if (target < 0) target = input.Target ?? -1;
        // A pointer selection can arrive one frame after projection.
        if (target >= 0 && Context.Npcs.TryGetValue(target, out var npc) &&
            DistanceSquared(npc, Context.Players[Context.MainPlayerId]) <= PickRangeSquared &&
            Interact(target) is uint interaction) return new(interaction, target);

        dt = Math.Min(dt, .1f);
        if (CanTurnCamera)
        {
            float stick = MathF.Abs(input.CameraStick) < .2f ? 0 : Math.Clamp(input.CameraStick, -1, 1);
            float degrees = 120f * Math.Clamp(input.Turn, -1, 1) + 200f * stick;
            float rotation = degrees * (MathF.PI / 180f) * dt + input.DragPixels * .006f;
            if (rotation != 0) Context.TurnCamera(rotation);
        }
        var axis = input.Movement + input.Stick;
        if (!float.IsFinite(axis.LengthSquared())) axis = Vector2.Zero;
        var script = Move(axis, dt, camera);
        return new(script, StartedBattle: Battle != null);
    }

    // Direct movement remains available to simulation and replay callers.
    public uint? Move(Vector2 axis, float dt, Pal5FollowCamera? camera = null)
    {
        if (!CanControl) return null;
        var script = Director.MovePlayer(axis, dt);
        if (script.HasValue) _pending = null;
        else if (InteractiveBattles && CanControl && Director.Finished && dt > 0)
        {
            // Map events and direct interactions always get first refusal.
            _encounterGrace = Math.Max(0, _encounterGrace - Math.Min(.1f, dt));
            if (Context.UpdateRoamers(dt) is { } npc && _encounterGrace == 0)
            {
                var teams = Data.Config.Enemy(npc.NpcId)!.FieldTeams;
                if (Data.Config.BattleTeam(teams[Pal.Compat.MathUtil.SharedRandom.Next(teams.Length)]) is { } team)
                    Battle = Pal5Battle.Create(Context, team, practice: false, fieldMonster: npc, camera: camera);
                if (Battle != null) Context.PlayerStop();
            }
        }
        return script;
    }

    public bool CanInteract(Pal5NpcState npc) => npc.Roamer == null && npc.Visible && !npc.Disabled &&
        npc.Appear != 2 && Data.Config.NpcScript(npc.NpcId) is > 0;

    private static float DistanceSquared(Pal5ActorState a, Pal5ActorState b)
    {
        var d = a.Position - b.Position;
        return d.X * d.X + d.Z * d.Z;
    }

    public int NearestInteractable()
    {
        if (!CanControl || !Context.Players.TryGetValue(Context.MainPlayerId, out var leader)) return -1;
        int best = -1;
        float distance = float.PositiveInfinity;
        foreach (var npc in Context.Npcs.Values)
        {
            if (!CanInteract(npc)) continue;
            float d = DistanceSquared(npc, leader);
            if (!(d <= 120f * 120f && d < distance)) continue;
            best = npc.Handle;
            distance = d;
        }
        return best;
    }

    private const float PickRangeSquared = 320f * 320f;
    public static float PickRadius(float viewportHeight) => MathF.Max(72, viewportHeight * 0.13f);
    public static Vector3 PickPoint(Pal5NpcState npc) => npc.Position + Vector3.UnitY * 22;

    // Project into the same viewport pixels as the pointer. A null result
    // excludes points behind the camera without depending on an engine API.
    public int PickNpc(Vector2 pointer, float viewportHeight, Func<Vector3, Vector2?> project)
    {
        if (!CanControl || !Context.Players.TryGetValue(Context.MainPlayerId, out var leader)) return -1;
        int best = -1;
        float radius = PickRadius(viewportHeight);
        float nearest = radius * radius;
        foreach (var npc in Context.Npcs.Values)
        {
            if (!CanInteract(npc) || !(DistanceSquared(npc, leader) <= PickRangeSquared) ||
                project(PickPoint(npc)) is not { } p) continue;
            float d = Vector2.DistanceSquared(p, pointer);
            if (!(d < nearest)) continue;
            best = npc.Handle;
            nearest = d;
        }
        return best;
    }

    public uint? Interact(int handle)
    {
        if (!CanControl ||
            !Context.Npcs.TryGetValue(handle, out var npc) || !CanInteract(npc) ||
            Data.Config.NpcScript(npc.NpcId) is not uint script) return null;
        if (!Director.StartScript(script, new double[] { handle })) return null;
        var delta = npc.Position - Context.Players[Context.MainPlayerId].Position;
        if (delta.X * delta.X + delta.Z * delta.Z > 0.001f)
            Context.PlayerSetAt(Context.MainPlayerId, delta.X, delta.Z);
        Context.SetCurrentNpc(handle);
        _pending = null;
        return script;
    }

    public Pal5HudInfo GetHudInfo()
    {
        if (Context.WideScreen || Context.MoviePlaying || Context.Dialog != null || Context.IsChoiceOpen)
            return new(null, -1);
        return new(Context.PlayerControlled ? Context.MainQuestHint : null, NearestInteractable());
    }

    // Lua can replace or remove the speaker while retaining the same line.
    // The display revision is independent of the voice/advance clock.
    public Pal5DialogInfo GetDialogInfo()
    {
        var line = Context.Dialog;
        var speaker = line?.Speaker is int handle ? Context.Npcs.GetValueOrDefault(handle) : null;
        if (ReferenceEquals(line, _displayLine) && ReferenceEquals(speaker, _displaySpeaker)) return _dialog;
        _displayLine = line;
        _displaySpeaker = speaker;
        bool prequel = Data.Profile == Pal5Profile.Prequel;
        string? sheet = prequel ? null : speaker?.ModelId switch
        {
            1 => "bq-l@",
            2 => "bq-t@",
            4 => "bq-m@",
            8 => "bq-l1@",
            104 => "bq-2NPC2@",
            106 => "bq-2NPC8@",
            _ => null,
        };
        string name = speaker == null ? "" : Data.Config.NpcName(speaker.NpcId) ?? "";
        return _dialog = new(_dialog.Revision + 1, line?.VisibleText, name, sheet,
            Math.Clamp(line?.Expression ?? 0, 0, 19), line is { Side: not 0 })
        {
            PortraitRegion = prequel ? PrequelPortrait(line?.PortraitId ?? 0) : null
        };
    }

    private Pal5UvFrame? PrequelPortrait(int id)
    {
        // Dialogue IDs are one-based. ResolveCard's adjacent-ID fallback would give
        // portraitless lines (e.g. 100) the first expression of another character.
        if (id <= 0 || !Data.UvList.Entries.TryGetValue((uint)(id - 1), out var entry) ||
            entry.Frames.Count == 0) return null;
        var frame = entry.Frames[0];
        return frame.Atlas.Replace('\\', '/').StartsWith("UI/UIP5W/js/", StringComparison.OrdinalIgnoreCase)
            && frame.U0 >= 0 && frame.U0 < frame.U1 && frame.U1 <= 1
            && frame.V0 >= 0 && frame.V0 < frame.V1 && frame.V1 <= 1 ? frame : null;
    }

    public bool WantsVoiceState => Context.Dialog != null &&
        Context.Choice == null && (AutoDialogue || DialogSeconds > 0);

    public void UpdateDialogue(float dt, bool advance, bool voicePlaying)
    {
        if (Context.Dialog is not { } line || Context.Choice != null)
        {
            _line = null;
            return;
        }
        if (!ReferenceEquals(_line, line))
        {
            _line = line;
            _readTime = _afterVoice = 0;
            _hadVoice = false;
        }
        _readTime += dt;
        if (!advance && WantsVoiceState && voicePlaying)
        {
            _hadVoice = true;
            _afterVoice = 0;
            return;
        }
        if (_hadVoice) _afterVoice += dt;
        bool expired = DialogSeconds > 0 && _readTime >= DialogSeconds;
        bool auto = AutoDialogue && (_hadVoice ? _afterVoice >= 0.4f : _readTime >= 3f);
        if (!advance && !expired && !auto) return;
        Context.AdvanceDialog();
        _line = null;
    }

    /// <summary>Debug playback only. Turning it off during the delay leaves all flags untouched.</summary>
    public uint? AdvanceStory(float dt)
    {
        if (Battle != null || !AutoStory || Director.Error != null) return null;
        if (!Director.Finished)
        {
            _pending = null;
            return null;
        }
        if (_pending == null)
        {
            if (Pal5StoryFlow.Next(Data, Director, Context.StoryProgress) is not uint id ||
                _started.Contains(id)) return null;
            _pending = id;
            _delay = 2;
        }
        _delay -= dt;
        if (_delay > 0) return null;
        uint next = _pending.Value;
        _pending = null;
        if (Context.CanExplore && Context.StoryTrigger == null && Context.ExitTrigger is uint exit &&
            _started.Add(exit) && Director.StartScript(exit)) return exit;
        if (Context.StoryTrigger != next) Pal5StoryFlow.SatisfyGate(Data, Context, next);
        return StartScript(next, resolveMap: Context.StoryTrigger != next) ? next : null;
    }

    public bool StartScript(uint id, bool resolveMap = true)
    {
        if (Battle != null) return false;
        if (resolveMap && Pal5MapResolver.Resolve(Data, id, Context.Scene?.MapId ?? 0) is int map &&
            Context.Scene?.MapId != map) Context.MapChange(0, map);
        if (!Director.StartScript(id)) return false;
        _started.Add(id);
        _pending = null;
        return true;
    }
}
