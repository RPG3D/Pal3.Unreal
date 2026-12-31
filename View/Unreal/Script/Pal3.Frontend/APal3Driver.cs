// One UE driver pumps loading, coroutines, story, attached scripts and presentation in order.
using System;
using UnrealSharp;
using UnrealSharp.Attributes;
using UnrealSharp.CoreUObject;
using UnrealSharp.Engine;
using Engine.Core.Abstraction;
using Engine.Core.Implementation;
using Engine.Extensions;
using Pal3.Game;
using Pal3.Game.Camera;
using Pal3.Game.State;
using UnrealSharp.InputCore;

namespace ManagedPalUnreal
{
    [UClass]
    public partial class APal3Driver : AActor
    {

        /// <summary>Set by the menu's "back to game list" action; the host then stops this session.</summary>
        internal bool ReturnToLauncherRequested { get; private set; }

        private bool _capturePaused;

        public APal3Driver()
        {
            _startMenu = new(_touchStick, RequestReturnToLauncher);
            _automation = new(_touchStick);
            // AActor ticks by default (CanEverTick/StartWithTickEnabled) - nothing to enable.
        }

        private void RequestReturnToLauncher() => ReturnToLauncherRequested = true;

        private bool CanFreeze()
        {
            if (!Pal3Boot.IsGameReady || Pal3Boot.WaitingForMenuStart || _startMenu.IsOpen) return false;
            Pal3Game game = Pal3Boot.Game;
            if (game.Scenes.IsLoading || game.Story.CurrentScene == null || game.Map.IsVisible()) return false;
            return game.Story.State.GetCurrentState() != GameState.VideoPlaying;
        }

        // P toggles a debug capture freeze (RenderDoc/screenshots); Esc/Tab still
        // open the normal menus. Match APal5Driver's SetGamePaused semantics.
        private void SetCapturePause(bool freeze)
        {
            bool paused = UGameplayStatics.IsGamePaused();
            if (!paused) _capturePaused = false;
            if (freeze == _capturePaused) return;
            if (freeze && (paused || !CanFreeze())) return;
            if (!UGameplayStatics.SetGamePaused(freeze)) return;
            _capturePaused = freeze;
            UnrealSharp.Log.UnrealLogger.Log("Pal3", freeze ? "[debug] freeze=1" : "[debug] freeze=0");
        }

        public override void BeginPlay()
        {
            base.BeginPlay();
            // Keep the capture hotkey available when the world clock is stopped.
            TickableWhenPaused = true;

            // Fresh PIE session: the managed runtime survives world teardown, so drop
            // every static left over from the previous run BEFORE touching anything.
            // Skipping this made the 2nd PIE run show the old dialogue line, skip the
            // full boot (static _fullBootStarted) and then crash on a stale coroutine.
            Pal3Boot.ResetForNewSession();
            Pal3StartMenu.ResetStatics();
            JsonUiDemo.Hide();

            GameEntityFactory.RegisterWorldContext(this);

            // Managed-side monitoring: crash hooks + hang watchdog. UE covers the
            // native half (CrashReportClient / Saved/Crashes); Mono has no equivalent.
            Engine.Diagnostics.DebugOverlay.Install();
            Engine.Diagnostics.DebugOverlay.Info("[boot] driver BeginPlay");
            Engine.Diagnostics.ManagedDiagnostics.Install();
            Engine.Diagnostics.ManagedDiagnostics.StartWatchdog();

            // Diagnostics: with PAL3_DEBUG_CUBE=1 drop a huge checker cube at a known
            // spot. Distinguishes "camera sees nothing" from "procedural meshes missing".
            if (Environment.GetEnvironmentVariable("PAL3_DEBUG_CUBE") == "1")
            {
                UnrealSharp.Engine.UStaticMesh? cube = UnrealSharp.CoreUObject.UObject.StaticLoadObject<UnrealSharp.Engine.UStaticMesh>(
                    "/Engine/BasicShapes/Cube.Cube");
                UnrealSharp.Engine.UStaticMeshComponent smc =
                    AddComponentByClass<UnrealSharp.Engine.UStaticMeshComponent>(false, new UnrealSharp.CoreUObject.FTransform());
                smc.SetStaticMesh(cube);
                smc.RelativeScale3D = new UnrealSharp.CoreUObject.FVector(30, 30, 30);
                SetActorLocation(new UnrealSharp.CoreUObject.FVector(0, 0, 300));
                UnrealSharp.Log.UnrealLogger.Log("Pal3", cube != null ? "[DebugCube] spawned 30x cube" : "[DebugCube] cube asset missing");
            }
            global::Pal3.Presentation.Debug.Log("[APal3Driver] BeginPlay - starting managed runtime smoke probe");
            Pal3Boot.RunSmokeProbe();
            Pal3Boot.RunFullBoot();
            _automation.Start();
        }

