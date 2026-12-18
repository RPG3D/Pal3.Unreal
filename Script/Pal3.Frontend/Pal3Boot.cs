using System;
using System.Collections;
using System.Threading.Tasks;
using Engine.Core.Abstraction;
using Engine.Core.Implementation;
using GameHost.Contracts;
using Pal3.Core.Contract.Constants;
using Pal3.Core.DataReader.Nav;
using Pal3.Core.DataReader.Scn;
using Pal3.Core.DataReader.Sce;
using Pal3.Core.DataReader.Cpk;
using Pal3.Core.FileSystem;
using Pal3.Game.Settings;
using Pal3.Game.Constants;
using Pal3.Core.Command.SceCommands;
using Pal3.Game.Command.Extensions;
using Pal3.Game.Command;
using Pal3.Game.Dev;
using Pal3.Game.Data;
using Pal3.Game.GamePlay;
using Pal3.Game.GameSystems.Team;
using Pal3.Game.Scene;
using Pal3.Game.Script;
using Pal3.Game.State;
using global::Pal3.Presentation;

namespace Pal3.Game
{
    public static class Pal3Boot
    {
        private sealed class LifecycleProbeScript : TickableGameEntityScript
        {
            public int OnEnableCount, OnDisableCount, UpdateCount, LateUpdateCount;
            public bool StartCompleted;
            public bool EntityViewsMatch;

            protected override void OnEnableGameEntity()
            {
                OnEnableCount++;
                StartCoroutine(Start());
            }
            protected override void OnDisableGameEntity() => OnDisableCount++;

            private IEnumerator Start()
            {
                Debug.Log("[Pal3Boot] Start coroutine begin");
                yield return null;                       // next frame
                Debug.Log("[Pal3Boot] after yield null (frame 2)");
                yield return 0.2f;                       // float seconds
                Debug.Log("[Pal3Boot] after yield 0.2f");
                yield return Task.Delay(50);             // Task
                Debug.Log("[Pal3Boot] after Task.Delay(50)");
                yield return Nested();                   // nested IEnumerator
                Debug.Log("[Pal3Boot] after nested coroutine");
                bool waited = false;
                yield return Engine.Coroutine.CoroutineYieldInstruction.WaitUntil(() =>
                {
                    if (waited) return true;
                    waited = true;
                    return false;
                });
                StartCompleted = true;
                Debug.Log("[Pal3Boot] after predicate wait - Start coroutine done");
            }

            private static IEnumerator Nested()
            {
                yield return null;
                yield return null;
            }

            protected override void OnUpdateGameEntity(float deltaTime) => UpdateCount++;
            protected override void OnLateUpdateGameEntity(float deltaTime) => LateUpdateCount++;
        }

        private static LifecycleProbeScript? _probe;
        private static float _probeLifetime;
        private static bool _summaryLogged;
        private static Pal3Game? _game;
        internal static Pal3Game Game => _game ?? throw new InvalidOperationException("No running PAL3 game.");

        /// <summary>
        /// Drops every piece of static state left over from the previous PIE session.
        ///
        /// The UnrealSharp managed runtime is NOT reloaded between PIE runs, so the
        /// boot statics (_fullBootStarted!) and session references keep pointing at
        /// actors destroyed with the old world. Without this reset the second PIE run
        /// skips the full boot (no menu, no scene) and its first tick steps a stale
        /// cutscene coroutine -> EXCEPTION_ACCESS_VIOLATION in K2_GetActorLocation.
        /// Called from APal3Driver.BeginPlay, i.e. once per fresh session.
        /// </summary>
        public static void ResetForNewSession()
        {
            // Probe/boot flags.
            _probe = null;
            GameClock.Reset();
            _probeLifetime = 0f;
            _summaryLogged = false;
            _fullBootStarted = false;
            _sessionDataPath = null;
            CancelMount();
            _game = null;
            BootError = null;
            StoragePermissionRequired = false;
            CanSelectDataFolder = false;
            WaitingForMenuStart = false;
            IsGameReady = false;
            _camera = null;
            CameraActor = null;

            // Frame-driven state: coroutines, script registry, entity factory, renderer.
            Engine.Core.Implementation.CoroutineScheduler.ResetForNewSession();
            Engine.Core.Implementation.GameEntityScriptRuntime.ResetForNewSession();
            GameEntityFactory.ResetForNewSession();
            Engine.Renderer.StaticMeshRenderer.ResetForNewSession();

            // Clear managed presentation state from the previous PIE session.
            Engine.Diagnostics.DebugOverlay.ResetForNewSession();
            global::Pal3.Game.Dev.DialoguePresentation.Clear();
            try { UnrealSharp.SharpDemo.UPal3AudioHelper.StopAllAudio(); }
            catch (Exception) { }

            ReleaseTransientAssets();

            Debug.Log("[Pal3Boot] Session state reset (PIE restart safe)");
        }

