namespace GameHost.Contracts;

/// <summary>UE-facing adapter. Domain code remains owned by the game project.</summary>
public interface IGameModule
{
    string GameId { get; }
    IGameSession CreateSession();
}

public interface IGameSession : IDisposable
{
    bool ReturnToLauncherRequested => false;
    void Start();
    string ExecuteCommand(string command, string argument);
}

public sealed record GameDescriptor(string Id, string Title, string EntryAssembly, string EntryType)
{
    public string[]? PlatformAllowList { get; init; }
    public string[] StartupAssemblies { get; init; } = [];
}

/// <summary>Product policy provided by the C# host, including persisted selection.</summary>
public interface IGameCatalog
{
    string SelectedGame { get; }
    IReadOnlyList<GameDescriptor> Games { get; }
    bool IsAvailable(string gameId);
    void Select(string gameId);
}

public static class GameHostServices
{
    public static IGameCatalog Catalog { get; set; } = null!;

    /// <summary>Original-data directories shared by the launcher and the game frontends.</summary>
    public static GameDataPaths? DataPaths { get; set; }
}
