namespace Pal5.Core.Game;

// A collected story point: every point comes from a task-update save recorded
// by `Pal5.Cli story --snapshots`; the menu restores it directly without replay.
public sealed record Pal5StoryPoint(int Map, int Progress, string Label)
{
    public int Quest { get; init; }
    public Pal5Save? Snapshot { get; init; }
}
