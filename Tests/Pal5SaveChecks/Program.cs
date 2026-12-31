using System.Text.Json;
using ManagedSharpDemo;
using Pal5.Core.Game;

if (JsonSerializer.IsReflectionEnabledByDefault)
    throw new Exception("Save checks require JSON reflection to be disabled.");

using var layout = JsonDocument.Parse(SaveMenuLayout.Build(1180, 820, 10));
if (layout.RootElement.GetProperty("touchScroll").GetProperty("rowCount").GetInt32() != 11 ||
    !layout.RootElement.GetRawText().Contains("saves_original"))
    throw new Exception("Missing auto-save slot or story point button.");

var data = Pal5GameData.Load(args.Single());
var points = data.StorySnapshots;
foreach (var point in points)
{
    var save = point.Snapshot!;
    var restored = Pal5Save.Parse(data, save.Serialize());
    if (restored.Map != point.Map || restored.Progress != point.Progress ||
        restored.Music != save.Music || restored.MusicVolume != save.MusicVolume ||
        restored.Eye != save.Eye || restored.Look != save.Look ||
        !restored.Players.Select(p => (p.Position, p.Facing)).SequenceEqual(
            save.Players.Select(p => (p.Position, p.Facing))))
        throw new Exception($"Snapshot mismatch at {point.Label}");
}
Console.WriteLine($"PASS save layout and {points.Count} snapshots without JSON reflection");
