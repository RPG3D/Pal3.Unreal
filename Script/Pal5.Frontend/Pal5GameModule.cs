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
            string? path = Environment.GetEnvironmentVariable(variable);
            if (string.IsNullOrWhiteSpace(path)) path = GameHostServices.DataPaths?.Get(id);
            if (string.IsNullOrWhiteSpace(path) && UGameplayStatics.PlatformName == "Android")
            {
                path = "/sdcard/Download/" + id.ToUpperInvariant();
                if (!Directory.Exists(path))
                    throw new DirectoryNotFoundException($"请将原版游戏数据放到 {path} 后重试。");
            }
            if (string.IsNullOrWhiteSpace(path))
                path = SteamGameInstallations.Find(id, root => File.Exists(Path.Combine(root, "Config", "Data", "MapInfo.ini")));
            if (string.IsNullOrWhiteSpace(path))
                throw new DirectoryNotFoundException($"Set {variable} or configure [{id}] DataPath in GameHost/GamePaths.ini.");
            var data = Pal5GameData.Load(new TracedVfs(Pal5Vfs.LocateRoot(path)));
            if (data.Profile != profile)
                throw new InvalidDataException($"Expected {id} data but found {data.Profile.GameId} at {path}.");
            _driver = UGameplayStatics.SpawnActor(
                actorType: new TSubclassOf<APal5Driver>(typeof(APal5Driver)),
                spawnMethod: ESpawnActorCollisionHandlingMethod.AlwaysSpawn)
                ?? throw new InvalidOperationException("Could not create the PAL5 session driver.");
            _driver.StartStory(data);
        }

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
