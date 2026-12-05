using System.Text.Json;
using Pal4.Core.Game;

namespace ManagedSharpDemo;

public partial class APal4Driver
{
    private string ExecuteAutomation(string payload)
    {
        using var document = System.Text.Json.JsonDocument.Parse(payload);
        var request = document.RootElement;
        string command = request.GetProperty("command").GetString()!;
        var args = request.TryGetProperty("arguments", out var a) ? a : System.Text.Json.JsonSerializer.SerializeToElement(new { });
        if (command == "status" && _automationController == null)
            return System.Text.Json.JsonSerializer.Serialize(new
            {
                scene = (string?)null,
                block = (string?)null,
                progress = 0,
                canWalk = false,
                worldLoading = false,
                faults = 0,
                aborts = 0,
                operation = new { status = "none" }
            }, AutomationJson);
        if (command == "new")
        {
            if (_game != null) ReturnToPal4Title();
            string result = HandleTitleAction("title_new");
            if (result != "ok") throw new InvalidOperationException("New game: " + result);
        }
        else if (command == "checkpoint")
        {
            Pal4StoryPoint? point = args.TryGetProperty("point", out var inline)
                ? System.Text.Json.JsonSerializer.Deserialize<Pal4StoryPoint>(inline.GetRawText(), new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true, IncludeFields = true })
                : Pal4StoryPoints.Find(args.GetProperty("id").GetString()!);
            if (point == null) throw new ArgumentException("Unknown checkpoint");
            // Preflight only the managed scene/metadata while the old game is
            // still intact. No UE actors or frontend resources are created.
            if (_game != null)
            {
                var candidate = new Pal4GameSession(_library!) { SceneData = _sceneData };
                if (!candidate.StartAtStoryPoint(point)) throw new InvalidOperationException("Checkpoint refused");
            }
            TryStartStoryPoint(point);
            if (_game == null) throw new InvalidOperationException("Checkpoint did not start; check data access.");
        }
        else
        {
            var controller = _automationController ?? throw new InvalidOperationException("No PAL4 session.");
            bool loading = _worldLoadActive || !ReferenceEquals(_shownPopulation, _game?.Population);
            if (command == "status") return System.Text.Json.JsonSerializer.Serialize(controller.Snapshot(loading), AutomationJson);
            if (loading) throw new InvalidOperationException("Scene loading; wait before issuing actions.");
            return System.Text.Json.JsonSerializer.Serialize(controller.Execute(command, args), AutomationJson);
        }
        return System.Text.Json.JsonSerializer.Serialize(_automationController!.Snapshot(true), AutomationJson);
    }
}
