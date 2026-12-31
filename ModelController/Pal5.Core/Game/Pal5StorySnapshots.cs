namespace Pal5.Core.Game;

using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text.Json;

/// <summary>
/// Reads the quest-update snapshots recorded by <c>Pal5.Cli story --snapshots</c>.
/// Each entry is restored and validated through the normal save parser.
/// </summary>
internal static class Pal5StorySnapshots
{
    public static IReadOnlyList<Pal5StoryPoint> Load(Pal5GameData data)
    {
        string resourceName =
            $"Pal5.Core.Resources.StorySnapshots.{data.Profile.GameId}.json.gz";
        using Stream? stream = typeof(Pal5StorySnapshots).Assembly
            .GetManifestResourceStream(resourceName);
        if (stream == null)
            throw new InvalidDataException($"缺少剧情快照资源 {resourceName}");
        using var gzip = new GZipStream(stream, CompressionMode.Decompress);
        using var document = JsonDocument.Parse(gzip);
        var root = document.RootElement;
        if (root.GetProperty("schema").GetInt32() != 1 ||
            root.GetProperty("game").GetString() != data.Profile.GameId ||
            root.GetProperty("profile").GetString() !=
                (data.Profile == Pal5Profile.Prequel ? "prequel" : "original"))
            throw new InvalidDataException("剧情快照资源版本或游戏不匹配。");
        var points = new List<Pal5StoryPoint>();
        foreach (var element in root.GetProperty("points").EnumerateArray())
        {
            int index = element.GetProperty("Index").GetInt32();
            int map = element.GetProperty("Map").GetInt32();
            int progress = element.GetProperty("Progress").GetInt32();
            int quest = element.GetProperty("Quest").GetInt32();
            string label = element.GetProperty("Label").GetString() ?? $"{map}/{progress}";
            var save = Pal5Save.Parse(data, element.GetProperty("Save").GetRawText());
            if (save.Map != map || save.Progress != progress || save.Quest != quest)
                throw new InvalidDataException($"剧情快照 {index} ({label}) 与保存状态不一致。");
            points.Add(new Pal5StoryPoint(map, progress, label)
            {
                Quest = quest,
                Snapshot = save,
            });
        }
        if (points.Count == 0)
            throw new InvalidDataException("剧情快照资源为空。");
        return points;
    }
}
