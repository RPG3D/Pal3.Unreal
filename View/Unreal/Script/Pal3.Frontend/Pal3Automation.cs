using System.Diagnostics;
using GameHost.Contracts;
using System.Globalization;
using System.Text.Json;
using global::Pal3.Presentation;
using Pal3.Core.Contract.Constants;
using Pal3.Core.Command.SceCommands;
using Pal3.Game;
using Pal3.Game.Actor.Controllers;
using Pal3.Game.Camera;
using Pal3.Game.Dev;
using Pal3.Game.GamePlay;
using Pal3.Game.GameSystems.Caption;
using Pal3.Game.GameSystems.Dialogue;
using Pal3.Game.GameSystems.Team;
using Pal3.Game.Scene;
using Pal3.Game.Script;
using Pal3.Game.State;
using Debug = global::Pal3.Presentation.Debug;

namespace ManagedPalUnreal
{
    internal sealed class Pal3Automation(PalTouchStick touchStick)
    {
        private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
        private FileCommandServer? _channel;
        private long _lastPoll;
        private double _cameraUntil;
        private float _cameraAxis;
        private double _movementUntil;
        private System.Numerics.Vector2 _movementDirection;
        private bool _pathTookOver;

        public void Start()
        {
            string? directory = Environment.GetEnvironmentVariable("PAL3_AUTOMATION_DIR");
            if (string.IsNullOrWhiteSpace(directory))
            {
                // Android launches through ActivityManager, so host shell environment
                // variables do not reach the app. Reuse UE's command-line parser.
                UnrealSharp.Engine.SystemLibrary.ParseCommandLine(UnrealSharp.Engine.SystemLibrary.CommandLine,
                    out _, out _, out var parameters);
                parameters.TryGetValue("Pal3AutomationDir", out directory);
            }
            if (string.IsNullOrWhiteSpace(directory)) return;

            try
            {
                _channel = UeFileCommands.Create(Path.GetFullPath(directory), new
                {
                    game = global::Pal3.Game.Constants.GameConstants.AppName.ToLowerInvariant(),
                    simulatedClock = false
                });
            }
            catch (Exception e)
            {
                Engine.Diagnostics.DebugOverlay.Error("[PAL3 automation] " + e.Message);
            }
        }

        public void Stop()
        {
            if (_channel == null) return;
            try
            {
                _channel.Dispose();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Engine.Diagnostics.DebugOverlay.Error("[PAL3 automation] " + e.Message);
            }
            finally
            {
                _channel = null;
            }
        }

        // World state and actions are accessed on the UE game thread.
        public void Poll(Action afterTransition)
        {
            if (_channel == null || Stopwatch.GetElapsedTime(_lastPoll).TotalMilliseconds < 200) return;
            _lastPoll = Stopwatch.GetTimestamp();
            _channel.Poll(request => Execute(request, afterTransition));
            if (_channel.LastError is { } error) Engine.Diagnostics.DebugOverlay.Error("[PAL3 automation] " + error);
        }

