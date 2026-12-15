namespace Pal5.Core.Game;

using System.Collections.Generic;

// Behaviour belongs to the loaded installation. Never switch global state
// when another session or a CLI probe opens a different data directory.
public sealed class Pal5Profile
{
    public static readonly Pal5Profile Original = new("pal5", 5001)
    {
        TitleMap = 29,
        ManualMoveSpeed = 120f,
        FallbackTitleMusic = (46, "map/046.mp3"),
        EndingFlag = 177,
        Routes = { [("kuangfengshanlu", 2)] = (7002, "path1") },
        ExitHints =
        {
            [("kuangfengzhai", 6)] = 30001,
            [("kuangfengshanlu", 13)] = 30005,
            [("jiujiaomigong", 18)] = 30079,
        },
    };

    public static readonly Pal5Profile Prequel = new("pal5q", 6001)
    {
        TitleMap = 9999,
        ManualMoveSpeed = 165f,
        FallbackTitleMusic = (151, "event/gs01.mp3"),
        ScriptedTitle = true,
        EndingFlag = 451,
        Routes = { [("mingzhou", 12)] = (7003, null), [("mingzhou", 13)] = (12010, null) },
    };

    private Pal5Profile(string gameId, int storyFlag) => (GameId, StoryFlag) = (gameId, storyFlag);
    public string GameId { get; }
    public int StoryFlag { get; }
    public int EndingFlag { get; private init; }
    public float ManualMoveSpeed { get; private init; }
    public int TitleMap { get; private init; }
    internal (int Id, string Path) FallbackTitleMusic { get; private init; }
    public bool ScriptedTitle { get; private init; }

    // Optional hints for camera rails and non-linear debug checkpoints.
    // Never gate map initialization or player movement on these hints.
    private Dictionary<(string Map, int Flag), (uint Script, string? Trail)> Routes { get; } = new();
    private Dictionary<(string Map, int Flag), uint> ExitHints { get; } = new();

    internal (uint Script, string? Trail) Route(string map, int flag) => Routes.GetValueOrDefault((map, flag));
    internal uint? ExitHint(string map, int flag) =>
        ExitHints.TryGetValue((map, flag), out uint script) ? script : null;
}