        public static void ReleaseTransientAssets()
        {
            Pal3TransientAssets.ReleaseSession();
        }

        internal static void EndSession()
        {
            CancelMount();
            ReleaseGameComponentHost();
            _probe?.GameEntity.Destroy();
            _probe = null;
            _camera?.Destroy();
            _camera = null;
            CameraActor = null;
            GameEntityFactory.ResetForNewSession();
            CoroutineScheduler.ResetForNewSession();
            GameEntityScriptRuntime.ResetForNewSession();
        }

        private static void ReleaseGameComponentHost()
        {
            try { _game?.Dispose(); }
            finally
            {
                _game = null;
                IsGameReady = false;
            }
        }

        /// <summary>Starts the lifecycle/coroutine smoke probe. Call from the UE driver actor.</summary>
        public static void RunSmokeProbe()
        {
            if (_probe != null) return; // already running

            Debug.Log("[Pal3Boot] Smoke probe starting");
            const string probeName = "LifecycleProbe";
            var host = GameEntityFactory.Create(probeName);
            _probe = host.Attach(new LifecycleProbeScript());
            var position = new Vector3(1, 2, 3);
            _probe.Transform.Position = position;
            var parent = GameEntityFactory.Create("LifecycleProbeParent");
            host.SetParent(parent, worldPositionStays: true);
            var childActor = host.NativeObject as UnrealSharp.Engine.AActor;
            var parentActor = parent.NativeObject as UnrealSharp.Engine.AActor;
            _probe.EntityViewsMatch = ReferenceEquals(host, _probe.GameEntity)
                                   && ReferenceEquals(_probe, host.GetComponent<LifecycleProbeScript>())
                                   && host.Transform.Position == position
                                   && ReferenceEquals(host, parent.FindChild(probeName))
                                   && (childActor == null || childActor.AttachParentActor == parentActor);
            host.SetParent(null, worldPositionStays: true);
            _probe.EntityViewsMatch &= parent.FindChild(probeName) == null
                                    && (childActor == null || childActor.AttachParentActor == null);
            parent.Destroy();
            _probeLifetime = 0f;
            _summaryLogged = false;
        }

        public static Runtime.Pal3Input? InputActions => IsGameReady ? ActivePal3.Session.Input : null;


        /// <summary>Call every frame after GameEntityScriptRuntime.LateUpdate; logs the probe verdict.</summary>
        public static void TickSmokeProbe(float deltaTime)
        {
            if (_probe == null || _summaryLogged) return;

            _probeLifetime += deltaTime;

            // Allow time for the probe delays and nested coroutine to finish.
            if (_probeLifetime > 2.5f)
            {
                _summaryLogged = true;
                _probe.GameEntity.Destroy();
                bool released = _probe.GameEntity.IsNativeObjectDisposed && !_probe.IsAttached
                             && _probe.GameEntity.GetComponent<LifecycleProbeScript>() == null;
                bool ok = _probe.OnEnableCount == 1 && _probe.OnDisableCount == 1
                       && _probe.StartCompleted
                       && _probe.EntityViewsMatch
                       && released
                       && _probe.UpdateCount > 30
                       && _probe.LateUpdateCount == _probe.UpdateCount;
                Debug.Log(ok
                    ? $"[Pal3Boot] SMOKE PASS - Update x{_probe.UpdateCount}, LateUpdate x{_probe.LateUpdateCount}, shared entity state"
                    : $"[Pal3Boot] SMOKE FAIL - OnEnable:{_probe.OnEnableCount} "
                      + $"OnDisable:{_probe.OnDisableCount} Start:{_probe.StartCompleted} "
                      + $"EntityViews:{_probe.EntityViewsMatch} Released:{released} "
                      + $"Update:{_probe.UpdateCount} LateUpdate:{_probe.LateUpdateCount}");

                _probe = null;
            }
        }

