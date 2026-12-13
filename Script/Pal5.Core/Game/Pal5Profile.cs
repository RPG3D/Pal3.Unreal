namespace Pal5.Core.Game;

using System.Collections.Generic;

// Behaviour belongs to the loaded installation. Never switch global state
// when another session or a CLI probe opens a different data directory.
public sealed class Pal5Profile
{
    public static readonly Pal5Profile Original = new("pal5", 5001)
    {
        TitleMap = 29,
        FallbackTitleMusic = (46, "map/046.mp3"),
        MapEntries = { ("kuangfengshanlu", 1) },
        // Only enable exits between playable maps. Lua owns the trigger
        // geometry, travel restrictions, destination and spawn transform.
        Exits = { ["kuangfengzhai"] = 30001, ["test_kuangfenghoushan"] = 30002 },
        Routes = { [("kuangfengshanlu", 2)] = (7002, "path1") },
    };

    public static readonly Pal5Profile Prequel = new("pal5q", 6001)
    {
        TitleMap = 9999,
        FallbackTitleMusic = (151, "event/gs01.mp3"),
        ScriptedTitle = true,
        MapEntries = { ("mingzhou", 11), ("xiahoujia", 13) },
        Routes = { [("mingzhou", 12)] = (7003, null), [("mingzhou", 13)] = (12010, null) },
    };

    private Pal5Profile(string gameId, int storyFlag) => (GameId, StoryFlag) = (gameId, storyFlag);
    public string GameId { get; }
    public int StoryFlag { get; }
    public int TitleMap { get; private init; }
    internal (int Id, string Path) FallbackTitleMusic { get; private init; }
    public bool ScriptedTitle { get; private init; }

    // Limit map scripts to verified story stages until battle and side quests
    // work. MapInfo and Lua supply the actual script, triggers and radii.
    private HashSet<(string Map, int Flag)> MapEntries { get; } = new();
    private Dictionary<(string Map, int Flag), (uint Script, string? Trail)> Routes { get; } = new();

    private Dictionary<string, uint> Exits { get; } = new();
    internal uint Exit(string map) => Exits.GetValueOrDefault(map);
    internal bool Initializes(string map, int flag) => Exits.ContainsKey(map) || MapEntries.Contains((map, flag));
    internal (uint Script, string? Trail) Route(string map, int flag) => Routes.GetValueOrDefault((map, flag));
}
