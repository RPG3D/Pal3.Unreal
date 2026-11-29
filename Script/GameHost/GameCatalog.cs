using GameHost.Contracts;
using UnrealSharp.Engine;
using UnrealSharp.SharpDemo;
using UnrealSharp.Plugins;

namespace GameHost;

internal sealed class GameCatalog : IGameCatalog
{
    private readonly string _selectionPath;
    public IReadOnlyList<GameDescriptor> Games { get; }
    public string SelectedGame { get; private set; }

    public GameCatalog()
    {
        UnrealSharp.Engine.SystemLibrary.ParseCommandLine(UnrealSharp.Engine.SystemLibrary.CommandLine,
            out _, out _, out var parameters);
        string path = Path.Combine(UProjectFileLibrary.ProjectDirectory,
            parameters.TryGetValue("GameHostCatalog", out string? catalogPath) ? catalogPath : GameCatalogReader.DefaultPath);
        if (!UProjectFileLibrary.ReadText(path, out string text)) throw new IOException("Cannot read game catalog: " + path);
        Games = GameCatalogReader.ReadGames(text, UGameplayStatics.PlatformName);
        _selectionPath = Path.Combine(UProjectFileLibrary.SavedDirectory, "GameHost/SelectedGame.txt");
        // Read the previous product preference once; future writes use the host namespace.
        if (!UProjectFileLibrary.ReadText(_selectionPath, out string selected))
            UProjectFileLibrary.ReadText(Path.Combine(UProjectFileLibrary.SavedDirectory, "Pal3Variant.txt"), out selected);
        SelectedGame = Games.FirstOrDefault(game => game.Id.Equals(selected.Trim(), StringComparison.OrdinalIgnoreCase))?.Id
            ?? Games[0].Id;
    }

    public bool IsAvailable(string gameId) => Games.Any(game =>
        game.Id.Equals(gameId, StringComparison.OrdinalIgnoreCase) &&
        PluginLoader.FindPlugin(game.EntryAssembly)?.Assembly?.IsAlive == true);

    public void Select(string gameId)
    {
        string id = Games.Single(game => game.Id.Equals(gameId, StringComparison.OrdinalIgnoreCase)).Id;
        if (!UProjectFileLibrary.WriteTextAtomic(_selectionPath, id)) throw new IOException("Cannot save the selected game.");
        SelectedGame = id;
    }

}