        // Data folder name follows the compiled variant: PAL3 (仙剑三) vs PAL3A (仙三外传).
        private static string GameDataFolderName => ActivePal3.AppName;
        private static string AndroidDataPath => $"/sdcard/Download/{GameDataFolderName}";

        // Keep the existing PAL3 iOS bookmark, with a separate grant for PAL3A.
        public static string DataFolderStorageKey => Constants.GameConstants.IsPal3A ? GameDataFolderName : string.Empty;
        public static string DataFolderDisplayName => GameDataFolderName;
        public static string RequiredDataFile => ActivePal3.IsPal3A ? FileConstants.ScnCpkFileRelativePath : FileConstants.BaseDataCpkFileRelativePath;

        private static bool _fullBootStarted;
        private static Task<(ICpkFileSystem Files, GameSettings Settings)>? _mount;
        private static CancellationTokenSource? _mountCancellation;

        private static void CancelMount()
        {
            _mountCancellation?.Cancel();
            _mountCancellation?.Dispose();
            _mountCancellation = null;
            _mount = null;
        }
        private static string? _sessionDataPath;
        public static string? BootError { get; private set; }
        public static bool StoragePermissionRequired { get; private set; }
        public static bool CanSelectDataFolder { get; private set; }
        /// <summary>True when the desktop host can browse for the data folder.</summary>
        public static bool CanBrowseForDataFolder { get; private set; }

        private static string DesktopDataPathFile => System.IO.Path.Combine(
            UnrealSharp.SharpDemo.UProjectStorageLibrary.ResolveWritableSavedDirectory(), $"Pal3DataPath-{GameDataFolderName}.txt");

