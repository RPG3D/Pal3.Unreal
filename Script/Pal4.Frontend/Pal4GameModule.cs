using GameHost.Contracts;
using UnrealSharp;
using UnrealSharp.CoreUObject;
using UnrealSharp.Engine;

namespace ManagedSharpDemo;

/// <summary>UE-facing PAL4 session: spawns the managed driver actor.</summary>
public sealed class Pal4GameModule : IGameModule
{
    public string GameId => "pal4";

    public IGameSession CreateSession() => new Pal4Session();

    private sealed class Pal4Session : IGameSession
    {
        private APal4Driver? _driver;

        public bool ReturnToLauncherRequested => _driver?.ReturnToLauncherRequested == true;

        public void Start()
        {
            _driver = UGameplayStatics.SpawnActor(
                actorType: new TSubclassOf<APal4Driver>(typeof(APal4Driver)),
                spawnMethod: ESpawnActorCollisionHandlingMethod.AlwaysSpawn)
                ?? throw new InvalidOperationException("Could not create the PAL4 session driver.");
            _driver.ShowTitleMenu();
        }

        public string ExecuteCommand(string command, string argument) =>
            _driver?.ExecutePal4Command(command, argument)
            ?? throw new InvalidOperationException("The PAL4 session has not started.");

        public void Dispose()
        {
            if (_driver is { } driver && driver.IsValid()) driver.DestroyActor();
            _driver = null;
        }
    }
}