        private object Execute(FileCommandRequest request, Action afterTransition)
        {
            if (Pal3Boot.IsGameReady && Pal3Boot.Game.Scenes.IsLoading &&
                request.Command is not ("status" or "list" or "slots"))
            {
                throw new InvalidOperationException("A PAL3 scene is already loading.");
            }
            switch (request.Command)
            {
                case "status": return Snapshot();
                case "tip-preview":
                    if (!Pal3Boot.IsGameReady) throw new InvalidOperationException("PAL3 is not ready.");
                    if (string.IsNullOrWhiteSpace(request.Argument)) throw new ArgumentException("Expected tip text.");
                    Pal3Boot.Game.Story.Execute(new UIDisplayNoteCommand(request.Argument));
                    return Snapshot();
                case "retry-boot":
                    Pal3Boot.RunFullBoot();
                    return Snapshot();
                case "pose": return SampleActorPose(request.Argument);
                case "slots":
                    if (!Pal3Boot.IsGameReady) throw new InvalidOperationException("PAL3 is not ready.");
                    var saves = Pal3Boot.Game.Saves;
                    return Enumerable.Range(0, SaveManager.ManualSlotCount + 1).Select(slot => new
                    {
                        slot,
                        occupied = saves.SaveSlotExists(slot),
                        lastWriteTime = saves.SaveSlotExists(slot) ? saves.GetSaveSlotLastWriteTime(slot) : (DateTime?)null
                    }).ToArray();
                case "save":
                    RequirePlayerControl();
                    Pal3Boot.SaveToSlot(ParseSlot(request.Argument));
                    return Snapshot();
                case "list":
                    return new { checkpoints = Pal3StartMenu.Stories, scenes = Pal3StartMenu.Scenes.Select(scene => scene.Label) };
                case "language":
                    if (!string.IsNullOrWhiteSpace(request.Argument) &&
                        !UnrealSharp.RuntimeWidgetLayout.URuntimeJsonWidgetLibrary.SetLanguage(request.Argument))
                        throw new ArgumentException("Unsupported UI language.");
                    return new { language = UnrealSharp.RuntimeWidgetLayout.URuntimeJsonWidgetLibrary.Language };
                case "gc":
                    UnrealSharp.Engine.SystemLibrary.CollectGarbage();
                    return new { scheduled = true };
                case "auto":
                    if (!bool.TryParse(request.Argument, out bool auto)) throw new ArgumentException("Use true or false.");
                    Pal3Boot.AutoDialogueEnabled = auto;
                    return Snapshot();
                case "overlay":
                    if (!bool.TryParse(request.Argument, out bool visible)) throw new ArgumentException("Use true or false.");
                    Engine.Diagnostics.DebugOverlay.IsOverlayVisible = visible;
                    return Snapshot();
                case "touch-sticks":
                    if (!PalTouchStick.IsSupported) throw new InvalidOperationException("Touch controls are disabled.");
                    if (!bool.TryParse(request.Argument, out bool transparent)) throw new ArgumentException("Use true or false.");
                    touchStick.Hidden = transparent;
                    return new { transparent = touchStick.Hidden };
                case "demo":
                    JsonUiDemo.Show();
                    return new { visible = JsonUiDemo.IsVisible };
                case "advance":
                    if (!Pal3Boot.IsGameReady) throw new InvalidOperationException("PAL3 is not ready.");
                    if (Pal3Boot.Game.Story.State.GetCurrentState() == GameState.VideoPlaying)
                    {
                        ActivePal3.Session.Input.RequestVideoSkip();
                        return Snapshot();
                    }
                    ActivePal3.Session.Input.RequestContinue();
                    return Snapshot();
                case "video":
                    if (!Pal3Boot.IsGameReady || string.IsNullOrWhiteSpace(request.Argument))
                        throw new InvalidOperationException("Use video <clip name> after PAL3 starts.");
                    Pal3Boot.Game.Story.Execute(new PlayVideoCommand(request.Argument));
                    return Snapshot();
                case "choose":
                    if (!Pal3Boot.IsGameReady || !int.TryParse(request.Argument, out int choice) || choice < 1 ||
                        !Pal3Boot.Game.Story.Dialogue.TryChoose(choice - 1))
                    {
                        throw new ArgumentException("Choose a valid 1-based index from the pending dialogue choices.");
                    }
                    return Snapshot();
                case "move":
                    RequirePlayerControl();
                    ScheduleMovement(request.Argument);
                    return Snapshot();
                case "rotate-camera":
                    RequirePlayerControl();
                    if (!Pal3Boot.Game.Camera.CanRotateByUser)
                        throw new InvalidOperationException("This PAL3 camera is locked.");
                    var (turn, duration, strength) = ParseTimedDirection(request.Argument, allowStrength: true);
                    _cameraAxis = turn switch
                    {
                        "left" => -strength,
                        "right" => strength,
                        _ => throw new ArgumentException("Camera direction must be left or right.")
                    };
                    _cameraUntil = GameClock.Seconds + duration;
                    return Snapshot();
                case "move-to":
                    RequirePlayerControl();
                    MoveToTile(request.Argument);
                    return Snapshot();
                case "interact":
                    RequirePlayerControl();
                    ActivePal3.Session.Input.RequestInteraction();
                    return Snapshot();
                case "scene-script":
                    RequirePlayerControl();
                    RunSceneScript(request.Argument);
                    return Snapshot();
            }