        private static string? ReadPersistedDesktopDataPath()
        {
            try
            {
                string path = System.IO.File.ReadAllText(DesktopDataPathFile).Trim();
                return path.Length > 0 && System.IO.Directory.Exists(path) ? path : null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        public static void SetDesktopDataPath(string folder)
        {
            _sessionDataPath = folder;
            GameHostServices.DataPaths?.Set(GameDataFolderName.ToLowerInvariant(), folder);
            try
            {
                System.IO.File.WriteAllText(DesktopDataPathFile, folder);
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[Pal3Boot] Failed to persist game data folder path: {ex.Message}");
            }
        }

        /// <summary>Checks the marker files the CPK initializer needs for this variant.</summary>
        public static bool HasRequiredGameData(string folder)
        {
            if (string.IsNullOrWhiteSpace(folder)) return false;
            if (!System.IO.File.Exists(System.IO.Path.Combine(folder, RequiredDataFile))) return false;
            return string.Equals(RequiredDataFile, FileConstants.BaseDataCpkFileRelativePath, StringComparison.Ordinal) ||
                   System.IO.File.Exists(System.IO.Path.Combine(folder, FileConstants.BaseDataCpkFileRelativePath));
        }

        /// <summary>The view target owned by the current UE session.</summary>
        private static GameEntity? _camera;
        public static UnrealSharp.Engine.AActor? CameraActor { get; private set; }

        /// <summary>Creates the camera before any scene uses its transform.</summary>
        private static void EnsureCameraActor()
        {
            if (CameraActor != null && UnrealSharp.CoreUObject.UObjectExtensions.IsValid(CameraActor)) return;

            _camera = GameEntityFactory.Create("Pal3Camera");
            CameraActor = _camera.Actor;
            GameEntityFactory.CameraActor = CameraActor;

            UnrealSharp.Engine.UCameraComponent camera =
                CameraActor.AddComponentByClass<UnrealSharp.Engine.UCameraComponent>(
                    false, new UnrealSharp.CoreUObject.FTransform());
            // Unity's camera is a long lens: fieldOfView = 18.15 (VERTICAL, degrees).
            // UE's UCameraComponent.FieldOfView is HORIZONTAL, so convert:
            //   h = 2*atan(tan(18.15/2) * 16/9) = 31.7 deg
            // (Verified against the Unity build via the Unity MCP probe.)
            camera.FieldOfView = 31.7f;
            Pal3SceneLighting.ConfigureCamera(camera);
            CameraActor.SetActorLocation(new UnrealSharp.CoreUObject.FVector(0, 0, 250));
            Engine.Diagnostics.DebugOverlay.Info("[camera] Pal3Camera actor created");
            UnrealSharp.Log.UnrealLogger.Log("Pal3", $"[camera] Pal3Camera actor created at {CameraActor.ActorLocation}");
        }

        private static string? ResolveDesktopDataPath(string configuredPath)
        {
            string gameId = GameDataFolderName.ToLowerInvariant();
            string?[] configured = [configuredPath, GameHostServices.DataPaths?.Get(gameId), ReadPersistedDesktopDataPath()];
            foreach (string? candidate in configured)
            {
                if (!string.IsNullOrWhiteSpace(candidate) && HasRequiredGameData(candidate.Trim())) return candidate.Trim();
            }

            string localData = System.IO.Path.Combine(UnrealSharp.SharpDemo.UProjectStorageLibrary.ResolveWritableSavedDirectory(), GameDataFolderName);
            // Preserve the existing macOS Saved directory override, including symbolic links.
            if (OperatingSystem.IsMacOS() && HasRequiredGameData(localData)) return localData;

            string? steam = SteamGameInstallations.Find(gameId, HasRequiredGameData);
            if (steam != null) return steam;

            // Keep the usual loose-data locations available when Steam is absent.
            string?[] looseData = [
                localData,
                System.IO.Path.Combine(Path.Combine(AppContext.BaseDirectory, "StreamingAssets"), GameDataFolderName),
                System.IO.Path.GetDirectoryName(Environment.CurrentDirectory),
            ];
            return looseData.FirstOrDefault(candidate => candidate != null && HasRequiredGameData(candidate));
        }

        public static void RunFullBoot()
        {
            if (_fullBootStarted) return;

            // Precedence: folder picked this session > environment > saved pick > Steam or platform default.
            string dataPath = _sessionDataPath ??
                Environment.GetEnvironmentVariable(GameDataFolderName + "_DATA_PATH") ?? string.Empty;
            string platform = UnrealSharp.Engine.UGameplayStatics.PlatformName;
            bool isAndroid = platform == "Android";
            bool isDesktop = platform is "Mac" or "Windows" or "Linux";
            CanSelectDataFolder = platform == "IOS" && string.IsNullOrWhiteSpace(dataPath);
            CanBrowseForDataFolder = isDesktop &&
                UnrealSharp.SharpDemo.UProjectStorageLibrary.SupportsDesktopFolderSelection();

            if (isDesktop)
            {
                dataPath = ResolveDesktopDataPath(dataPath) ?? string.Empty;
            }
            else if (string.IsNullOrWhiteSpace(dataPath))
            {
                dataPath = platform switch
                {
                    "Android" => AndroidDataPath,
                    "IOS" => GetIosDataPath(),
                    _ => string.Empty,
                };
            }

            StoragePermissionRequired = isAndroid && dataPath == AndroidDataPath &&
                !UnrealSharp.SharpDemo.UProjectStorageLibrary.HasSharedStorageAccess();
            if (StoragePermissionRequired)
            {
                BootError = $"读取 Download/{GameDataFolderName} 需要文件访问权限。请点击「去授权」。";
                return;
            }

            if (isAndroid && dataPath == AndroidDataPath &&
                !System.IO.File.Exists(System.IO.Path.Combine(dataPath, FileConstants.BaseDataCpkFileRelativePath)))
            {
                BootError = $"找不到 Download/{GameDataFolderName}/basedata/basedata.cpk。请放入原版游戏数据后重试。";
                return;
            }

            if (CanSelectDataFolder &&
                (!System.IO.File.Exists(System.IO.Path.Combine(dataPath, FileConstants.BaseDataCpkFileRelativePath)) ||
                 !System.IO.File.Exists(System.IO.Path.Combine(dataPath, RequiredDataFile))))
            {
                BootError = $"请在启动器的「数据文件夹」中选择共享文件夹（其中应有 {GameDataFolderName} 子文件夹），或将数据放到 Documents/{GameDataFolderName} 后重试。";
                return;
            }

            if (isDesktop && string.IsNullOrEmpty(dataPath))
            {
                BootError = $"未找到原版 {GameDataFolderName} 数据。请选择包含 {RequiredDataFile} 的游戏目录。";
                return;
            }

            _fullBootStarted = true;
            BootError = null;

            Debug.Log($"[Pal3Boot] Full boot starting, game data folder: {dataPath}");

            // PAL3 data files use GBK/Big5 text encodings (codepages 936/950), which
            // are not available in the default .NET encoding provider on this host.
            System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);

            EnsureCameraActor();

            // Resolve platform paths on the game thread. A worker only sees this attempt's
            // immutable inputs, so an old mount cannot activate the next game or PIE world.
            string[] candidates = GetGameDataSearchLocations(new GameSettings(dataPath)).ToArray();
            var profile = ActivePal3.Profile;
            CancelMount();
            _mountCancellation = new();
            var token = _mountCancellation.Token;
            _mount = Task.Run(() => MountData(candidates, profile, token), token);
        }

        private static (ICpkFileSystem, GameSettings) MountData(string[] candidates, Core.Pal3Profile profile, CancellationToken token)
        {
            var crc = new Crc32Hash();
            crc.Init();
            List<string> paths = [FileConstants.BaseDataCpkFileRelativePath, FileConstants.MusicCpkFileRelativePath];
            foreach (string name in profile.Files.SceneCpkFileNames)
                paths.Add(FileConstants.GetSceneCpkFileRelativePath(name));
            if (profile.IsPal3A)
            {
                paths.Add(FileConstants.ScnCpkFileRelativePath);
                paths.Add(FileConstants.SceCpkFileRelativePath);
            }

            Exception? firstFailure = null;
            foreach (string path in candidates)
            {
                try
                {
                    var settings = new GameSettings(path);
                    int codepage = settings.Language == Language.SimplifiedChinese ? 936 : 950;
                    var files = new CpkFileSystem(path, crc, codepage);
                    foreach (string archive in paths)
                    {
                        token.ThrowIfCancellationRequested();
                        files.Mount(archive, codepage);
                    }
                    return (files, settings);
                }
                catch (Exception error) when (error is not OperationCanceledException) { firstFailure ??= error; }
            }
            throw firstFailure ?? new DirectoryNotFoundException("找不到原版游戏数据目录。");
        }

        internal static void PollMount()
        {
            if (_mount is not { IsCompleted: true } mount) return;
            _mount = null;
            _mountCancellation?.Dispose();
            _mountCancellation = null;
            try
            {
                var (files, settings) = mount.GetAwaiter().GetResult();
                ActivateGame(files, settings);
            }
            catch (Exception error)
            {
                ReportDataLoadFailure(error switch
                {
                    DirectoryNotFoundException => $"找不到原版游戏数据目录：{error.Message}",
                    FileNotFoundException => $"找不到游戏数据文件：{error.Message}",
                    _ => $"游戏数据加载失败：{error.Message}"
                });
            }
        }

        private static string GetIosDataPath()
        {
            // The shared data folder granted in Files holds every game. The
            // single-game grant and the Documents relay copy remain fallbacks.
            string? shared = SharedDataFolder.FindGameFolder(GameDataFolderName);
            if (shared != null && HasRequiredGameData(shared)) return shared;

            string selected = UnrealSharp.SharpDemo.UProjectStorageLibrary.ResolveAuthorizedFolder(DataFolderStorageKey);
            if (!string.IsNullOrEmpty(selected) &&
                System.IO.File.Exists(System.IO.Path.Combine(selected, RequiredDataFile)))
            {
                return selected;
            }

            return GetIosSandboxDataPath();
        }

        private static string GetIosSandboxDataPath() =>
            System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), GameDataFolderName);

