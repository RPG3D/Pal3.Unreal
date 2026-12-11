using GameHost.Contracts;
using UnrealSharp;
using UnrealSharp.CoreUObject;
using UnrealSharp.Engine;

namespace ManagedSharpDemo;

/// <summary>UE-facing PAL5 session: spawns the managed driver actor.</summary>
public sealed class Pal5GameModule : IGameModule
{
    public string GameId => "pal5";

    public IGameSession CreateSession() => new Pal5Session();

    private sealed class Pal5Session : IGameSession
    {
        private APal5Driver? _driver;

        public bool ReturnToLauncherRequested => _driver?.ReturnToLauncherRequested == true;

        public void Start()
        {
            _driver = UGameplayStatics.SpawnActor(
                actorType: new TSubclassOf<APal5Driver>(typeof(APal5Driver)),
                spawnMethod: ESpawnActorCollisionHandlingMethod.AlwaysSpawn)
                ?? throw new InvalidOperationException("Could not create the PAL5 session driver.");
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