            if (!Pal3Boot.IsGameReady || (!Pal3Boot.WaitingForMenuStart &&
                Pal3Boot.Game.Story.State.GetCurrentState() != GameState.Gameplay))
            {
                throw new InvalidOperationException("Start, load, checkpoint and scene require the title or gameplay state.");
            }

            switch (request.Command)
            {
                case "start":
                    RunTransition("new game", Pal3Boot.StartFromMenu);
                    break;
                case "load":
                    int slot = ParseSlot(request.Argument);
                    RunTransition($"load slot {slot}", () => Pal3Boot.LoadFromSlot(slot));
                    break;
                case "checkpoint":
                    string checkpoint = Select(Pal3StartMenu.Stories, request.Argument);
                    RunTransition(checkpoint, () => Pal3Boot.StartFromCheckpoint(checkpoint));
                    break;
                case "scene":
                    string label = Select(Pal3StartMenu.Scenes.Select(scene => scene.Label).ToArray(), request.Argument);
                    var scene = Pal3StartMenu.Scenes.Single(scene => scene.Label == label);
                    RunTransition($"{scene.City}/{scene.Scene}", () => Pal3Boot.SwitchScene(scene.City, scene.Scene, scene.X, scene.Y));
                    break;
                default:
                    throw new ArgumentException($"Unknown PAL3 automation command: {request.Command}");
            }

            afterTransition();
            return Snapshot();
        }

        private static int ParseSlot(string? argument) =>
            int.TryParse(argument, out int slot) && slot is >= 0 and <= SaveManager.ManualSlotCount
                ? slot : throw new ArgumentException($"Use a save slot from 0 to {SaveManager.ManualSlotCount}.");

        private static void RequirePlayerControl()
        {
            if (!Pal3Boot.HasPlayerControl()) throw new InvalidOperationException("PAL3 gameplay input is disabled.");
        }

        private static void RunSceneScript(string? argument)
        {
            var tokens = argument?.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (tokens is not { Length: 3 } || !int.TryParse(tokens[2], out int id) ||
                id < ScriptConstants.SystemScriptIdMax)
            {
                throw new ArgumentException("Use '<city> <scene> <scene-script-id>', e.g. 'q01 b 287'.");
            }

            var scene = Pal3Boot.Game.Scenes.GetCurrentScene();
            if (scene == null || !scene.GetSceneInfo().Is(tokens[0], tokens[1]))
            {
                throw new InvalidOperationException("The requested PAL3 scene is not loaded.");
            }

            Pal3Boot.Game.Story.Execute(new Pal3.Core.Command.SceCommands.ScriptExecuteCommand(id));
        }

        public float GetCameraAxis(bool enabled)
        {
            if (!enabled) _cameraUntil = 0;
            return GameClock.Seconds < _cameraUntil ? _cameraAxis : 0f;
        }

        private static (string Direction, float Seconds, float Strength) ParseTimedDirection(string? argument,
            bool allowStrength = false)
        {
            var tokens = argument?.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (tokens == null || tokens.Length < 2 || tokens.Length > (allowStrength ? 3 : 2) ||
                !float.TryParse(tokens[1], NumberStyles.Float, CultureInfo.InvariantCulture, out float seconds) ||
                !float.IsFinite(seconds) || seconds <= 0f || seconds > 5f)
            {
                throw new ArgumentException("Use a direction and a duration in seconds, e.g. 'right 1' (max 5 seconds).");
            }
            float strength = 1f;
            if (tokens.Length == 3 &&
                (!float.TryParse(tokens[2], NumberStyles.Float, CultureInfo.InvariantCulture, out strength) ||
                 !(strength >= 0f && strength <= 1f)))
            {
                throw new ArgumentException("Camera stick strength must be between 0 and 1.");
            }
            return (tokens[0].ToLowerInvariant(), seconds, strength);
        }

        public (System.Numerics.Vector2 Direction, bool PathTookOver) ReadMovement(bool enabled)
        {
            if (!enabled) _movementUntil = 0;
            var direction = GameClock.Seconds < _movementUntil
                ? _movementDirection : System.Numerics.Vector2.Zero;
            bool pathTookOver = _pathTookOver;
            _pathTookOver = false;
            return (direction, pathTookOver);
        }