        internal static IEnumerable<string> GetGameDataSearchLocations(Settings.GameSettings settings)
        {
            var locations = settings.GetGameDataFolderSearchLocations();
            if (!CanSelectDataFolder) return locations;

            string sandbox = GetIosSandboxDataPath();
            if (!System.IO.File.Exists(System.IO.Path.Combine(sandbox, RequiredDataFile)))
                return locations;

            // Keep the authorized folder first so an incomplete set of CPKs
            // can fall back to the sandbox before the generic search paths.
            string sandboxKey = System.IO.Path.TrimEndingDirectorySeparator(sandbox);
            bool IsSandbox(string path) => string.Equals(
                System.IO.Path.TrimEndingDirectorySeparator(path), sandboxKey, StringComparison.Ordinal);

            var candidates = new List<string>(locations);
            candidates.RemoveAll(IsSandbox);
            string preferred = settings.GameDataFolderPath;
            int fallbackIndex = !string.IsNullOrEmpty(preferred) && !IsSandbox(preferred) ? 1 : 0;
            candidates.Insert(fallbackIndex, sandbox);
            return candidates;
        }

        private static void ReportDataLoadFailure(string message)
        {
            BootError = message;
            _fullBootStarted = false;
            Debug.LogWarning($"[Pal3Boot] {message}");
        }

