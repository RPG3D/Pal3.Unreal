namespace Pal5.Core.Game;

using System.Collections.Generic;

// Behaviour belongs to the loaded installation. Never switch global state
// when another session or a CLI probe opens a different data directory.
public sealed class Pal5Profile
{
    public static readonly Pal5Profile Original = new("pal5", 5001)
    {
        HasTitleScene = true,
        MapEntries = { ("kuangfengshanlu", 1) },
        Routes = { [("kuangfengshanlu", 2)] = (7002, "path1") },
    };

    public static readonly Pal5Profile Prequel = new("pal5q", 6001)
    {
        MapEntries = { ("mingzhou", 11), ("xiahoujia", 13) },
        Routes = { [("mingzhou", 12)] = (7003, null), [("mingzhou", 13)] = (12010, null) },
    };

    private Pal5Profile(string gameId, int storyFlag) => (GameId, StoryFlag) = (gameId, storyFlag);
    public string GameId { get; }
    public int StoryFlag { get; }
    public bool HasTitleScene { get; private init; }

    // Limit map scripts to verified story stages until battle and side quests
    // work. MapInfo and Lua supply the actual script, triggers and radii.
    private HashSet<(string Map, int Flag)> MapEntries { get; } = new();
    private Dictionary<(string Map, int Flag), (uint Script, string? Trail)> Routes { get; } = new();

    internal bool Initializes(string map, int flag) => MapEntries.Contains((map, flag));
    internal (uint Script, string? Trail) Route(string map, int flag) => Routes.GetValueOrDefault((map, flag));
}