        private bool _cameraBound;
        private bool _cameraWarned;

        /// <summary>
        /// Points the UE view at the actor the ported CameraManager drives (created by
        /// Pal3Boot) and hides the leftover demo pawn. Idempotent, called from the
        /// heartbeat until it succeeds.
        /// </summary>
        private void EnsurePal3Camera(UnrealSharp.Engine.APawn? pawn)
        {
            if (_cameraBound) return;

            UnrealSharp.Engine.AActor? cameraActor = Pal3Boot.CameraActor;
            UnrealSharp.Engine.APlayerController? pc =
                UnrealSharp.Engine.UGameplayStatics.GetPlayerController(0);

            if (cameraActor == null || pc == null)
            {
                if (!_cameraWarned)
                {
                    _cameraWarned = true;
                    UnrealSharp.Log.UnrealLogger.LogWarning("Pal3",
                        $"[camera] waiting: actor={(cameraActor == null ? "null" : "ok")} pc={(pc == null ? "null" : "ok")}");
                }
                return;
            }

            if (pawn != null)
            {
                pawn.ActorHiddenInGame = true;
            }

            pc.SetViewTargetWithBlend(cameraActor, 0.0f);
            _cameraBound = true;
            UnrealSharp.Log.UnrealLogger.Log("Pal3",
                $"[camera] view target -> Pal3Camera at {cameraActor.ActorLocation}");
        }

        private float _heartbeat;