        private void ScheduleMovement(string? argument)
        {
            var (input, seconds, _) = ParseTimedDirection(argument);
            _movementDirection = input switch
            {
                "up" => new(0, 1),
                "down" => new(0, -1),
                "left" => new(-1, 0),
                "right" => new(1, 0),
                _ => throw new ArgumentException("Direction must be up, down, left or right.")
            };
            _movementUntil = GameClock.Seconds + seconds;
            _pathTookOver = false;
        }

        private void MoveToTile(string? argument)
        {
            var tokens = argument?.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (tokens is not { Length: 2 or 3 } ||
                !int.TryParse(tokens[0], out int x) || !int.TryParse(tokens[1], out int y) ||
                (tokens.Length == 3 && tokens[2] is not ("walk" or "run")))
            {
                throw new ArgumentException("Use '<tile-x> <tile-y> [walk|run]', e.g. '81 357 run'.");
            }

            var scene = Pal3Boot.Game.Scenes.GetCurrentScene();
            int actorId = Pal3Boot.Game.Story.Player.GetPlayerActorId();
            var movement = scene?.GetActorGameEntity(actorId)?.GetComponent<ActorMovementController>();
            if (scene == null || movement == null ||
                !ActivePal3.Session.Story!.TryMoveTo(scene.GetTilemap(), movement.GetCurrentLayerIndex(),
                    new TileCoord(x, y), tokens.Length == 3 && tokens[2] == "run"))
                throw new InvalidOperationException("The destination is not walkable on the player's current layer.");
            _movementUntil = 0;
            _pathTookOver = true;
        }

        public string ExecuteRemote(string command, string argument, Action afterTransition)
        {
            try
            {
                object result = Execute(new FileCommandRequest(command, argument, DateTimeOffset.MaxValue), afterTransition);
                return JsonSerializer.Serialize(new { ok = true, result }, JsonOptions);
            }
            catch (Exception e)
            {
                return JsonSerializer.Serialize(new { ok = false, error = e.GetBaseException().Message }, JsonOptions);
            }
        }

        private static string Select(string[] choices, string? argument)
        {
            if (int.TryParse(argument, out int number) && number >= 1 && number <= choices.Length)
            {
                return choices[number - 1];
            }
            return choices.FirstOrDefault(choice => choice == argument)
                ?? throw new ArgumentException("Unknown selection. Run list and use its 1-based index or exact name.");
        }

        public static void RunTransition(string target, Action action)
        {
            target = target.Replace('\n', ' ').Replace('\r', ' ');
            var timer = Stopwatch.StartNew();
            Debug.Log($"[PAL3 transition] begin {target}");
            try
            {
                action();
            }
            catch (Exception e)
            {
                Debug.LogError($"[PAL3 transition] failed {target} ({timer.ElapsedMilliseconds} ms): {e}");
                throw;
            }
            try
            {
                Debug.Log($"[PAL3 transition] dispatched {target} ({timer.ElapsedMilliseconds} ms): {JsonSerializer.Serialize(Snapshot(), JsonOptions)}");
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[PAL3 transition] dispatched {target}; snapshot unavailable: {e.Message}");
            }
        }

        private static object Snapshot()
        {
            bool autoDialogue = Pal3Boot.AutoDialogueEnabled;
            if (!Pal3Boot.IsGameReady) return new
            {
                state = "Booting",
                autoDialogue,
                bootError = Pal3Boot.BootError,
                storagePermissionRequired = Pal3Boot.StoragePermissionRequired
            };

