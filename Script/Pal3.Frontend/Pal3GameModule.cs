using GameHost.Contracts;
using Pal3.Core;
using Pal3.Runtime;
using UnrealSharp;
using UnrealSharp.CoreUObject;
using UnrealSharp.Engine;

namespace ManagedSharpDemo;

public sealed class Pal3GameModule() : Pal3Module(Pal3Profile.Original);
public sealed class Pal3AGameModule() : Pal3Module(Pal3Profile.SideStory);

public abstract class Pal3Module(Pal3Profile profile) : IGameModule
{
    public string GameId => profile.GameId;

    public IGameSession CreateSession() => new HostSession(new Pal3Session(profile));

    private sealed class HostSession(Pal3Session session) : IGameSession
    {
        private APal3Driver? _driver;

        public bool ReturnToLauncherRequested => _driver?.ReturnToLauncherRequested == true;

        public void Start()
        {
            ActivePal3.Bind(session);
            try
            {
                _driver = UGameplayStatics.SpawnActor(actorType: new TSubclassOf<APal3Driver>(typeof(APal3Driver)),
                    spawnMethod: ESpawnActorCollisionHandlingMethod.AlwaysSpawn)
                    ?? throw new InvalidOperationException("Could not create the PAL3 session driver.");
            }
            catch
            {
                ActivePal3.Unbind(session);
                throw;
            }
        }

        public string ExecuteCommand(string command, string argument) =>
            _driver?.ExecutePal3Command(command, argument)
            ?? throw new InvalidOperationException("The game session has not started.");

        public void Dispose()
        {
            try
            {
                if (_driver is { } driver && driver.IsValid()) driver.DestroyActor();
            }
            finally
            {
                _driver = null;
                ActivePal3.Unbind(session);
            }
        }
    }
}