        public override void Tick(float deltaTime)
        {
            base.Tick(deltaTime);
            _touchButtons.AdvanceAnimations(deltaTime);

            var pc = UGameplayStatics.GetPlayerController(0);
            if (_capturePaused && !UGameplayStatics.IsGamePaused()) _capturePaused = false;
            if (pc?.WasInputKeyJustPressed(Keys.P) == true && (_capturePaused || CanFreeze()))
            {
                SetCapturePause(!_capturePaused);
                return;
            }
            if (_capturePaused || UGameplayStatics.IsGamePaused()) return;

            bool menuHasInput = true;
            if (pc != null && !_bootRecovery.Tick(pc, deltaTime))
            {
                string touchClick = _touchButtons.ConsumeClick();
                bool startMenuHasInput = _startMenu.Tick(pc, touchClick == Pal3TouchButtons.Menu);
                menuHasInput = _worldMap.Tick(pc) || startMenuHasInput ||
                    Pal3.Game.Dev.DialoguePresentation.Choices.Count > 0;
                _touchButtons.Tick(menuHasInput);
                PollInput(pc, menuHasInput, touchClick);
            }

            string jsonClick = JsonUiDemo.PollClick();
            if (!string.IsNullOrEmpty(jsonClick))
            {
                Engine.Diagnostics.DebugOverlay.Info("[JsonUi] clicked: " + jsonClick);
            }

            Engine.Diagnostics.ManagedDiagnostics.Heartbeat();
            Pal3Boot.PollMount();
            GameEntityScriptRuntime.BeginFrame(deltaTime);
            if (Pal3Boot.IsGameReady)
            {
                Pal3Boot.Game.Story.Dialogue.Paused = _startMenu.IsOpen;
                try { Pal3Boot.Game.Tick(deltaTime); }
                catch (Exception error) { Pal3.Presentation.Debug.LogError($"PAL3 game update: {error}"); }
            }
            GameEntityScriptRuntime.Update(deltaTime);
            if (Pal3Boot.IsGameReady)
            {
                try { Pal3Boot.Game.LateTick(deltaTime); }
                catch (Exception error) { Pal3.Presentation.Debug.LogError($"PAL3 late update: {error}"); }
            }
            GameEntityScriptRuntime.LateUpdate(deltaTime);
            Pal3.Game.Data.Pal3TransientAssets.Tick();
            UnrealSharp.PalUnreal.UPal3AudioHelper.TickAudio();
            Pal3Boot.TickSmokeProbe(deltaTime);
            _automation.Poll(CloseStartMenu);
            if (pc != null)
            {
                if (Pal3Boot.IsGameReady)
                    Pal3Boot.Game.Information.Tick(deltaTime, menuHasInput || Pal3Boot.WaitingForMenuStart ||
                        Pal3Boot.Game.Scenes.IsLoading || Pal3Boot.Game.Story.State.GetCurrentState() == GameState.VideoPlaying);
                _hud.Tick(deltaTime);
                _interactionHint.Tick(pc, deltaTime, menuHasInput || Pal3.Game.Dev.DialoguePresentation.Choices.Count > 0);
                _dialogueChoices.Tick(pc);
            }

            // Runtime probe: proves the ported simulation is actually progressing
            // (entities spawned, scripts/coroutines alive) without any rendering.
            _heartbeat += deltaTime;
            if (_heartbeat >= 2f)
            {
                _heartbeat = 0f;
                UnrealSharp.Engine.APawn? pawn = UnrealSharp.Engine.UGameplayStatics.GetPlayerPawn(0);
                EnsurePal3Camera(pawn);
                string camInfo = "";
                if (Pal3Boot.CameraActor is { } cam && UnrealSharp.CoreUObject.UObjectExtensions.IsValid(cam))
                {
                    var fwd = cam.ActorForwardVector;
                    double cx = (Engine.Renderer.StaticMeshRenderer.MinX + Engine.Renderer.StaticMeshRenderer.MaxX) * 0.5;
                    double cy = (Engine.Renderer.StaticMeshRenderer.MinY + Engine.Renderer.StaticMeshRenderer.MaxY) * 0.5;
                    double cz = (Engine.Renderer.StaticMeshRenderer.MinZ + Engine.Renderer.StaticMeshRenderer.MaxZ) * 0.5;
                    var p = cam.ActorLocation;
                    double dx = cx - p.X, dy = cy - p.Y, dz = cz - p.Z;
                    double len = System.Math.Sqrt(dx * dx + dy * dy + dz * dz);
                    double dot = len > 0 ? (fwd.X * dx + fwd.Y * dy + fwd.Z * dz) / len : 0;
                    var r = cam.ActorRotation;
                    camInfo = $" cam=({p.X:F0},{p.Y:F0},{p.Z:F0}) fwd=({fwd.X:F2},{fwd.Y:F2},{fwd.Z:F2})"
                            + $" rot=(P{r.Pitch:F0},Y{r.Yaw:F0},R{r.Roll:F0}) towardCenter={dot:F2}";
                }

                string pawnInfo = pawn != null
                    ? $"pawn=({pawn.ActorLocation.X:F0},{pawn.ActorLocation.Y:F0},{pawn.ActorLocation.Z:F0})"
                    : "pawn=NULL";

                // Safety net: the level's collision may not catch the pawn on the first
                // frames (or the spawn point is inside geometry). Keep it in the scene
                // bounds so the camera never falls out of the world.
                if (pawn != null && Engine.Renderer.StaticMeshRenderer.UploadCount > 0
                    && pawn.ActorLocation.Z < Engine.Renderer.StaticMeshRenderer.MinZ - 500)
                {
                    double cx = (Engine.Renderer.StaticMeshRenderer.MinX + Engine.Renderer.StaticMeshRenderer.MaxX) * 0.5;
                    double cy = (Engine.Renderer.StaticMeshRenderer.MinY + Engine.Renderer.StaticMeshRenderer.MaxY) * 0.5;
                    double cz = Engine.Renderer.StaticMeshRenderer.MaxZ + 200;
                    pawn.SetActorLocation(new UnrealSharp.CoreUObject.FVector(cx, cy, cz));
                    UnrealSharp.Log.UnrealLogger.Log("Pal3", $"[Pal3Driver] pawn respawned into scene at ({cx:F0},{cy:F0},{cz:F0})");
                }
                UnrealSharp.PalUnreal.UPal3AudioHelper.GetAudioStats(out int decodedAudio, out int failedAudio,
                    out int activeAudio, out long activePcmBytes);
                UnrealSharp.Log.UnrealLogger.Log("Pal3",
                    $"[Pal3Driver] actors={GameEntityFactory.CreatedCount}"
                    + $" scripts={GameEntityScriptRuntime.ActiveScriptCount}"
                    + $" coroutines={Engine.Core.Implementation.CoroutineScheduler.ActiveCount}"
                    + $" meshes={Engine.Renderer.StaticMeshRenderer.UploadCount}"
                    + $" rcalls={Engine.Renderer.StaticMeshRenderer.RenderCalls}"
                    + $" tex={Engine.Diagnostics.DebugOverlay.AssetStats}"
                    + $" ddsBC={Pal3.Game.Data.Pal3Texture.CompressedUploads} ddsRGBA={Pal3.Game.Data.Pal3Texture.DecodedUploads}"
                    + $" audio=decoded={decodedAudio} failed={failedAudio} active={activeAudio} pcmBytes={activePcmBytes}"
                    + $" mstat={Pal3.Game.Rendering.Material.Pal3Surface.SetTextureCalls}/{Pal3.Game.Rendering.Material.Pal3Surface.BindFailures}"
                    + $" reupl={Engine.Renderer.StaticMeshRenderer.ReuploadCount}"
                    + $" verts={Engine.Renderer.StaticMeshRenderer.TotalVertices}"
                    + $" tris={Engine.Renderer.StaticMeshRenderer.TotalTriangles}"
                    + " " + pawnInfo
                    + $" bounds=({Engine.Renderer.StaticMeshRenderer.MinX:F0},{Engine.Renderer.StaticMeshRenderer.MinY:F0},{Engine.Renderer.StaticMeshRenderer.MinZ:F0})"
                    + $"..({Engine.Renderer.StaticMeshRenderer.MaxX:F0},{Engine.Renderer.StaticMeshRenderer.MaxY:F0},{Engine.Renderer.StaticMeshRenderer.MaxZ:F0})"
                    + camInfo
                    + ActorPositionsInfo()
                    + $" t={Pal3.Presentation.GameClock.Seconds:F1}s");
            }
        }

