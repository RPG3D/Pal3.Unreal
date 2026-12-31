namespace Pal4.Core.Game
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Linq;
    using System.Numerics;
    using System.Text;
    using Pal4.Core.AngelScript;
    using Pal4.Core.Formats;

    public sealed record Pal4PlayerAction(string Animation, int RepeatCount);

    public readonly record struct Pal4CharacterPose(
        Vector3 Position, float Angle, bool Visible, bool Moving, bool Running, Pal4PlayerAction? Action);

    /// <summary>A script-requested block load waiting for the loading screen.</summary>
    public sealed record Pal4PendingArenaLoad(string Scene, string Block, string DataBlock, bool ShowLoading);

    /// <summary>
    /// A script-requested PAL4 effect (<c>giEffectPlay*</c>). The frontend
    /// resolves the name through Effect.cpk and spawns the particle/model.
    /// </summary>
    public sealed record Pal4EffectPlay(
        string Name, Vector3 Position, float Yaw, int Flags, bool Loop, string? Anchor,
        Vector3? Rotation = null);

    /// <summary>An EVF event of the current block that transfers to another scene.</summary>
    public sealed record Pal4MazeExit(string TriggerName, string Scene, string Block);

    public enum Pal4SoundCommandKind
    {
        Play,
        StopCurrent,
        StopId,
        /// <summary>Block entry stopped every detached <c>gi2DSoundStopID</c> sample.</summary>
        ResetScriptData,
        /// <summary>A one-shot sound independent of script-controlled sound slots.</summary>
        PlayOneShot,
    }

    /// <summary>
    /// One <c>gi2DSoundPlay</c>/<c>gi2DSoundStop*</c> request. Playback happens
    /// in the frontend because the audio helper is an Unreal type; Core only
    /// validates and sequences requests.
    /// </summary>
    public readonly record struct Pal4SoundCommand(
        Pal4SoundCommandKind Kind, string Name, int Mode, int Id);

    /// <summary>Designer jump marker kind under the player's feet.</summary>
    public enum Pal4JumpZoneKind
    {
        None,
        LeapingArea,
    }

    /// <summary>PAL4 script host and session state shared by the CLI and UE driver.</summary>
    public sealed partial class Pal4GameSession
    {
        private readonly Pal4ScriptLibrary _library;
        private PlayerState _leader = new PlayerState();
        private readonly bool[] _garb2 = new bool[4];
        public string PlayerModel(int slot) => Pal4PartyMembers.ModelFor(slot, _garb2[slot]);
        public int LeaderSlot { get; private set; }
        private Pal4FloatingPlatforms? _floatingPlatforms;
        private string? _jumpPlatform;
        private Vector3 _jumpPlatformLocal;
        private readonly Dictionary<int, PlayerState> _otherPlayers = new Dictionary<int, PlayerState>();
        private readonly AsGlobalContext _context = new AsGlobalContext();
        private readonly AsVm _vm;
        private readonly AsVm _periodicVm;
        private readonly AsVm _worldMapVm;
        // EVF walking triggers run on their own stack so they never own the
        // foreground VM (and therefore never freeze manual movement just by
        // executing). Trigger scripts queue here while the lane is busy.
        private readonly AsVm _eventVm;
        private readonly Dictionary<string, AsVm> _platformScripts = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<AsVm> _platformScriptsToTick = new();
        private AsVm? _executingPlatformScript;
        private readonly Queue<(AsModule Module, int Index, string Name)> _eventQueue = new();
        private string? _eventTriggerName;
        private float _triggerClock;
        private const float TriggerRepeatCooldown = 0.35f;
        private readonly Dictionary<string, float> _triggerCooldownUntil = new(StringComparer.Ordinal);
        private AsVm? _promptVm;
        public Pal4ScriptDialogs Prompts { get; } = new();
        private bool _arenaLoadReady;
        private readonly float _dialogSeconds;
        private float _dialogRemaining;
        private string? _nextDialogPortrait;
        private bool _nextDialogPortraitLeft;
        private readonly List<string> _randTalkLines = new();
        private bool _selectSceneMusic;
        private bool _scriptOverridesSceneMusic;
        private (AsModule Module, int Index, float Period)? _periodicScript;
        private float _periodicElapsed;

        private readonly Dictionary<string, bool> _objectVisible =
            new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, bool> _objectResearch = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>Increments whenever a GOB visibility override changes.</summary>
        public int VisibilityRevision { get; private set; }
        private readonly Dictionary<int, int> _inventory = new();
        private readonly Dictionary<string, PlayerState> _npcs =
            new Dictionary<string, PlayerState>(StringComparer.OrdinalIgnoreCase);
        private IReadOnlyDictionary<string, Pal4CameraShot>? _cameraShots;
        private string? _cameraName;
        private CameraMotion? _cameraMotion;

        // Full-screen actdrop (giFlashIn/OutBlack|White). The original engine
        // advances this interpolation every frame, even while the VM waits on
        // a block load. game.Tick advances it, and the driver adds one more
        // tick while a staged world load skips game.Tick.
        private float _screenFadeFrom;
        private float _screenFadeTo;
        private float _screenFadeDuration;
        private float _screenFadeElapsed;
        private bool _screenFadeWhite;

        private readonly List<string> _transitions = new List<string>();
        private bool _mazeExitsCached;
        private List<Pal4MazeExit> _mazeExitsCache = new();

        // World map (giShowWorldMap / giWorldMapSetState): the script blocks
        // until the player picks an unlocked destination or closes the map.
        private readonly Dictionary<string, int> _worldMapStates =
            new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        private bool _worldMapOpen;
        private string? _worldMapChoice;
        private bool _gotoLogoRequested;

        public bool WorldMapOpen => _worldMapOpen;
        public int WorldMapRevision { get; private set; }
        public IReadOnlyDictionary<string, int> WorldMapStates => _worldMapStates;
        public uint StoryProgress => GetSharedGlobal(0);

        /// <summary>giGotoLogo: the frontend must release the ending scene and
        /// rebuild the original title menu (giGotoLogoWait stays a stub).</summary>
        public bool GotoLogoRequested => _gotoLogoRequested;

        public void AcknowledgeGotoLogo() => _gotoLogoRequested = false;

        public Pal4GameSession(Pal4ScriptLibrary library, float dialogSeconds = 2f / 60f)
        {
            _library = library;
            _dialogSeconds = dialogSeconds;
            _vm = new AsVm(_context)
            {
                Log = message => Log?.Invoke(message),
            };
            _periodicVm = new AsVm(_context)
            {
                Log = message => Log?.Invoke(message),
            };
            _worldMapVm = new AsVm(_context)
            {
                Log = message => Log?.Invoke(message),
            };
            _eventVm = new AsVm(_context)
            {
                Log = message => Log?.Invoke(message),
            };
            InstallHostFunctions();
        }

        public event Action<string>? Log;

        /// <summary>Raised for <c>giEffectPlay*</c>; the frontend plays it.</summary>
        public event Action<Pal4EffectPlay>? EffectPlayRequested;

        /// <summary>Raised for <c>giEffectStopWithOBJ</c>/detach calls.</summary>
        public event Action<string>? EffectStopRequested;

        public Pal4SceneData? SceneData { get; set; }

        public IReadOnlyList<string> Transitions => _transitions;

        public AsVm Vm => _vm;
        public bool IsEventScriptRunning => _eventVm.IsRunning || _eventQueue.Count > 0;
        public bool IsParallelScriptRunning => _periodicVm.IsRunning || IsEventScriptRunning ||
                                               _platformScripts.Values.Any(vm => vm.IsRunning);
        internal string ActiveScriptFunction => !_vm.IsRunning && _eventVm.IsRunning
            ? _eventVm.CurrentFunctionName
            : _vm.CurrentFunctionName;

        public int FaultCount =>
            _vm.FaultCount + _periodicVm.FaultCount + _worldMapVm.FaultCount + _eventVm.FaultCount +
            _platformScripts.Values.Sum(vm => vm.FaultCount);
        public int AbortCount =>
            _vm.AbortCount + _periodicVm.AbortCount + _worldMapVm.AbortCount + _eventVm.AbortCount +
            _platformScripts.Values.Sum(vm => vm.AbortCount);
        public int StubbedHostCalls =>
            _vm.StubbedHostCalls + _periodicVm.StubbedHostCalls + _worldMapVm.StubbedHostCalls +
            _eventVm.StubbedHostCalls + _platformScripts.Values.Sum(vm => vm.StubbedHostCalls);

        public int HostFunctionCount => _context.Functions.Count;

        public int ImplementedHostFunctionCount
        {
            get
            {
                int implemented = 0;
                foreach (AsHostEntry entry in _context.Functions)
                {
                    if (entry.Impl != null) implemented++;
                }

                return implemented;
            }
        }

        /// <summary>Per-name stub calls merged across the main and periodic VMs.</summary>
        public IReadOnlyDictionary<string, int> StubHostCallCounts
        {
            get
            {
                Dictionary<string, int> merged = new(StringComparer.Ordinal);
                foreach (AsVm vm in new[] { _vm, _periodicVm, _worldMapVm })
                {
                    foreach (KeyValuePair<string, int> pair in vm.StubCallCounts)
                    {
                        merged.TryGetValue(pair.Key, out int count);
                        merged[pair.Key] = count + pair.Value;
                    }
                }

                return merged;
            }
        }

        /// <summary>
        /// Host API coverage report: registered vs implemented host entries
        /// plus the stub calls actually seen this session, most frequent
        /// first. Text is one line so it survives adb logcat filtering.
        /// </summary>
        public string HostApiStats(int top = 20)
        {
            int total = HostFunctionCount;
            int implemented = ImplementedHostFunctionCount;
            IReadOnlyDictionary<string, int> merged = StubHostCallCounts;

            int calls = 0;
            foreach (int count in merged.Values) calls += count;

            List<KeyValuePair<string, int>> ranked = new(merged);
            ranked.Sort((a, b) => a.Value != b.Value
                ? b.Value.CompareTo(a.Value)
                : string.CompareOrdinal(a.Key, b.Key));

            StringBuilder text = new();
            text.Append("hosts=").Append(total)
                .Append(" implemented=").Append(implemented)
                .Append(" missing=").Append(total - implemented)
                .Append(" stubCalls=").Append(calls)
                .Append(" stubApis=").Append(merged.Count);
            int shown = 0;
            foreach (KeyValuePair<string, int> pair in ranked)
            {
                text.Append(shown == 0 ? " top=" : ",")
                    .Append(pair.Key).Append('x').Append(pair.Value);
                if (++shown >= top) break;
            }

            return text.ToString();
        }

        public string? Scene { get; private set; }

        public string? Block { get; private set; }

        public string? DataBlock { get; private set; }

        public Pal4ScenePopulation Population { get; private set; } = Pal4ScenePopulation.Empty;

        public Vector3 PlayerPosition => _leader.Position;

        public bool IsPlayerMoving => _leader.Move.HasValue;

        public bool IsPlayerRunning => _leader.Move is { Speed: RunSpeed };

        public Pal4PlayerAction? PlayerAction => _leader.Action;

        public bool PlayerVisible => _leader.Visible;

        public float PlayerAngle => _leader.Angle;

        public bool IsPlayerLocked { get; private set; }

        /// <summary>giAlwaysJump: the M10 tutorial force-enables jumping.</summary>
        public bool AlwaysJump { get; private set; }

        /// <summary>
        /// giSetTempGameState: 0 = day, 1 = night. The 柳府 night maze sets 1
        /// before the first light gate; the frontend updates its night presentation.
        /// </summary>
        public int TempGameState { get; private set; }

        public bool IsNight => TempGameState == 1;

        /// <summary>
        /// giCGEffPlay: active full-screen CG effect type, -1 when none. The
        /// 石沉溪洞 father memory brackets the cutscene with type 11 (old TV,
        /// the sepia look); the frontend maps it to a camera display grade.
        /// </summary>
        public int CgEffect { get; private set; } = -1;

        /// <summary>Bumped whenever the active CG effect changes.</summary>
        public int CgEffectRevision { get; private set; }

        // Script-driven weapon presence: giAddPlayerEquip/giRemoveEquipment.
        // Default -1 means the character has no weapon until a story script
        // equips one; the visual model stays the role's starting weapon until
        // the inventory system is ported.
        private readonly int?[] _equippedItem = new int?[4];

        /// <summary>
        /// True when a story script has equipped an item on the party slot that
        /// owns <paramref name="modelId"/>. The port currently uses this as the
        /// weapon show/hide signal (the real equipment table is not ported yet).
        /// </summary>
        public bool IsWeaponEquippedForModel(string modelId) =>
            Pal4DefaultEquipment.SlotForModel(modelId) is int slot && _equippedItem[slot] != null;

        private Vector3? _jumpStart;

        public bool IsPlayerJumping => _leader.Jump != null;

        private float _playSeconds;
        private Pal4StoryPoint? _pendingStoryStart;

        /// <summary>Accumulated play time of this session.</summary>
        public int PlaySeconds => (int)_playSeconds;

        public bool CanWalk => !IsPlayerLocked && !_vm.IsRunning && !IsPlayerMoving &&
                               _leader.Jump == null && PendingMovie == null &&
                               PendingArenaLoad == null && !IsDialogVisible &&
                               !IsPoetryVisible && _cameraMotion == null &&
                               ScriptCameraPose == null && !_worldMapOpen && _worldMapChoice == null &&
                               Prompts.Current == null && _promptVm == null;

        /// <summary>Platform script continuations are transient and cannot be saved.</summary>
        public bool CanSave => CanWalk && !_platformScripts.Values.Any(vm => vm.IsRunning);

        public Pal4CameraPose? ScriptCameraPose { get; private set; }
        public Pal4CameraPose? FollowCameraPose { private get; set; }
        public string? ScriptCameraShot { get; private set; }
        public bool IsCameraMoving => _cameraMotion != null;
        public int CameraMode { get; private set; }

        /// <summary>Actdrop opacity 0..1; 1 keeps the screen fully covered.</summary>
        public float ScreenFadeAlpha => _screenFadeDuration <= 0 || _screenFadeElapsed >= _screenFadeDuration
            ? _screenFadeTo
            : _screenFadeFrom + (_screenFadeTo - _screenFadeFrom) * (_screenFadeElapsed / _screenFadeDuration);

        public bool ScreenFadeWhite => _screenFadeWhite;

        /// <summary>True while the actdrop interpolation still has time to run.</summary>
        public bool ScreenFadeActive => _screenFadeElapsed < _screenFadeDuration;

        /// <summary>
        /// Starts a full-screen actdrop interpolation. Matches the original
        /// <c>ActDrop</c>: <paramref name="duration"/> is seconds, a zero
        /// duration snaps to the target, and a new flash replaces the old
        /// interpolation from the given start value.
        /// </summary>
        public void SetScreenFade(float from, float to, float duration, bool white)
        {
            _screenFadeFrom = from;
            _screenFadeTo = to;
            _screenFadeDuration = float.IsFinite(duration) ? Math.Max(0f, duration) : 0f;
            _screenFadeElapsed = 0f;
            _screenFadeWhite = white;
        }

        /// <summary>Advances the actdrop independently of script execution.</summary>
        public void TickScreenFade(float deltaSeconds)
        {
            if (deltaSeconds <= 0f || _screenFadeElapsed >= _screenFadeDuration) return;
            _screenFadeElapsed = Math.Min(_screenFadeDuration, _screenFadeElapsed + deltaSeconds);
        }

        public bool WaitForMoviePlayback { get; init; }

        /// <summary>UE sets this so giArenaLoad(loading=true) can show a loading screen.</summary>
        public bool WaitForArenaLoading { get; init; }

        public string? PendingMovie { get; private set; }

        public Pal4PendingArenaLoad? PendingArenaLoad { get; private set; }

        public string? CurrentMusic { get; private set; }

        public int MusicRevision { get; private set; }

        private const int MaxQueuedSoundCommands = 256;
        private readonly Queue<Pal4SoundCommand> _soundCommands = new();
        private int _nextSoundId;

        /// <summary>
        /// Resolved <c>gamedata</c> folder, when a frontend/CLI consumer exists.
        /// It lets <see cref="QueueSound"/> reject missing WAVs like the native
        /// ScriptSound2d (failed detached playback returns -1).
        /// </summary>
        public string? DataRoot { get; set; }

        /// <summary>A visible item reward, emitted after the inventory is updated.</summary>
        public event Action<int, int>? ItemRewarded;

        /// <summary>
        /// Drains one queued <c>gi2DSoundPlay</c> request. The frontend owns the
        /// sample handles; Core only decides the script-visible ID sequence.
        /// </summary>
        public bool TryTakeSoundCommand(out Pal4SoundCommand command) =>
            _soundCommands.TryDequeue(out command);

        private void EnqueueSoundCommand(Pal4SoundCommand command)
        {
            // Headless CLI runs never drain this queue. Cap it so a long smoke
            // run cannot grow without bound; the frontend drains every frame.
            if (_soundCommands.Count >= MaxQueuedSoundCommands) _soundCommands.Dequeue();
            _soundCommands.Enqueue(command);
        }

        public string? LastDialogText { get; private set; }

        /// <summary>True while <c>giShowPoetry</c> has a poem window on screen.</summary>
        public bool IsPoetryVisible { get; private set; }

        public int PoetryId { get; private set; }

        /// <summary>Bumped whenever the poem visibility/id changes.</summary>
        public int PoetryRevision { get; private set; }

        /// <summary>Minimum on-screen time for a poem, even if the script hides it early.</summary>
        private const float PoetryMinimumSeconds = 5f;
        private float _poetryHoldRemaining;
        private bool _poetryHideRequested;

        public string? LastDialogVoice { get; private set; }

        public string? LastDialogPortrait { get; private set; }
        public bool LastDialogPortraitLeft { get; private set; }

        public bool IsDialogVoicePlaying { get; set; }

        // The host knows whether a voice really started, including missing or invalid audio.
        // Headless script runs keep their own short delay.
        public void BeginDialogPlayback(bool voiceStarted)
        {
            IsDialogVoicePlaying = voiceStarted;
            if (!voiceStarted && IsDialogVisible) _dialogRemaining = 3f;
        }

        public bool AutoDialogueEnabled { get; set; } = true;

        public bool IsDialogVisible { get; private set; }

        public int DialogCount { get; private set; }

        public int Ticks { get; private set; }

        public bool TraceHostCalls
        {
            get => _vm.TraceHostCalls;
            set => _vm.TraceHostCalls = _periodicVm.TraceHostCalls = value;
        }

        public bool TraceInstructions
        {
            get => _vm.TraceInstructions;
            set => _vm.TraceInstructions = _periodicVm.TraceInstructions = value;
        }

        public bool StartNewGame()
        {
            if (Scene != null || _vm.IsRunning || !StartFunction("script", "NewGame", setScene: false))
            {
                return false;
            }

            IsPlayerLocked = true;
            return true;
        }

        public bool StartScene(string scene, string block, string? dataBlock = null)
        {
            AsModule? module = _library.GetModule(scene);
            if (module == null)
            {
                Log?.Invoke($"[game] module '{scene}' not found");
                return false;
            }

            dataBlock = string.IsNullOrEmpty(dataBlock) ? block : dataBlock;
            int index = FindSceneEntry(module, scene, block, dataBlock);
            if (!EnterBlock(scene, block, dataBlock))
            {
                return false;
            }

            // StartScene is an explicit external jump (story menu, save load,
            // automation), unlike a giArenaLoad issued by a running event
            // script. Old trigger scripts must not keep acting on the new
            // scene after the foreground VM is reset.
            ResetEventLane();
            // A full-screen CG grade belongs to the scene that requested it.
            // giArenaLoad goes through EnterBlock below and preserves the
            // effect for scripts that intentionally span a load; an explicit
            // external jump starts clean.
            if (CgEffect != -1)
            {
                Log?.Invoke($"[game] clear CG effect {CgEffect} for explicit scene start");
            }
            CgEffect = -1;
            CgEffectRevision++;
            IsPlayerLocked = false;
            CompleteMovie();
            PendingArenaLoad = null;
            _arenaLoadReady = false;
            _vm.Reset();
            if (index >= 0)
            {
                _vm.SetFunction(module, index);
                Log?.Invoke($"[game] enter {module.Functions[index].Name} ({scene}/{block})");
            }
            else
            {
                // Some rooms/geometry blocks have no init function; load their
                // data and let the block's EVF/GOB events drive the scene.
                Log?.Invoke($"[game] entered data-only block {scene}/{block}");
            }
            return true;
        }

        /// <summary>
        /// Starts a curated story checkpoint: sets the progress global and
        /// enters the scene block, optionally placing the player.
        /// </summary>
        public bool StartAtStoryPoint(Pal4StoryPoint point)
        {
            if (point.Snapshot is { } seed && (!Pal4SaveSnapshot.IsUsable(seed) ||
                seed.Scene!=point.Scene || seed.Block!=point.Block ||
                (seed.DataBlock??seed.Block)!=(point.DataBlock??point.Block) ||
                (seed.Globals.Count>0?seed.Globals[0]:0)!=point.Progress)) return false;
            if (point.X.HasValue != point.Y.HasValue || point.X.HasValue != point.Z.HasValue ||
                point.X is float px && (!float.IsFinite(px) || !float.IsFinite(point.Y!.Value) || !float.IsFinite(point.Z!.Value)) ||
                point.Angle is float pa && !float.IsFinite(pa)) return false;
            // Enter the block first: a failed scene/module load must not
            // leave the shared progress global mutated. The init function is
            // only executed on the next Tick, so the value is still in place.
            if (!(point.Snapshot is { } snapshot ? StartFromSaveSnapshot(snapshot) : StartScene(point.Scene, point.Block, point.DataBlock)))
            {
                return false;
            }

            if (point.Snapshot == null)
            {
                SetSharedGlobal(0, point.Progress);
                RestoreGarb(null, point.Progress);
                SetLeader(point.LeaderSlot ?? 0);
            }
            if (point.X is float x && point.Y is float y && point.Z is float z)
            {
                _leader.Position = new Vector3(x, y, z);
                _leader.Move = null;
                if (point.Angle is float angle) _leader.Angle = angle;
            }

            if (point.Snapshot != null || point.RestorePositionAfterInit)
                _pendingStoryStart = point;

            return true;
        }

        /// <summary>
        /// Fires an EVF trigger of the current block by calling its script
        /// function (the equivalent of the player walking into the volume).
        /// </summary>
        public bool FireTrigger(string triggerName)
        {
            if (SceneData == null || Scene == null || Block == null)
            {
                Log?.Invoke($"[game] cannot fire '{triggerName}': no scene data/active scene");
                return false;
            }

            if (_vm.IsRunning || PendingMovie != null || Prompts.Current != null || _promptVm != null)
            {
                Log?.Invoke($"[game] cannot fire '{triggerName}': a script is running");
                return false;
            }

            string triggerBlock = GetTriggerBlock(SceneData, Scene, Block);
            EvfEvent? trigger = SceneData.FindTrigger(Scene, triggerBlock, triggerName);
            if (trigger == null)
            {
                Log?.Invoke($"[game] trigger '{triggerName}' not found in {Scene}/{Block}");
                return false;
            }

            return StartTrigger(trigger, out _);
        }

        /// <summary>Lets a pending giArenaLoad continuation enter the block.</summary>
        public bool ContinueArenaLoad()
        {
            if (PendingArenaLoad == null) return false;
            // Clear immediately: if the VM was reset/faulted and the
            // continuation was discarded, the frontend must not wait forever.
            PendingArenaLoad = null;
            _arenaLoadReady = true;
            return true;
        }

        /// <summary>
        /// Nearby headings tried when the direct walk is blocked. PAL4 slides
        /// the character around low obstacles instead of stopping dead; the
        /// probe is limited to ±30° so a perpendicular wall still blocks.
        /// </summary>
        private static readonly float[] WalkSlideAngles = [10f, -10f, 20f, -20f, 30f, -30f];
        public const float TriggerProbeHeight = 10f;

        /// <summary>Optional walk-phase timings reported with the phase's Stopwatch start timestamp.</summary>
        public Action<string, long>? RecordWalkTiming { get; set; }

        /// <summary>Moves the unlocked leader in PAL4's XZ plane and checks the travelled segment for events.</summary>
        public bool TryWalkPlayer(Vector2 delta) => TryWalkPlayer(delta, out _);

        /// <summary>Also reports the EVF script accepted during this movement step.</summary>
        internal bool TryWalkPlayer(Vector2 delta, out string? acceptedEventFunction)
        {
            acceptedEventFunction = null;
            if (!CanWalk ||
                !float.IsFinite(delta.X) || !float.IsFinite(delta.Y) || delta == Vector2.Zero ||
                SceneData is not { } data || Scene is not { } scene || Block is not { } block)
            {
                return false;
            }

            Vector3 from = PlayerPosition;
            Pal4BlockCollision? collision = data.GetCollision(scene, block);
            if (collision == null) return false;

            var recordTiming = RecordWalkTiming;
            Vector2 move = delta;
            bool moved = TryWalkOnSurface(collision, from, move, out Vector3 to, out string? platform, recordTiming);
            if (!moved)
            {
                // Original behaviour: when the straight line is blocked, try
                // the closest nearby heading that still has floor and no wall.
                foreach (float degrees in WalkSlideAngles)
                {
                    float radians = degrees * (MathF.PI / 180f);
                    float cos = MathF.Cos(radians);
                    float sin = MathF.Sin(radians);
                    var candidate = new Vector2(
                        delta.X * cos - delta.Y * sin,
                        delta.X * sin + delta.Y * cos);
                    if (!TryWalkOnSurface(collision, from, candidate, out to, out platform, recordTiming)) continue;
                    move = candidate;
                    moved = true;
                    break;
                }
            }

            if (!moved) return false;

            _floatingPlatforms?.SetRider(platform);
            _leader.Position = to;
            _leader.Angle = MathF.Atan2(move.X, move.Y) * (180f / MathF.PI);
            long triggerStart = recordTiming != null ? Stopwatch.GetTimestamp() : 0;
            IReadOnlyList<EvfEvent>? triggers = data.GetTriggers(scene, GetTriggerBlock(data, scene, block));
            var probeHeight = Vector3.UnitY * TriggerProbeHeight;
            // A momentary trigger script keeps manual movement alive; do not
            // replace it with another trigger while it is still running.
            if (triggers != null &&
                Pal4BlockCollision.FindCrossedTrigger(triggers, from + probeHeight, to + probeHeight) is { } trigger)
            {
                if (_vm.IsRunning)
                {
                    Log?.Invoke($"[game] ignore {trigger.Name}: foreground script running " +
                        $"(global0={GetSharedGlobal(0)})");
                }
                else
                {
                    Log?.Invoke($"[game] crossed {trigger.Name} on foot global0={GetSharedGlobal(0)} " +
                        $"from=({from.X:0.#},{from.Y:0.#},{from.Z:0.#}) " +
                        $"to=({to.X:0.#},{to.Y:0.#},{to.Z:0.#})");
                    StartTrigger(trigger, out acceptedEventFunction);
                }
            }

            if (CanWalk && !_eventVm.IsRunning && _eventQueue.Count == 0)
                foreach (GobPlacement placement in Population.Objects)
                    if (placement.Kind == GobKind.Touch && placement.InteractionDistance > 0 &&
                        Vector3.DistanceSquared(PlayerPosition, placement.Position) <= placement.InteractionDistance * placement.InteractionDistance &&
                        TryTouchObject(placement.Name)) break;

            recordTiming?.Invoke("walkTriggers", triggerStart);
            return true;
        }

        private bool TryWalkOnSurface(Pal4BlockCollision collision, Vector3 from, Vector2 delta,
            out Vector3 to, out string? platform, Action<string, long>? recordTiming)
        {
            bool hasGround = collision.TryWalkFloor(from, delta, out Vector3 groundTo, recordTiming);
            bool ground = hasGround && collision.IsWalkClear(from, groundTo, recordTiming);
            to = groundTo;
            platform = null;
            Vector3 destination = from + new Vector3(delta.X, 0, delta.Y);
            float floor = 0;
            string? surface = null;
            bool hasPlatform = _floatingPlatforms != null &&
                _floatingPlatforms.TrySample(destination, 30f, 45f, out floor, out surface);
            if (hasPlatform && (!ground || floor >= groundTo.Y - .5f))
            {
                Vector3 candidate = new(destination.X, floor, destination.Z);
                if (collision.IsWalkClear(from, candidate, recordTiming) ||
                    IsDockTransition(collision, from, hasGround, groundTo, hasPlatform, floor))
                {
                    to = candidate;
                    platform = surface;
                    return true;
                }
            }
            if (!ground && hasGround &&
                IsDockTransition(collision, from, hasGround, groundTo, hasPlatform, hasPlatform ? floor : 0))
            {
                to = groundTo;
                return true;
            }
            bool sourceUnsupported = false;
            if (!ground && (hasGround || hasPlatform) && _floatingPlatforms?.IsNearSurface(from, 32f) == true)
                sourceUnsupported = !collision.TryWalkFloor(from, Vector2.Zero, out _) &&
                    !_floatingPlatforms.TrySample(from, 5f, 10f, out _, out _);
            if (!ground && ((!hasGround && !hasPlatform) || sourceUnsupported) && TryBridgeDockGap(collision, from, delta))
            {
                to = hasPlatform ? new Vector3(destination.X, floor, destination.Z)
                    : hasGround ? groundTo : destination;
                platform = hasPlatform ? surface : null;
                return true;
            }
            return ground;
        }

        private bool TryBridgeDockGap(Pal4BlockCollision collision, Vector3 from, Vector2 delta)
        {
            if (_floatingPlatforms == null || !_floatingPlatforms.IsNearSurface(from, 32f)) return false;
            const int maxGap = 12;
            const float maxHeightDifference = 15f;
            float length = delta.Length();
            if (length <= 0 || length > maxGap) return false;
            Vector2 direction = delta / length;
            Vector3 destination = from + new Vector3(delta.X, 0, delta.Y);
            float backGround = float.PositiveInfinity, backPlatform = float.PositiveInfinity;
            float frontGround = float.PositiveInfinity, frontPlatform = float.PositiveInfinity;
            float backGroundY = 0, backPlatformY = 0, frontGroundY = 0, frontPlatformY = 0;
            for (int distance = 0; distance <= maxGap - length; distance++)
            {
                Vector3 offset = new(direction.X * distance, 0, direction.Y * distance);
                if (float.IsPositiveInfinity(backGround) &&
                    collision.TryWalkFloor(from - offset, Vector2.Zero, out Vector3 bg))
                { backGround = distance; backGroundY = bg.Y; }
                if (float.IsPositiveInfinity(backPlatform) &&
                    _floatingPlatforms.TrySample(from - offset, 30f, 45f, out float bp, out _))
                { backPlatform = distance; backPlatformY = bp; }
                if (float.IsPositiveInfinity(frontGround) &&
                    collision.TryWalkFloor(destination + offset, Vector2.Zero, out Vector3 fg))
                { frontGround = distance; frontGroundY = fg.Y; }
                if (float.IsPositiveInfinity(frontPlatform) &&
                    _floatingPlatforms.TrySample(destination + offset, 30f, 45f, out float fp, out _))
                { frontPlatform = distance; frontPlatformY = fp; }
                if (backGround + length + frontPlatform <= maxGap &&
                    MathF.Abs(backGroundY - frontPlatformY) <= maxHeightDifference &&
                    MathF.Abs(from.Y - backGroundY) <= maxHeightDifference) return true;
                if (backPlatform + length + frontGround <= maxGap &&
                    MathF.Abs(backPlatformY - frontGroundY) <= maxHeightDifference &&
                    MathF.Abs(from.Y - backPlatformY) <= maxHeightDifference) return true;
            }
            return false;
        }

        private bool IsDockTransition(Pal4BlockCollision collision, Vector3 from, bool hasGroundTo,
            Vector3 groundTo, bool hasPlatformTo, float platformToY)
        {
            if (_floatingPlatforms == null || !_floatingPlatforms.IsNearSurface(from, 32f)) return false;
            const float maxSeamHeight = 15f;
            bool groundFrom = collision.TryWalkFloor(from, Vector2.Zero, out Vector3 sourceGround);
            bool platformFrom = _floatingPlatforms.TrySample(from, 5f, 10f, out float sourcePlatformY, out _);
            // Only cross a wall at the edge of one support surface, with an
            // actual, nearly level surface on the other side. Ordinary walls,
            // large height changes and open gaps still block walking.
            return platformFrom && hasGroundTo && (!groundFrom || !hasPlatformTo) &&
                       MathF.Abs(sourcePlatformY - groundTo.Y) <= maxSeamHeight ||
                   groundFrom && hasPlatformTo && (!platformFrom || !hasGroundTo) &&
                       MathF.Abs(sourceGround.Y - platformToY) <= maxSeamHeight;
        }

        /// <summary>True when a low obstacle is directly ahead and a floor exists beyond it.</summary>
        public bool FindJumpSpot(out Vector3 landing) => FindJumpSpot(320f, out landing);

        private bool FindJumpSpot(float maxDistance, out Vector3 landing) =>
            TryPlanJump(maxDistance, 0.5f, out landing, out _);

        /// <summary>
        /// Designer jump markers: PAL4 puts a flat <c>leaping_area*</c> EVF
        /// volume at every spot where the original shows the jump prompt
        /// (M03's prologue log). Other blocks, including 石沉溪洞, have no
        /// such volume and must not allow jumping. Chaohu's fences are
        /// separate: they are GOB props literally named <c>wall*</c>.
        /// </summary>
        private Pal4JumpZoneKind JumpZoneAt(Vector3 position)
        {
            if (SceneData is not { } data || Scene is not { } scene || Block is not { } block)
            {
                return Pal4JumpZoneKind.None;
            }

            IReadOnlyList<EvfEvent>? triggers = data.GetTriggers(scene, GetTriggerBlock(data, scene, block));
            if (triggers == null) return Pal4JumpZoneKind.None;
            foreach (EvfEvent ev in triggers)
            {
                if (ev.Name.StartsWith("leaping_area", StringComparison.OrdinalIgnoreCase) &&
                    (Pal4BlockCollision.IsInsideJumpZone(ev, position) ||
                     Pal4BlockCollision.IsNearJumpZone(ev, position, 120f)))
                {
                    return Pal4JumpZoneKind.LeapingArea;
                }
            }

            return Pal4JumpZoneKind.None;
        }

        /// <summary>Diagnostic label for the jump zone under the player.</summary>
        public string JumpZoneName => JumpZoneAt(_leader.Position) switch
        {
            Pal4JumpZoneKind.LeapingArea => "leaping_area",
            _ => "-",
        };

        private bool TryPlanJump(float maxDistance, float charge, out Vector3 landing, out float height) =>
            TryPlanJump(maxDistance, charge, out landing, out height, out _);

        private bool TryPlanJump(float maxDistance, float charge, out Vector3 landing, out float height,
            out string? platform)
        {
            landing = default;
            height = 0f;
            platform = null;
            if (!CanWalk || SceneData is not { } data || Scene is not { } scene || Block is not { } block)
            {
                return false;
            }

            Pal4BlockCollision? collision = data.GetCollision(scene, block);
            if (collision == null) return false;

            // M03-style leaping area: the designer volume itself authorizes
            // the leap; pick floor ahead (or the first floor past a gap).
            if (JumpZoneAt(_leader.Position) == Pal4JumpZoneKind.LeapingArea ||
                AlwaysJump || _floatingPlatforms?.HasRider == true)
            {
                if (collision.TryFindLeapLanding(_leader.Position, PlayerForward(), maxDistance,
                        out landing, out _))
                {
                    height = Math.Clamp(120f + charge * 100f, 120f, 220f);
                    return true;
                }
            }

            if (_floatingPlatforms != null &&
                _floatingPlatforms.TryFindJumpLanding(_leader.Position, PlayerForward(), maxDistance, out landing, out platform))
            {
                height = Math.Clamp(120f + charge * 100f, 120f, 220f);
                return true;
            }

            // Chaohu's fences are placed GOB props (name wall*, model B),
            // not block-wall triangles: the BSP probe cannot see them.
            // Jump over the prop and land beyond it.
            Pal4ScenePopulation population = data.GetPopulation(scene, block, DataBlock ?? block);
            Vector2 forward = PlayerForward();
            foreach (GobPlacement obj in population.Objects)
            {
                if (!obj.HasMesh) continue;
                if (!obj.Name.StartsWith("wall", StringComparison.OrdinalIgnoreCase)) continue;

                float dx = obj.Position.X - _leader.Position.X;
                float dz = obj.Position.Z - _leader.Position.Z;
                // Use the horizontal distance: the fence GOB sits one body
                // height above the floor, and a 3D distance inflated by that
                // Y offset made the facing dot fail when standing right next
                // to the trunk after crossing (the return jump looked like a
                // one-way trigger).
                float distance = MathF.Sqrt(dx * dx + dz * dz);
                if (distance < 10f || distance > 220f) continue;
                if (MathF.Abs(obj.Position.Y - _leader.Position.Y) > 200f) continue;
                if ((dx * forward.X + dz * forward.Y) / distance < 0.5f) continue;

                // Aim the landing line at the fence itself so the arc crosses
                // the prop instead of landing beside it when the player is
                // facing slightly off.
                var wallForward = new Vector2(dx / distance, dz / distance);
                if (collision.TryFindLanding(_leader.Position, wallForward, distance + 40f, distance + 260f,
                        out landing))
                {
                    height = Math.Clamp(140f + charge * 80f, 140f, 240f);
                    return true;
                }
            }

            return false;
        }

        /// <summary>CLI diagnostic: moves the leader without touching script state.</summary>
        public void DebugSetPlayerPosition(Vector3 position)
        {
            _floatingPlatforms?.ClearRider();
            _leader.Position = position;
        }

        /// <summary>CLI diagnostic: sets the leader facing angle in degrees.</summary>
        public void DebugSetPlayerAngle(float angleDegrees) => _leader.Angle = angleDegrees;

        /// <summary>Diagnostic hook for the day/night color grade.</summary>
        public void DebugSetTempGameState(int state) => TempGameState = state;

        /// <summary>CLI diagnostic: pins an explicit script-camera pose (PAL4 coordinates).</summary>
        public void DebugSetCameraPose(Vector3 eye, Vector3 target)
        {
            DebugCameraPose = new Pal4CameraPose(eye, target, 0f);
        }

        /// <summary>CLI diagnostic: returns to the follow camera.</summary>
        public void DebugClearCameraPose()
        {
            DebugCameraPose = null;
        }

        /// <summary>Keeps a debug camera pose alive while the player can walk.</summary>
        public bool DebugCameraPinned => DebugCameraPose != null;
        // A diagnostic view must not be overwritten by, or cancel, a running
        // cutscene's own camera motion and its synchronous script wait.
        public Pal4CameraPose? DebugCameraPose { get; private set; }

        /// <summary>CLI diagnostic: geometric jump probe ignoring CanWalk.</summary>
        public bool ProbeJumpRaw(float angleDegrees, out Vector3 landing, out Pal4JumpProbe probe)
        {
            landing = default;
            probe = new Pal4JumpProbe();
            if (SceneData is not { } data || Scene is not { } scene || Block is not { } block)
            {
                return false;
            }

            Pal4BlockCollision? collision = data.GetCollision(scene, block);
            if (collision == null) return false;
            float radians = angleDegrees * (MathF.PI / 180f);
            var forward = new Vector2(MathF.Sin(radians), MathF.Cos(radians));
            return collision.TryFindJumpSpot(_leader.Position, forward, 320f, out landing, out _, out probe);
        }

        /// <summary>CLI diagnostic: designer-zone leap landing ignoring CanWalk.</summary>
        public bool ProbeLeapRaw(float angleDegrees, float maxDistance, out Vector3 landing, out float distance)
        {
            landing = default;
            distance = 0f;
            if (SceneData is not { } data || Scene is not { } scene || Block is not { } block)
            {
                return false;
            }

            Pal4BlockCollision? collision = data.GetCollision(scene, block);
            if (collision == null) return false;
            float radians = angleDegrees * (MathF.PI / 180f);
            var forward = new Vector2(MathF.Sin(radians), MathF.Cos(radians));
            return collision.TryFindLeapLanding(_leader.Position, forward, maxDistance,
                out landing, out distance);
        }

        /// <summary>Diagnostic dump of every input to the jump plan.</summary>
        public string DebugJumpState()
        {
            var text = new System.Text.StringBuilder();
            text.Append($"zone={JumpZoneName} always={AlwaysJump} canWalk={CanWalk} angle={_leader.Angle:0.#} ");
            if (SceneData is not { } data || Scene is not { } scene || Block is not { } block ||
                data.GetCollision(scene, block) is not { } collision)
            {
                text.Append("no-collision");
                return text.ToString();
            }

            bool leap = collision.TryFindLeapLanding(_leader.Position, PlayerForward(), 347f,
                out Vector3 leapLanding, out float leapDistance);
            text.Append($"leap={leap} leapDist={leapDistance:0.#} " +
                $"leapLanding=({leapLanding.X:0.#},{leapLanding.Y:0.#},{leapLanding.Z:0.#}) ");

            Pal4ScenePopulation population = data.GetPopulation(scene, block, DataBlock ?? block);
            Vector2 forward = PlayerForward();
            foreach (GobPlacement obj in population.Objects)
            {
                if (!obj.Name.StartsWith("wall", StringComparison.OrdinalIgnoreCase)) continue;
                float dx = obj.Position.X - _leader.Position.X;
                float dz = obj.Position.Z - _leader.Position.Z;
                float d = MathF.Sqrt(dx * dx + dz * dz);
                float dot = d > 0f ? (dx * forward.X + dz * forward.Y) / d : 0f;
                text.Append($"wall={obj.Name}@{d:0.#} dot={dot:0.##} ");
            }

            text.Append(FindJumpSpot(320f, out Vector3 plan)
                ? $"plan=({plan.X:0.#},{plan.Y:0.#},{plan.Z:0.#})"
                : "plan=none");
            return text.ToString();
        }

        /// <summary>
        /// CLI diagnostic: EVF trigger volumes containing the player. The
        /// original only fires on entering a volume; logging the current
        /// story global and the active event lane makes a missed trigger
        /// reproducible.
        /// </summary>
        public string DebugTriggerState()
        {
            if (SceneData is not { } data || Scene is not { } scene || Block is not { } block)
            {
                return "no-scene";
            }

            string triggerBlock = GetTriggerBlock(data, scene, block);
            IReadOnlyList<EvfEvent>? triggers = data.GetTriggers(scene, triggerBlock);
            var inside = new List<string>();
            int scripted = 0;
            if (triggers != null)
            {
                foreach (EvfEvent trigger in triggers)
                {
                    if (string.IsNullOrEmpty(trigger.Function.Function)) continue;
                    scripted++;
                    if (!Pal4BlockCollision.IsInsideVolume(trigger,
                            _leader.Position + Vector3.UnitY * TriggerProbeHeight) &&
                        !Pal4BlockCollision.IsInsideTriggerBounds(trigger,
                            _leader.Position + Vector3.UnitY * TriggerProbeHeight)) continue;
                    inside.Add($"{trigger.Name}->{trigger.Function.Function}");
                }
            }

            return $"scene={scene}/{block} triggerBlock={triggerBlock} scripted={scripted} " +
                   $"inside={inside.Count} global0={GetSharedGlobal(0)} vm={_vm.IsRunning} " +
                   $"eventVm={_eventVm.IsRunning} queue={_eventQueue.Count}\n" +
                   string.Join("\n", inside.Take(12));
        }

        /// <summary>CLI diagnostic: floor sample at an arbitrary point.</summary>
        public bool DebugSampleFloor(Vector3 position, out float floorY)
        {
            floorY = 0f;
            if (SceneData is not { } data || Scene is not { } scene || Block is not { } block) return false;
            Pal4BlockCollision? collision = data.GetCollision(scene, block);
            return collision != null && collision.DebugSampleFloor(position, out floorY);
        }

        /// <summary>CLI diagnostic: floor sample with a custom drop distance.</summary>
        public bool DebugSampleFloor(Vector3 position, float maxDrop, out float floorY)
        {
            floorY = 0f;
            if (SceneData is not { } data || Scene is not { } scene || Block is not { } block) return false;
            Pal4BlockCollision? collision = data.GetCollision(scene, block);
            return collision != null && collision.DebugSampleFloor(position, maxDrop, out floorY);
        }

        /// <summary>CLI diagnostic: probes a jump spot in the given facing direction.</summary>
        public bool ProbeJump(float angleDegrees, out Vector3 landing, out Pal4JumpProbe probe)
        {
            landing = default;
            probe = new Pal4JumpProbe();
            if (!CanWalk || SceneData is not { } data || Scene is not { } scene || Block is not { } block)
            {
                return false;
            }

            Pal4BlockCollision? collision = data.GetCollision(scene, block);
            if (collision == null) return false;
            float radians = angleDegrees * (MathF.PI / 180f);
            var forward = new Vector2(MathF.Sin(radians), MathF.Cos(radians));
            return collision.TryFindJumpSpot(_leader.Position, forward, 320f, out landing, out _, out probe);
        }

        /// <summary>Schedules a charged jump over the obstacle ahead (0..1 charge).</summary>
        public bool TryJump(float charge)
        {
            if (!CanWalk || SceneData is not { } data || Scene is not { } scene || Block is not { } block)
            {
                return false;
            }

            Pal4BlockCollision? collision = data.GetCollision(scene, block);
            if (collision == null) return false;
            float maxDistance = 180f + Math.Clamp(charge, 0f, 1f) * 220f;
            if (!TryPlanJump(maxDistance, charge, out Vector3 landing, out float height, out string? platform))
            {
                return false;
            }

            Vector3 from = _leader.Position;
            float distance = Vector2.Distance(
                new Vector2(from.X, from.Z),
                new Vector2(landing.X, landing.Z));
            float duration = Math.Clamp(0.45f + distance / 600f, 0.5f, 1.3f);
            _jumpStart = from;
            _jumpPlatform = platform != null && _floatingPlatforms != null &&
                _floatingPlatforms.TryLocalPoint(platform, landing, out _jumpPlatformLocal) ? platform : null;
            _floatingPlatforms?.ClearRider();
            _leader.Jump = (from, landing, height, duration, 0f);
            _leader.Move = null;
            _leader.Action = null;
            Log?.Invoke(
                $"[game] jump {distance:0.#} units, height {height:0.#} (charge {charge:0.##}, zone {JumpZoneName})");
            return true;
        }

        private Vector2 PlayerForward()
        {
            float radians = _leader.Angle * (MathF.PI / 180f);
            return new Vector2(MathF.Sin(radians), MathF.Cos(radians));
        }

        /// <summary>giAlwaysJump(bool): M10's tutorial enables jumping anywhere.</summary>
        private AsHostResult AlwaysJumpCommand(AsVm vm, string name)
        {
            bool enabled = vm.PopBool();
            AlwaysJump = enabled;
            Log?.Invoke($"[game] jump always={enabled}");
            return AsHostResult.Completed;
        }

        /// <summary>giResetPlayerToJumpStart: danger triggers send the player
        /// back to where the current jump began.</summary>
        private AsHostResult ResetPlayerToJumpStart(AsVm vm, string name)
        {
            if (_jumpStart is { } start)
            {
                _jumpPlatform = null;
                _leader.Position = start;
                _leader.Jump = null;
                _leader.Move = null;
                _leader.Action = null;
                Log?.Invoke($"[game] reset to jump start ({start.X:0.#}, {start.Y:0.#}, {start.Z:0.#})");
            }

            return AsHostResult.Completed;
        }

        private static void AdvancePlayerJump(PlayerState player, float deltaSeconds)
        {
            if (player.Jump is not { } jump) return;
            float elapsed = jump.Elapsed + deltaSeconds;
            if (elapsed >= jump.Duration)
            {
                player.Position = jump.To;
                player.Jump = null;
                return;
            }

            float t = elapsed / jump.Duration;
            Vector3 horizontal = Vector3.Lerp(jump.From, jump.To, t);
            player.Position = horizontal + Vector3.UnitY * (jump.Height * MathF.Sin(MathF.PI * t));
            player.Jump = (jump.From, jump.To, jump.Height, jump.Duration, elapsed);
        }

        /// <summary>
        /// Finds the current block's exit: the first EVF event whose script
        /// requests a different scene. Each candidate runs in a throwaway
        /// session seeded with the current shared globals, so story conditions
        /// are respected without touching the live game state.
        /// </summary>
        public Pal4MazeExit? FindMazeExit()
        {
            IReadOnlyList<Pal4MazeExit> exits = FindMazeExits();
            return exits.Count == 0 ? null : exits[0];
        }

        public IReadOnlyList<Pal4MazeExit> FindMazeExits()
        {
            if (_mazeExitsCached) return _mazeExitsCache;
            _mazeExitsCached = true;
            _mazeExitsCache.Clear();
            if (SceneData is not { } data || Scene is not { } scene || Block is not { } block)
            {
                return _mazeExitsCache;
            }

            IReadOnlyList<EvfEvent>? triggers = data.GetTriggers(scene, block);
            if (triggers == null) return _mazeExitsCache;

            var probe = new Pal4GameSession(_library) { WaitForArenaLoading = true };
            for (int slot = 0; slot < AsGlobalContext.SharedGlobalCount; slot++)
            {
                probe.SetSharedGlobal(slot, GetSharedGlobal(slot));
            }

            var exits = new List<(Pal4MazeExit Exit, float Distance)>();
            var seen = new HashSet<(string Name, string Scene, string Block)>();
            TryExit("", "");

            void TryExit(string name, string function)
            {
                if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(function)) return;
                AsModule? module = _library.GetModule(scene);
                int index = module?.FunctionIndex(function) ?? -1;
                // Only functions that actually call giArenaLoad can be exits;
                // this keeps the probe to a handful of events per block.
                if (module == null || index < 0 || !CallsArenaLoad(module, index)) return;
                if (!probe.StartFunction(scene, function)) return;
                for (int frame = 0; frame < 300 && probe.Vm.IsRunning && probe.PendingArenaLoad == null; frame++)
                {
                    probe.Tick(1f / 60f);
                }

                if (probe.PendingArenaLoad is not { } load ||
                    string.Equals(load.Scene, scene, StringComparison.OrdinalIgnoreCase) ||
                    !seen.Add((name, load.Scene, load.Block)))
                {
                    return;
                }

                exits.Add((new Pal4MazeExit(name, load.Scene, load.Block), DistanceTo(name)));
            }

            foreach (EvfEvent trigger in triggers)
            {
                TryExit(trigger.Name, trigger.Function.Function);
            }

            // GOB examine functions can also be exits (e.g. the Chaohu vine).
            foreach (GobPlacement placement in Population.Objects)
            {
                if (placement.ExamineFunction.Length != 0) TryExit(placement.Name, placement.ExamineFunction);
            }

            float DistanceTo(string name)
            {
                foreach (EvfEvent trigger in triggers)
                {
                    if (string.Equals(trigger.Name, name, StringComparison.Ordinal))
                    {
                        return TriggerDistance(trigger);
                    }
                }

                foreach (GobPlacement placement in Population.Objects)
                {
                    if (string.Equals(placement.Name, name, StringComparison.Ordinal))
                    {
                        return Vector2.Distance(new Vector2(placement.Position.X, placement.Position.Z),
                            new Vector2(_leader.Position.X, _leader.Position.Z));
                    }
                }

                return 0f;
            }

            // Closest first; EVF order is authoring order, the caller shows
            // the destination and the player picks.
            exits.Sort((a, b) => a.Distance.CompareTo(b.Distance));
            foreach ((Pal4MazeExit exit, _) in exits) _mazeExitsCache.Add(exit);
            return _mazeExitsCache;
        }

        private float TriggerDistance(EvfEvent trigger)
        {
            if (trigger.Vertices.Count == 0) return 0f;
            double x = 0, z = 0;
            foreach (EvfTriggerVertex vertex in trigger.Vertices)
            {
                x += vertex.Center.X;
                z += vertex.Center.Z;
            }

            x /= trigger.Vertices.Count;
            z /= trigger.Vertices.Count;
            return Vector2.Distance(new Vector2((float)x, (float)z),
                new Vector2(_leader.Position.X, _leader.Position.Z));
        }

        private static bool CallsArenaLoad(AsModule module, int functionIndex)
        {
            const int arenaLoadIndex = 64; // giArenaLoad in AsHostTable
            foreach (AsInstruction instruction in module.Functions[functionIndex].Instructions)
            {
                if ((AsOpcode)instruction.Opcode != AsOpcode.CallSys || instruction.Operands.Length < 4)
                {
                    continue;
                }

                int operand = BitConverter.ToInt32(instruction.Operands, 0);
                if (-operand - 1 == arenaLoadIndex) return true;
            }

            return false;
        }

        /// <summary>Starts a detected maze exit (EVF trigger or GOB examine).</summary>
        public bool UseMazeExit(Pal4MazeExit exit)
        {
            if (_vm.IsRunning || PendingMovie != null) return false;
            if (SceneData is { } data && Scene != null && Block != null &&
                data.FindTrigger(Scene, GetTriggerBlock(data, Scene, Block), exit.TriggerName) != null)
            {
                if (!FireTrigger(exit.TriggerName)) return false;
                Log?.Invoke($"[game] maze exit {exit.TriggerName} -> {exit.Scene}/{exit.Block}");
                return true;
            }

            foreach (GobPlacement placement in Population.Objects)
            {
                if (!string.Equals(placement.Name, exit.TriggerName, StringComparison.Ordinal) ||
                    placement.ExamineFunction.Length == 0)
                {
                    continue;
                }

                AsModule? module = Scene == null ? null : _library.GetModule(Scene);
                if (module == null || !_vm.SetFunctionByName(module, placement.ExamineFunction)) return false;
                Log?.Invoke($"[game] maze exit {exit.TriggerName} -> {placement.ExamineFunction}");
                return true;
            }

            return false;
        }

        public GobPlacement? GetInteractionTarget()
        {
            if (!CanWalk) return null;

            GobPlacement? nearest = null;
            float nearestDistance = float.PositiveInfinity;
            foreach (GobPlacement placement in Population.Objects)
            {
                bool hasExamine = placement.ExamineFunction.Length > 0;
                bool isPickup = placement.Kind == GobKind.Pickup && placement.HasPickupReward;
                if ((!hasExamine && !isPickup) || !float.IsFinite(placement.InteractionDistance) ||
                    placement.InteractionDistance <= 0 ||
                    !_objectVisible.GetValueOrDefault(placement.Name, placement.InitiallyVisible) ||
                    !_objectResearch.GetValueOrDefault(placement.Name, placement.InitiallyResearchable))
                {
                    continue;
                }

                // PAL4 proximity triggers are horizontal (XZ) only. The
                // original relies on this for tall props and block links:
                // e.g. M02/1 LinkObj01 sits 362 units below the cliff top
                // and its examine (func1001) loads M02/3. A 3D check would
                // make it unreachable until the player was already down.
                float dx = PlayerPosition.X - placement.Position.X;
                float dz = PlayerPosition.Z - placement.Position.Z;
                float distance = dx * dx + dz * dz;
                if (!float.IsFinite(distance) || distance > placement.InteractionDistance * placement.InteractionDistance ||
                    distance >= nearestDistance)
                {
                    continue;
                }
                nearest = placement;
                nearestDistance = distance;
            }
            return nearest;
        }

        public NpcPlacement? GetNpcInteractionTarget()
        {
            if (!CanWalk) return null;
            NpcPlacement? nearest = null;
            // NPCs are not GOBs: they have no per-object InteractionDistance.
            // The old 50-unit radius required standing almost inside the
            // character; PAL4's talk prompt is visible from a normal
            // conversational distance. 100 is a moderate increase, not the
            // 150-unit "whole screen" radius.
            float best = 100f * 100f;
            foreach (NpcPlacement npc in Population.Npcs)
            {
                if (npc.TalkFunction.Length == 0 || !TryGetNpcPose(npc.Name, out var pose) || !pose.Visible) continue;
                float dx = PlayerPosition.X - pose.Position.X, dz = PlayerPosition.Z - pose.Position.Z;
                float distance = dx * dx + dz * dz;
                if (!float.IsFinite(distance) || distance > best) continue;
                best = distance;
                nearest = npc;
            }
            return nearest;
        }

        public bool TryInteract()
        {
            if (Scene == null || _vm.IsRunning || _eventVm.IsRunning || _eventQueue.Count > 0) return false;
            // Characters take priority over nearby props. Q03S has NPCs close
            // to examine-able GOBs; the old GOB-first branch made E always hit
            // the prop and never started the NPC talk function.
            if (GetNpcInteractionTarget() is { } npc &&
                _library.GetModule(Scene) is { } npcModule &&
                _vm.SetFunctionByName(npcModule, npc.TalkFunction))
            {
                Log?.Invoke($"[game] talk {npc.Name} -> {npc.TalkFunction}");
                return true;
            }

            if (GetInteractionTarget() is not { } target)
            {
                return false;
            }

            if (target.ExamineFunction.Length > 0)
            {
                if (_library.GetModule(Scene) is not { } module ||
                    !_vm.SetFunctionByName(module, target.ExamineFunction))
                {
                    return false;
                }

                Log?.Invoke($"[game] interact {target.Name} -> {target.ExamineFunction}");
                return true;
            }

            if (target.Kind == GobKind.Pickup && target.HasPickupReward)
            {
                return GrantPickup(target);
            }

            return false;
        }

        /// <summary>Supported type-10 reward pickups dispatch their touch script
        /// once on contact. Hazard/skill programs need their real obstacle runtime.</summary>
        public bool TryTouchObject(string name)
        {
            if (!CanWalk || Scene == null || _library.GetModule(Scene) is not { } module) return false;
            foreach (GobPlacement target in Population.Objects)
            {
                if (target.Name != name || target.Kind != GobKind.Touch || !float.IsFinite(target.InteractionDistance) || target.InteractionDistance <= 0 ||
                    !_objectVisible.GetValueOrDefault(name, target.InitiallyVisible) ||
                    Vector3.DistanceSquared(PlayerPosition, target.Position) > target.InteractionDistance * target.InteractionDistance)
                    continue;
                int function = module.FunctionIndex(target.ExamineFunction);
                if (function < 0 || module.Functions[function].ParameterTypes.Count != 0 ||
                    !IsTouchReward(module.Functions[function])) return false;
                _vm.SetFunction(module, function);
                _objectVisible[name] = false;
                VisibilityRevision++;
                Log?.Invoke($"[game] touch {name} -> {target.ExamineFunction}");
                return true;
            }
            return false;
        }

        private bool IsTouchReward(AsFunction function)
        {
            // Tag 10 also describes recurring fire/knockback regions (Q06's
            // burning01..04). Never hide or run those as one-shot pickups.
            foreach (AsInstruction instruction in function.Instructions)
            {
                if ((AsOpcode)instruction.Opcode != AsOpcode.CallSys || instruction.Operands.Length != 4) continue;
                int index = -BitConverter.ToInt32(instruction.Operands, 0) - 1;
                if (index >= 0 && index < _context.Functions.Count && _context.Functions[index].Name == "giAddProperty") return true;
            }
            return false;
        }

        /// <summary>Diagnostic fast-forward of a configured script task. This
        /// does not implement automatic machine scheduling or arbitrary eval.</summary>
        public bool TryRunMachineScript(string name, int scriptIndex)
        {
            if (!CanWalk || _periodicVm.IsRunning || Scene == null || scriptIndex < 0 ||
                _library.GetModule(Scene) is not { } module) return false;
            foreach (GobPlacement machine in Population.Objects)
            {
                if (machine.Name != name || machine.Kind != GobKind.Machine || machine.Parameters == null ||
                    !_objectVisible.GetValueOrDefault(name, machine.InitiallyVisible)) continue;
                if (machine.Parameters.TryGetValue("PAL4_GameObject-machine-condition", out var conditions) &&
                    conditions is IEnumerable<IReadOnlyDictionary<string, object?>> conditionRows)
                    foreach (var row in conditionRows)
                        if (row.GetValueOrDefault("PAL4_GameObject-machine-propid") is int property && property > 0)
                            return false; // Conditional task chains need their real scheduler.
                int index = 0;
                foreach (var pair in machine.Parameters)
                {
                    if (!pair.Key.StartsWith("PAL4-GOMTask-[", StringComparison.Ordinal) ||
                        pair.Value is not IEnumerable<IReadOnlyDictionary<string, object?>> rows) continue;
                    foreach (var row in rows)
                    {
                        if (row.GetValueOrDefault("PAL4_GOMTask_type") is not int kind || kind != 2 ||
                            row.GetValueOrDefault("PAL4_GOMTask_script_func") is not string function) continue;
                        if (index++ != scriptIndex) continue;
                        int entry = module.FunctionIndex(function);
                        if (entry < 0 || module.Functions[entry].ParameterTypes.Count != 0) return false;
                        _periodicVm.SetFunction(module, entry);
                        Log?.Invoke($"[game:shortcut] machine {name} script {scriptIndex} -> {function}");
                        return true;
                    }
                }
            }
            return false;
        }

        /// <summary>Item 3067 invokes the scene's authored EarthBall continuation;
        /// the script chooses the destination and checks story conditions.</summary>
        public bool TryUseEarthPearl()
        {
            if (!CanWalk || Scene == null || GetItemCount(3067) <= 0 ||
                _library.GetModule(Scene) is not { } module || module.FunctionIndex("EarthBall") < 0)
                return false;
            Log?.Invoke("[game] use earth pearl -> " + Scene + ".EarthBall");
            return _vm.SetFunctionByName(module, "EarthBall");
        }

        private bool GrantPickup(GobPlacement target)
        {
            int item = target.PickupPropertyId > 0 ? target.PickupPropertyId : target.PickupEquipmentId;
            if (item <= 0) return false;

            int count = target.PickupCount;
            _inventory[item] = (int)Math.Min(int.MaxValue,
                (long)_inventory.GetValueOrDefault(item) + count);
            _objectVisible[target.Name] = false;
            VisibilityRevision++;
            EnqueueSoundCommand(new(Pal4SoundCommandKind.PlayOneShot, "WA06", 1, -1));
            ItemRewarded?.Invoke(item, count);
            Log?.Invoke($"[game] pickup {target.Name} item {item} x{count}");
            return true;
        }

        public int GetItemCount(int item) => _inventory.GetValueOrDefault(item);

        /// <summary>Runs an authored world-map destination, preserving the
        /// current globals/inventory. UI unlocking is not implemented here.</summary>
        public bool TryTravelByWorldMap(string destination, bool fromWorldMap = false)
        {
            if ((!CanWalk && !fromWorldMap) || string.IsNullOrEmpty(destination)) return false;
            if (_vm.IsRunning || _worldMapOpen) return false;
            destination = destination.ToUpperInvariant();
            var module = _library.GetModule("worldMap");
            int function = module?.FunctionIndex(destination) ?? -1;
            if (module == null || function < 0 || module.Functions[function].ParameterTypes.Count != 0 ||
                _library.GetModule(destination) == null) return false;
            _vm.SetFunction(module, function);
            Log?.Invoke("[game] authored world-map destination " + destination +
                        (fromWorldMap ? " (map selection)" : " (shortcut)"));
            return true;
        }

        /// <summary>The original map can be opened on foot once 御剑 is
        /// available; dungeons keep the scripted exits instead.</summary>
        public bool CanOpenWorldMap =>
            CanWalk && Scene is { } scene && StoryProgress >= 70500 && IsWorldMapScene(scene) &&
            _library.GetModule("worldMap") != null;

        private static bool IsWorldMapScene(string scene) =>
            scene.StartsWith("Q", StringComparison.OrdinalIgnoreCase) ||
            scene.Equals("M02", StringComparison.OrdinalIgnoreCase) ||
            scene.Equals("M05", StringComparison.OrdinalIgnoreCase) ||
            scene.Equals("M11", StringComparison.OrdinalIgnoreCase);

        /// <summary>Opens the map from the HUD (no script is waiting).</summary>
        public bool RequestWorldMap()
        {
            if (_worldMapOpen) return true;
            if (!CanOpenWorldMap) return false;
            return OpenWorldMap(manual: true);
        }

        /// <summary>Closes the map without travelling (Escape / 返回).</summary>
        public void CloseWorldMap()
        {
            if (!_worldMapOpen) return;
            _worldMapOpen = false;
            _worldMapChoice = null;
            WorldMapRevision++;
            Log?.Invoke("[game] world map closed");
        }

        /// <summary>Player picked an unlocked destination. The script waiting
        /// in giShowWorldMap resumes and the authored travel starts after it
        /// returns to idle.</summary>
        public bool SelectWorldMapDestination(string destination)
        {
            if (!_worldMapOpen || string.IsNullOrEmpty(destination)) return false;
            destination = destination.ToUpperInvariant();
            if (!_worldMapStates.TryGetValue(destination, out int state) || state <= 0) return false;
            _worldMapOpen = false;
            WorldMapRevision++;
            Log?.Invoke("[game] world map destination selected: " + destination);
            if (_vm.IsRunning || _eventVm.IsRunning)
            {
                // A giShowWorldMap continuation is waiting; let it resume
                // and start the travel once the surrounding script returns.
                _worldMapChoice = destination;
            }
            else if (!TryTravelByWorldMap(destination, fromWorldMap: true))
            {
                Log?.Invoke("[game] world map destination failed: " + destination);
            }

            return true;
        }

        private bool OpenWorldMap(bool manual)
        {
            if (_worldMapOpen) return true;
            if (manual && !CanOpenWorldMap) return false;
            if (!RunWorldMapInit()) return false;
            _worldMapOpen = true;
            _worldMapChoice = null;
            WorldMapRevision++;
            Log?.Invoke("[game] world map opened" + (manual ? " from HUD" : " by script"));
            return true;
        }

        /// <summary>Runs worldMap.init in its own VM so the shared globals
        /// stay untouched and the foreground script keeps its stack. The
        /// init function only reports unlock states through
        /// giWorldMapSetState.</summary>
        private bool RunWorldMapInit()
        {
            if (_library.GetModule("worldMap") is not { } module) return false;
            int index = module.FunctionIndex("init");
            if (index < 0) return false;
            _worldMapStates.Clear();
            _worldMapVm.Reset();
            _worldMapVm.SetFunction(module, index);
            for (int frame = 0; frame < 256 && _worldMapVm.IsRunning; frame++)
            {
                _worldMapVm.Execute(1f / 60f);
            }

            if (_worldMapVm.IsRunning)
            {
                Log?.Invoke("[game] worldMap.init did not finish; keeping partial state");
                _worldMapVm.Reset();
            }

            Log?.Invoke("[game] world map unlocked: " +
                        string.Join(",", _worldMapStates.Where(pair => pair.Value > 0).Select(pair => pair.Key)));
            return true;
        }

        private AsHostResult WorldMapSetState(AsVm vm, string name)
        {
            string destination = ResolveString(vm, vm.PopU32());
            int state = vm.PopI32();
            if (!string.IsNullOrEmpty(destination))
            {
                _worldMapStates[destination] = state;
            }

            return AsHostResult.Completed;
        }

        private AsHostResult ShowWorldMap(AsVm vm, string name)
        {
            if (!OpenWorldMap(manual: false))
            {
                Log?.Invoke("[game] giShowWorldMap: worldMap module unavailable");
                return AsHostResult.Completed;
            }

            return AsHostResult.Yield((_, _) => _worldMapOpen
                ? AsContinuationState.Loop
                : AsContinuationState.Completed);
        }

        private AsHostResult GotoLogo(AsVm vm, string name)
        {
            _gotoLogoRequested = true;
            Log?.Invoke("[game] giGotoLogo -> title menu");
            return AsHostResult.Completed;
        }

        private string GetTriggerBlock(Pal4SceneData data, string scene, string block) =>
            DataBlock is { } subBlock && subBlock != block && data.GetTriggers(scene, subBlock) != null
                ? subBlock
                : block;

        private bool StartTrigger(EvfEvent trigger, out string? acceptedFunction)
        {
            acceptedFunction = null;
            string triggerName = trigger.Name;
            string functionName = trigger.Function.Function;
            if (IsTriggerSuppressed(triggerName)) return true;
            Log?.Invoke($"[game] fire {triggerName} -> {functionName} global0={GetSharedGlobal(0)}");
            if (string.IsNullOrEmpty(functionName))
            {
                Log?.Invoke($"[game] fire {triggerName}: no function bound");
                return true;
            }
            AsModule? module = _library.GetModule(
                string.IsNullOrEmpty(trigger.Function.Scene) ? Scene! : trigger.Function.Scene);
            if (module == null)
            {
                Log?.Invoke($"[game] fire {triggerName}: module missing");
                return false;
            }

            int index = module.FunctionIndex(functionName);
            if (index < 0)
            {
                Log?.Invoke($"[game] fire {triggerName}: function '{functionName}' missing");
                return false;
            }

            if (_eventVm.IsRunning || _eventQueue.Count > 0)
            {
                if (_eventQueue.Count >= 8)
                {
                    Log?.Invoke($"[game] fire {triggerName}: event queue full, dropping " +
                        $"(global0={GetSharedGlobal(0)})");
                    return false;
                }

                _eventQueue.Enqueue((module, index, triggerName));
                acceptedFunction = functionName;
                Log?.Invoke($"[game] queue {triggerName} -> {functionName} " +
                    $"global0={GetSharedGlobal(0)} queued={_eventQueue.Count}");
                return true;
            }

            _eventTriggerName = triggerName;
            _eventVm.SetFunction(module, index);
            acceptedFunction = functionName;
            return true;
        }

        /// <summary>
        /// A trigger face can be crossed twice within a few frames when touch
        /// input or collision resolution jitters at its boundary. The first
        /// script owns the event lane; queueing the same trigger again would
        /// replay the cutscene, so drop the duplicate until it finishes and a
        /// short cooldown expires.
        /// </summary>
        private bool IsTriggerSuppressed(string triggerName)
        {
            if (string.Equals(_eventTriggerName, triggerName, StringComparison.Ordinal))
            {
                Log?.Invoke($"[game] ignore duplicate trigger {triggerName} (running)");
                return true;
            }

            foreach ((AsModule _, int _, string name) in _eventQueue)
            {
                if (!string.Equals(name, triggerName, StringComparison.Ordinal)) continue;
                Log?.Invoke($"[game] ignore duplicate trigger {triggerName} (queued)");
                return true;
            }

            if (_triggerCooldownUntil.TryGetValue(triggerName, out float until) &&
                _triggerClock < until)
            {
                Log?.Invoke($"[game] ignore trigger {triggerName} " +
                    $"(cooldown {until - _triggerClock:0.00}s)");
                return true;
            }

            return false;
        }

        /// <summary>
        /// Stops the EVF lane for an explicit scene jump. A <c>giArenaLoad</c>
        /// issued by a running event trigger goes through <see cref="EnterBlock"/>
        /// instead and keeps that script alive.
        /// </summary>
        private void ResetEventLane()
        {
            bool active = _eventVm.IsRunning || _eventQueue.Count > 0 || _eventTriggerName != null;
            _eventVm.Reset();
            _eventQueue.Clear();
            _eventTriggerName = null;
            _triggerCooldownUntil.Clear();
            if (active) Log?.Invoke("[game] reset event lane for explicit scene start");
        }

        /// <summary>Starts the next queued EVF trigger when its lane is free.</summary>
        private void PumpEventQueue()
        {
            if (_eventVm.IsRunning || _eventQueue.Count == 0) return;
            var (module, index, name) = _eventQueue.Dequeue();
            Log?.Invoke($"[game] run queued {name}");
            _eventTriggerName = name;
            _eventVm.SetFunction(module, index);
        }

        /// <summary>Runs until no script is active (or the frame budget is spent).</summary>
        public int RunUntilIdle(int maxFrames, float deltaSeconds = 1f / 60f)
        {
            int frames = 0;
            while (frames < maxFrames &&
                   (_vm.IsRunning || _eventVm.IsRunning || _eventQueue.Count > 0 ||
                    _platformScripts.Values.Any(vm => vm.IsRunning)))
            {
                Tick(deltaSeconds);
                frames++;
            }

            return frames;
        }

        public bool StartFunction(string scene, string functionName) => StartFunction(scene, functionName, setScene: true);

        private bool StartFunction(string scene, string functionName, bool setScene)
        {
            if (Prompts.Current != null || _promptVm != null) return false;
            AsModule? module = _library.GetModule(scene);
            if (module == null)
            {
                Log?.Invoke($"[game] module '{scene}' not found");
                return false;
            }

            int index = module.FunctionIndex(functionName);
            if (index < 0)
            {
                Log?.Invoke($"[game] function '{functionName}' not found in {scene}");
                return false;
            }

            if (setScene)
            {
                Scene = scene;
                // External function jumps have the same semantics as an
                // explicit StartScene; do not let an old EVF script continue
                // against the new scene.
                ResetEventLane();
            }
            CompleteMovie();
            PendingArenaLoad = null;
            _arenaLoadReady = false;
            _vm.Reset();
            _vm.SetFunction(module, index);
            Log?.Invoke($"[game] enter {module.Functions[index].Name}");
            return true;
        }

        public void SetSharedGlobal(int slot, uint value)
        {
            if (slot < 0 || slot >= _context.Vars.Length)
            {
                throw new ArgumentOutOfRangeException(nameof(slot));
            }

            // The maze exit probe depends on the story progress; a change
            // inside the same block must not keep a stale exit list.
            if (slot == 0 && _context.Vars[slot] != value)
            {
                _mazeExitsCached = false;
                _mazeExitsCache.Clear();
            }

            _context.Vars[slot] = value;
        }

        public uint GetSharedGlobal(int slot) => _context.Vars[slot];

        /// <summary>Captures the restorable session state (safe only when CanWalk).</summary>
        public Pal4SaveSnapshot CaptureSaveSnapshot()
        {
            var globals = new uint[AsGlobalContext.SharedGlobalCount];
            for (int slot = 0; slot < globals.Length; slot++) globals[slot] = GetSharedGlobal(slot);

            var npcs = new List<Pal4NpcSnapshot>(_npcs.Count);
            foreach ((string name, PlayerState state) in _npcs)
            {
                npcs.Add(new Pal4NpcSnapshot(name, state.Position, state.Angle, state.Visible));
            }

            var players = new Dictionary<int, Pal4PlayerSnapshot>(_otherPlayers.Count);
            foreach ((int id, PlayerState state) in _otherPlayers)
                players.Add(id, new Pal4PlayerSnapshot(state.Position, state.Angle, state.Visible));

            return new Pal4SaveSnapshot(
                Version: 1,
                SavedAtUtc: DateTime.UtcNow,
                PlaySeconds: PlaySeconds,
                TempGameState: TempGameState,
                Scene: Scene ?? string.Empty,
                Block: Block ?? string.Empty,
                Position: _leader.Position,
                Angle: _leader.Angle,
                Globals: globals,
                Inventory: new Dictionary<int, int>(_inventory),
                Npcs: npcs,
                ObjectVisible: new Dictionary<string, bool>(_objectVisible),
                ObjectResearch: new Dictionary<string, bool>(_objectResearch),
                Players: players,
                PlayerVisible: _leader.Visible,
                DataBlock: DataBlock,
                LeaderSlot: LeaderSlot,
                Garb2: (bool[])_garb2.Clone(),
                FloatingPlatforms: _floatingPlatforms?.Capture(_leader.Position, _leader.Jump != null));
        }

        /// <summary>Starts the saved block; actor overrides follow after init completes.</summary>
        public bool StartFromSaveSnapshot(Pal4SaveSnapshot snapshot)
        {
            if (!Pal4SaveSnapshot.IsUsable(snapshot)) return false;
            if (!StartScene(snapshot.Scene, snapshot.Block, snapshot.DataBlock)) return false;
            // Old port saves did not store the leader. The shipped Chen Zhou
            // checkpoint was captured during Lingsha's solo section.
            SetLeader(SavedLeader(snapshot));
            ApplySaveSnapshotBeforeInit(snapshot);
            _leader.Position = snapshot.Position;
            _leader.Angle = snapshot.Angle;
            return true;
        }

        /// <summary>Applies globals/inventory/play time before the block init runs.</summary>
        public void ApplySaveSnapshotBeforeInit(Pal4SaveSnapshot snapshot)
        {
            int count = Math.Min(snapshot.Globals.Count, AsGlobalContext.SharedGlobalCount);
            for (int slot = 0; slot < count; slot++) SetSharedGlobal(slot, snapshot.Globals[slot]);
            RestoreGarb(snapshot.Garb2, count > 0 ? snapshot.Globals[0] : 0);
            _inventory.Clear();
            foreach ((int itemId, int amount) in snapshot.Inventory) _inventory[itemId] = amount;
            // Keep the save slot's play time across load instead of restarting
            // the session clock at zero (the next save would otherwise lose it).
            _playSeconds = Math.Max(0, snapshot.PlaySeconds);
            // 柳府 night state is part of the session, not the block data.
            TempGameState = snapshot.TempGameState;
        }

        /// <summary>
        /// Applies the actor/object part after the block init has settled, so
        /// the init cannot overwrite the saved positions or overrides.
        /// </summary>
        public void ApplySaveSnapshotAfterReady(Pal4SaveSnapshot snapshot)
        {
            RestoreGarb(snapshot.Garb2, snapshot.Globals.Count > 0 ? snapshot.Globals[0] : 0);
            SetLeader(SavedLeader(snapshot));
            if (snapshot.FloatingPlatforms != null && _floatingPlatforms?.Restore(snapshot.FloatingPlatforms) != true)
                Log?.Invoke("[save] floating-platform state does not match the current block");
            _leader.Position = snapshot.Position;
            _leader.Angle = snapshot.Angle;
            _leader.Visible = snapshot.PlayerVisible;
            // Saves are only offered with player control. A hidden leader in
            // that state is a pre-fix capture of the departure-cutscene bug
            // (the party is hidden before giArenaLoad); do not revive it.
            if (!_leader.Visible && CanWalk)
            {
                _leader.Visible = true;
                Log?.Invoke("[save] hidden leader in walkable snapshot; restored visibility");
            }
            _leader.Move = null;
            _leader.Action = null;
            _leader.Jump = null;
            _leader.HideRemaining = null;

            if (snapshot.Players != null)
            {
                PlayerState? legacyTianhe = snapshot.LeaderSlot == null && LeaderSlot != 0
                    ? _otherPlayers.GetValueOrDefault(0) : null;
                _otherPlayers.Clear();
                if (legacyTianhe != null) _otherPlayers[0] = legacyTianhe;
                foreach ((int id, Pal4PlayerSnapshot player) in snapshot.Players)
                {
                    if (id == LeaderSlot || id == -1) continue;
                    _otherPlayers.Add(id, new PlayerState
                    {
                        Position = player.Position, Angle = player.Angle, Visible = player.Visible,
                    });
                }
            }

            foreach (Pal4NpcSnapshot npc in snapshot.Npcs)
            {
                if (!_npcs.TryGetValue(npc.Name, out PlayerState? state)) continue;
                state.Position = npc.Position;
                state.Angle = npc.Angle;
                state.Visible = npc.Visible;
                state.Move = null;
                state.Action = null;
                state.Jump = null;
                state.HideRemaining = null;
            }

            _objectVisible.Clear();
            foreach ((string name, bool visible) in snapshot.ObjectVisible) _objectVisible[name] = visible;
            _objectResearch.Clear();
            foreach ((string name, bool research) in snapshot.ObjectResearch) _objectResearch[name] = research;
            VisibilityRevision++;
        }

        private static int SavedLeader(Pal4SaveSnapshot snapshot) => snapshot.LeaderSlot ??
            (snapshot.Scene.Equals("Q04", StringComparison.OrdinalIgnoreCase) &&
             snapshot.Block.Equals("Q04C", StringComparison.OrdinalIgnoreCase) &&
             snapshot.Globals.Count > 0 && snapshot.Globals[0] == 50200 ? 1 : 0);

        private void RestoreGarb(IReadOnlyList<bool>? saved, uint progress)
        {
            if (saved != null)
            {
                for (int i = 0; i < _garb2.Length; i++) _garb2[i] = saved[i];
                return;
            }
            // Legacy saves and direct story checkpoints have no garb state.
            // Q06 func2004 switches everyone during 61300; func2023 restores
            // Tianhe/Mengli during 120400, then func2025 restores Lingsha.
            _garb2[0] = progress > 61300 && progress <= 120400;
            _garb2[1] = progress > 61300 && progress <= 120500;
            _garb2[2] = progress > 61300 && progress <= 120400;
            _garb2[3] = false;
        }

        /// <summary>Shows/hides a poetry window (script <c>giShowPoetry</c>).</summary>
        public void SetPoetryVisible(int poetryId, bool visible)
        {
            if (visible)
            {
                // Re-showing the same poem only refreshes the hold timer; the
                // frontend rebuilds its widget on a revision bump, so doing
                // that per script tick would reparse ui.cpk every frame.
                bool samePoem = IsPoetryVisible && PoetryId == poetryId;
                IsPoetryVisible = true;
                PoetryId = poetryId;
                _poetryHoldRemaining = PoetryMinimumSeconds;
                _poetryHideRequested = false;
                if (!samePoem) PoetryRevision++;
            }
            else if (IsPoetryVisible)
            {
                // The script often hides the poem after a very short wait;
                // defer the hide so the poem stays readable for five seconds.
                if (_poetryHoldRemaining > 0f)
                {
                    _poetryHideRequested = true;
                }
                else
                {
                    IsPoetryVisible = false;
                    PoetryRevision++;
                }
            }

            Log?.Invoke($"[poetry] id={poetryId} visible={visible}");
        }

        public void AdvanceDialog()
        {
            if (Prompts.Current is { } prompt)
            {
                if (prompt.Kind == Pal4PromptKind.Message) Prompts.Choose(prompt.Id, 0);
                return;
            }
            if (IsPoetryVisible)
            {
                // Space/click also dismisses a poem (the script hides it again
                // later; keeping this idempotent avoids getting stuck).
                IsPoetryVisible = false;
                _poetryHoldRemaining = 0f;
                _poetryHideRequested = false;
                PoetryRevision++;
                return;
            }

            _dialogRemaining = 0;
            IsDialogVoicePlaying = false;
            IsDialogVisible = false;
        }

        public void CompleteMovie() => PendingMovie = null;

        public void Tick(float deltaSeconds)
        {
            Ticks++;
            _playSeconds += Math.Max(0f, deltaSeconds);

            if (IsPoetryVisible && _poetryHoldRemaining > 0f)
            {
                _poetryHoldRemaining = Math.Max(0f, _poetryHoldRemaining - deltaSeconds);
                if (_poetryHoldRemaining <= 0f && _poetryHideRequested)
                {
                    IsPoetryVisible = false;
                    _poetryHideRequested = false;
                    PoetryRevision++;
                }
            }
            TickCamera(deltaSeconds);
            TickScreenFade(deltaSeconds);
            if (IsDialogVisible && Prompts.Current == null)
            {
                _dialogRemaining = Math.Max(0, _dialogRemaining - deltaSeconds);
                if (AutoDialogueEnabled && _dialogRemaining == 0 && !IsDialogVoicePlaying)
                {
                    AdvanceDialog();
                }
            }
            if (_floatingPlatforms != null)
            {
                Vector3 position = _leader.Position;
                _floatingPlatforms.Tick(deltaSeconds, ref position, _leader.Jump != null);
                _leader.Position = position;
            }
            if (_leader.Jump is { } jump && _jumpPlatform != null &&
                _floatingPlatforms?.TryWorldPoint(_jumpPlatform, _jumpPlatformLocal, out Vector3 landing) == true)
                _leader.Jump = (jump.From, landing, jump.Height, jump.Duration, jump.Elapsed);
            AdvancePlayerMove(_leader, deltaSeconds);
            AdvancePlayerJump(_leader, deltaSeconds);
            if (_leader.Jump == null) _jumpPlatform = null;
            foreach (PlayerState player in _otherPlayers.Values)
            {
                AdvancePlayerMove(player, deltaSeconds);
            }

            foreach (PlayerState npc in _npcs.Values)
            {
                AdvancePlayerMove(npc, deltaSeconds);
                if (npc.HideRemaining is float remaining)
                {
                    float left = remaining - deltaSeconds;
                    npc.HideRemaining = left > 0 ? left : null;
                    if (left <= 0)
                    {
                        npc.Visible = false;
                    }
                }
            }
            if (Prompts.Current != null && _promptVm == null) return; // layout diagnostic
            if (_promptVm is { } promptVm)
            {
                // A periodic VM may also own a modal dialog. Resume only its
                // continuation; do not advance another script behind the decision.
                promptVm.Execute(deltaSeconds);
                if (Prompts.Current == null) _promptVm = null;
                return;
            }
            if (_worldMapChoice is { } worldMapDestination && !_vm.IsRunning && !_eventVm.IsRunning)
            {
                // giShowWorldMap yielded until the player picked. Let the
                // waiting script return first, then start the authored
                // worldMap.<destination> function on the now-free stack.
                _worldMapChoice = null;
                if (!TryTravelByWorldMap(worldMapDestination, fromWorldMap: true))
                {
                    Log?.Invoke("[game] world map destination failed: " + worldMapDestination);
                }
            }

            // EVF triggers have their own lane; they must keep running while
            // the foreground script (or player input) is active.
            _triggerClock += MathF.Max(0f, deltaSeconds);
            if (_eventTriggerName != null && !_eventVm.IsRunning)
            {
                _triggerCooldownUntil[_eventTriggerName] = _triggerClock + TriggerRepeatCooldown;
                _eventTriggerName = null;
            }
            PumpEventQueue();
            _eventVm.Execute(deltaSeconds);

            if (_platformScripts.Count > 0)
            {
                _platformScriptsToTick.Clear();
                foreach (AsVm platformVm in _platformScripts.Values)
                    if (platformVm.IsRunning) _platformScriptsToTick.Add(platformVm);
                foreach (AsVm platformVm in _platformScriptsToTick)
                {
                    if (!platformVm.IsRunning) continue;
                    _executingPlatformScript = platformVm;
                    try { platformVm.Execute(deltaSeconds); }
                    finally { _executingPlatformScript = null; }
                }
            }

            _vm.Execute(deltaSeconds);
            if (_vm.IsRunning)
            {
                return;
            }

            if (_pendingStoryStart is { } start && CanWalk && FaultCount == 0 && AbortCount == 0)
            {
                _pendingStoryStart = null;
                if (start.Snapshot is { } saved) ApplySaveSnapshotAfterReady(saved);
                else if (start.RestorePositionAfterInit && start.X is float x && start.Y is float y && start.Z is float z)
                {
                    _leader.Position = new Vector3(x,y,z);
                    if (start.Angle is float angle) _leader.Angle = angle;
                }
            }

            // A scripted shot ends only when the camera lane is idle. A
            // non-sync giCameraRunSingle can outlive its script, and dialogs,
            // prompts, world-map choices and queued EVF triggers still own the
            // camera until they finish.
            bool cameraLaneIdle = !_vm.IsRunning && !_eventVm.IsRunning &&
                _eventQueue.Count == 0 && _cameraMotion == null &&
                !IsDialogVisible && Prompts.Current == null && _promptVm == null &&
                !_worldMapOpen;
            if (ScriptCameraPose != null && cameraLaneIdle && !DebugCameraPinned)
            {
                ClearActiveCamera();
            }

            if (_selectSceneMusic)
            {
                _selectSceneMusic = false;
                if (Scene != null && _library.GetModule("Music") is { } music &&
                    _vm.SetFunctionByName(music, $"{Scene}_MUSIC"))
                {
                    _vm.Execute(deltaSeconds);
                    if (_vm.IsRunning) return;
                }
            }

            // A repeating task may yield indefinitely until it is cancelled by a story event.
            // Run it on a separate stack so foreground input and EVF can still start that event.
            if (!_periodicVm.IsRunning && _periodicScript is { } periodic)
            {
                _periodicElapsed += deltaSeconds;
                if (_periodicElapsed >= periodic.Period)
                {
                    _periodicElapsed = 0;
                    _periodicVm.SetFunction(periodic.Module, periodic.Index);
                }
            }

            _periodicVm.Execute(deltaSeconds);
        }

        public void Run(int frames, float deltaSeconds = 1f / 60f)
        {
            for (int i = 0; i < frames &&
                 (_vm.IsRunning || _eventVm.IsRunning || _eventQueue.Count > 0); i++)
            {
                Tick(deltaSeconds);
            }
        }

        public bool TryGetObjectVisible(string name, out bool visible) =>
            _objectVisible.TryGetValue(name, out visible);

        public bool TryGetFloatingPlatformPose(string name, out Pal4FloatingPlatformPose pose)
        {
            if (_floatingPlatforms != null) return _floatingPlatforms.TryGetPose(name, out pose);
            pose = default;
            return false;
        }

        public bool TryGetNpcPose(string name, out Pal4CharacterPose pose) =>
            GetPose(_npcs.GetValueOrDefault(name), out pose);

        public bool TryGetPlayerPose(int id, out Pal4CharacterPose pose) =>
            GetPose(id == -1 || id == LeaderSlot ? _leader : _otherPlayers.GetValueOrDefault(id), out pose);

        /// <summary>
        /// Diagnostics: lines the non-leader party up beside the leader so a
        /// scene does not need to reach the authored cutscene to inspect their
        /// models (weapons, garb, animations). Not part of the script ABI.
        /// </summary>
        public void DebugShowParty()
        {
            int index = 0;
            foreach (Pal4PartyMember member in Pal4PartyMembers.All)
            {
                if (member.Slot == LeaderSlot) continue;
                PlayerState state = GetPlayer(member.Slot);
                float side = (index % 2 == 0 ? 1f : -1f) * (55f * (index / 2 + 1));
                float radians = _leader.Angle * (MathF.PI / 180f);
                float cos = MathF.Cos(radians);
                float sin = MathF.Sin(radians);
                const float forward = 25f;
                state.Position = _leader.Position + new Vector3(side * cos + forward * sin, 0f,
                    -side * sin + forward * cos);
                state.Angle = _leader.Angle;
                state.Visible = true;
                state.HideRemaining = null;
                state.Move = null;
                state.Jump = null;
                state.Action = null;
                index++;
            }

            Log?.Invoke("[game] debug party shown");
        }

        private static bool GetPose(PlayerState? state, out Pal4CharacterPose pose)
        {
            pose = state == null ? default : new Pal4CharacterPose(
                state.Position, state.Angle, state.Visible, state.Move.HasValue,
                state.Move is { Speed: RunSpeed }, state.Action);
            return state != null;
        }

        // ---- host API -----------------------------------------------------

        private void StartPlatformScript(string function)
        {
            if (Scene == null || _library.GetModule(Scene) is not { } module) return;
            int index = module.FunctionIndex(function);
            if (index < 0) return;
            if (!_platformScripts.TryGetValue(function, out AsVm? vm))
            {
                vm = new AsVm(_context) { Log = message => Log?.Invoke(message) };
                _platformScripts.Add(function, vm);
            }
            if (!vm.IsRunning) vm.SetFunction(module, index);
        }

        private AsHostResult ClearScriptsExceptCurrent(AsVm current, string name)
        {
            if (!ReferenceEquals(_vm, current)) _vm.Reset();
            if (!ReferenceEquals(_eventVm, current)) _eventVm.Reset();
            if (!ReferenceEquals(_periodicVm, current)) _periodicVm.Reset();
            if (!ReferenceEquals(_worldMapVm, current)) _worldMapVm.Reset();
            foreach (AsVm vm in _platformScripts.Values)
                if (!ReferenceEquals(vm, current)) vm.Reset();
            _eventQueue.Clear();
            _eventTriggerName = null;
            if (_promptVm != null && !ReferenceEquals(_promptVm, current))
            {
                _promptVm = null;
                Prompts.Reset();
            }
            return AsHostResult.Completed;
        }

        private void InstallHostFunctions()
        {
            Dictionary<string, AsHostFn> implementations =
                new Dictionary<string, AsHostFn>(StringComparer.Ordinal)
                {
                    ["giArenaLoad"] = ArenaLoad,
                    ["giArenaReady"] = NoOp,
                    ["giArenaReadyRestore"] = NoOp,
                    ["giArenaHint"] = NoOp,
                    ["giWait"] = Wait,
                    ["giTalk"] = Talk,
                    ["giTalkWait"] = (vm, name) => WaitForDialog(),
                    ["giRandTalkPush"] = RandTalkPush,
                    ["giRandTalk"] = RandTalk,
                    ["giRandTalkRelease"] = RandTalkRelease,
                    ["giSelectDialogAddItem"] = SelectDialogAddItem,
                    ["giSelectDialogSetDefaultSelect"] = (vm, name) =>
                    { Prompts.SetDefaultIndex(vm.PopI32()); return AsHostResult.Completed; },
                    ["giSelectDialogGetLastSelect"] = (vm, name) =>
                    { vm.SetReturnI32(Prompts.TakeSelectionResult()); return AsHostResult.Completed; },
                    ["giCommonDialogGetLastSelect"] = (vm, name) =>
                    { vm.SetReturnI32(Prompts.TakeCommonResult()); return AsHostResult.Completed; },
                    ["giShowSelectDialog"] = ShowSelectDialog,
                    ["giShowCommonDialog"] = ShowCommonDialog,
                    ["giShowCommonDialogInSelectMode"] = ShowCommonDialog,
                    ["giShowInnDialog"] = ShowInnDialog,
                    ["giGetInnDialogResult"] = (vm, name) =>
                    { vm.SetReturnI32(Prompts.TakeInnResult()); return AsHostResult.Completed; },
                    ["giIMMBegin"] = NoOp,
                    ["giIMMEnd"] = NoOp,
                    ["giScriptClearCTXButCurrent"] = ClearScriptsExceptCurrent,
                    ["giPlayerLock"] = PlayerLock,
                    ["giPlayerUnLock"] = PlayerUnlock,
                    ["giPlayerSetLeader"] = PlayerSetLeader,
                    ["giPlayerGetLeader"] = (vm, name) =>
                    { vm.SetReturnI32(LeaderSlot); return AsHostResult.Completed; },
                    ["giPlayerSetPos"] = PlayerSetPos,
                    ["giPlayerCurrentSetPos"] = PlayerCurrentSetPos,
                    ["giPlayerCurrentGetPosY"] = PlayerCurrentGetPosY,
                    ["giPlayerSetDir"] = PlayerSetDir,
                    ["giPlayerSetAng"] = PlayerSetAng,
                    ["giPlayerCurrentSetAng"] = PlayerCurrentSetAng,
                    ["giPlayerWalkTo"] = PlayerMoveTo,
                    ["giPlayerRunTo"] = PlayerMoveTo,
                    ["giPlayerBackTo"] = PlayerMoveTo,
                    ["giPlayerCurrentWalkTo"] = PlayerCurrentWalkTo,
                    ["giCurrentPlayerEndMove"] = (vm, name) =>
                    { _leader.Move = null; return AsHostResult.Completed; },
                    ["giPlayerEndMove"] = PlayerEndMove,
                    ["giPlayerDoAction"] = PlayerDoAction,
                    ["giPlayerEndAction"] = PlayerEndAction,
                    ["giPlayerCurrentDoAction"] = PlayerCurrentDoAction,
                    ["giPlayerCurrentEndAction"] = PlayerCurrentEndAction,
                    ["giPlayerCurrentSetVisible"] = PlayerCurrentSetVisible,
                    ["giPlayerSetVisible"] = PlayerSetVisible,
                    ["giAllPlayerGarb1"] = SetAllPlayerGarb,
                    ["giAllPlayerGarb2"] = SetAllPlayerGarb,
                    ["giPlayerGarb1"] = SetPlayerGarb,
                    ["giPlayerGarb2"] = SetPlayerGarb,
                    ["giAlwaysJump"] = AlwaysJumpCommand,
                    ["giResetPlayerToJumpStart"] = ResetPlayerToJumpStart,
                    ["giCurrentPlayerFaceToNpc"] = FaceToNpc,
                    ["giNpcFaceToCurrentPlayer"] = NpcFaceToPlayer,
                    ["giNpcResetDir"] = NpcResetDir,
                    ["giNpcSetPos"] = NpcSetPos,
                    ["giNpcSetDir"] = NpcSetDir,
                    ["giNpcSetAng"] = NpcSetAng,
                    ["giNpcWalkTo"] = NpcMoveTo,
                    ["giNpcRunTo"] = NpcMoveTo,
                    ["giNpcDoAction"] = NpcDoAction,
                    ["giNpcEndAction"] = NpcEndAction,
                    ["giNpcBlendIn"] = NpcBlendIn,
                    ["giNpcBlendOut"] = NpcBlendOut,
                    ["giSetObjectVisible"] = SetObjectVisible,
                    ["giGetVisibleObject"] = GetVisibleObject,
                    ["giOBJBlendOut"] = ObjectBlend,
                    ["giOBJBlendIn"] = ObjectBlend,
                    ["giGameObjectSetResearch"] = SetObjectResearch,
                    ["giAddProperty"] = AddProperty,
                    ["giAddPlayerEquip"] = AddPlayerEquip,
                    ["giRemoveEquipment"] = RemoveEquipment,
                    ["giGetPropertyNumb"] = (vm, name) =>
                    { vm.SetReturnI32(GetItemCount(vm.PopI32())); return AsHostResult.Completed; },
                    ["giCheckPackProperty"] = (vm, name) =>
                    { int item = vm.PopI32(), count = vm.PopI32(); vm.SetReturnI32(GetItemCount(item) >= count ? 1 : 0); return AsHostResult.Completed; },
                    ["giDelProperty"] = DeleteProperty,
                    ["giUnknown"] = UnidentifiedHostCall,
                    ["giSetNpcVisible"] = SetNpcVisible,
                    ["giScriptMusicPlay"] = ScriptMusicPlay,
                    ["giPlayMovie"] = PlayMovie,
                    ["giPlayMovieFinal"] = PlayMovie,
                    ["giShowPoetry"] = ShowPoetry,
                    ["giEffectPlay"] = EffectPlay,
                    ["giEffectPlayWithPlayer"] = EffectPlayWithPlayer,
                    ["giEffectPlayWithCurrentPlayer"] = EffectPlayWithCurrentPlayer,
                    ["giEffectPlayWithNPC"] = EffectPlayWithNpc,
                    ["giEffectPlayWithOBJ"] = EffectPlayWithObj,
                    ["giEffectStopWithOBJ"] = EffectStopWithObj,
                    ["giEffectAttachToPlayer"] = EffectAttachToPlayer,
                    ["giEffectDetachFromPlayer"] = EffectDetachFromPlayer,
                    ["giEffectAttachToCurrentPlayer"] = EffectAttachToCurrentPlayer,
                    ["giEffectDetachFromCurrentPlayer"] = EffectDetachFromCurrentPlayer,
                    ["giEffectAttachToNpc"] = EffectAttachToNpc,
                    ["giEffectDetachFromNpc"] = EffectDetachFromNpc,
                    ["giScriptMusicStop"] = ScriptMusicStop,
                    ["giArenaMusicStop"] = ScriptMusicStop,
                    ["giBGMConfigIsInArea"] = MusicIsInArea,
                    ["giBGMConfigSetMusic"] = SetSceneMusic,
                    ["gi2DSoundPlay"] = SoundPlay,
                    ["gi2DSoundStop"] = SoundStop,
                    ["gi2DSoundStopID"] = SoundStopId,
                    ["giSetPortrait"] = SetPortrait,
                    ["giFlashInBlack"] = FlashInBlack,
                    ["giFlashOutBlack"] = FlashOutBlack,
                    ["giFlashInWhite"] = FlashInWhite,
                    ["giFlashOutWhite"] = FlashOutWhite,
                    ["giCGEffPlay"] = CgEffectPlay,
                    ["giCGEffStop"] = CgEffectStop,
                    ["giCameraPrepare"] = CameraPrepare,
                    ["giCameraRunSingle"] = CameraRunSingle,
                    ["giCameraWait"] = (vm, name) => WaitForCamera(),
                    ["giCameraSeekToPlayer"] = (vm, name) => { ClearActiveCamera(); return AsHostResult.Completed; },
                    ["giCameraAutoSeek"] = CameraAutoSeek,
                    ["giCameraSetMode"] = CameraSetMode,
                    ["giSetTempGameState"] = SetTempGameState,
                    ["giIsNightTime"] = IsNightTime,
                    ["giCheckMagicMastered"] = SkipMagicTutorial,
                    ["giTimeScript"] = TimeScript,
                    ["giTimeScriptTerminate"] = TimeScriptTerminate,
                    ["giWorldMapSetState"] = WorldMapSetState,
                    ["giShowWorldMap"] = ShowWorldMap,
                    ["giGotoLogo"] = GotoLogo,
                };

            foreach (AsHostEntry entry in _context.Functions)
            {
                if (implementations.TryGetValue(entry.Name, out AsHostFn? implementation))
                {
                    entry.Impl = implementation;
                }
            }
        }

        private static AsHostResult NoOp(AsVm vm, string name)
        {
            vm.PopArguments(FindEntry(vm, name).Parameters, name);
            return AsHostResult.Completed;
        }

        private static AsHostEntry FindEntry(AsVm vm, string name)
        {
            foreach (AsHostEntry entry in vm.Context.Functions)
            {
                if (string.Equals(entry.Name, name, StringComparison.Ordinal))
                {
                    return entry;
                }
            }

            throw new InvalidOperationException($"host entry '{name}' not found");
        }

        private static string ResolveString(AsVm vm, uint word)
        {
            // Script string arguments arrive as object handles: either a
            // heap index or the address of a stack slot holding one.
            int? index = vm.ResolveObjectIndex(word);
            if (index == null)
            {
                vm.Log?.Invoke($"[as] unresolved string handle {word:x}");
                return string.Empty;
            }

            return vm.GetObject(index.Value) ?? string.Empty;
        }

        private AsHostResult ShowPoetry(AsVm vm, string name)
        {
            int poetryId = vm.PopI32();
            bool show = vm.PopBool();
            SetPoetryVisible(poetryId, show);
            return AsHostResult.Completed;
        }

        private AsHostResult EffectPlay(AsVm vm, string name)
        {
            // Host arguments are pushed right-to-left, so the StringHandle
            // (first declared parameter) is the first word popped.
            string effect = ResolveString(vm, vm.PopU32());
            int flags = vm.PopI32();
            float x = vm.PopF32();
            float y = vm.PopF32();
            float z = vm.PopF32();
            RaiseEffect(effect, new Vector3(x, y, z), 0f, flags, null);
            return AsHostResult.Completed;
        }

        private AsHostResult EffectPlayWithPlayer(AsVm vm, string name)
        {
            string effect = ResolveString(vm, vm.PopU32());
            int flags = vm.PopI32();
            int playerId = vm.PopI32();
            PlayerState player = GetPlayer(playerId);
            RaiseEffect(effect, player.Position, player.Angle, flags, playerId == 0 ? null : $"player:{playerId}");
            return AsHostResult.Completed;
        }

        private AsHostResult EffectPlayWithCurrentPlayer(AsVm vm, string name)
        {
            string effect = ResolveString(vm, vm.PopU32());
            int flags = vm.PopI32();
            RaiseEffect(effect, _leader.Position, _leader.Angle, flags, null);
            return AsHostResult.Completed;
        }

        private AsHostResult EffectPlayWithNpc(AsVm vm, string name)
        {
            string effect = ResolveString(vm, vm.PopU32());
            int flags = vm.PopI32();
            string npc = ResolveString(vm, vm.PopU32());
            if (_npcs.TryGetValue(npc, out PlayerState? state))
            {
                RaiseEffect(effect, state.Position, state.Angle, flags, $"npc:{npc}");
            }
            else
            {
                Log?.Invoke($"[effect] '{effect}' has no NPC '{npc}'");
            }

            return AsHostResult.Completed;
        }

        private AsHostResult EffectPlayWithObj(AsVm vm, string name)
        {
            string effect = ResolveString(vm, vm.PopU32());
            int flags = vm.PopI32();
            string obj = ResolveString(vm, vm.PopU32());
            Vector3 position = default;
            Vector3 rotation = default;
            float yaw = 0f;
            bool found = false;
            if (Population != null)
            {
                foreach (GobPlacement placement in Population.Objects)
                {
                    if (!placement.Name.Equals(obj, StringComparison.OrdinalIgnoreCase)) continue;
                    position = placement.Position;
                    rotation = placement.Rotation;
                    yaw = placement.Rotation.Y;
                    found = true;
                    break;
                }
            }

            if (found)
            {
                RaiseEffect(effect, position, yaw, flags, $"obj:{obj}", rotation);
            }
            else
            {
                Log?.Invoke($"[effect] '{effect}' has no object '{obj}'");
            }

            return AsHostResult.Completed;
        }

        private AsHostResult EffectStopWithObj(AsVm vm, string name)
        {
            string obj = ResolveString(vm, vm.PopU32());
            EffectStopRequested?.Invoke($"obj:{obj}");
            return AsHostResult.Completed;
        }

        private AsHostResult EffectAttachToPlayer(AsVm vm, string name)
        {
            int player = vm.PopI32();
            string effect = ResolveString(vm, vm.PopU32());
            // The original bool is the hand selector: true = left, false =
            // right (ScriptPlayerGobAttachment::AttachEffect). Detaching is a
            // separate call.
            bool left = vm.PopBool();
            string anchor = $"attach:player:{player}:{(left ? "L" : "R")}";
            if (TryGetPlayerPose(player, out Pal4CharacterPose pose))
            {
                RaiseEffect(effect, pose.Position, pose.Angle, -1, anchor);
            }
            else
            {
                // Slot data is only created when a script positions the
                // character; until then the effect still belongs to the
                // leader's current location rather than the map origin.
                RaiseEffect(effect, _leader.Position, _leader.Angle, -1, anchor);
            }

            Log?.Invoke($"[effect] attach '{effect}' to player {player} {(left ? "left" : "right")} hand");
            return AsHostResult.Completed;
        }

        private AsHostResult EffectDetachFromPlayer(AsVm vm, string name)
        {
            int player = vm.PopI32();
            StopPlayerHandEffects(player);
            Log?.Invoke($"[effect] detach player {player}");
            return AsHostResult.Completed;
        }

        private void StopPlayerHandEffects(int player)
        {
            // The original DetachEffect clears both hand slots at once.
            EffectStopRequested?.Invoke($"attach:player:{player}:L");
            EffectStopRequested?.Invoke($"attach:player:{player}:R");
        }

        private AsHostResult EffectAttachToCurrentPlayer(AsVm vm, string name)
        {
            string effect = ResolveString(vm, vm.PopU32());
            bool left = vm.PopBool();
            RaiseEffect(effect, _leader.Position, _leader.Angle, -1,
                $"attach:player:0:{(left ? "L" : "R")}");
            return AsHostResult.Completed;
        }

        private AsHostResult EffectDetachFromCurrentPlayer(AsVm vm, string name)
        {
            StopPlayerHandEffects(0);
            return AsHostResult.Completed;
        }

        private AsHostResult EffectAttachToNpc(AsVm vm, string name)
        {
            string npc = ResolveString(vm, vm.PopU32());
            string effect = ResolveString(vm, vm.PopU32());
            // Declared as int in the host table; the original reads only the
            // low byte as the left-hand flag.
            bool left = vm.PopI32() != 0;
            if (_npcs.TryGetValue(npc, out PlayerState? state))
            {
                RaiseEffect(effect, state.Position, state.Angle, -1,
                    $"attach:npc:{npc}:{(left ? "L" : "R")}");
            }

            return AsHostResult.Completed;
        }

        private AsHostResult EffectDetachFromNpc(AsVm vm, string name)
        {
            string npc = ResolveString(vm, vm.PopU32());
            EffectStopRequested?.Invoke($"attach:npc:{npc}:L");
            EffectStopRequested?.Invoke($"attach:npc:{npc}:R");
            return AsHostResult.Completed;
        }

        private void RaiseEffect(string effect, Vector3 position, float yaw, int flags, string? anchor,
            Vector3? rotation = null)
        {
            if (string.IsNullOrWhiteSpace(effect)) return;
            Log?.Invoke(
                $"[effect] play '{effect}' at ({position.X:0.#},{position.Y:0.#},{position.Z:0.#}) " +
                $"flags={flags} anchor={anchor ?? "-"}");
            EffectPlayRequested?.Invoke(new Pal4EffectPlay(
                effect, position, yaw, flags, Loop: flags < 0, Anchor: anchor, Rotation: rotation));
        }

        private AsHostResult PlayMovie(AsVm vm, string name)
        {
            string movie = ResolveString(vm, vm.PopU32());
            Log?.Invoke($"[game] play movie '{movie}'");
            if (!WaitForMoviePlayback || string.IsNullOrEmpty(movie))
            {
                return AsHostResult.Completed;
            }

            PendingMovie = movie;
            return AsHostResult.Yield((_, _) => PendingMovie != null
                ? AsContinuationState.Loop : AsContinuationState.Completed);
        }

        private AsHostResult ArenaLoad(AsVm vm, string name)
        {
            string scene = ResolveString(vm, vm.PopU32());
            string block = ResolveString(vm, vm.PopU32());
            string data = ResolveString(vm, vm.PopU32());
            bool showLoading = vm.PopBool();
            Log?.Invoke(
                $"[game] giArenaLoad(scene='{scene}', block='{block}', data='{data}', loading={showLoading})");

            AsModule? module = _library.GetModule(scene);
            string dataBlock = string.IsNullOrEmpty(data) ? block : data;
            int index = module == null ? -1 : FindSceneEntry(module, scene, block, dataBlock);
            if (module == null || index < 0)
            {
                Log?.Invoke(
                    $"[game] giArenaLoad: no init for '{scene}/{block}' (data '{dataBlock}'); loading data only");
            }

            // Let the frontend put its loading screen up before the blocking
            // block load. CLI/smoke sessions do not wait; scripts that pass
            // loading=false continue immediately everywhere.
            PendingArenaLoad = showLoading && WaitForArenaLoading
                ? new Pal4PendingArenaLoad(scene, block, dataBlock, true)
                : null;
            _arenaLoadReady = PendingArenaLoad == null;

            return AsHostResult.Yield((v, delta) =>
            {
                if (!_arenaLoadReady) return AsContinuationState.Loop;
                _arenaLoadReady = false;
                PendingArenaLoad = null;
                string from = $"{Scene}/{Block}";
                if (!EnterBlock(scene, block, dataBlock))
                {
                    v.AbortScript($"giArenaLoad: invalid scene data for '{scene}/{block}'");
                    return AsContinuationState.Completed;
                }
                _transitions.Add($"{from} -> {scene}/{block}");
                if (module != null && index >= 0)
                {
                    AsVm target = ReferenceEquals(v, _periodicVm) ? _vm : v;
                    target.SetFunction(module, index);
                    Log?.Invoke($"[game] enter {module.Functions[index].Name}");
                }
                else
                {
                    Log?.Invoke($"[game] data-only block {scene}/{block}");
                }
                return AsContinuationState.Completed;
            });
        }

        private static int FindSceneEntry(AsModule module, string scene, string block, string dataBlock)
        {
            int index = module.FunctionIndex($"{scene}_{dataBlock}_init");
            if (index < 0 && dataBlock != block)
            {
                index = module.FunctionIndex($"{scene}_{block}_init");
            }

            // Room sub-blocks share their base room init. Q01/N02 and Q01/N03
            // are rooms of the Q01 house and run Q01_N01_init; without this
            // fallback every room transition aborts with "entry ... missing".
            if (index < 0)
            {
                string? baseBlock = BaseBlock(block);
                if (baseBlock != null && !string.Equals(baseBlock, block, StringComparison.OrdinalIgnoreCase))
                {
                    index = module.FunctionIndex($"{scene}_{baseBlock}_init");
                }
            }

            if (index < 0 && dataBlock != block)
            {
                string? baseData = BaseBlock(dataBlock);
                if (baseData != null)
                {
                    index = module.FunctionIndex($"{scene}_{baseData}_init");
                }
            }

            return index >= 0 ? index : module.FunctionIndex($"{scene}_1_init");
        }

        /// <summary>N02/N03 -> N01; returns null for numeric-only or digit-free blocks.</summary>
        private static string? BaseBlock(string block)
        {
            int digitStart = block.Length;
            while (digitStart > 0 && char.IsDigit(block[digitStart - 1])) digitStart--;
            if (digitStart == 0 || digitStart == block.Length) return null;
            return block[..digitStart] + "01";
        }

        private bool EnterBlock(string scene, string block, string dataBlock)
        {
            Pal4ScenePopulation population;
            try
            {
                population = SceneData?.GetPopulation(scene, block, dataBlock) ?? Pal4ScenePopulation.Empty;
                // Warm the collision cache during block entry, before the first movement or camera query.
                SceneData?.GetCollision(scene, block);
            }
            catch (Exception error) when (error is System.IO.IOException or System.IO.InvalidDataException)
            {
                Log?.Invoke($"[game] invalid scene data for {scene}/{block} (placements '{dataBlock}'): {error.Message}");
                return false;
            }

            Scene = scene;
            Block = block;
            DataBlock = dataBlock;
            _scriptOverridesSceneMusic = false;
            // Queued old-block triggers must not run against the new scene.
            // A running event script is the caller of this load and resumes.
            if (_eventQueue.Count > 0)
            {
                Log?.Invoke($"[game] clear {_eventQueue.Count} queued trigger(s) entering {scene}/{block}");
            }
            _eventQueue.Clear();
            foreach (var entry in _platformScripts.ToArray())
            {
                if (ReferenceEquals(entry.Value, _executingPlatformScript)) continue;
                entry.Value.Reset();
                _platformScripts.Remove(entry.Key);
            }
            // Native SoundServices::ResetScriptData stops detached samples and
            // restarts the gi2DSoundStopID sequence at zero. The "current"
            // sample keeps playing until it finishes or is stopped.
            _nextSoundId = 0;
            EnqueueSoundCommand(new(Pal4SoundCommandKind.ResetScriptData,
                string.Empty, 0, -1));
            _selectSceneMusic = true;
            Population = population;
            _floatingPlatforms = null;
            if (SceneData != null && population.Objects.Any(obj => obj.Kind == GobKind.Floating && obj.HasMesh))
            {
                try
                {
                    _floatingPlatforms = new Pal4FloatingPlatforms(population, DataRoot ?? SceneData.DataRoot,
                        obj => _objectVisible.GetValueOrDefault(obj.Name, obj.InitiallyVisible),
                        function => _library.GetModule(scene)?.FunctionIndex(function) >= 0,
                        StartPlatformScript);
                }
                catch (Exception error) when (error is System.IO.IOException or System.IO.InvalidDataException or ArgumentException)
                {
                    Log?.Invoke($"[game] floating platform assets unavailable: {error.Message}");
                }
            }
            _pendingStoryStart = null;
            Prompts.Reset();
            _promptVm = null;
            _leader.Move = null;
            _leader.Action = null;
            _leader.Jump = null;
            // A danger trigger in the new block must not teleport the player
            // back to a jump start recorded in the previous scene.
            _jumpStart = null;
            _jumpPlatform = null;
            _mazeExitsCached = false;
            _mazeExitsCache.Clear();
            foreach (PlayerState player in _otherPlayers.Values)
            {
                player.Move = null;
                player.Action = null;
                player.Jump = null;
                player.HideRemaining = null;
                // Native blocks create all party actors hidden; their init
                // script or the saved snapshot explicitly shows the right slots.
                player.Visible = false;
            }
            // Block entry re-applies the leader (native swap -> set_leader),
            // which shows the current player. Departure cutscenes hide the
            // whole party right before giArenaLoad, so without this the
            // protagonist stays invisible in the destination block
            // (Q03 Q03S after the Liu residence farewell).
            _leader.Visible = true;
            ClearPeriodicScript();
            AdvanceDialog();
            _objectVisible.Clear();
            _objectResearch.Clear();
            VisibilityRevision++;
            _nextDialogPortrait = null;
            LastDialogPortrait = null;
            _cameraShots = null;
            _cameraName = null;
            FollowCameraPose = null;
            CameraMode = 0;
            ClearActiveCamera();
            DebugClearCameraPose();
            _npcs.Clear();
            foreach (NpcPlacement placement in population.Npcs)
            {
                _npcs.TryAdd(placement.Name, new PlayerState
                {
                    Position = placement.Position,
                    Angle = placement.Rotation.Y,
                    InitialAngle = placement.Rotation.Y,
                    Visible = placement.InitiallyVisible,
                });
            }

            return true;
        }

        private AsHostResult Wait(AsVm vm, string name)
        {
            double remaining = vm.PopF64();
            // A trigger script that waits is no longer a momentary event.
            return AsHostResult.Yield((v, delta) =>
            {
                remaining -= delta;
                return remaining <= 0 ? AsContinuationState.Completed : AsContinuationState.Loop;
            });
        }

        private AsHostResult Talk(AsVm vm, string name)
        {
            string text = ResolveString(vm, vm.PopU32());
            string voice = ResolveString(vm, vm.PopU32());
            Pal4AmbientDialogue.Adapt(vm, LeaderSlot, voice, ref text, ref _nextDialogPortrait);
            return ShowTalk(text, voice);
        }

        private AsHostResult ShowTalk(string text, string voice)
        {
            LastDialogText = text;
            LastDialogVoice = voice;
            LastDialogPortrait = _nextDialogPortrait;
            LastDialogPortraitLeft = _nextDialogPortraitLeft;
            _nextDialogPortrait = null;
            DialogCount++;
            _dialogRemaining = _dialogSeconds;
            IsDialogVisible = !AutoDialogueEnabled || _dialogRemaining > 0;
            Log?.Invoke($"[dialog] {text}{(string.IsNullOrEmpty(voice) ? string.Empty : $" (voice {voice})")}");

            return WaitForDialog();
        }

        /// <summary>
        /// giRandTalkPush/giRandTalk/giRandTalkRelease are the NPC ambient-talk
        /// path used by Q03.func4001 etc. The shipped script pushes one or more
        /// GBK lines, then giRandTalk displays one and waits for the player,
        /// then giRandTalkRelease clears the set. These hosts were stubbed, so
        /// NPCs turned to the player but never showed a line.
        /// </summary>
        private AsHostResult RandTalkPush(AsVm vm, string name)
        {
            string text = ResolveString(vm, vm.PopU32());
            if (text.Length > 0) _randTalkLines.Add(text);
            return AsHostResult.Completed;
        }

        private AsHostResult RandTalk(AsVm vm, string name)
        {
            if (_randTalkLines.Count == 0) return AsHostResult.Completed;
            string text = _randTalkLines.Count == 1
                ? _randTalkLines[0]
                : _randTalkLines[Pal.Compat.MathUtil.SharedRandom.Next(_randTalkLines.Count)];
            return ShowTalk(text, string.Empty);
        }

        private AsHostResult RandTalkRelease(AsVm vm, string name)
        {
            _randTalkLines.Clear();
            return AsHostResult.Completed;
        }

        /// <summary>
        /// Shows a dialog payload without a running script. Used by the
        /// diagnostics command to exercise text rendering (markup, wrapping).
        /// </summary>
        public void ShowDebugDialog(string text)
        {
            LastDialogText = text;
            LastDialogVoice = string.Empty;
            LastDialogPortrait = null;
            _nextDialogPortrait = null;
            DialogCount++;
            _dialogRemaining = _dialogSeconds;
            IsDialogVisible = true;
            Log?.Invoke($"[dialog:preview] {text}");
        }

        private AsHostResult WaitForDialog() => IsDialogVisible
            ? AsHostResult.Yield((v, delta) => IsDialogVisible ? AsContinuationState.Loop : AsContinuationState.Completed)
            : AsHostResult.Completed;

        private AsHostResult PlayerLock(AsVm vm, string name)
        {
            IsPlayerLocked = true;
            Log?.Invoke("[game] player control locked");
            return AsHostResult.Completed;
        }

        private AsHostResult PlayerUnlock(AsVm vm, string name)
        {
            IsPlayerLocked = false;
            Log?.Invoke("[game] player control unlocked");
            return AsHostResult.Completed;
        }

        private AsHostResult PlayerSetPos(AsVm vm, string name)
        {
            int playerId = vm.PopI32();
            float x = vm.PopF32();
            float y = vm.PopF32();
            float z = vm.PopF32();
            PlayerState player = GetPlayer(playerId);
            player.Position = new Vector3(x, y, z);
            player.Move = null;
            Log?.Invoke($"[game] player {playerId} set pos ({x}, {y}, {z})");
            return AsHostResult.Completed;
        }

        private AsHostResult PlayerCurrentSetPos(AsVm vm, string name)
        {
            float x = vm.PopF32();
            float y = vm.PopF32();
            float z = vm.PopF32();
            _leader.Position = new Vector3(x, y, z);
            _leader.Move = null;
            Log?.Invoke($"[game] player set pos ({x}, {y}, {z})");
            return AsHostResult.Completed;
        }

        /// <summary>
        /// giPlayerCurrentGetPosY: PAL4's rope scripts compare the player's
        /// height to decide whether the next interaction goes up or down.
        /// Returning 0 (the old stub) made both ends teleport down.
        /// </summary>
        private AsHostResult PlayerCurrentGetPosY(AsVm vm, string name)
        {
            vm.SetReturnF32(_leader.Position.Y);
            return AsHostResult.Completed;
        }

        private AsHostResult PlayerSetDir(AsVm vm, string name)
        {
            int playerId = vm.PopI32();
            float angle = vm.PopF32();
            bool sync = vm.PopBool();
            GetPlayer(playerId).Angle = angle;
            Log?.Invoke($"[game] player {playerId} dir {angle} (sync={sync})");
            return AsHostResult.Completed;
        }

        private AsHostResult PlayerSetAng(AsVm vm, string name)
        {
            int playerId = vm.PopI32();
            float angle = vm.PopF32();
            GetPlayer(playerId).Angle = angle;
            Log?.Invoke($"[game] player {playerId} ang {angle}");
            return AsHostResult.Completed;
        }

        private AsHostResult PlayerCurrentSetAng(AsVm vm, string name)
        {
            float angle = vm.PopF32();
            _leader.Angle = angle;
            return AsHostResult.Completed;
        }

        // Recovered from OpenPAL3's PAL4 director (world units/s).
        private const float WalkSpeed = 75f;
        private const float RunSpeed = 150f;

        private AsHostResult PlayerMoveTo(AsVm vm, string name)
        {
            int playerId = vm.PopI32();
            float x = vm.PopF32();
            float y = vm.PopF32();
            float z = vm.PopF32();
            bool sync = vm.PopBool();
            PlayerState player = GetPlayer(playerId);
            Log?.Invoke($"[game] {name} player {playerId} -> ({x}, {y}, {z}) sync={sync}");
            return MovePlayer(player, new Vector3(x, y, z), name == "giPlayerRunTo" ? RunSpeed : WalkSpeed, sync);
        }

        private AsHostResult PlayerCurrentWalkTo(AsVm vm, string name)
        {
            float x = vm.PopF32();
            float y = vm.PopF32();
            float z = vm.PopF32();
            bool sync = vm.PopBool();
            Log?.Invoke($"[game] {name} leader {LeaderSlot} -> ({x}, {y}, {z}) sync={sync}");
            return MovePlayer(_leader, new Vector3(x, y, z), WalkSpeed, sync);
        }

        private static AsHostResult MovePlayer(PlayerState player, Vector3 target, float speed, bool sync)
        {
            player.Move = (target, speed);
            return sync
                ? AsHostResult.Yield((v, delta) => player.Move.HasValue ? AsContinuationState.Loop : AsContinuationState.Completed)
                : AsHostResult.Completed;
        }

        private static void AdvancePlayerMove(PlayerState player, float deltaSeconds)
        {
            if (player.Move is not { } move)
            {
                return;
            }

            Vector3 offset = move.Target - player.Position;
            float distance = offset.Length();
            float step = move.Speed * deltaSeconds;
            if (distance <= step)
            {
                player.Position = move.Target;
                player.Move = null;
                return;
            }

            player.Position += offset * (step / distance);
            if (offset.X != 0 || offset.Z != 0)
            {
                player.Angle = MathF.Atan2(offset.X, offset.Z) * (180f / MathF.PI);
            }
        }

        private AsHostResult PlayerEndMove(AsVm vm, string name)
        {
            GetPlayer(vm.PopI32()).Move = null;
            return AsHostResult.Completed;
        }

        private AsHostResult PlayerDoAction(AsVm vm, string name)
        {
            int playerId = vm.PopI32();
            string action = ResolveString(vm, vm.PopU32());
            int times = vm.PopI32();
            bool sync = vm.PopBool();
            if (action.Length != 0)
            {
                GetPlayer(playerId).Action = new Pal4PlayerAction(action, times);
            }

            Log?.Invoke($"[game] player {playerId} action '{action}' times={times} sync={sync}");
            return AsHostResult.Completed;
        }

        private AsHostResult PlayerEndAction(AsVm vm, string name)
        {
            int playerId = vm.PopI32();
            GetPlayer(playerId).Action = null;

            Log?.Invoke($"[game] player {playerId} end action");
            return AsHostResult.Completed;
        }

        private AsHostResult PlayerCurrentDoAction(AsVm vm, string name)
        {
            string action = ResolveString(vm, vm.PopU32());
            int times = vm.PopI32();
            bool sync = vm.PopBool();
            if (action.Length != 0)
            {
                _leader.Action = new Pal4PlayerAction(action, times);
            }

            Log?.Invoke($"[game] current player action '{action}' times={times} sync={sync}");
            if (sync) Log?.Invoke("[game] current player action sync is not implemented; continuing");
            return AsHostResult.Completed;
        }

        private AsHostResult PlayerCurrentEndAction(AsVm vm, string name)
        {
            _leader.Action = null;
            Log?.Invoke("[game] current player end action");
            return AsHostResult.Completed;
        }

        private AsHostResult PlayerSetVisible(AsVm vm, string name)
        {
            int playerId = vm.PopI32();
            bool visible = vm.PopBool();
            GetPlayer(playerId).Visible = visible;
            Log?.Invoke($"[game] player {playerId} visible={visible}");
            return AsHostResult.Completed;
        }

        private AsHostResult SetAllPlayerGarb(AsVm vm, string name)
        {
            bool second = name == "giAllPlayerGarb2";
            for (int i = 0; i < _garb2.Length; i++) _garb2[i] = second;
            return AsHostResult.Completed;
        }

        private AsHostResult SetPlayerGarb(AsVm vm, string name)
        {
            int slot = vm.PopI32();
            if (slot == -1) slot = LeaderSlot;
            if ((uint)slot < (uint)_garb2.Length) _garb2[slot] = name == "giPlayerGarb2";
            return AsHostResult.Completed;
        }

        private AsHostResult PlayerCurrentSetVisible(AsVm vm, string name)
        {
            _leader.Visible = vm.PopBool();
            return AsHostResult.Completed;
        }

        private PlayerState GetPlayer(int id)
        {
            if (id == LeaderSlot || id == -1)
            {
                return _leader;
            }

            if (!_otherPlayers.TryGetValue(id, out PlayerState? player))
            {
                player = new PlayerState { Visible = false };
                _otherPlayers.Add(id, player);
            }

            return player;
        }

        private AsHostResult PlayerSetLeader(AsVm vm, string name)
        {
            SetLeader(vm.PopI32());
            return AsHostResult.Completed;
        }

        private void SetLeader(int slot)
        {
            if (slot < 0 || slot >= Pal4PartyMembers.All.Count) return;
            if (slot != LeaderSlot)
            {
                _floatingPlatforms?.ClearRider();
                PlayerState previous = _leader;
                if (!_otherPlayers.Remove(slot, out PlayerState? next))
                    next = new PlayerState { Position = previous.Position, Angle = previous.Angle };
                _otherPlayers[LeaderSlot] = previous;
                _leader = next;
                LeaderSlot = slot;
            }
            _leader.Visible = true;
            Log?.Invoke($"[game] leader={slot}");
        }

        private sealed class PlayerState
        {
            public Vector3 Position;
            public float Angle;
            public float InitialAngle;
            public bool Visible = true;
            public float? HideRemaining;
            public Pal4PlayerAction? Action;
            public (Vector3 Target, float Speed)? Move;
            public (Vector3 From, Vector3 To, float Height, float Duration, float Elapsed)? Jump;
        }

        private AsHostResult FaceToNpc(AsVm vm, string name)
        {
            string npc = ResolveString(vm, vm.PopU32());
            bool sync = vm.PopBool();
            if (_npcs.TryGetValue(npc, out PlayerState? target))
            {
                Face(_leader, target.Position);
            }

            Log?.Invoke($"[game] player faces '{npc}' sync={sync}");
            return AsHostResult.Completed;
        }

        private AsHostResult NpcFaceToPlayer(AsVm vm, string name)
        {
            string npc = ResolveString(vm, vm.PopU32());
            bool sync = vm.PopBool();
            if (_npcs.TryGetValue(npc, out PlayerState? state))
            {
                Face(state, _leader.Position);
            }

            Log?.Invoke($"[game] npc '{npc}' faces player sync={sync}");
            return AsHostResult.Completed;
        }

        private AsHostResult NpcResetDir(AsVm vm, string name)
        {
            string npc = ResolveString(vm, vm.PopU32());
            if (_npcs.TryGetValue(npc, out PlayerState? state))
            {
                state.Angle = state.InitialAngle;
            }

            Log?.Invoke($"[game] npc '{npc}' reset dir");
            return AsHostResult.Completed;
        }

        private static void Face(PlayerState actor, Vector3 point)
        {
            Vector3 offset = point - actor.Position;
            if (offset.X != 0 || offset.Z != 0)
            {
                actor.Angle = MathF.Atan2(offset.X, offset.Z) * (180f / MathF.PI);
            }
        }

        private AsHostResult NpcSetPos(AsVm vm, string name)
        {
            string npc = ResolveString(vm, vm.PopU32());
            var position = new Vector3(vm.PopF32(), vm.PopF32(), vm.PopF32());
            if (_npcs.TryGetValue(npc, out PlayerState? state))
            {
                state.Position = position;
                state.Move = null;
            }

            return AsHostResult.Completed;
        }

        private AsHostResult NpcSetDir(AsVm vm, string name)
        {
            string npc = ResolveString(vm, vm.PopU32());
            float angle = vm.PopF32();
            vm.PopBool();
            if (_npcs.TryGetValue(npc, out PlayerState? state))
            {
                state.Angle = angle;
            }

            return AsHostResult.Completed;
        }

        private AsHostResult NpcSetAng(AsVm vm, string name)
        {
            string npc = ResolveString(vm, vm.PopU32());
            float angle = vm.PopF32();
            if (_npcs.TryGetValue(npc, out PlayerState? state))
            {
                state.Angle = angle;
            }

            return AsHostResult.Completed;
        }

        private AsHostResult NpcMoveTo(AsVm vm, string name)
        {
            string npc = ResolveString(vm, vm.PopU32());
            var position = new Vector3(vm.PopF32(), vm.PopF32(), vm.PopF32());
            bool sync = vm.PopBool();
            if (!_npcs.TryGetValue(npc, out PlayerState? state))
            {
                return AsHostResult.Completed;
            }

            state.Move = (position, name == "giNpcRunTo" ? RunSpeed : WalkSpeed);
            return sync
                ? AsHostResult.Yield((v, delta) => state.Move.HasValue ? AsContinuationState.Loop : AsContinuationState.Completed)
                : AsHostResult.Completed;
        }

        private AsHostResult NpcDoAction(AsVm vm, string name)
        {
            string npc = ResolveString(vm, vm.PopU32());
            string action = ResolveString(vm, vm.PopU32());
            int times = vm.PopI32();
            bool sync = vm.PopBool();
            if (_npcs.TryGetValue(npc, out PlayerState? state) && action.Length != 0)
            {
                Log?.Invoke($"[game] npc do action '{npc}' '{action}' times={times} sync={sync}");
                if (sync)
                {
                    // Cross-layer action completion is not wired yet; blocking
                    // here would risk hanging cutscenes, so keep the historical
                    // non-blocking behavior and make the gap explicit.
                    Log?.Invoke($"[game] npc action sync is not implemented; continuing ({npc})");
                }
                state.Action = new Pal4PlayerAction(action, times);
            }

            return AsHostResult.Completed;
        }

        private AsHostResult NpcEndAction(AsVm vm, string name)
        {
            string npc = ResolveString(vm, vm.PopU32());
            vm.PopBool();
            if (_npcs.TryGetValue(npc, out PlayerState? state))
            {
                state.Action = null;
            }

            return AsHostResult.Completed;
        }

        private AsHostResult NpcBlendOut(AsVm vm, string name)
        {
            string npc = ResolveString(vm, vm.PopU32());
            float seconds = vm.PopF32();
            bool sync = vm.PopBool();
            if (!_npcs.TryGetValue(npc, out PlayerState? state))
            {
                return AsHostResult.Completed;
            }

            if (!float.IsFinite(seconds) || seconds <= 0 || !state.Visible)
            {
                state.Visible = false;
                state.HideRemaining = null;
                return AsHostResult.Completed;
            }

            state.HideRemaining = seconds;
            return sync
                ? AsHostResult.Yield((v, delta) => state.HideRemaining.HasValue ? AsContinuationState.Loop : AsContinuationState.Completed)
                : AsHostResult.Completed;
        }

        private AsHostResult NpcBlendIn(AsVm vm, string name)
        {
            string npc = ResolveString(vm, vm.PopU32());
            float seconds = vm.PopF32();
            bool sync = vm.PopBool();
            if (!_npcs.TryGetValue(npc, out PlayerState? state))
            {
                return AsHostResult.Completed;
            }

            // Scene NPCs can start invisible (e.g. the two 琼华 elders in
            // Q08); the plot fades them in instead of toggling visibility.
            state.Visible = true;
            state.HideRemaining = null;
            Log?.Invoke($"[game] npc '{npc}' blend-in {seconds:0.##}s sync={sync}");
            if (!sync || !float.IsFinite(seconds) || seconds <= 0)
            {
                return AsHostResult.Completed;
            }

            float remaining = seconds;
            return AsHostResult.Yield((_, delta) =>
            {
                remaining -= delta;
                return remaining > 0f ? AsContinuationState.Loop : AsContinuationState.Completed;
            });
        }

        private AsHostResult SetObjectVisible(AsVm vm, string name)
        {
            string objectName = ResolveString(vm, vm.PopU32());
            bool visible = vm.PopBool();
            if (objectName.Length != 0)
            {
                _objectVisible[objectName] = visible;
                VisibilityRevision++;
                Log?.Invoke($"[game] object '{objectName}' visible={visible}");
            }
            return AsHostResult.Completed;
        }

        private AsHostResult SetObjectResearch(AsVm vm, string name)
        {
            string obj = ResolveString(vm, vm.PopU32());
            bool enabled = vm.PopBool();
            _objectResearch[obj] = enabled;
            Log?.Invoke($"[game] object '{obj}' interactable={enabled}");
            return AsHostResult.Completed;
        }

        private AsHostResult AddProperty(AsVm vm, string name)
        {
            int item = vm.PopI32();
            int count = vm.PopI32();
            bool showNotification = vm.PopBool();
            if (item > 0 && count > 0)
            {
                _inventory[item] = (int)Math.Min(int.MaxValue, (long)GetItemCount(item) + count);
                if (showNotification)
                {
                    EnqueueSoundCommand(new(Pal4SoundCommandKind.PlayOneShot, "WA06", 1, -1));
                    ItemRewarded?.Invoke(item, count);
                }
                Log?.Invoke($"[game] inventory item {item} +{count}");
            }
            return AsHostResult.Completed;
        }

        private AsHostResult DeleteProperty(AsVm vm, string name)
        {
            int item = vm.PopI32(), count = vm.PopI32();
            vm.PopBool();
            if (item > 0) _inventory[item] = (int)Math.Clamp((long)GetItemCount(item) - count, 0, int.MaxValue);
            return AsHostResult.Completed;
        }

        private AsHostResult AddPlayerEquip(AsVm vm, string name)
        {
            int player = vm.PopI32();
            int equip = vm.PopI32();
            if (equip <= 0)
            {
                Log?.Invoke($"[game] ignored player equip player={player} item={equip}");
            }
            else if (player == -1)
            {
                // The shipped declaration allows -1 for "all party members".
                for (int slot = 0; slot < _equippedItem.Length; slot++)
                {
                    _equippedItem[slot] = equip;
                }

                Log?.Invoke($"[game] all players equip item {equip} (weapon visible)");
            }
            else if (player is >= 0 and < 4)
            {
                _equippedItem[player] = equip;
                Log?.Invoke($"[game] player {player} equips item {equip} (weapon visible)");
            }
            else
            {
                Log?.Invoke($"[game] ignored player equip player={player} item={equip}");
            }

            return AsHostResult.Completed;
        }

        private AsHostResult RemoveEquipment(AsVm vm, string name)
        {
            int equip = vm.PopI32();
            bool showHint = vm.PopBool();
            bool removed = false;
            for (int slot = 0; slot < _equippedItem.Length; slot++)
            {
                if (_equippedItem[slot] != equip) continue;
                _equippedItem[slot] = null;
                removed = true;
            }

            Log?.Invoke($"[game] remove equipment {equip} removed={removed} hint={showHint}");
            return AsHostResult.Completed;
        }

        private AsHostResult UnidentifiedHostCall(AsVm vm, string name)
        {
            // All 136 slot-90 sites in the shipped Steam scripts are standalone
            // no-argument statements (including M06/Q06 and the late chapters).
            // There is one fixed ABI slot, so a per-scene/function whitelist
            // only locks later plots. Preserve it as a counted no-arg stub;
            // the original camera/alignment side effect is still unimplemented.
            // Other unidentified ABI entries retain AsHostEntry's abort guard.
            vm.LogHostStub(name);
            return AsHostResult.Completed;
        }

        private AsHostResult SetNpcVisible(AsVm vm, string name)
        {
            string npcName = ResolveString(vm, vm.PopU32());
            bool visible = vm.PopBool();
            if (_npcs.TryGetValue(npcName, out PlayerState? state))
            {
                state.Visible = visible;
                state.HideRemaining = null;
            }
            Log?.Invoke($"[game] npc '{npcName}' visible={visible}");
            return AsHostResult.Completed;
        }

        private AsHostResult ScriptMusicPlay(AsVm vm, string name)
        {
            string music = ResolveString(vm, vm.PopU32());
            vm.PopI32(); // mode
            vm.PopF32(); // fade in
            vm.PopF32(); // fade out
            _scriptOverridesSceneMusic = true;
            RequestMusic(music, restart: true);
            return AsHostResult.Completed;
        }

        private AsHostResult ScriptMusicStop(AsVm vm, string name)
        {
            bool restoreSceneMusic = name == "giScriptMusicStop" && vm.PopI32() != 0;
            vm.PopF32(); // fade duration
            // An explicit silence also owns the channel if a music config is
            // already running on the foreground VM.
            _scriptOverridesSceneMusic = !restoreSceneMusic;
            RequestMusic(string.Empty, restart: false);
            // The scene's music config may already have run before the cutscene.
            // Re-evaluate it when the foreground VM is available.
            _selectSceneMusic = restoreSceneMusic;
            return AsHostResult.Completed;
        }

        private AsHostResult MusicIsInArea(AsVm vm, string name)
        {
            string area = ResolveString(vm, vm.PopU32());
            vm.SetReturnI32(string.Equals(area, Block, StringComparison.OrdinalIgnoreCase) ? 1 : 0);
            return AsHostResult.Completed;
        }

        private AsHostResult SetSceneMusic(AsVm vm, string name)
        {
            string track = ResolveString(vm, vm.PopU32());
            if (!_scriptOverridesSceneMusic) RequestMusic(track, restart: false);
            return AsHostResult.Completed;
        }

        private void RequestMusic(string track, bool restart)
        {
            string normalized = Pal4MusicLibrary.NormalizeTrackName(track);
            string? requested = normalized.Length > 0 ? normalized : null;
            if (!restart && CurrentMusic == requested) return;

            CurrentMusic = requested;
            MusicRevision++;
            Log?.Invoke(requested == null ? "[game] music stop" : $"[game] music '{requested}'");
        }

        private AsHostResult SoundPlay(AsVm vm, string name)
        {
            string sound = ResolveString(vm, vm.PopU32());
            int mode = vm.PopI32();
            vm.SetReturnI32(QueueSound(sound, mode));
            Log?.Invoke($"[game] sound '{sound}' mode={mode}");
            return AsHostResult.Completed;
        }

        /// <summary>
        /// Queues a 2D sample with the original ID rules (also used by the
        /// <c>sound</c> diagnostic command). mode &lt; 0 returns a detached
        /// script ID (0,1,2...) for gi2DSoundStopID; mode &gt;= 0 plays into the
        /// single current slot and returns -1 for gi2DSoundStop. A missing file
        /// plays nothing; the original returns -1 for the current slot too.
        /// </summary>
        public int QueueSound(string sound, int mode)
        {
            // Native ScriptSound2d appends ".wav" unconditionally. With a known
            // data root, a missing sample returns -1 and registers nothing, so
            // scripts that later call StopID do not target a stale/next ID.
            if (DataRoot is { Length: > 0 } root &&
                (sound.Length == 0 || Pal4SoundLibrary.ResolveWavPath(root, sound) == null))
            {
                Log?.Invoke($"[game] sound '{sound}' missing; not queued");
                return -1;
            }

            if (mode < 0)
            {
                int id = _nextSoundId++;
                EnqueueSoundCommand(new(Pal4SoundCommandKind.Play, sound, mode, id));
                return id;
            }

            EnqueueSoundCommand(new(Pal4SoundCommandKind.Play, sound, mode, -1));
            return -1;
        }

        /// <summary>gi2DSoundStop: stops the current-slot sample (diagnostics).</summary>
        public void QueueSoundStop() =>
            EnqueueSoundCommand(new(Pal4SoundCommandKind.StopCurrent, string.Empty, 0, -1));

        /// <summary>gi2DSoundStopID: stops one detached ID (diagnostics).</summary>
        public bool QueueSoundStopId(int id)
        {
            if (id < 0) return false;
            EnqueueSoundCommand(new(Pal4SoundCommandKind.StopId, string.Empty, 0, id));
            return true;
        }

        private AsHostResult SoundStop(AsVm vm, string name)
        {
            vm.PopArguments(FindEntry(vm, name).Parameters, name);
            QueueSoundStop();
            return AsHostResult.Completed;
        }

        private AsHostResult SoundStopId(AsVm vm, string name)
        {
            QueueSoundStopId(vm.PopI32());
            return AsHostResult.Completed;
        }

        private AsHostResult SetPortrait(AsVm vm, string name)
        {
            string portrait = ResolveString(vm, vm.PopU32());
            _nextDialogPortraitLeft = vm.PopBool();
            _nextDialogPortrait = portrait.Length == 0 ? null : portrait;
            Log?.Invoke($"[game] portrait '{portrait}' left={_nextDialogPortraitLeft}");
            return AsHostResult.Completed;
        }

        private AsHostResult CameraPrepare(AsVm vm, string name)
        {
            string camera = ResolveString(vm, vm.PopU32());
            _cameraShots = null;
            _cameraName = camera;
            if (SceneData != null && Scene is { } scene && Block is { } block)
            {
                try
                {
                    _cameraShots = SceneData.GetCamera(scene, block, DataBlock ?? block, camera);
                }
                catch (Exception error) when (error is System.IO.IOException or System.IO.InvalidDataException)
                {
                    Log?.Invoke($"[game] invalid camera '{camera}' in {scene}/{block}: {error.Message}");
                }
                if (_cameraShots == null) Log?.Invoke($"[game] camera '{camera}' not available in {scene}/{block}");
            }
            vm.SetReturnI32(_cameraShots != null || SceneData == null ? 1 : 0);
            Log?.Invoke($"[game] camera prepare '{camera}'");
            return AsHostResult.Completed;
        }

        private AsHostResult CameraRunSingle(AsVm vm, string name)
        {
            string camera = ResolveString(vm, vm.PopU32());
            bool sync = vm.PopBool();
            Log?.Invoke($"[game] camera run '{camera}' sync={sync}");
            if (_cameraShots == null || !_cameraShots.TryGetValue(camera, out Pal4CameraShot shot))
            {
                vm.SetReturnI32(SceneData == null ? 1 : 0);
                return AsHostResult.Completed;
            }

            ScriptCameraShot = $"{_cameraName}/{camera}";
            Pal4CameraPose from = ScriptCameraPose ?? FollowCameraPose ?? shot.Pose;
            ScriptCameraPose = shot.Cut || shot.Seconds <= 0 ? shot.Pose : from;
            _cameraMotion = shot.Cut || shot.Seconds <= 0 ? null : new CameraMotion(from, shot);
            vm.SetReturnI32(1);
            return sync ? WaitForCamera() : AsHostResult.Completed;
        }

        private AsHostResult CameraSetMode(AsVm vm, string name)
        {
            CameraMode = vm.PopI32();
            vm.PopBool();
            return AsHostResult.Completed;
        }

        private AsHostResult CameraAutoSeek(AsVm vm, string name)
        {
            if (vm.PopBool()) ClearActiveCamera();
            return AsHostResult.Completed;
        }

        private AsHostResult WaitForCamera() => _cameraMotion == null ? AsHostResult.Completed :
            AsHostResult.Yield((_, _) => _cameraMotion == null ? AsContinuationState.Completed : AsContinuationState.Loop);

        private AsHostResult FlashOutBlack(AsVm vm, string name)
        {
            float duration = vm.PopF32();
            vm.PopU32(); // keep flag; unused by the original runtime
            bool sync = vm.PopBool();
            SetScreenFade(0f, 1f, duration, white: false);
            Log?.Invoke($"[game] flash out black {duration:0.##}s sync={sync}");
            return sync ? WaitForScreenFade() : AsHostResult.Completed;
        }

        private AsHostResult FlashInBlack(AsVm vm, string name)
        {
            float duration = vm.PopF32();
            bool sync = vm.PopBool();
            SetScreenFade(1f, 0f, duration, white: false);
            Log?.Invoke($"[game] flash in black {duration:0.##}s sync={sync}");
            return sync ? WaitForScreenFade() : AsHostResult.Completed;
        }

        private AsHostResult FlashOutWhite(AsVm vm, string name)
        {
            float duration = vm.PopF32();
            vm.PopU32(); // keep flag; unused by the original runtime
            bool sync = vm.PopBool();
            SetScreenFade(0f, 1f, duration, white: true);
            Log?.Invoke($"[game] flash out white {duration:0.##}s sync={sync}");
            return sync ? WaitForScreenFade() : AsHostResult.Completed;
        }

        private AsHostResult FlashInWhite(AsVm vm, string name)
        {
            float duration = vm.PopF32();
            bool sync = vm.PopBool();
            SetScreenFade(1f, 0f, duration, white: true);
            Log?.Invoke($"[game] flash in white {duration:0.##}s sync={sync}");
            return sync ? WaitForScreenFade() : AsHostResult.Completed;
        }

        private AsHostResult WaitForScreenFade() => !ScreenFadeActive ? AsHostResult.Completed :
            AsHostResult.Yield((_, _) => ScreenFadeActive ? AsContinuationState.Loop : AsContinuationState.Completed);

        private AsHostResult CgEffectPlay(AsVm vm, string name)
        {
            int effect = vm.PopI32();
            CgEffect = effect;
            CgEffectRevision++;
            Log?.Invoke(Pal4CgEffects.IsKnown(effect)
                ? $"[game] CG effect {effect} ({Pal4CgEffects.Name(effect)})"
                : $"[game] CG effect {effect} (unknown)");
            return AsHostResult.Completed;
        }

        private AsHostResult CgEffectStop(AsVm vm, string name)
        {
            if (CgEffect == -1) return AsHostResult.Completed;
            Log?.Invoke($"[game] CG effect stop {CgEffect}");
            CgEffect = -1;
            CgEffectRevision++;
            return AsHostResult.Completed;
        }

        private void TickCamera(float deltaSeconds)
        {
            if (_cameraMotion is not { } motion) return;

            motion.Elapsed += deltaSeconds;
            float t = Math.Clamp(motion.Elapsed / motion.Shot.Seconds, 0, 1);
            Pal4CameraPose target = motion.Shot.Pose;
            float rollDelta = MathF.IEEERemainder(target.Roll - motion.From.Roll, 360);
            ScriptCameraPose = new Pal4CameraPose(Vector3.Lerp(motion.From.Eye, target.Eye, t),
                Vector3.Lerp(motion.From.Target, target.Target, t), motion.From.Roll + rollDelta * t);
            if (t == 1) _cameraMotion = null;
        }

        private void ClearActiveCamera()
        {
            _cameraMotion = null;
            ScriptCameraPose = null;
            ScriptCameraShot = null;
        }

        private sealed class CameraMotion(Pal4CameraPose from, Pal4CameraShot shot)
        {
            public Pal4CameraPose From { get; } = from;
            public Pal4CameraShot Shot { get; } = shot;
            public float Elapsed { get; set; }
        }

        private AsHostResult SetTempGameState(AsVm vm, string name)
        {
            int state = vm.PopI32();
            TempGameState = state;
            Log?.Invoke($"[game] temp game state {state} (night={IsNight})");
            return AsHostResult.Completed;
        }

        /// <summary>giIsNightTime: scripts branch on the current day/night state.</summary>
        private AsHostResult IsNightTime(AsVm vm, string name)
        {
            vm.SetReturnI32(IsNight ? 1 : 0);
            return AsHostResult.Completed;
        }

        private static AsHostResult SkipMagicTutorial(AsVm vm, string name)
        {
            // Until the magic menu exists, let scripts leave the tutorial loop.
            vm.LogHostStub(name);
            vm.SetReturnI32(1);
            return AsHostResult.Completed;
        }

        private AsHostResult TimeScript(AsVm vm, string name)
        {
            float periodFrames = vm.PopF32();
            string function = ResolveString(vm, vm.PopU32());
            ClearPeriodicScript();
            if (vm.Module is { } module && float.IsFinite(periodFrames) && periodFrames > 0)
            {
                int index = module.FunctionIndex(function);
                if (index >= 0)
                {
                    float seconds = Math.Max(0.1f, periodFrames / 60f);
                    _periodicScript = (module, index, seconds);
                    Log?.Invoke($"[game] periodic script '{function}' every {seconds}s while idle");
                }
            }

            return AsHostResult.Completed;
        }

        private AsHostResult TimeScriptTerminate(AsVm vm, string name)
        {
            ClearPeriodicScript();
            return AsHostResult.Completed;
        }

        private void ClearPeriodicScript()
        {
            _periodicScript = null;
            _periodicElapsed = 0;
            _periodicVm.Reset();
        }
    }
}
