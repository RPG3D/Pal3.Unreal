using GameHost.Contracts;
using Pal.UI.Frontend;

namespace GameHost;

internal static class GameLauncherLayout
{
    public const string GameButtonPrefix = LauncherLayout.GameButtonPrefix;
    public static string BindGames(string json, IReadOnlyList<GameDescriptor> games, bool showDataFolder) =>
        LauncherLayout.BindGames(json, games, game => game.Id, game => game.Title, showDataFolder);
}