        private readonly PalTouchStick _touchStick = new();
        private readonly Pal3TouchButtons _touchButtons = new();
        private readonly Pal3BootRecovery _bootRecovery = new();
        private readonly Pal3InteractionHint _interactionHint = new();
        private readonly Pal3StartMenu _startMenu;
        private readonly Pal3Automation _automation;
        private readonly Pal3Hud _hud = new();
        private readonly Pal3DialogueChoices _dialogueChoices = new();
        private readonly Pal3WorldMapMenu _worldMap = new();

        [UFunction(FunctionFlags.BlueprintCallable)]
        public string ExecutePal3Command(string command, string argument)
        {
            if (string.Equals(command, "quit", StringComparison.OrdinalIgnoreCase))
            {
                RequestReturnToLauncher();
                return "{\"ok\":true}";
            }
            // Dev/automation only: re-render the start menu (the button handlers do the
            // same Show() call), so UI refresh paths can be verified without synthetic
            // input, which Slate drops in automation environments.
            if (string.Equals(command, "refresh-menu", StringComparison.OrdinalIgnoreCase))
            {
                _startMenu.Refresh();
                return "{\"ok\":true}";
            }

            if (string.Equals(command, "menu", StringComparison.OrdinalIgnoreCase))
                return _startMenu.MenuAction(argument.ToLowerInvariant())
                    ? "{\"ok\":true}" : "{\"ok\":false,\"error\":\"Unavailable menu action\"}";

            return _automation.ExecuteRemote(command, argument, CloseStartMenu);
        }

        private void CloseStartMenu()
        {
            var pc = UGameplayStatics.GetPlayerController(0);
            if (pc != null) _startMenu.Close(pc);
        }

