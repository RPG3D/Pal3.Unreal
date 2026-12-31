namespace Pal5.Core.Game
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Numerics;
    using Pal5.Core.Formats;

    public readonly record struct Pal5MapEvent(uint Script, Vector2 Center, float Radius, double[]? Arguments = null)
    {
        public bool Contains(Vector2 position) => Vector2.DistanceSquared(position, Center) <= Radius * Radius;
    }

    public abstract class Pal5ActorState
    {
        public int ModelId { get; init; }
        public Vector3 Position;
        public Vector3 Scale = Vector3.One;
        public bool Visible = true;
        public Vector2 Facing = new(0f, -1f);
        public int IdleAnimation = 200;
        public int Animation = -1;
        public float AnimationTime;
        public float AnimationSpeed = 1f;
        public Dictionary<int, int>? RefItems { get; internal set; }
        public void AttachItem(int slot, int modelId)
        {
            if (modelId > 0) (RefItems ??= new())[slot] = modelId;
        }
        public bool AnimationDone = true;
        internal Pal5AnimationBinding? Clip;
        /// <summary>False when the current animation id has no role-index clip
        /// (the renderer then shows the bind pose, a visible T-pose).</summary>
        public bool HasAnimationClip => Clip != null;
        internal bool MovingAnimation;
        internal Queue<(int From, int To)>? Chain;
    }

    public sealed class Pal5NpcState : Pal5ActorState
    {
        public Pal5Roamer? Roamer { get; internal set; }
        public int Handle { get; init; }
        public int NpcId { get; init; }
        public Vector3? MoveTarget;
        /// <summary>Script speed multiplier from npc.SetSpeed (retail default 1).</summary>
        public float Speed = 1f;
        internal float MoveSpeed;
        internal bool MoveRun;
        internal bool FloatingMove;
        public int Appear;
        /// <summary>npc.Disable(handle): hide the touch interaction; the model stays visible.</summary>
        public bool Disabled;
        internal Vector2? TurnTarget;
        internal bool TurningAnimation;
        public bool IsMoving => MoveTarget.HasValue;
        // Autonomous route from npc.SetPatrolType/AddPatrolPoint. Type 10
        // walks the points once and stops; type 1 ping-pongs two points;
        // types 0 and 2 loop the route.
        public List<(Vector2 Point, float Wait)>? PatrolPoints;
        public int PatrolType;
        internal int PatrolIndex;
        internal float PatrolWait;
        internal bool PatrolForward = true;
        internal bool PatrolActive;
        internal bool PatrolLegActive;
        internal bool PatrolConfigured;
    }

    public sealed class Pal5PlayerState : Pal5ActorState
    {
        public Vector3 FormationOffset;
        internal float BlockedSeconds;
        internal float RetrySeconds;
    }

    public sealed class Pal5DialogState
    {
        public int? Speaker { get; init; }
        public string Text { get; init; } = string.Empty;
        public string VisibleText { get; init; } = string.Empty;
        public int Side { get; init; }
        public int PortraitId { get; init; }
        public int Expression { get; init; }
        public float FontSize { get; init; } = 18f;
        // Retained for existing host adapters. ui.Message now raises MessageRequested.
        public bool IsMessage { get; init; }
        public float Duration { get; init; }
    }

    public sealed class Pal5ChoiceState
    {
        public string Prompt { get; init; } = string.Empty;
        public List<string> Options { get; init; } = new();
        public int FlagId { get; init; }
    }

    public sealed record Pal5ChoiceRecord(
        int FlagId, string Prompt, string[] Options, int Picked, int Value, int MapId, int Progress);

    public sealed class Pal5CameraLerp
    {
        public Vector3 FromEye;
        public Vector3 FromLook;
        public Vector3 ToEye;
        public Vector3 ToLook;
        public float Duration;
        public float Elapsed;
    }

    /// <summary>An effect spawned by npc.CreateSE / global.CreateSE.</summary>
    public sealed class Pal5ScriptEffect
    {
        public int Serial { get; init; }
        public int EffectId { get; init; }
        /// <summary>0 for a world effect; otherwise the owning NPC handle.</summary>
        public int NpcHandle { get; init; }
        public Vector3 Position { get; internal set; }
        public float Rotation { get; init; }
        public float Scale { get; init; } = 1f;
        public bool Visible { get; internal set; } = true;
        public bool Running { get; internal set; } = true;
    }

    /// <summary>
    /// PAL5 story state and command implementations. The Lua bridge calls
    /// these methods; the frontend polls the public state each frame.
    /// </summary>
    public sealed partial class Pal5ScriptContext
    {
        private readonly Dictionary<int, int> _flags = new();
        private readonly Dictionary<int, Pal5NpcState> _npcs = new();
        private readonly Dictionary<int, Pal5PlayerState> _players = new();
        private bool _formationDirty = true;
        private readonly Stack<(Vector3 Eye, Vector3 Look)> _savedCameras = new();
        private readonly List<Pal5ScriptEffect> _scriptEffects = new();
        private int _nextEffectSerial = 1;
        private int _mainPlayer = 1;
        private int _currentNpcHandle = -1;

        private float _pendingLerpMs;
        private Pal5CameraLerp? _lerp;
        private int? _bindNpc;
        private Vector3? _playerMoveTarget;
        private float _playerMoveSpeed = 160f;
        private bool _playerRuns = true;
        private Vector3 _bindEyeOffset;
        private Vector3 _bindLookOffset;
        private float _fadeAlpha;
        private float _fadeTarget;
        private float _fadeSpeed = 1f;
        private float _dialogTimer;
        private float _shakeTimer;
        private float _shakeStrength;
        private bool _startMenuClosed;

        public Pal5ScriptContext(Pal5GameData data)
        {
            _data = data;
            CameraEye = new Vector3(0f, 0f, 0f);
            CameraLook = new Vector3(0f, 0f, 1f);
        }

        private Pal5GameData? _data;
        public Pal5GameData Data => _data ?? throw new ObjectDisposedException(nameof(Pal5ScriptContext));
        public Pal5Scene? Scene { get; private set; }
        public IReadOnlyDictionary<int, Pal5NpcState> Npcs => _npcs;
        public IReadOnlyDictionary<int, Pal5PlayerState> Players => _players;
        public IReadOnlyList<Pal5ScriptEffect> ScriptEffects => _scriptEffects;

        /// <summary>Script id of the currently controlled party member.</summary>
        public int MainPlayerId => _players.ContainsKey(_mainPlayer)
            ? _mainPlayer
            : _players.Count > 0 ? _players.Keys.Min() : 1;
        public IReadOnlyDictionary<int, int> Flags => _flags;

        public Vector3? FollowAnchor { get; private set; }
        public Vector3 CameraEye { get; private set; }
        public Vector3 CameraLook { get; private set; }
        public float FadeAlpha => _fadeAlpha;
        public bool FadeWhite { get; private set; }
        // Retail projection m00=1.5 at 16:9. UE expects the horizontal angle.
        public float CameraFieldOfView { get; private set; } = Pal5FollowCamera.DefaultHorizontalFov;
        public float MotionSpeed { get; private set; } = 1f;
        public bool WideScreen { get; private set; }
        public int QuestId { get; private set; }
        private int _mainQuestId;
        public string? MainQuestHint => _mainQuestId == 0 ? null : Data.Config.QuestHint(_mainQuestId);
        public int NameSeId { get; private set; }
        public int NameSeRevision { get; private set; }
        public int CameraSeId { get; private set; }
        public int CameraSeOwner { get; private set; }
        public int CameraSeRevision { get; private set; }
        public float CameraSeRemaining { get; private set; }
        public float MusicVolume { get; private set; }
        public int MusicId { get; private set; } = -1;
        public int MovieId { get; private set; } = -1;
        public bool MoviePlaying { get; private set; }
        public float ShakeSeconds => _shakeTimer;
        public float ShakeStrength => _shakeStrength;
        public Pal5DialogState? Dialog { get; private set; }
        public Pal5ChoiceState? Choice { get; private set; }
        public bool IsChoiceOpen => Choice != null;
        public int WeatherType { get; private set; }
        public int WeatherCount { get; private set; } = 240;
        public float WeatherSpeed { get; private set; } = 1f;
        public int WeatherRevision { get; private set; }
        public float DialogFontSize { get; private set; } = 18f;
        public bool StartMenuClosed => _startMenuClosed;
        public int SceneVersion { get; private set; }
        public int DialogsShown { get; private set; }
        public bool Finished { get; private set; }

        public float SleepSeconds { get; private set; }
        public bool IsSleeping => SleepSeconds > 0f;
        public bool AutoAdvanceDialogs { get; set; }
        // Automated runs (CLI, story seek, tests) answer ui.DialogChoose /
        // ui.PopoChoose immediately instead of waiting for the choice UI.
        public bool AutoChoose { get; set; }
        public Func<Pal5ChoiceState, int>? ChoiceSelector { get; set; }
        public List<Pal5ChoiceRecord> ChoicesMade { get; } = new();

        public event Action<int, float, double>? MusicRequested;
        public event Action<double, float?, float>? MusicFadeInRequested;
        public event Action<double, float?, float>? MusicFadeOutRequested;
        public event Action<int, float>? SoundRequested;
        public event Action<int, float>? SoundLoopRequested;
        public event Action<IReadOnlyList<Pal5TextRun>>? MessageRequested;
        public event Action<int>? VoiceRequested;
        public event Action? VoiceStopRequested;
        public event Action<int>? MovieRequested;
        public event Action<int, float>? CameraSeRequested;
        public event Action? SceneChanged;

        // A retired Lua thread may still hold a host delegate. Detach the
        // session without mutating map/data objects shared by a save probe.
        internal void ReleaseRuntime()
        {
            MusicRequested = null;
            MusicFadeInRequested = MusicFadeOutRequested = null;
            SoundRequested = SoundLoopRequested = null;
            MessageRequested = null;
            VoiceRequested = null;
            VoiceStopRequested = null;
            MovieRequested = null;
            CameraSeRequested = null;
            SceneChanged = null;
            ChoiceSelector = null;
            Dialog = null;
            Choice = null;
            FollowAnchor = null;
            _npcs.Clear();
            _players.Clear();
            _flags.Clear();
            _items.Clear();
            _events.Clear();
            _insideEvents.Clear();
            _savedCameras.Clear();
            _scriptEffects.Clear();
            ChoicesMade.Clear();
            Scene = null;
            _data = null;
        }

        public void MarkFinished()
        {
            if (Finished) return;
            Finished = true;
            _handoff = null;
            // Map exits can change map and camera without another Control(1).
            // Arm events only after Lua has finished placing the party.
            if (PlayerControlled) PrepareExploration();
        }

        public void ResetFinished()
        {
            // All entry points (NPC, map, debug) transfer control before Lua runs.
            if (CanExplore) PlayerStop();
            Finished = false;
            _handoff = null;
        }

        public void SetSleep(float seconds) => SleepSeconds = MathF.Max(0f, seconds);

        public float CameraLerpRemaining => _lerp == null ? 0f : MathF.Max(0f, _lerp.Duration - _lerp.Elapsed);

        public void CompleteCameraLerp()
        {
            if (_lerp != null)
            {
                ApplyCamera(_lerp.ToEye, _lerp.ToLook);
                _lerp = null;
            }

            _pendingLerpMs = 0f;
        }

        public void Update(float deltaSeconds)
        {
            if (SleepSeconds > 0f) SleepSeconds = MathF.Max(0f, SleepSeconds - deltaSeconds);

            if (_fadeAlpha != _fadeTarget)
            {
                float step = MathF.Max(0.001f, _fadeSpeed) * deltaSeconds;
                _fadeAlpha = _fadeTarget > _fadeAlpha
                    ? MathF.Min(_fadeTarget, _fadeAlpha + step)
                    : MathF.Max(_fadeTarget, _fadeAlpha - step);
            }

            if (_shakeTimer > 0f) _shakeTimer = MathF.Max(0f, _shakeTimer - deltaSeconds);

            if (CameraSeRemaining > 0f)
            {
                CameraSeRemaining = MathF.Max(0f, CameraSeRemaining - deltaSeconds);
                if (CameraSeRemaining <= 0f) CameraSeClear();
            }

            UpdateCameraLerp(deltaSeconds);
            float motionSeconds = deltaSeconds * MotionSpeed;
            UpdateNpcs(motionSeconds);
            UpdatePlayers(motionSeconds);

            if (Dialog != null && (AutoAdvanceDialogs || Dialog.Duration > 0))
            {
                _dialogTimer += deltaSeconds;
                if (_dialogTimer >= (AutoAdvanceDialogs ? 0.15f : Dialog.Duration)) CloseDialog();
            }
        }

        public void AdvanceDialog() => CloseDialog();

        public void CloseDialog()
        {
            if (Dialog != null) VoiceStopRequested?.Invoke();
            Dialog = null;
            _dialogTimer = 0f;
        }

        public bool IsDialogOpen => Dialog != null;

        private long _npcAtMisses;

        public bool NpcAt(double handle, double x, double? y, double z)
        {
            if (!_npcs.TryGetValue((int)handle, out Pal5NpcState? npc)) return true;
            // PAL5 scripts often MoveTo a point a few units away from the
            // coordinate they then wait for (m026_2 uses 3338 vs 3341), so the
            // arrival test must be looser than one world unit.
            bool matchesXZ = MathF.Abs(npc.Position.X - (float)x) <= 4f && MathF.Abs(npc.Position.Z - (float)z) <= 4f;
            bool matches = matchesXZ && (y is not double expectedY || MathF.Abs(npc.Position.Y - (float)expectedY) <= 4f);
            if (!matches && (++_npcAtMisses % 5000) == 0)
            {
                Console.WriteLine($"[PAL5] wait npc {handle} want=({x:0},{z:0}) at=({npc.Position.X:0},{npc.Position.Z:0}) " +
                                  $"move={(npc.MoveTarget is Vector3 target ? $"({target.X:0},{target.Z:0})" : "none")} " +
                                  $"visible={npc.Visible} anim={npc.Animation}");
            }

            return matches;
        }

        public bool NpcAnimationDone(double handle, double animation) =>
            !_npcs.TryGetValue((int)handle, out var npc) || npc.AnimationDone ||
            (animation > 0 && npc.Animation != (int)animation);

        public bool NpcTurnDone(double handle) =>
            !_npcs.TryGetValue((int)handle, out var npc) || npc.TurnTarget == null;

        // ---- global -------------------------------------------------

        public void Print(string text) => Console.WriteLine($"[PAL5 script] {text}");

        // BeginScene enters cutscene mode. Both games select the actual
        // destination in a subsequent map.Change[NoScript] call.
        public void BeginScene(double sceneId)
        {
        }

        public void EndScene(double sceneId)
        {
        }

        public void SetWideScreen(double on) => WideScreen = on != 0;

        public void PlayMusic(double musicId, double volume, double fadeMilliseconds = 0)
        {
            int id = (int)musicId;
            MusicId = id;
            MusicVolume = (float)volume;
            MusicRequested?.Invoke(id, (float)volume, Math.Max(0, fadeMilliseconds));
        }

        public double GetMusicId() => MusicId;

        public void MusicFadeIn(double milliseconds, double? from = null, double to = 100) =>
            MusicFadeInRequested?.Invoke(Math.Max(0, milliseconds),
                from.HasValue ? (float)Math.Clamp(from.Value, 0, 100) : null, (float)Math.Clamp(to, 0, 100));

        // Fading only changes the current stream's volume; keep MusicId so a
        // following MusicFadeIn (or a save/battle restore) knows the track.
        public void MusicFadeOut(double milliseconds, double? from = null, double to = 0) =>
            MusicFadeOutRequested?.Invoke(Math.Max(0, milliseconds),
                from.HasValue ? (float)Math.Clamp(from.Value, 0, 100) : null, (float)Math.Clamp(to, 0, 100));

        public void PlaySound(double soundId, double volume) => SoundRequested?.Invoke((int)soundId, (float)volume);

        public void PlaySoundLoop(double soundId, double volume) =>
            SoundLoopRequested?.Invoke((int)soundId, (float)volume);

        public void StopLastSound()
        {
            SoundRequested?.Invoke(-1, 0f);
        }

        public void PlayCg(double movieId)
        {
            MovieId = (int)movieId;
            MoviePlaying = true;
            MovieRequested?.Invoke(MovieId);
        }

        public void EndMovie()
        {
            MoviePlaying = false;
        }

        // ---- flag ---------------------------------------------------

        private int _flagRevision;

        /// <summary>Bumped whenever any flag value changes; lets callers retry
        /// guarded scripts after a side flag (e.g. 6013) changed.</summary>
        public int FlagRevision => _flagRevision;

        public void FlagSet(double flag, double value)
        {
            int key = (int)flag;
            int next = (int)value;
            if (!_flags.TryGetValue(key, out int previous) || previous != next) _flagRevision++;
            _flags[key] = next;
        }

        public double FlagGet(double flag) => _flags.TryGetValue((int)flag, out int value) ? value : 0;

        // ---- player -------------------------------------------------

        public void PlayerCreate(double modelId, double x, double z)
        {
            int slot = (int)modelId;
            var position = new Vector3((float)x, Scene?.ActorHeightAt((float)x, (float)z) ?? 0f, (float)z);
            var player = new Pal5PlayerState { ModelId = Data.Config.PartyModel(slot), Position = position };
            _players[slot] = player;
            _formationDirty = true;
            PlayAnimation(player, player.IdleAnimation);
        }

        public void PlayerSetPos(double x, double z)
        {
            PlayerStop();
            EnsureFormation();
            int leader = MainPlayerId;
            foreach (var (key, player) in _players)
            {
                if (key == leader)
                {
                    float y = Scene?.ActorHeightAt((float)x, (float)z) ?? 0f;
                    player.Position = new Vector3((float)x, y, (float)z);
                    Trail?.Relocate(player.Position);
                }
                else
                {
                    float px = (float)x + player.FormationOffset.X;
                    float pz = (float)z + player.FormationOffset.Z;
                    player.Position = new Vector3(px, Scene?.ActorHeightAt(px, pz) ?? 0f, pz);
                }
            }
        }

        public void PlayerSetMoveMode(double mode) => _playerRuns = mode != 0;

        public void PlayerMoveTo(double x, double z, bool backwards = false)
        {
            if (!_players.TryGetValue(MainPlayerId, out Pal5PlayerState? leader)) return;
            EnsureFormation();
            var target = new Vector3((float)x, Scene?.ActorHeightAt((float)x, (float)z) ?? 0f, (float)z);
            if (!backwards)
                leader.Facing = NormalizeFacing(target.X - leader.Position.X, target.Z - leader.Position.Z);
            _playerMoveTarget = target;
            foreach (var player in _players.Values)
            {
                player.Facing = leader.Facing;
                PlayAnimation(player, _playerRuns && !backwards ? 202 : 201, moving: true);
            }
        }

        public void PlayerSetMoveSpeed(double speed) =>
            _playerMoveSpeed = Math.Clamp((float)speed, 10f, 1000f);

        public bool PlayerAt(double x, double z)
        {
            if (!_players.TryGetValue(MainPlayerId, out Pal5PlayerState? leader)) return true;
            return MathF.Abs(leader.Position.X - (float)x) <= 4f &&
                   MathF.Abs(leader.Position.Z - (float)z) <= 4f;
        }

        public (double X, double Y, double Z) PlayerGetPos(double modelId)
        {
            if (_players.TryGetValue((int)modelId, out Pal5PlayerState? player))
                return (player.Position.X, player.Position.Y, player.Position.Z);
            return (0, 0, 0);
        }

        public (double X, double Z) NpcGetAt(double handle)
        {
            if (_npcs.TryGetValue((int)handle, out Pal5NpcState? npc))
                return (npc.Facing.X, npc.Facing.Y);
            return (0, 0);
        }

        /// <summary>Handle of the NPC whose touch script is currently running.</summary>
        public int CurrentNpcHandle => _currentNpcHandle;

        public void SetCurrentNpc(double handle) => _currentNpcHandle = (int)handle;

        /// <summary>Scripts call npc.GetCurrentID() with no arguments inside touch results.</summary>
        public double NpcGetCurrentId() => _currentNpcHandle;

        public void PlayerSetVisible(double modelId, double visible)
        {
            if (_players.TryGetValue((int)modelId, out Pal5PlayerState? player)) player.Visible = visible != 0;
        }

        public void PlayerRemove(double modelId)
        {
            if (_players.Remove((int)modelId)) _formationDirty = true;
        }

        public void PlayerSetAt(double modelId, double dx, double dz)
        {
            if (_players.TryGetValue((int)modelId, out Pal5PlayerState? player))
            {
                player.Facing = NormalizeFacing((float)dx, (float)dz);
            }
        }

        public void PlayerSetAnim(double modelId, double animation)
        {
            if (_players.TryGetValue((int)modelId, out var player))
                PlayAnimation(player, (int)animation);
        }

        public void PlayerStop()
        {
            _playerMoveTarget = null;
            foreach (var player in _players.Values)
            {
                player.BlockedSeconds = player.RetrySeconds = 0;
                if (player.MovingAnimation) PlayAnimation(player, player.IdleAnimation);
            }
        }

        public bool PlayerControlled { get; private set; }
        public Pal5Trail? Trail { get; private set; }
        public uint? StoryTrigger { get; private set; }
        public uint? ExitTrigger { get; private set; }
        // Lua owns movement permission. A missing local story or exit must
        // never disable the stick after Control(1).
        public bool CanExplore => PlayerControlled && Finished && Scene != null &&
            _players.TryGetValue(MainPlayerId, out var leader) && leader.Visible &&
            Dialog == null && Choice == null && !MoviePlaying;
        private readonly HashSet<int> _insideEvents = new();
        private Vector2 _walkForward;
        private (int Leader, Vector2 Point)? _handoff;

        public void PlayerControl(double on)
        {
            if (on == 0 && CanExplore) PlayerStop();
            PlayerControlled = on != 0;
            // A nested map change can hand control back before the caller
            // runs its own func_end with coordinates from the previous map.
            // Only repair a second blocked handoff in the same script chain.
            if (!PlayerControlled || Finished) _handoff = null;
            else if (_players.TryGetValue(MainPlayerId, out var leader))
            {
                var point = new Vector2(leader.Position.X, leader.Position.Z);
                if (_handoff is { } prior && prior.Leader == MainPlayerId && prior.Point != point &&
                    Scene?.WalkGrid is { } grid && !grid.Allows(point) && grid.Allows(prior.Point))
                {
                    PlayerSetPos(prior.Point.X, prior.Point.Y);
                    point = prior.Point;
                }
                _handoff = (MainPlayerId, point);
            }
            Trail = null;
            StoryTrigger = ExitTrigger = null;
            if (PlayerControlled && Finished) PrepareExploration();
        }

        private void PrepareExploration()
        {
            Trail = null;
            StoryTrigger = ExitTrigger = null;
            if (Scene == null || !_players.TryGetValue(MainPlayerId, out var player)) return;
            var profile = Data.Profile;
            var route = profile.Route(Scene.Name, StoryProgress);
            uint script = route.Script;
            if (script == 0 && profile == Pal5Profile.Original)
                script = Pal5StoryFlow.ByProgress(StoryProgress);
            // Route hints are for debug playback; physical movement still
            // dispatches the actual map event, including its arguments.
            if (profile.ExitHint(Scene.Name, StoryProgress) is uint exit &&
                _events.Any(e => e.Script == exit)) ExitTrigger = exit;
            _walkForward = NormalizeFacing(CameraLook.X - CameraEye.X, CameraLook.Z - CameraEye.Z);
            if (route.Trail != null)
            {
                if (Scene.Paths == null || !Scene.Paths.Tracks.TryGetValue(route.Trail, out var path) ||
                    path.Points.Length < 2) return;
                Trail = new Pal5Trail(Scene, path.Points, player.Position);
            }
            // Resolve static geometry at handoff, before the first input.
            _ = Scene.CollisionMesh;
            _ = Scene.WalkGrid;
            if (_events.Any(e => e.Script == script)) StoryTrigger = script;
            // A spawn, restore or scripted reposition inside a door is not an
            // entry. Wait for the player to leave that region and re-enter.
            _insideEvents.Clear();
            var spawn = new Vector2(player.Position.X, player.Position.Z);
            for (int i = 0; i < _events.Count; i++)
                if (_events[i].Contains(spawn)) _insideEvents.Add(i);
        }

        public void TurnCamera(float radians)
        {
            if (!CanExplore || Trail != null || !float.IsFinite(radians)) return;
            _walkForward = Vector2.Transform(_walkForward, Matrix3x2.CreateRotation(radians));
        }

        // Return a script only on entering its registered radius. Movement
        // remains in the core so CLI, RC, touch and keyboard share the same steps.
        public Pal5MapEvent? MovePlayer(Vector2 input, float dt)
        {
            if (!CanExplore || Scene == null || !_players.TryGetValue(MainPlayerId, out var actor)) return null;
            dt = Math.Clamp(dt, 0, 0.1f);
            var old = actor.Position;
            if (input.LengthSquared() > 0.01f)
            {
                if (input.LengthSquared() > 1) input = Vector2.Normalize(input);
                Vector2 step = input * (Data.Profile.ManualMoveSpeed * dt);
                if (Trail != null) actor.Position = Trail.Step(Scene, old, step);
                else
                {
                    // Local exploration around the handoff, without a path rail.
                    var right = new Vector2(-_walkForward.Y, _walkForward.X);
                    var delta = _walkForward * step.Y + right * step.X;
                    actor.Position = Scene.MoveAndSlide(old, delta);
                }
            }
            var point = new Vector2(actor.Position.X, actor.Position.Z);
            UpdateLocomotion(actor, point - new Vector2(old.X, old.Z), input.LengthSquared() > .36f);

            // A stationary or wall-blocked leader can still have a trailing party.
            if (_players.Count > 1 && _playerMoveTarget == null && !WideScreen && dt > 0)
                FollowParty(Scene, actor, dt);

            SetFollowCamera(actor);
            // One event per entry. Track registrations, not just script IDs:
            // different doors may call the same Lua function with different IDs.
            Pal5MapEvent? entered = null;
            for (int i = 0; i < _events.Count; i++)
            {
                var gate = _events[i];
                if (!gate.Contains(point)) _insideEvents.Remove(i);
                else if (_insideEvents.Add(i) && (!entered.HasValue || gate.Script == StoryTrigger))
                    entered = gate;
            }
            return entered;
        }

        /// <summary>
        /// Place the free-roam camera on the leader before the first visible
        /// frame after a map change. Without this the cover is removed while
        /// CameraEye/CameraLook still hold the previous map's coordinates.
        /// </summary>
        public void SnapFollowCamera()
        {
            if (!CanExplore || _lerp != null || _bindNpc != null) return;
            if (Scene != null && _players.TryGetValue(MainPlayerId, out var actor))
                SetFollowCamera(actor);
        }

        private void SetFollowCamera(Pal5PlayerState actor)
        {
            if (Scene == null) return;
            var (eye, look) = Pal5FollowCamera.Desired(Scene, actor.Position, Trail?.Forward ?? _walkForward);
            SetCameraPose(eye, look);
            FollowAnchor = actor.Position;
        }

        // Reserve existing slots even when a party member is temporarily hidden.
        // A legacy save must still round-trip unchanged until gameplay resumes.
        private void EnsureFormation()
        {
            if (!_formationDirty) return;
            _formationDirty = false;
            int leader = MainPlayerId;
            var occupied = new HashSet<Vector3> { Vector3.Zero };
            foreach (var (id, player) in _players.OrderBy(pair => pair.Key))
            {
                if (id == leader)
                {
                    player.FormationOffset = default;
                    continue;
                }
                if (occupied.Add(player.FormationOffset)) continue;
                player.FormationOffset = FreeFormationOffset();
                occupied.Add(player.FormationOffset);
            }
        }

        private Vector3 FreeFormationOffset()
        {
            int leader = MainPlayerId;
            return FreeFormationOffset(offset => _players.Any(pair =>
                pair.Key != leader && pair.Value.FormationOffset == offset));
        }

        internal static Vector3 FreeFormationOffset(Func<Vector3, bool> occupied)
        {
            for (int slot = 0; ; slot++)
            {
                // First row: left/right. Subsequent rows: center, left, right.
                int row = (slot + 1) / 3 + 1;
                int side = (slot % 3) switch { 0 => -1, 1 => 1, _ => 0 };
                var offset = new Vector3(side * 28f * row, 0, 38f * row);
                if (!occupied(offset)) return offset;
            }
        }

        private const float PartyGap = 20f;

        // Within the separation radius, return the nearest neighbour and its
        // distance. Compare only horizontal movement, as in the walk grid.
        private float PartyClearance(Pal5PlayerState member, Vector3 position, out Vector2 away)
        {
            away = default;
            float best = PartyGap * PartyGap;
            foreach (var other in _players.Values)
            {
                if (other == member || !other.Visible) continue;
                var delta = new Vector2(position.X - other.Position.X, position.Z - other.Position.Z);
                float squared = delta.LengthSquared();
                if (squared >= best) continue;
                best = squared;
                away = delta;
            }
            return MathF.Sqrt(best);
        }

        private void FollowParty(Pal5Scene scene, Pal5PlayerState leader, float dt)
        {
            bool firstStep = _formationDirty;
            EnsureFormation();
            const float warpDistance = 200f;
            foreach (var member in _players.Values)
            {
                if (member == leader || !member.Visible) continue;
                var delta = leader.Position - member.Position;
                var toward = new Vector2(delta.X, delta.Z);
                float distance = toward.Length();
                float spacing = Math.Max(28f, member.FormationOffset.Length());
                float excess = distance - spacing;
                bool far = delta.LengthSquared() > warpDistance * warpDistance;
                member.RetrySeconds = Math.Max(0, member.RetrySeconds - dt);
                float gap = PartyClearance(member, member.Position, out var away);
                bool crowded = gap < PartyGap;
                if (!far && !crowded && excess <= 0.01f && Math.Abs(delta.Y) < spacing)
                {
                    member.BlockedSeconds = 0;
                    if (member.MovingAnimation) PlayAnimation(member, member.IdleAnimation);
                    continue;
                }

                bool stuck = member.BlockedSeconds >= 1f;
                // Repair coincident spawns once. Passing through a follower
                // on a U-turn must never cause an instant regroup.
                bool overlap = firstStep && gap < 0.01f;
                if ((far || stuck || overlap) && member.RetrySeconds == 0)
                {
                    if (TryRegroup(scene, leader, member, spacing))
                    {
                        member.BlockedSeconds = 0;
                        if (member.MovingAnimation) PlayAnimation(member, member.IdleAnimation);
                        continue;
                    }
                    // A very narrow ledge may have no free landing. Keep trying
                    // to walk, but don't repeat the whole search every frame.
                    member.RetrySeconds = 0.5f;
                }

                var before = member.Position;
                var direction = crowded ? away : toward;
                if (crowded && direction.LengthSquared() < 0.0001f)
                    direction = new Vector2(member.FormationOffset.X, member.FormationOffset.Z);
                // Clear the boundary by a small margin. A sub-millimetre
                // remainder can otherwise round back to the same world position.
                float step = Math.Min(crowded ? PartyGap + 0.5f - gap : excess, 190f * dt);
                if (step > 0 && direction.LengthSquared() > 0)
                {
                    // A crowded follower may need several steps to get clear.
                    // Allow partial progress, then try either side if blocked.
                    var advance = Vector2.Normalize(direction) * step;
                    float angle = member.FormationOffset.X < 0 ? -MathF.PI / 4 : MathF.PI / 4;
                    for (int i = 0; i < 3; i++)
                    {
                        var move = i == 0 ? advance : Vector2.Transform(advance,
                            Matrix3x2.CreateRotation(i == 1 ? angle : -angle));
                        var next = scene.MoveAndSlide(before, move);
                        float clearance = PartyClearance(member, next, out _);
                        if (crowded ? clearance <= gap : clearance < PartyGap) continue;
                        if (next == before) continue;
                        member.Position = next;
                        break;
                    }
                }
                var motion = new Vector2(member.Position.X - before.X, member.Position.Z - before.Z);
                bool progress = crowded ? motion.LengthSquared() > 0.000001f :
                    step > 0 && Vector2.Dot(motion, toward) > 0.1f * step * distance;
                member.BlockedSeconds = !progress && (crowded || excess > 12f || Math.Abs(delta.Y) >= spacing)
                    ? member.BlockedSeconds + dt : 0;
                UpdateLocomotion(member, motion, leader.Animation != 201 || excess >= 12f);
            }
        }

        // Animate only real travel after collision and trail constraints. A stationary
        // frame may end locomotion but must never replace a script-owned pose.
        private void UpdateLocomotion(Pal5PlayerState actor, Vector2 travel, bool run)
        {
            if (travel.LengthSquared() <= .000001f)
            {
                if (actor.MovingAnimation) PlayAnimation(actor, actor.IdleAnimation);
                return;
            }
            actor.Facing = Vector2.Normalize(travel);
            int animation = run ? 202 : 201;
            if (!actor.MovingAnimation || actor.Animation != animation)
                PlayAnimation(actor, animation, moving: true);
        }

        private bool TryRegroup(Pal5Scene scene, Pal5PlayerState leader, Pal5PlayerState member, float spacing)
        {
            // Sweep outwards from the leader, never down from the sky. This
            // uses the same wall, step, support surface and BPD tests as input.
            var forward = NormalizeFacing(leader.Facing.X, leader.Facing.Y);
            var right = new Vector2(-forward.Y, forward.X);
            var offset = member.FormationOffset;
            var preferred = offset == Vector3.Zero ? -forward * spacing :
                right * offset.X - forward * offset.Z;
            for (int i = 0; i < 8; i++)
            {
                var direction = Vector2.Transform(preferred, Matrix3x2.CreateRotation(i * MathF.PI / 4));
                var candidate = scene.MoveAndSlide(leader.Position, direction);
                var point = new Vector2(candidate.X, candidate.Z);
                if (scene.WalkGrid?.Allows(point) == false) continue;
                if (PartyClearance(member, candidate, out _) < PartyGap) continue;
                member.Position = candidate;
                member.Facing = forward;
                return true;
            }
            return false;
        }

        public double PlayerIsInTeam(double modelId) => _players.ContainsKey((int)modelId) ? 1 : 0;

        private readonly Dictionary<int, int> _items = new();
        public double PlayerGetItemCount(double itemId) => _items.GetValueOrDefault((int)itemId);

        public void PlayerAddItem(double itemId, double amount)
        {
            int id = (int)itemId;
            if (id > 0) _items[id] = Math.Max(0, _items.GetValueOrDefault(id) + (int)amount);
        }

        public double PlayerGetMainPlayer() => MainPlayerId;

        public void PlayerSetMainPlayer(double slotId)
        {
            int id = (int)slotId;
            if (id > 0 && id != _mainPlayer)
            {
                _mainPlayer = id;
                _formationDirty = true;
            }
        }

        public double PlayerGetWeaponModelId() => 0;

        public void PlayerAdd(double modelId, double x, double z)
        {
            int id = (int)modelId;
            if (_players.ContainsKey(id)) return;

            // Adding the selected player back can change MainPlayerId. Resolve
            // that first so the leader gets the exact Lua position.
            var player = new Pal5PlayerState { ModelId = Data.Config.PartyModel(id) };
            _players.Add(id, player);
            if (id != MainPlayerId) player.FormationOffset = FreeFormationOffset();
            float fx = (float)x + player.FormationOffset.X, fz = (float)z + player.FormationOffset.Z;
            player.Position = new Vector3(fx, Scene?.ActorHeightAt(fx, fz) ?? 0f, fz);
            _formationDirty = true;
            PlayAnimation(player, player.IdleAnimation);
        }

        // Lua uses percentages (m001_5 ends its slow-motion sequence with 100).
        // Scale motion once, keeping dialog timers, waits and camera lerps on real time.
        public void SetMotionSpeed(double percent) =>
            MotionSpeed = Math.Clamp((float)percent / 100f, 0.01f, 10f);

        // ---- npc ----------------------------------------------------

        public void NpcCreate(double npcId, double handle, double x, double z) =>
            NpcCreateFloat(npcId, handle, x, Scene?.ActorHeightAt((float)x, (float)z) ?? 0f, z);

        public void NpcSetPos(double handle, double x, double z)
        {
            if (!_npcs.TryGetValue((int)handle, out Pal5NpcState? npc)) return;
            npc.MoveTarget = null;
            npc.PatrolActive = npc.PatrolLegActive = false;
            if (npc.MovingAnimation) PlayAnimation(npc, npc.IdleAnimation);
            npc.Position = new Vector3((float)x, Scene?.NpcHeightAt(npc, (float)x, (float)z) ?? 0f, (float)z);
        }

        public void NpcSetPos3D(double handle, double x, double y, double z)
        {
            if (!_npcs.TryGetValue((int)handle, out Pal5NpcState? npc)) return;
            npc.MoveTarget = null;
            npc.PatrolActive = npc.PatrolLegActive = false;
            if (npc.MovingAnimation) PlayAnimation(npc, npc.IdleAnimation);
            npc.Position = new Vector3((float)x, (float)y, (float)z);
        }

        // Retail CCharacter stores npc.SetSpeed as a multiplier at +0x408 and
        // the walk/run target states scale it by 40/100 units per second.
        private const float NpcWalkBaseSpeed = 40f;
        private const float NpcRunBaseSpeed = 100f;

        private static float NpcMoveSpeedUnits(Pal5NpcState npc, bool run) =>
            (run ? NpcRunBaseSpeed : NpcWalkBaseSpeed) * MathF.Max(0f, npc.Speed);

        public void NpcMoveTo(double handle, double x, double z, bool run, bool backwards = false)
        {
            if (!_npcs.TryGetValue((int)handle, out Pal5NpcState? npc)) return;
            float fx = (float)x, fz = (float)z;
            npc.PatrolActive = npc.PatrolLegActive = false;
            EndTurn(npc);
            if (!backwards) npc.Facing = NormalizeFacing(fx - npc.Position.X, fz - npc.Position.Z);
            npc.FloatingMove = false;
            npc.MoveTarget = new Vector3(fx, Scene?.NpcHeightAt(npc, fx, fz) ?? 0f, fz);
            npc.MoveRun = run;
            npc.MoveSpeed = NpcMoveSpeedUnits(npc, run);
            PlayAnimation(npc, run ? 202 : 201, moving: true);
        }

        public void NpcCreateFloat(double npcId, double handle, double x, double y, double z)
        {
            int id = (int)npcId;
            int modelId = Data.Config.NpcModel(id) ?? id;
            int idleAnimation = Data.Config.NpcIdleAnimations.GetValueOrDefault(id, 200);
            // Effect/prop NPCs (e.g. the scene-transition arrow 1375) have no
            // character action 200; their model carries only animation 0.
            if (Data.RoleIndex.Animation((uint)modelId, idleAnimation) == null &&
                Data.RoleIndex.Animation((uint)modelId, 0) != null)
                idleAnimation = 0;
            var npc = new Pal5NpcState
            {
                Handle = (int)handle,
                NpcId = id,
                // Zero yaw is +Z, matching npc.SetRot(handle, 0). Scripts can
                // leave one side of a confrontation at this default.
                Facing = Vector2.UnitY,
                Scale = Data.Config.NpcScales.GetValueOrDefault(id, Vector3.One),
                IdleAnimation = idleAnimation,
                ModelId = modelId,
                Position = new Vector3((float)x, (float)y, (float)z),
            };
            Scene?.Platforms.Remove(npc.Handle);
            _npcs[npc.Handle] = npc;
            PlayAnimation(npc, npc.IdleAnimation);
        }

        public void NpcDashTo(double handle, double x, double z) =>
            NpcMoveTo(handle, x, z, run: true);

        public void NpcStop(double handle)
        {
            if (_npcs.TryGetValue((int)handle, out Pal5NpcState? npc))
            {
                npc.MoveTarget = null;
                PlayAnimation(npc, npc.IdleAnimation);
            }
        }

        public void NpcAddRefItem(double handle, double slot, double modelId)
        {
            if (_npcs.TryGetValue((int)handle, out var npc)) npc.AttachItem((int)slot, (int)modelId);
        }

        public void NpcRemoveRefItem(double handle, double slot)
        {
            if (_npcs.TryGetValue((int)handle, out var npc)) npc.RefItems?.Remove((int)slot);
        }

        public void NpcFloatTo(double handle, double x, double y, double z)
        {
            if (!_npcs.TryGetValue((int)handle, out Pal5NpcState? npc)) return;
            npc.FloatingMove = true;
            npc.MoveTarget = new Vector3((float)x, (float)y, (float)z);
            npc.MoveRun = true;
            npc.MoveSpeed = NpcMoveSpeedUnits(npc, true);
            // FloatTo often follows an explicit flying animation.
            if (npc.MovingAnimation || npc.Animation == npc.IdleAnimation)
                PlayAnimation(npc, 202, moving: true);
        }

        public void NpcSetAnimSpeed(double handle, double speed)
        {
            if (_npcs.TryGetValue((int)handle, out Pal5NpcState? npc))
                npc.AnimationSpeed = Math.Clamp((float)speed / 100f, 0.05f, 10f);
        }

        public void NpcTurnToPlayer(double handle)
        {
            if (!_players.TryGetValue(MainPlayerId, out Pal5PlayerState? leader)) return;
            NpcTurnToPos(handle, leader.Position.X, leader.Position.Z);
        }

        public void NpcSetAppear(double handle, double mode)
        {
            if (!_npcs.TryGetValue((int)handle, out var npc)) return;
            // Lua stages actors with SetVisible(0), then uses SetAppear(1)
            // alone to bring them on stage. Apply the transition's end state.
            npc.Appear = (int)mode;
            if (npc.Appear == 1) npc.Visible = true;
            else if (npc.Appear == 2 || (npc.Appear == 0 && Data.Profile == Pal5Profile.Prequel))
                npc.Visible = false;
        }

        public bool NpcGone(double handle) =>
            !_npcs.TryGetValue((int)handle, out Pal5NpcState? npc) || !npc.Visible || npc.Appear == 2;

        // SetAt uses a direction, SetAtPos a point in world space. Neither
        // moves the actor or cancels movement already scheduled by a script.
        public void NpcSetAtPos(double handle, double x, double z)
        {
            if (_npcs.TryGetValue((int)handle, out var npc))
                NpcSetAt(handle, x - npc.Position.X, z - npc.Position.Z);
        }

        public void NpcSetRot(double handle, double degrees)
        {
            if (!_npcs.TryGetValue((int)handle, out Pal5NpcState? npc)) return;
            float radians = (float)(degrees * Math.PI / 180.0);
            EndTurn(npc);
            npc.Facing = new Vector2(MathF.Sin(radians), MathF.Cos(radians));
        }

        internal bool IsBuilding(Pal5NpcState npc) =>
            Data.FindAsset((uint)npc.ModelId)?.NormalizedPath.StartsWith("Building", StringComparison.OrdinalIgnoreCase) == true;

        public void NpcSetCollisionType(double handle, double type)
        {
            int key = (int)handle;
            if (Scene == null || !_npcs.TryGetValue(key, out var npc)) return;
            if (type != 2) Scene.Platforms.Remove(key);
            else if (!Scene.Platforms.ContainsKey(key) && IsBuilding(npc) &&
                Pal5IndoorFloor.LoadLocal(Data, (uint)npc.ModelId) is { } hull)
                Scene.Platforms[key] = (npc, hull);
        }

        public void NpcSetVisible(double handle, double visible)
        {
            if (!_npcs.TryGetValue((int)handle, out var npc)) return;
            // An explicit show must also clear a previous disappearance.
            npc.Appear = 0;
            npc.Visible = visible != 0;
        }

        public Pal5ScriptEffect AddScriptEffect(int effectId, Vector3 position, int npcHandle,
            float rotation, float scale)
        {
            if (_scriptEffects.Count >= 256) _scriptEffects.RemoveAt(0);
            var effect = new Pal5ScriptEffect
            {
                Serial = _nextEffectSerial++,
                EffectId = effectId,
                NpcHandle = npcHandle,
                Position = position,
                Rotation = rotation,
                Scale = float.IsFinite(scale) && scale > 0f ? scale : 1f,
            };
            _scriptEffects.Add(effect);
            return effect;
        }

        private Vector3 NpcEffectPosition(int handle) =>
            _npcs.TryGetValue(handle, out Pal5NpcState? npc) ? npc.Position : Vector3.Zero;

        public void NpcCreateSe(double handle, double effectId, double scale = 1, double rotation = 0)
        {
            int key = (int)handle;
            AddScriptEffect((int)effectId, NpcEffectPosition(key), key, (float)rotation, (float)scale);
        }

        public void NpcCreateScaledSe(double handle, double effectId, double scale) =>
            NpcCreateSe(handle, effectId, scale, 0);

        public void GlobalCreateSe(double effectId, double x, double y, double z,
            double rotation = 0, double scale = 1) =>
            AddScriptEffect((int)effectId, new Vector3((float)x, (float)y, (float)z), 0,
                (float)rotation, (float)scale);

        public void NpcStopSe(double handle, double effectId = 0)
        {
            int key = (int)handle, id = (int)effectId;
            foreach (Pal5ScriptEffect effect in _scriptEffects)
            {
                if (effect.NpcHandle != key || (id > 0 && effect.EffectId != id)) continue;
                effect.Running = false;
            }
        }

        public void NpcSetSeVisible(double handle, double visible)
        {
            int key = (int)handle;
            bool on = visible != 0;
            foreach (Pal5ScriptEffect effect in _scriptEffects)
                if (effect.NpcHandle == key) effect.Visible = on;
        }

        public void ClearSe(double effectId = 0)
        {
            int id = (int)effectId;
            if (id <= 0) _scriptEffects.Clear();
            else _scriptEffects.RemoveAll(effect => effect.EffectId == id);
        }

        public void NpcDisable(double handle)
        {
            if (_npcs.TryGetValue((int)handle, out Pal5NpcState? npc)) npc.Disabled = true;
        }

        public void NpcEnable(double handle)
        {
            if (_npcs.TryGetValue((int)handle, out Pal5NpcState? npc)) npc.Disabled = false;
        }

        public void NpcDestroy(double handle)
        {
            int key = (int)handle;
            Scene?.Platforms.Remove(key);
            _npcs.Remove(key);
            _scriptEffects.RemoveAll(effect => effect.NpcHandle == key);
        }

        public double NpcIsCreated(double handle) => _npcs.ContainsKey((int)handle) ? 1 : 0;

        public void NpcSetSpeed(double handle, double speed)
        {
            if (!_npcs.TryGetValue((int)handle, out Pal5NpcState? npc)) return;
            npc.Speed = MathF.Max(0f, (float)speed);
            npc.MoveSpeed = NpcMoveSpeedUnits(npc, npc.MoveRun);
        }

        public void NpcAddPatrolPoint(double handle, double x, double z, double wait)
        {
            if (!_npcs.TryGetValue((int)handle, out Pal5NpcState? npc)) return;
            var points = npc.PatrolPoints ??= new();
            points.Add((new Vector2((float)x, (float)z), MathF.Max(0f, (float)wait)));
            // Some field routes supply points without an explicit patrol type.
            if (npc.Roamer != null) npc.PatrolConfigured = true;
            // Scripts often call SetPatrolType before AddPatrolPoint.
            if (npc.PatrolConfigured && !npc.PatrolActive && points.Count > 0)
            {
                npc.PatrolActive = true;
                npc.PatrolIndex = 0;
                npc.PatrolForward = true;
                npc.PatrolWait = 0f;
                npc.PatrolLegActive = false;
            }
        }

        public void NpcSetPatrolType(double handle, double type)
        {
            if (!_npcs.TryGetValue((int)handle, out Pal5NpcState? npc)) return;
            npc.PatrolType = (int)type;
            npc.PatrolConfigured = true;
            npc.PatrolIndex = 0;
            npc.PatrolForward = true;
            npc.PatrolWait = 0f;
            npc.PatrolLegActive = false;
            npc.PatrolActive = npc.PatrolPoints is { Count: > 0 };
            if (npc.PatrolActive) StartPatrolLeg(npc);
        }

        public void NpcStopPatrol(double handle)
        {
            if (!_npcs.TryGetValue((int)handle, out Pal5NpcState? npc)) return;
            npc.PatrolActive = npc.PatrolLegActive = false;
            npc.MoveTarget = null;
            if (npc.MovingAnimation) PlayAnimation(npc, npc.IdleAnimation);
        }

        public void NpcContinuePatrol(double handle)
        {
            if (!_npcs.TryGetValue((int)handle, out Pal5NpcState? npc)) return;
            if (npc.PatrolPoints is not { Count: > 0 }) return;
            if (npc.PatrolActive) return;
            npc.PatrolActive = true;
            npc.PatrolLegActive = false;
            npc.PatrolWait = 0f;
            StartPatrolLeg(npc);
        }

        private void StartPatrolLeg(Pal5NpcState npc)
        {
            if (npc.PatrolPoints is not { Count: > 0 } points) { npc.PatrolActive = false; return; }
            npc.PatrolIndex = Math.Clamp(npc.PatrolIndex, 0, points.Count - 1);
            Vector2 point = points[npc.PatrolIndex].Point;
            EndTurn(npc);
            npc.Facing = NormalizeFacing(point.X - npc.Position.X, point.Y - npc.Position.Z);
            npc.FloatingMove = false;
            npc.MoveTarget = new Vector3(point.X, Scene?.NpcHeightAt(npc, point.X, point.Y) ?? 0f, point.Y);
            npc.MoveRun = false;
            npc.MoveSpeed = NpcMoveSpeedUnits(npc, false);
            npc.PatrolLegActive = true;
            PlayAnimation(npc, 201, moving: true);
        }

        private void AdvancePatrol(Pal5NpcState npc)
        {
            if (npc.PatrolPoints is not { Count: > 0 } points) { npc.PatrolActive = false; return; }
            if (npc.PatrolType == 10)
            {
                if (npc.PatrolIndex + 1 >= points.Count) { npc.PatrolActive = false; return; }
                npc.PatrolIndex++;
            }
            else if (npc.PatrolType == 1)
            {
                if (points.Count <= 1) { npc.PatrolActive = false; return; }
                if (npc.PatrolForward)
                {
                    if (npc.PatrolIndex + 1 >= points.Count) { npc.PatrolForward = false; npc.PatrolIndex--; }
                    else npc.PatrolIndex++;
                }
                else
                {
                    if (npc.PatrolIndex == 0) { npc.PatrolForward = true; npc.PatrolIndex++; }
                    else npc.PatrolIndex--;
                }
            }
            else
            {
                npc.PatrolIndex = (npc.PatrolIndex + 1) % points.Count;
            }
            StartPatrolLeg(npc);
        }

        private void UpdatePatrol(Pal5NpcState npc, float deltaSeconds)
        {
            if (!npc.PatrolActive || npc.PatrolPoints is not { Count: > 0 } points) return;
            if (npc.MoveTarget.HasValue) return;
            if (npc.PatrolLegActive)
            {
                npc.PatrolLegActive = false;
                npc.PatrolWait = points[Math.Clamp(npc.PatrolIndex, 0, points.Count - 1)].Wait;
                if (npc.PatrolWait <= 0f) AdvancePatrol(npc);
                return;
            }
            if (npc.PatrolWait > 0f)
            {
                npc.PatrolWait = MathF.Max(0f, npc.PatrolWait - deltaSeconds);
                if (npc.PatrolWait <= 0f) AdvancePatrol(npc);
            }
            else
            {
                StartPatrolLeg(npc);
            }
        }

        public void NpcSetAnim(double handle, double animationId)
        {
            if (_npcs.TryGetValue((int)handle, out Pal5NpcState? npc))
            {
                PlayAnimation(npc, (int)animationId);
            }
        }

        public void NpcAddAnimChain(double handle, double current, double next)
        {
            if (!_npcs.TryGetValue((int)handle, out var npc)) return;
            if (npc.Animation == (int)current && npc.AnimationDone)
            {
                PlayAnimation(npc, (int)next);
                return;
            }
            if (npc.Animation != (int)current && (npc.Chain == null || npc.Chain.Count == 0)) return;
            npc.Chain ??= new();
            npc.Chain.Enqueue(((int)current, (int)next));
        }

        public void NpcSetAt(double handle, double dx, double dz)
        {
            if (_npcs.TryGetValue((int)handle, out Pal5NpcState? npc))
            {
                EndTurn(npc);
                npc.Facing = NormalizeFacing((float)dx, (float)dz);
            }
        }

        private void BeginTurn(Pal5NpcState npc, float dx, float dz)
        {
            var target = NormalizeFacing(dx, dz);
            if (dx * dx + dz * dz < 0.000001f || Vector2.Dot(target, npc.Facing) > 0.99999f)
            {
                EndTurn(npc);
                return;
            }
            npc.TurnTarget = target;
            // Turn in place with the walk cycle. Never replace a scripted
            // gesture, a queued transition or locomotion owned by MoveTo.
            if (npc.IsMoving || npc.TurningAnimation || npc.Chain?.Count > 0 ||
                (npc.Animation != npc.IdleAnimation && !npc.AnimationDone) ||
                Data.RoleIndex.Animation((uint)npc.ModelId, 201) == null) return;
            PlayAnimation(npc, 201, moving: true);
            npc.TurningAnimation = true;
        }

        private void EndTurn(Pal5NpcState npc)
        {
            npc.TurnTarget = null;
            if (npc.TurningAnimation) PlayAnimation(npc, npc.IdleAnimation);
        }

        public void NpcTurnTo(double handle, double dx, double dz)
        {
            if (_npcs.TryGetValue((int)handle, out var npc))
                BeginTurn(npc, (float)dx, (float)dz);
        }

        public void NpcTurnToNpc(double handle, double other)
        {
            if (!_npcs.TryGetValue((int)other, out Pal5NpcState? target)) return;
            NpcTurnToPos(handle, target.Position.X, target.Position.Z);
        }

        public void NpcTurnToPos(double handle, double x, double z)
        {
            if (!_npcs.TryGetValue((int)handle, out Pal5NpcState? npc)) return;
            BeginTurn(npc, (float)x - npc.Position.X, (float)z - npc.Position.Z);
        }

        // ---- camera -------------------------------------------------

        public void CameraChangeStatic(double ex, double ey, double ez, double lx, double ly, double lz)
        {
            _bindNpc = null;
            var eye = new Vector3((float)ex, (float)ey, (float)ez);
            var look = new Vector3((float)lx, (float)ly, (float)lz);
            if (_pendingLerpMs > 0f)
            {
                _lerp = new Pal5CameraLerp
                {
                    FromEye = CameraEye,
                    FromLook = CameraLook,
                    ToEye = eye,
                    ToLook = look,
                    Duration = _pendingLerpMs / 1000f,
                };
                _pendingLerpMs = 0f;
            }
            else
            {
                _lerp = null;
                ApplyCamera(eye, look);
            }
        }

        public void CameraResetLerp(double milliseconds) => _pendingLerpMs = MathF.Max(0f, (float)milliseconds);

        public void CameraChangePath(string cameraName, string pathName)
        {
            _bindNpc = null;
            _lerp = null;
            _pendingLerpMs = 0f;
            // Path timing is not decoded yet; use the first authored camera
            // point and its matching ground-path point as a stable framing
            // fallback instead of leaving the previous (possibly indoor) pose.
            if (Scene?.Paths is Pal5PathFile paths &&
                paths.Tracks.TryGetValue(cameraName, out Pal5PathTrack? camera) &&
                paths.Tracks.TryGetValue(pathName, out Pal5PathTrack? path) &&
                camera.Points.Length > 0)
            {
                int count = Math.Min(camera.Points.Length, path.Points.Length);
                int index = 0;
                if (count > 0 && _players.Count > 0)
                {
                    float best = float.MaxValue;
                    foreach (Pal5PlayerState player in _players.Values)
                    {
                        for (int i = 0; i < count; i++)
                        {
                            float distance = Vector3.DistanceSquared(player.Position, path.Points[i]);
                            if (distance < best)
                            {
                                best = distance;
                                index = i;
                            }
                        }
                    }
                }

                Vector3 eye = camera.Points[index];
                Vector3 look = count > 0 ? path.Points[index] : eye + new Vector3(0, 0, 1);
                ApplyCamera(eye, look);
            }
        }

        public void CameraChangeBindNpc(double handle, double dx, double dy, double dz)
        {
            _lerp = null;
            _pendingLerpMs = 0f;
            _bindNpc = (int)handle;
            _bindEyeOffset = new Vector3((float)dx, (float)dy, (float)dz);
            _bindLookOffset = Vector3.Zero;
        }

        public void CameraSetBindNpcOffset(double dx, double dy, double dz)
        {
            _bindLookOffset = new Vector3((float)dx, (float)dy, (float)dz);
        }

        public void CameraChangeFixDegree(double dx, double dy, double dz)
        {
            _lerp = null;
            _pendingLerpMs = 0f;
            _bindNpc = null;

            // The same signed XYZ offsets occur in Lua and type 2/7 EVT
            // records. In particular (300,100,0) is a side view, not zero
            // camera distance. Keep the horizontal heading across movement.
            Vector3 target = _players.TryGetValue(MainPlayerId, out var player) ? player.Position : CameraEye;
            var look = target + Vector3.UnitY * 38f;
            ApplyCamera(look + new Vector3((float)dx, (float)dy, (float)dz), look);
        }

        public void CameraChangeStaticToNpc(double x, double y, double z, double handle)
        {
            _lerp = null;
            _pendingLerpMs = 0f;
            _bindNpc = null;
            var eye = new Vector3((float)x, (float)y, (float)z);
            Vector3 look = _npcs.TryGetValue((int)handle, out Pal5NpcState? npc)
                ? npc.Position + new Vector3(0f, 38f, 0f)
                : CameraLook;
            ApplyCamera(eye, look);
        }

        public void CameraChangeStaticEye(double x, double y, double z)
        {
            _lerp = null;
            _pendingLerpMs = 0f;
            _bindNpc = null;
            ApplyCamera(new Vector3((float)x, (float)y, (float)z), CameraLook);
        }

        public void CameraSave() => _savedCameras.Push((CameraEye, CameraLook));

        public void CameraResume()
        {
            if (_savedCameras.Count == 0) return;
            (Vector3 eye, Vector3 look) = _savedCameras.Pop();
            _lerp = null;
            ApplyCamera(eye, look);
        }

        public void CameraShake(double seconds, double strength)
        {
            _shakeTimer = (float)seconds;
            _shakeStrength = (float)strength;
        }

        public void SetCameraPose(Vector3 eye, Vector3 look)
        {
            _lerp = null;
            _pendingLerpMs = 0f;
            ApplyCamera(eye, look);
        }

        // ---- effect -------------------------------------------------

        public void EffectFadeIn(double arg, double speed)
        {
            FadeWhite = false;
            _fadeTarget = 0f;
            _fadeSpeed = MathF.Max((float)speed, 0.05f);
        }

        public void EffectFadeOut(double arg, double speed)
        {
            FadeWhite = false;
            _fadeTarget = 1f;
            _fadeSpeed = MathF.Max((float)speed, 0.05f);
        }

        public void EffectFadeInWhite(double arg, double speed)
        {
            FadeWhite = true;
            _fadeTarget = 0f;
            _fadeSpeed = MathF.Max((float)speed, 0.05f);
        }

        public void EffectFadeOutWhite(double arg, double speed)
        {
            FadeWhite = true;
            _fadeTarget = 1f;
            _fadeSpeed = MathF.Max((float)speed, 0.05f);
        }

        public int FilterTextureId { get; private set; }

        public void EffectSetFilterTexture(double textureId, double enable)
        {
            FilterTextureId = Math.Max(0, (int)textureId);
            Console.WriteLine($"[PAL5] SetFilterTexture id={FilterTextureId} enable={enable:0}");
        }

        // ---- ui -----------------------------------------------------

        public void UiDialog(double stringId, double portraitId, double side, double speaker, double expression, double arg6,
            double duration = 0)
        {
            int id = (int)stringId;
            string text = Data.Config.String(id) ?? id.ToString();
            Dialog = new Pal5DialogState
            {
                Speaker = (int)speaker,
                PortraitId = (int)portraitId,
                Text = text,
                VisibleText = CleanDialogMarkup(text),
                Side = side != 0 ? 1 : 0,
                Expression = Math.Max(0, (int)expression),
                FontSize = DialogFontSize,
                Duration = (float)duration,
            };
            DialogsShown++;
            _dialogTimer = 0f;
            VoiceRequested?.Invoke(id);
        }

        public void UiPopo(double stringId, double mode, double speaker, double expression)
        {
            int id = (int)stringId;
            string text = Data.Config.String(id) ?? id.ToString();
            Dialog = new Pal5DialogState
            {
                Speaker = (int)speaker,
                Text = text,
                VisibleText = CleanDialogMarkup(text),
                Side = 0,
                Expression = Math.Max(0, (int)expression),
                FontSize = DialogFontSize,
            };
            DialogsShown++;
            _dialogTimer = 0f;
            VoiceRequested?.Invoke(id);
        }

        public void UiDialogChoose(double[] values)
        {
            if (values.Length < 4)
            {
                // Older/simple callers pass only a flag id; keep the old
                // auto-pick so non-UI scripts do not stall.
                if (values.Length > 0) FlagSet((int)values[0], 1);
                return;
            }

            // Retail passes (result flag, callback script, prompt, option 1, option 2, option 3).
            // Two-way choices reference an empty string for the final slot.
            int flagId = (int)values[0];
            int questionId = (int)values[2];
            var options = new List<string>();
            for (int i = 3; i < values.Length; i++)
            {
                int optionId = (int)values[i];
                if (optionId <= 0) continue;
                string text = CleanDialogMarkup(Data.Config.String(optionId) ?? optionId.ToString());
                text = text.Trim().TrimStart('◇', '◆');
                if (text.Length > 0) options.Add(text);
            }
            OpenChoice(flagId, questionId, options);
        }

        // ui.PopoChoose(questionStringId, resultFlag, callbackScript, optionCount, option1..N):
        // same choice model as DialogChoose with the question/flag/callback
        // order used by the prequel's Popo prompts.
        public void UiPopoChoose(double[] values)
        {
            if (values.Length < 4)
            {
                if (values.Length > 1) FlagSet((int)values[1], 1);
                return;
            }
            int questionId = (int)values[0];
            int flagId = (int)values[1];
            int count = Math.Clamp((int)values[3], 0, Math.Max(0, values.Length - 4));
            var options = new List<string>();
            for (int i = 0; i < count; i++)
            {
                int optionId = (int)values[4 + i];
                if (optionId <= 0) continue;
                string text = CleanDialogMarkup(Data.Config.String(optionId) ?? optionId.ToString());
                text = text.Trim().TrimStart('◇', '◆');
                if (text.Length > 0) options.Add(text);
            }
            OpenChoice(flagId, questionId, options);
        }

        private void OpenChoice(int flagId, int questionId, List<string> options)
        {
            if (options.Count == 0)
            {
                FlagSet(flagId, 1);
                return;
            }

            string prompt = CleanDialogMarkup(Data.Config.String(questionId) ?? string.Empty);
            Choice = new Pal5ChoiceState
            {
                Prompt = prompt.Trim().TrimStart('◇', '◆'),
                Options = options,
                FlagId = flagId,
            };
            if (AutoChoose) ResolveChoice(ChoiceSelector?.Invoke(Choice) ?? 0);
        }

        public void ResolveChoice(int index)
        {
            if (Choice == null) return;
            int picked = Math.Clamp(index, 0, Choice.Options.Count - 1);
            int value = picked + 1;
            FlagSet(Choice.FlagId, value);
            ChoicesMade.Add(new Pal5ChoiceRecord(Choice.FlagId, Choice.Prompt,
                Choice.Options.ToArray(), picked, value, Scene?.MapId ?? 0, StoryProgress));
            Choice = null;
        }

        public void UiFinishQuest(double questId)
        {
            if (QuestId == (int)questId) QuestId = 0;
            if (_mainQuestId == (int)questId) _mainQuestId = 0;
        }

        public void UiMessageById(double stringId)
        {
            int id = (int)stringId;
            PublishMessage(Data.Config.String(id) ?? id.ToString());
        }

        public void UiMessage(string text)
        {
            // Some scripts quote str.xml IDs. Preserve literal text (including
            // unknown numbers) and never interpret the resolved string twice.
            if (int.TryParse(text, System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture, out int id))
                text = Data.Config.String(id) ?? text;
            PublishMessage(text);
        }

        private void PublishMessage(string text)
        {
            // ui.Message is a transient notification, independent of the Lua dialog wait.
            var runs = Pal5TextRun.Parse(text);
            LastMessage = string.Concat(runs.Select(run => run.Text));
            if (LastMessage.Length > 0) MessageRequested?.Invoke(runs);
        }

        public string? LastMessage { get; private set; }

        public void UiSetDialogFontSize(double size) => DialogFontSize = (float)size;

        public void UiCloseStartMenu() => _startMenuClosed = true;

        public void UiAddQuest(double questId)
        {
            QuestId = (int)questId;
            QuestUpdateCount++;
            // Steam journal.xml groups the main story in the 500/600 series.
            // Side quests and DLC entries must not displace the story hint.
            if (QuestId is >= 500 and < 700) _mainQuestId = QuestId;
        }

        public int QuestUpdateCount { get; private set; }

        // ---- map ----------------------------------------------------

        public int StoryProgress => (int)FlagGet(Data.Profile.StoryFlag);
        internal uint MapScript => Scene?.Info is { ScriptId: > 0 } info && Data.Scripts.Find(info.ScriptId) != null
            ? info.ScriptId : 0;

        public void MapChangeNoScript(double variant, double mapId) => LoadScene((int)mapId);

        public void MapChange(double variant, double mapId)
        {
            if (Scene?.MapId != (int)mapId) LoadScene((int)mapId);
            else
            {
                if (MapScript != 0) ResetMapEvents();
                NotifySceneChanged();
            }
        }

        public double MapGetCurrentMapId() => Scene?.MapId ?? 0;

        public void MapCreateNameSe(double id)
        {
            NameSeId = (int)id;
            NameSeRevision++;
        }

        // global.CreateCameraSE(owner, sedGroup, wait): SED screen effects.
        // Only groups with Flash cues are rendered by this port; groups that
        // only carry unsupported particle/model tracks stay inert as before.
        public void CameraSeCreate(double owner, double effectId)
        {
            // A new request replaces the active camera SED even when the new
            // group has no Flash tracks, so an earlier poem cannot linger.
            CameraSeClear();
            int id = (int)effectId;
            if (id <= 0) return;
            var (duration, cues) = Data.Flash.Group(id);
            if (duration <= 0f || cues.Count == 0) return;
            CameraSeId = id;
            CameraSeOwner = (int)owner;
            CameraSeRemaining = duration;
            CameraSeRevision++;
            Console.WriteLine($"[PAL5] camera SE {id} owner={CameraSeOwner} duration={duration:0.##}s cues={cues.Count}");
            CameraSeRequested?.Invoke(id, duration);
        }

        public void CameraSeClear()
        {
            if (CameraSeId == 0 && CameraSeRemaining <= 0f) return;
            CameraSeId = 0;
            CameraSeRemaining = 0f;
            CameraSeRevision++;
        }

        public void CompleteCameraSe() => CameraSeClear();

        public bool CameraSeActive(double owner) =>
            CameraSeRemaining > 0f && CameraSeId != 0 &&
            (owner <= 0 || CameraSeOwner == (int)owner);

        public void MapWeather(double type, double count, double speed)
        {
            WeatherType = Math.Max(0, (int)type);
            WeatherCount = count > 0 ? Math.Clamp((int)count, 16, 800) : 240;
            WeatherSpeed = speed > 0 ? Math.Clamp((float)speed / 45f, 0.2f, 4f) : 1f;
            WeatherRevision++;
        }

        private readonly List<Pal5MapEvent> _events = new();
        public int EventCount => _events.Count;
        /// <summary>Registered walk-in events; the CLI uses them to enter doors.</summary>
        public IReadOnlyList<Pal5MapEvent> Events => _events;

        public void MapAddEvent(double x, double z, double radius, double script, double[]? arguments = null)
        {
            if (radius <= 0 || script <= 0 || Data.Scripts.Find((uint)script) == null) return;
            _events.Add(new((uint)script, new((float)x, (float)z), (float)radius, arguments));
        }

        private void LoadScene(int mapId)
        {
            if (Scene?.MapId == mapId) return;
            _handoff = null;
            Scene = Pal5Scene.Load(Data, mapId);
            CameraSeClear();
            NameSeId = 0;
            ResetMapEvents();
            WeatherType = 0;
            WeatherRevision++;
            NotifySceneChanged();
        }

        private void ResetMapEvents()
        {
            _events.Clear();
            Trail = null;
            _insideEvents.Clear();
            StoryTrigger = ExitTrigger = null;
            _scriptEffects.Clear();
            ClearMonsters();
            if (MapScript != 0)
            {
                Scene?.Platforms.Clear();
                _npcs.Clear();
            }
        }

        private void NotifySceneChanged()
        {
            FollowAnchor = null;
            SceneVersion++;
            SceneChanged?.Invoke();
        }

        private void ApplyCamera(Vector3 eye, Vector3 look)
        {
            FollowAnchor = null;
            CameraEye = eye;
            CameraLook = look;
        }

        private void UpdateCameraLerp(float deltaSeconds)
        {
            if (_bindNpc is int bind && _npcs.TryGetValue(bind, out Pal5NpcState? bound))
            {
                ApplyCamera(bound.Position + _bindEyeOffset, bound.Position + _bindLookOffset);
                return;
            }

            if (_lerp == null) return;
            _lerp.Elapsed += deltaSeconds;
            float t = _lerp.Duration > 0f ? Math.Clamp(_lerp.Elapsed / _lerp.Duration, 0f, 1f) : 1f;
            ApplyCamera(Vector3.Lerp(_lerp.FromEye, _lerp.ToEye, t),
                Vector3.Lerp(_lerp.FromLook, _lerp.ToLook, t));
            if (t >= 1f) _lerp = null;
        }

        private void UpdatePlayers(float deltaSeconds)
        {
            foreach (var player in _players.Values) AdvanceAnimation(player, deltaSeconds);
            if (_playerMoveTarget is not Vector3 target) return;
            int leaderKey = MainPlayerId;
            if (!_players.TryGetValue(leaderKey, out Pal5PlayerState? leader)) return;

            Vector3 delta = target - leader.Position;
            if (Scene != null) delta.Y = 0;
            float distance = delta.Length();
            float step = _playerMoveSpeed * deltaSeconds;
            if (step >= distance || distance < 0.001f)
            {
                leader.Position = target;
                PlayerStop();
            }
            else
            {
                leader.Position += delta * (step / distance);
                if (Scene != null)
                    leader.Position.Y = Scene.ActorHeightAt(leader.Position.X, leader.Position.Z, leader.Position.Y);
            }

            foreach (var (key, player) in _players)
            {
                if (key == leaderKey) continue;
                float px = leader.Position.X + player.FormationOffset.X;
                float pz = leader.Position.Z + player.FormationOffset.Z;
                player.Position = new Vector3(px, Scene?.ActorHeightAt(px, pz) ?? 0f, pz);
            }
        }

        private void UpdateNpcs(float deltaSeconds)
        {
            foreach (Pal5NpcState npc in _npcs.Values)
            {
                if (npc.Roamer is { } monster && (monster.RespawnIn > 0 || !npc.Visible)) continue;
                if (npc.Roamer is { Mode: not Pal5RoamMode.Idle } && npc.MoveTarget == null)
                {
                    AdvanceAnimation(npc, deltaSeconds);
                    continue;
                }
                if (npc.TurnTarget is Vector2 facing)
                {
                    // Approximate TurnTo by rotating on the shortest arc.
                    float angle = MathF.Atan2(npc.Facing.X, npc.Facing.Y);
                    float deltaAngle = MathF.IEEERemainder(MathF.Atan2(facing.X, facing.Y) - angle, (MathF.PI * 2f));
                    float stepAngle = (MathF.PI * 2f) * deltaSeconds;
                    if (MathF.Abs(deltaAngle) <= stepAngle)
                    {
                        npc.Facing = facing;
                        EndTurn(npc);
                    }
                    else
                    {
                        angle += Pal.Compat.MathUtil.CopySign(stepAngle, deltaAngle);
                        npc.Facing = new Vector2(MathF.Sin(angle), MathF.Cos(angle));
                    }
                }

                if (npc.MoveTarget is Vector3 target)
                {
                    Vector3 delta = target - npc.Position;
                    bool grounded = !npc.FloatingMove && Scene != null;
                    if (grounded) delta.Y = 0;
                    float distance = delta.Length();
                    float step = npc.MoveSpeed * deltaSeconds;
                    if (step >= distance || distance < 0.001f)
                    {
                        npc.Position = target;
                        npc.MoveTarget = null;
                        if (npc.MovingAnimation) PlayAnimation(npc, npc.IdleAnimation);
                    }
                    else
                    {
                        npc.Position += delta * (step / distance);
                        if (grounded)
                            npc.Position.Y = Scene!.NpcHeightAt(npc, npc.Position.X, npc.Position.Z, npc.Position.Y);
                    }
                }

                UpdatePatrol(npc, deltaSeconds);
                AdvanceAnimation(npc, deltaSeconds);
            }
        }

        private void PlayAnimation(Pal5ActorState actor, int id, bool moving = false, bool chained = false)
        {
            if (!chained) actor.Chain?.Clear();
            if (actor is Pal5NpcState npc) npc.TurningAnimation = false;
            var clip = Data.RoleIndex.Animation((uint)actor.ModelId, id);
            // Some shared NPC models have no running clip. Keep a valid
            // walking or idle pose instead of displaying the bind pose.
            if (clip == null && moving)
            {
                id = id == 202 && Data.RoleIndex.Animation((uint)actor.ModelId, 201) != null
                    ? 201 : actor.IdleAnimation;
                clip = Data.RoleIndex.Animation((uint)actor.ModelId, id);
            }
            if (clip == null && !moving && actor.Clip != null)
            {
                // Retail content references action ids a role does not define
                // (m001_4 sets 206 on Tang Yurou; her table jumps 204 -> 207).
                // The retail engine keeps the previous pose, while recording
                // the id with a null clip switched the renderer to the bind
                // pose, a visible T-pose for that line. WaitForNpcAnim still
                // completes because it also checks Animation != requested.
                return;
            }

            actor.MovingAnimation = moving;
            actor.Animation = id;
            actor.Clip = clip;
            actor.AnimationTime = clip?.Start ?? 0f;
            actor.AnimationDone = clip == null || clip.End <= clip.Start;
        }

        private void AdvanceAnimation(Pal5ActorState actor, float deltaSeconds)
        {
            var clip = actor.Clip;
            if (clip == null || clip.End <= clip.Start || (actor.AnimationDone && !clip.Loop)) return;
            actor.AnimationTime += deltaSeconds * clip.Speed * actor.AnimationSpeed;
            if (actor.AnimationTime < clip.End) return;

            // WaitForNpcAnim completes after one cycle even when the pose keeps
            // looping. A queued transition takes precedence over repetition.
            actor.AnimationDone = true;
            if (actor.Chain != null && actor.Chain.TryPeek(out var link) && link.From == actor.Animation)
            {
                actor.Chain.Dequeue();
                PlayAnimation(actor, link.To, chained: true);
            }
            else if (clip.Loop)
            {
                actor.AnimationTime = clip.Start + (actor.AnimationTime - clip.Start) % (clip.End - clip.Start);
            }
            else actor.AnimationTime = clip.End;
        }

        private static Vector2 NormalizeFacing(float x, float z)
        {
            var facing = new Vector2(x, z);
            return facing.LengthSquared() > 1e-6f ? Vector2.Normalize(facing) : new Vector2(0f, -1f);
        }

        public static string CleanDialogMarkup(string text) =>
            text.AsSpan().IndexOfAny('\\', '\u0001') < 0
                ? text : string.Concat(Pal5TextRun.Parse(text).Select(run => run.Text));
    }
}
