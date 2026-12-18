using GameHost.Contracts;
using Pal5.Core.Archive;
using Pal5.Core.Game;
using UnrealSharp;
using UnrealSharp.CoreUObject;
using UnrealSharp.Engine;

namespace ManagedSharpDemo;

/// <summary>UE-facing PAL5 session: spawns the managed driver actor.</summary>
public sealed class Pal5GameModule() : Pal5Module(Pal5Profile.Original);
public sealed class Pal5QGameModule() : Pal5Module(Pal5Profile.Prequel);

public abstract class Pal5Module(Pal5Profile profile) : IGameModule
{
    public string GameId => profile.GameId;

    public IGameSession CreateSession() => new Pal5Session(profile);

    private sealed class TracedVfs(string root) : Pal5Vfs(root)
    {
        private readonly int _gameThread = Environment.CurrentManagedThreadId;

        protected override string ResolveCaseInsensitive(string relative, string direct)
        {
            // Texture indexing and animation preparation also use the VFS.
            // UnrealSharp CPU scopes must stay on the game thread.
            if (Environment.CurrentManagedThreadId != _gameThread)
                return base.ResolveCaseInsensitive(relative, direct);

            using var trace = Profiler.TraceScope("Pal5.Vfs.ResolveFallback");
            return base.ResolveCaseInsensitive(relative, direct);
        }
    }

    private sealed class Pal5Session(Pal5Profile profile) : IGameSession
    {
        private APal5Driver? _driver;

        public bool ReturnToLauncherRequested => _driver?.ReturnToLauncherRequested == true;

        public void Start()
        {
            string id = profile.GameId;
            string variable = id.ToUpperInvariant() + "_DATA";
            string? configured = Environment.GetEnvironmentVariable(variable);
            if (string.IsNullOrWhiteSpace(configured)) configured = GameHostServices.DataPaths?.Get(id);
            string? path = HasData(configured) ? configured : null;
            string platform = UGameplayStatics.PlatformName;
            if (path == null && platform == "Android")
            {
                path = "/sdcard/Download/" + id.ToUpperInvariant();
                if (!Directory.Exists(path))
                    throw new DirectoryNotFoundException($"请将原版游戏数据放到 {path} 后重试。");
            }
            // Every game lives in the shared folder granted in Files; a
            // computer copy waits in the app's Documents until it is imported.
            string? iosRelay = null;
            if (path == null && platform == "IOS")
            {
                path = SharedDataFolder.FindGameData(id);
                iosRelay = SharedDataFolder.FindRelayCopy(id);
                if (path == null && iosRelay != null && SharedDataFolder.HasData(id, iosRelay)) path = iosRelay;
            }
            if (path == null)
                path = SteamGameInstallations.Find(id, root => File.Exists(Path.Combine(root, "Config", "Data", "MapInfo.ini")));
            if (path == null)
            {
                string folder = id.ToUpperInvariant();
                if (platform == "IOS")
                    throw new DirectoryNotFoundException(iosRelay != null
                        ? $"Documents/{folder} 中的游戏数据不完整，请在启动器的「数据文件夹」中完成导入后重试。"
                        : $"未找到原版游戏数据。请在启动器的「数据文件夹」中选择共享文件夹（其中应有 {folder} 子目录），或将数据放到 Documents/{folder}。");
                throw new DirectoryNotFoundException(configured != null
                    ? $"{variable} / [{id}] DataPath 指向的目录中没有 Config/Data/MapInfo.ini：{configured}"
                    : $"Set {variable} or configure [{id}] DataPath in GameHost/GamePaths.ini.");
            }
            var data = Pal5GameData.Load(new TracedVfs(Pal5Vfs.LocateRoot(path)));
            if (data.Profile != profile)
                throw new InvalidDataException($"Expected {id} data but found {data.Profile.GameId} at {path}.");
            _driver = UGameplayStatics.SpawnActor(
                actorType: new TSubclassOf<APal5Driver>(typeof(APal5Driver)),
                spawnMethod: ESpawnActorCollisionHandlingMethod.AlwaysSpawn)
                ?? throw new InvalidOperationException("Could not create the PAL5 session driver.");
            _driver.StartStory(data);
        }

        private static bool HasData(string? path) =>
            !string.IsNullOrWhiteSpace(path) &&
            File.Exists(Path.Combine(Pal5Vfs.LocateRoot(path), "Config", "Data", "MapInfo.ini"));

        public string ExecuteCommand(string command, string argument) =>
            _driver?.ExecutePal5Command(command, argument)
            ?? throw new InvalidOperationException("The PAL5 session has not started.");

        public void Dispose()
        {
            if (_driver is { } driver && driver.IsValid()) driver.DestroyActor();
            _driver = null;
        }
    }
}