        public override void EndPlay(EEndPlayReason endPlayReason)
        {
            if (_capturePaused) SetCapturePause(false);
            Engine.Diagnostics.ManagedDiagnostics.StopWatchdog();
            _automation.Stop();
            UnrealSharp.PalUnreal.UPal3AudioHelper.StopAllAudio();
            _dialogueChoices.Dispose();
            _worldMap.Dispose();
            _touchStick.Dispose();
            _touchButtons.Dispose();
            _interactionHint.Dispose();
            _hud.Dispose();
            _startMenu.RemoveWidget();
            _bootRecovery.Dispose();
            JsonUiDemo.Hide();
            Pal3Boot.EndSession();
            Pal3Boot.ReleaseTransientAssets();
            base.EndPlay(endPlayReason);
        }

        private void PollInput(APlayerController pc, bool menuHasInput, string touchClick)
        {
            bool gameplayEnabled = !menuHasInput && Pal3Boot.HasPlayerControl();
            bool cameraEnabled = gameplayEnabled && Pal3Boot.Game.Camera.CanRotateByUser;
            var touch = _touchStick.Tick(pc, gameplayEnabled, cameraEnabled);
            bool dialogueTap = _hud.ConsumeDialogueTap();
            var actions = Pal3Boot.InputActions;
            if (actions == null) return;

            if (gameplayEnabled && (pc.WasInputKeyJustPressed(Keys.M) ||
                pc.WasInputKeyJustPressed(Keys.Gamepad_Special_Right)))
            {
                actions.RequestWorldMap();
                gameplayEnabled = Pal3Boot.HasPlayerControl();
                cameraEnabled &= gameplayEnabled;
            }
            float cameraX = _automation.GetCameraAxis(cameraEnabled);
            float scroll = 0f;
            if (cameraEnabled)
            {
                float keyboardX = (pc.IsInputKeyDown(Keys.R) ? 1f : 0f) - (pc.IsInputKeyDown(Keys.Q) ? 1f : 0f);
                if (keyboardX != 0f) cameraX = keyboardX;
                else if (cameraX == 0f)
                    cameraX = touch.CameraX != 0f ? touch.CameraX : pc.GetInputAnalogKeyState(Keys.Gamepad_RightX);
                scroll = MathF.Sign(pc.GetInputAnalogKeyState(Keys.MouseWheelAxis));
            }
            const float cameraDeadZone = 0.25f;
            float cameraStrength = Math.Clamp((MathF.Abs(cameraX) - cameraDeadZone) / (1f - cameraDeadZone), 0f, 1f);
            float cameraAxis = MathF.CopySign(cameraStrength, cameraX);
            actions.SetCamera(cameraAxis, scroll);

            if (!menuHasInput && Pal3Boot.IsGameReady &&
                Pal3Boot.Game.Story.State.GetCurrentState() == GameState.VideoPlaying)
            {
                if (touchClick == Pal3TouchButtons.Continue || pc.WasInputKeyJustPressed(Keys.Escape) ||
                    pc.WasInputKeyJustPressed(Keys.SpaceBar) || pc.WasInputKeyJustPressed(Keys.Enter))
                    actions.RequestVideoSkip();
            }
            else if (!menuHasInput)
            {
                if (dialogueTap || touchClick == Pal3TouchButtons.Continue ||
                    pc.WasInputKeyJustPressed(UnrealSharp.InputCore.Keys.SpaceBar) ||
                    pc.WasInputKeyJustPressed(UnrealSharp.InputCore.Keys.Enter))
                {
                    actions.RequestContinue();
                }

                if ((touchClick == Pal3TouchButtons.Interact && gameplayEnabled) ||
                    pc.WasInputKeyJustPressed(UnrealSharp.InputCore.Keys.E))
                {
                    actions.RequestInteraction();
                }

            }

            float x = 0f, y = 0f;
            if (gameplayEnabled)
            {
                if (pc.IsInputKeyDown(UnrealSharp.InputCore.Keys.W) ||
                    pc.IsInputKeyDown(UnrealSharp.InputCore.Keys.Up)) y += 1f;
                if (pc.IsInputKeyDown(UnrealSharp.InputCore.Keys.S) ||
                    pc.IsInputKeyDown(UnrealSharp.InputCore.Keys.Down)) y -= 1f;
                if (pc.IsInputKeyDown(UnrealSharp.InputCore.Keys.D) ||
                    pc.IsInputKeyDown(UnrealSharp.InputCore.Keys.Right)) x += 1f;
                if (pc.IsInputKeyDown(UnrealSharp.InputCore.Keys.A) ||
                    pc.IsInputKeyDown(UnrealSharp.InputCore.Keys.Left)) x -= 1f;
            }

            // RC schedules a Game command, then supplies its vector to the same
            // session input used by keyboard and touch.
            var scheduled = _automation.ReadMovement(gameplayEnabled && Pal3Boot.HasPlayerControl());
            var movement = scheduled.Direction != System.Numerics.Vector2.Zero ? scheduled.Direction :
                x != 0f || y != 0f ? new System.Numerics.Vector2(x, y) : touch.Movement;
            actions.SetMovement(movement,
                !scheduled.PathTookOver && Pal3Boot.HasPlayerControl());
        }

