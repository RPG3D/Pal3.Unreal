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

    public static IReadOnlyList<GameDescriptor> ReadGames(string json)
    {
        var games = JsonSerializer.Deserialize<CatalogDocument>(json, JsonOptions)?.Games
            ?? throw new InvalidDataException("Empty game catalog.");
        if (games.Count == 0 || games.Select(game => game.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count() != games.Count)
            throw new InvalidDataException("The game catalog must contain unique game IDs.");
        return games;
    }

    /// <summary>Read the canonical catalog embedded in GameHost.Contracts.</summary>
    public static IReadOnlyList<GameDescriptor> ReadDefault()
    {
        using Stream? stream = typeof(GameCatalogReader).Assembly
            .GetManifestResourceStream("GameHost.Contracts.Games.json")
            ?? throw new FileNotFoundException("Missing embedded game catalog.");
        using var reader = new StreamReader(stream);
        return ReadGames(reader.ReadToEnd());
    }
}