        private static void ActivateGame(ICpkFileSystem files, GameSettings settings)
        {
            if (_game != null) throw new InvalidOperationException("PAL3 is already active.");
            if (_camera == null || _camera.IsNativeObjectDisposed) throw new InvalidOperationException("PAL3 camera is unavailable.");
            _game = new Pal3Game();
            try
            {
                _game.Initialize(_camera, files, settings);
            }
            catch (Exception error)
            {
                ReleaseGameComponentHost();
                ReportDataLoadFailure($"Failed to initialize {ActivePal3.AppName}: {error.Message}");
                Debug.LogError(error.ToString());
                return;
            }

            IsGameReady = true;

            bool autostart = Environment.GetEnvironmentVariable("PAL3_AUTOSTART") == "1" ||
                UnrealSharp.Engine.SystemLibrary.ParseParam(UnrealSharp.Engine.SystemLibrary.CommandLine, "PAL3Autostart");
            if (autostart && StartNewGameNow())
            {
                AutoDialogueEnabled = true;
                return;
            }

            // APal3Driver presents the JSON UMG start menu when boot is ready.
            WaitingForMenuStart = true;
        }

        /// <summary>Set while the minimal start menu is waiting for input.</summary>
        public static bool WaitingForMenuStart { get; private set; }
        public static bool IsGameReady { get; private set; }
        public static bool AutoDialogueEnabled
        {
            get => IsGameReady && ActivePal3.Session.Story?.Dialogue.AutoAdvance == true;
            set { if (IsGameReady && ActivePal3.Session.Story is { } story) story.Dialogue.AutoAdvance = value; }
        }

        public static bool HasPlayerControl() =>
            IsGameReady && !WaitingForMenuStart && ActivePal3.Session.Story?.CanControl == true;

        /// <summary>
        /// Start with ResetGameStateCommand
        /// first (clears LastKnownPosition etc. so the camera doesn't keep following the
        /// (77,77,77) parking spot), then main story var reset, init script, team actor,
        /// Cutscene state.
        /// </summary>
        public static bool StartNewGameNow()
        {
            try
            {
                // Stop the title orbit before the opening scene takes control.
                Game.Title.Leave();

                // Kill any in-flight init-view camera animation (CameraOrbitHorizontal
                // runs 20 s and would otherwise land its final write mid-cutscene).
                Game.Story.Execute(new CameraFollowPlayerCommand(0));

                bool ok = ActivePal3.Session.Story!.StartNewGame();
                return ok;
            }
            catch (Exception e)
            {
                Debug.LogError("[Pal3Boot] start failed: " + e);
                return false;
            }
        }

        public static void StartFromMenu()
        {
            if (!StartNewGameNow())
            {
                throw new InvalidOperationException("无法启动开场剧情，请查看 PAL3 日志。");
            }
            WaitingForMenuStart = false;
        }