            var sceneManager = Pal3Boot.Game.Scenes;
            var scene = sceneManager.GetCurrentScene();
            var info = scene?.GetSceneInfo();
            var player = Pal3Boot.Game.Story.Player;
            int actorId = player.GetPlayerActorId();
            var scripts = Pal3Boot.Game.Story.Scripts.GetScriptStatus();
            var saves = Pal3Boot.Game.Saves;
            var caption = Pal3Boot.Game.Caption;
            bool playerHasControl = Pal3Boot.HasPlayerControl();
            var gameState = Pal3Boot.Game.Story.State.GetCurrentState();
            return new
            {
                state = sceneManager.IsLoading ? "Loading" :
                    Pal3Boot.WaitingForMenuStart && gameState != GameState.VideoPlaying ? "Title" : gameState.ToString(),
                city = info?.CityName,
                scene = info?.SceneName,
                story = Pal3Boot.Game.Story.Variables.Get(ScriptConstants.MainStoryVariableId),
                player = DescribeActor(sceneManager.IsLoading ? null : scene, actorId),
                playerHasControl,
                cameraCanRotate = playerHasControl && Pal3Boot.Game.Camera.CanRotateByUser,
                cameraYaw = Pal3Boot.CameraActor?.ActorRotation.Yaw,
                cameraPitch = Pal3Boot.CameraActor?.ActorRotation.Pitch,
                cameraVerticalFov = Pal3Boot.Game.Camera.GetFieldOfView(),
                cameraHorizontalFov = ManagedPalUnreal.Rendering.UnrealCamera.ViewportHorizontalFov(Pal3Boot.CameraLens),
                autoDialogue,
                dialogue = DialoguePresentation.Text,
                captionOpacity = caption.DisplayTexture != null ? caption.Opacity : (float?)null,
                hasLocalSceneLight = scene?.SceneLightCount > 0,
                sceneLightCount = scene?.SceneLightCount ?? 0,
                shaderLightCount = scene?.ShaderLightCount ?? 0,
                choices = DialoguePresentation.Choices,
                choicePrompt = DialoguePresentation.ChoicePrompt,
                diagnosticsVisible = Engine.Diagnostics.DebugOverlay.IsOverlayVisible,
                team = Pal3Boot.Game.Story.Team.GetActorsInTeam().Select(ActivePal3.Profile.Actors.PlayerKey).Order().ToArray(),
                scripts,
                loadingScene = sceneManager.IsLoading,
                loadingPhase = sceneManager.LoadingPhase,
                loadingProgress = sceneManager.LoadingProgress,
                sceneLoadError = sceneManager.LastLoadError,
                loadingSave = saves.IsRestoring,
                saveLoadError = saves.LastLoadError,
                simulationSeconds = GameClock.Seconds
            };
        }

        private static object DescribeActor(GameScene? scene, int actorId)
        {
            try
            {
                var entity = scene?.GetActorGameEntity(actorId);
                var movement = entity?.GetComponent<ActorMovementController>();
                var tile = movement?.GetTilePosition();
                var position = entity?.Transform.Position;
                return new
                {
                    id = actorId, tileX = tile?.X, tileY = tile?.Y,
                    x = position?.X, y = position?.Y, z = position?.Z,
                    layer = movement?.GetCurrentLayerIndex(),
                    action = entity?.GetComponent<ActorActionController>()?.GetCurrentAction()
                };
            }
            catch (Exception e)
            {
                return new { id = actorId, unavailable = e.GetBaseException().Message };
            }
        }

        private static object SampleActorPose(string? argument)
        {
            if (!int.TryParse(argument, out int actorId) || actorId < 0)
            {
                throw new ArgumentException("Use a non-negative PAL3 actor ID.");
            }

            var scene = Pal3Boot.IsGameReady ? Pal3Boot.Game.Scenes.GetCurrentScene() : null;
            var entity = scene?.GetActorGameEntity(actorId);
            var action = entity?.GetComponent<ActorActionController>();
            var position = entity?.Transform.Position;
            var forward = entity?.Transform.Forward;
            var renderers = action is VertexAnimationActorActionController && entity != null
                ? entity.GetComponentsInChildren<Engine.Renderer.StaticMeshRenderer>()
                    .Where(renderer => renderer.IsVertexAnimated).ToArray()
                : Array.Empty<Engine.Renderer.StaticMeshRenderer>();
            return new
            {
                actorId,
                action = action?.GetCurrentAction(),
                x = position?.X,
                y = position?.Y,
                z = position?.Z,
                forward = forward is { } direction ? new { direction.X, direction.Y, direction.Z } : null,
                fingerprints = renderers.Select(renderer => renderer.FingerprintMesh()).ToArray(),
                meshBackends = renderers.Select(renderer => renderer.UsesGpuMv3 ? "gpu" : "cpu").ToArray(),
                simulationSeconds = GameClock.Seconds
            };
        }
    }
}
