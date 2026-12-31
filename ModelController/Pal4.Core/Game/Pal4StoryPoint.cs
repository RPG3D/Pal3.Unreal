namespace Pal4.Core.Game
{
    using System.Collections.Generic;
    using System.Text.Json;
    using System.Text.Json.Serialization;

    // The embedded catalog uses camelCase, while saved slots use PascalCase.
    [JsonSourceGenerationOptions(IncludeFields = true, PropertyNameCaseInsensitive = true,
        WriteIndented = true, GenerationMode = JsonSourceGenerationMode.Metadata)]
    [JsonSerializable(typeof(List<Pal4StoryPoint>), TypeInfoPropertyName = "Points")]
    [JsonSerializable(typeof(Pal4SaveSnapshot))]
    internal partial class Pal4SaveJson : JsonSerializerContext { }

    /// <summary>
    /// A scanned or diagnostic story checkpoint. <see cref="Progress"/> is the
    /// shared global slot 0 value the scene init branches on; the optional
    /// position/angle is used when the init script does not place the player.
    /// </summary>
    public sealed record Pal4StoryPoint(
        string Id,
        string Label,
        string Scene,
        string Block,
        uint Progress,
        float? X = null,
        float? Y = null,
        float? Z = null,
        float? Angle = null,
        string? DataBlock = null,
        bool RestorePositionAfterInit = false,
        string Source = "curated",
        string Validation = "manual",
        uint? ExpectedProgress = null,
        IReadOnlyList<string>? Aliases = null,
        Pal4SaveSnapshot? Snapshot = null,
        int? LeaderSlot = null);

    /// <summary>
    /// Story points verified with the CLI against the shipped scripts.
    /// X/Y/Z are PAL4 world coordinates; UE maps them with (z, -x, y).
    /// </summary>
    public static class Pal4StoryPoints
    {
        public static IReadOnlyList<Pal4StoryPoint> Candidates { get; }
        public static IReadOnlyList<Pal4StoryPoint> All { get; }

        static Pal4StoryPoints()
        {
            using var stream = typeof(Pal4StoryPoints).Assembly.GetManifestResourceStream("Pal4.Core.StoryPoints.json")
                ?? throw new System.IO.InvalidDataException("Missing story-point resource.");
            using var document = System.Text.Json.JsonDocument.Parse(stream);
            if (document.RootElement.GetProperty("schema").GetInt32() != 1)
                throw new System.IO.InvalidDataException("Unsupported story-point schema.");
            var points = document.RootElement.GetProperty("points").Deserialize(Pal4SaveJson.Default.Points)
                ?? throw new System.IO.InvalidDataException("Empty story-point catalog.");
            var ids = new HashSet<string>(System.StringComparer.OrdinalIgnoreCase);
            var available = new List<Pal4StoryPoint>();
            foreach (var point in points)
            {
                if (string.IsNullOrWhiteSpace(point.Id) || string.IsNullOrWhiteSpace(point.Label) ||
                    string.IsNullOrWhiteSpace(point.Scene) || string.IsNullOrWhiteSpace(point.Block) || !ids.Add(point.Id))
                    throw new System.IO.InvalidDataException("Invalid/duplicate story point: " + point.Id);
                if (point.Aliases != null)
                    foreach (string alias in point.Aliases)
                        if (string.IsNullOrWhiteSpace(alias) || !ids.Add(alias))
                            throw new System.IO.InvalidDataException("Duplicate story alias: " + alias);
                // The player-facing list is the scanned original-save catalog.
                // Curated/continuous points remain addressable by diagnostic ID,
                // but must not crowd the menu or be mistaken for scanned saves.
                if (point.Source.StartsWith("original-save:", System.StringComparison.Ordinal) &&
                    point.Validation is "ready" or "ready-replay") available.Add(point);
            }
            Candidates = points.AsReadOnly();
            available.Sort((a,b) => a.Progress != b.Progress ? a.Progress.CompareTo(b.Progress) : System.StringComparer.Ordinal.Compare(a.Id,b.Id));
            All = available.AsReadOnly();
        }

        public static Pal4StoryPoint? Find(string id)
        {
            foreach (Pal4StoryPoint point in Candidates)
            {
                if (string.Equals(point.Id, id, System.StringComparison.OrdinalIgnoreCase)) return point;
                if (point.Aliases != null)
                    foreach (string alias in point.Aliases)
                        if (string.Equals(alias,id,System.StringComparison.OrdinalIgnoreCase)) return point;
            }
            return null;
        }
    }
}