        public static void StartFromCheckpoint(string name)
        {
            ActivePal3.Session.Story!.StartCheckpoint(name,
                scene => CheckSceneResources(scene.SceneCityName, scene.SceneName),
                () =>
                {
                    Game.Title.Leave();
                    Game.Saves.IsAutoSaveEnabled = false;
                    Game.Story.Execute(new CameraFollowPlayerCommand(0));
                });
            WaitingForMenuStart = false;
        }

        public static void SwitchScene(string city, string scene)
        {
            var resources = Game.Resources;
            var description = resources.GetGameResourceFile<ScnFile>(ActivePal3.Profile.Files.GetScnFileVirtualPath(city, scene), useCache: false);
            var nav = resources.GetGameResourceFile<NavFile>(
                ActivePal3.Profile.Files.GetNavFileVirtualPath(description.SceneInfo.CityName, description.SceneInfo.Model), useCache: false);
            var spawn = DebugSceneSpawn.Find(description, nav);
            SwitchScene(city, scene, spawn.X, spawn.Y, spawn.Layer);
        }

        public static void SwitchScene(string city, string scene, int tileX, int tileY) =>
            SwitchScene(city, scene, tileX, tileY, 0);

        private static void SwitchScene(string city, string scene, int tileX, int tileY, int layer)
        {
            CheckSceneResources(city, scene);
            var game = Game.Story;
            if (WaitingForMenuStart)
            {
                Game.Title.Leave();
                game.Execute(new CameraFollowPlayerCommand(0));
                game.Execute(new ResetGameStateCommand());
                Game.Story.Team.AddActor(0);
            }
            game.Execute(new PlayerEnableInputCommand(0));
            ActivePal3.Session.Story!.RunSceneCommands(
            [
                new SceneLoadCommand(city, scene),
                new ActorActivateCommand(-1, 1),
                new ActorSetNavLayerCommand(-1, layer),
                new ActorSetTilePositionCommand(-1, tileX, tileY),
                new ActorEnablePlayerControlCommand(-1),
                new CameraFollowPlayerCommand(1),
                new CameraFadeInCommand(),
                new PlayerEnableInputCommand(1)
            ]);
            WaitingForMenuStart = false;
        }

        public static void LoadFromSlot(int slot)
        {
            var saves = Game.Saves;
            string data = saves.LoadFromSaveSlot(slot)
                ?? throw new InvalidOperationException($"存档 {slot} 为空。");
            saves.Restore(data, () =>
            {
                Game.Title.Leave();
                Game.Story.Execute(new CameraFollowPlayerCommand(0));
                WaitingForMenuStart = false;
            });
        }

        internal static void ReturnToSaveMenu() => WaitingForMenuStart = true;

        public static void SaveToSlot(int slot)
        {
            if (slot is < 1 or > SaveManager.ManualSlotCount)
                throw new ArgumentOutOfRangeException(nameof(slot));
            if (ActivePal3.Session.Story?.CanSave != true)
            {
                throw new InvalidOperationException("只能在可操作状态存档。");
            }
            var saves = Game.Saves;
            var commands = saves.ConvertCurrentGameStateToCommands(SaveLevel.Full)
                ?? throw new InvalidOperationException("当前没有可存档的 PAL3 场景。");
            if (!saves.SaveGameStateToSlot(slot, commands))
                throw new System.IO.IOException($"写入存档 {slot} 失败。");
        }

        internal static void CheckSceneResources(string city, string scene)
        {
            var resources = Game.Resources;
            var description = resources.GetGameResourceFile<ScnFile>(ActivePal3.Profile.Files.GetScnFileVirtualPath(city, scene));
            string modelPath = resources.GetSceneModelPrefix(description.SceneInfo, out _) + ".pol";
            if (!resources.FileExists(modelPath))
                throw new System.IO.FileNotFoundException($"场景模型缺失 · {modelPath}");
            resources.GetGameResourceFile<SceFile>(ActivePal3.Profile.Files.GetSceneSceFileVirtualPath(city));
        }
    }
}
