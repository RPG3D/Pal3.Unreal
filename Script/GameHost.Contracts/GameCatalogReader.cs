using System.Text.Json;

namespace GameHost.Contracts;

public static class GameCatalogReader
{
    public const string DefaultPath = "Script/GameHost/Resources/Games.json";

    private sealed class CatalogDocument
    {
        public List<GameDescriptor> Games { get; init; } = [];
    }

    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    public static IReadOnlyList<GameDescriptor> ReadGames(string json, string platform)
    {
        var games = JsonSerializer.Deserialize<CatalogDocument>(json, JsonOptions)?.Games
            ?? throw new InvalidDataException("Empty game catalog.");
        if (games.Count == 0 || games.Select(game => game.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count() != games.Count)
            throw new InvalidDataException("The game catalog must contain unique game IDs.");

        // UE reports Windows at runtime. The build target is called Win64.
        if (platform.Equals("Windows", StringComparison.OrdinalIgnoreCase)) platform = "Win64";
        var supported = games.Where(game =>
            game.PlatformAllowList == null || game.PlatformAllowList.Contains(platform, StringComparer.OrdinalIgnoreCase)).ToArray();
        if (supported.Length == 0) throw new InvalidDataException("The game catalog has no games for " + platform + ".");
        return supported;
    }
}