        // RC actor dumps can't see factory-spawned actors (TActorIterator from the
        // HTTP thread only sees level-placed actors), so verify script placements
        // (景天 tile (6,7) / 雪见 tile (16,12)) straight from the managed scene.
        private static string ActorPositionsInfo()
        {
            try
            {
                Pal3.Game.Scene.SceneManager? sceneManager =
                    Pal3Boot.Game.Scenes;
                Pal3.Game.Scene.GameScene? scene = sceneManager.GetCurrentScene();
                if (scene == null) return " actors=<no-scene>";

                string Describe(int actorId, string label)
                {
                    try
                    {
                        var entity = scene.GetActorGameEntity(actorId);
                        if (entity.IsNullOrDisposed()) return $" {label}=<none>";
                        var pos = entity.Transform.Position;
                        var ue = Engine.Core.Implementation.SceneCoordinates.ToUePosition(pos);
                        string native = "";
                        if (entity.NativeObject is UnrealSharp.Engine.AActor actor)
                        {
                            var loc = actor.ActorLocation;
                            native = $" nat=({loc.X:F0},{loc.Y:F0},{loc.Z:F0}) hid={(actor.ActorHiddenInGame ? 1 : 0)}";
                        }
                        return $" {label}=({pos.X:F1},{pos.Y:F1},{pos.Z:F1}|ue{ue.X:F0},{ue.Y:F0},{ue.Z:F0}){native}";
                    }
                    catch (Exception)
                    {
                        return $" {label}=<inactive>";
                    }
                }

                // UE child actors of an entity (mesh sections are separate child actors);
                // (hid) marks ActorHiddenInGame — quickly answers "is the model there
                // but invisible?" vs "no mesh at all".
                string DescribeChildren(int actorId)
                {
                    try
                    {
                        var entity = scene.GetActorGameEntity(actorId);
                        if (entity?.NativeObject is not UnrealSharp.Engine.AActor actor) return " kids=?";
                        var sb = new System.Text.StringBuilder(" kids=[");
                        int n = 0;
                        foreach (UnrealSharp.Engine.AActor child in actor.Children)
                        {
                            if (n++ >= 8) { sb.Append("..."); break; }
                            sb.Append(child.Name.ToString());
                            if (child.ActorHiddenInGame) sb.Append("(hid)");
                            sb.Append(';');
                        }
                        return sb.Append(']').ToString();
                    }
                    catch (Exception e)
                    {
                        return " kidsErr=" + e.GetType().Name;
                    }
                }

                // PAL3 actor ids: the cutscene drives actor 11 (景天); 5/12/13 are the
                // scene NPCs. Debug labels stay id-based (the old 0/1 labels were wrong).
                return Describe(11, "a11") + DescribeChildren(11)
                     + Describe(1, "a1") + Describe(12, "a12") + Describe(13, "a13")
                     + Describe(5, "a5") + Describe(0, "a0");
            }
            catch (Exception e)
            {
                return $" actorPosErr={e.GetType().Name}";
            }
        }
    }
}
