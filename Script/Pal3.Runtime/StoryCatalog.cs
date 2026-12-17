// ---------------------------------------------------------------------------------------------
//  Copyright (c) 2021-2025, Jiaqi (0x7c13) Liu. All rights reserved.
//  See LICENSE file in the project root for license information.
// ---------------------------------------------------------------------------------------------

using System.Text.Json;
using Pal3.Core;
using Pal3.Core.Command;
using Pal3.Core.Command.SceCommands;
using Pal3.Core.Contract.Constants;
using Pal3.Core.DataReader.Scn;
using Pal3.Game.Command.Extensions;

namespace Pal3.Runtime;

public sealed class StoryCatalog
{
    private readonly Dictionary<string, string> _scripts;
    private readonly Dictionary<string, string> _routes;
    public string[] Labels { get; }
    public string this[string name] => _scripts[name];
    public IEnumerable<string> MazeKeys => _routes.Keys;

    public IReadOnlyList<(string Label, string City, string Scene, int X, int Y)> SceneEntries { get; }
    private static readonly (string Label, string City, string Scene, int X, int Y)[] SideScenes =
    [
        ("唐家堡 · 登云麓", "Q01", "Q01", 190, 20),
        ("蜀山 · 回家", "q02", "qH", 91, 114),
        ("蜀山 · 绿萝嶂", "Q02", "HH", 342, 137),
    ];
    private static readonly (string Label, string City, string Scene, int X, int Y)[] OriginalScenes =
    [
        ("渝州 · 唐家堡方向", "q01", "b", 195, 212),
        ("渝州西南 · 客栈", "q01", "xa", 215, 47),
        ("宾化", "q02", "q02", 70, 209),
        ("镇江", "q03", "q03", 325, 165),
    ];

    internal StoryCatalog(Pal3Profile profile)
    {
        SceneEntries = profile.IsPal3A ? SideScenes : OriginalScenes;
        _scripts = Read(profile.GameId, "stories", StringComparer.Ordinal);
        _routes = Read(profile.GameId, "maze", StringComparer.OrdinalIgnoreCase);
        Labels = _scripts.Keys.ToArray();
    }

    private static Dictionary<string, string> Read(string game, string kind, StringComparer comparer)
    {
        string resource = $"Pal3.Runtime.{game}.{kind}.json";
        using var stream = typeof(StoryCatalog).Assembly.GetManifestResourceStream(resource)
            ?? throw new InvalidDataException($"Missing {resource}");
        using var json = JsonDocument.Parse(stream);
        var entries = new Dictionary<string, string>(comparer);
        foreach (var item in json.RootElement.EnumerateObject())
            entries.Add(item.Name, string.Join("\n", item.Value.EnumerateArray().Select(line => line.GetString())));
        return entries;
    }

    private static string Prefix(ScnSceneInfo info) => $"{info.CityName}_{info.SceneName}_";
    public bool HasMazeRoutes(ScnSceneInfo scene) =>
        _routes.Keys.Any(key => key.StartsWith(Prefix(scene), StringComparison.OrdinalIgnoreCase));

    internal string MazeKey(ScnSceneInfo scene, bool entrance, int progress)
    {
        string prefix = Prefix(scene);
        if (entrance) return prefix + "0";
        string specific = prefix + progress;
        return progress > 1 && _routes.ContainsKey(specific) ? specific : prefix + "1";
    }

    public ICommand[] ParseMazeRoute(string key, Pal3CommandCodec codec)
    {
        // The player alias is resolved during dispatch. Never reuse mutated commands.
        return _routes[key].Split('\n').Select(line => line == nameof(PlayerInteractionRequest)
            ? new PlayerInteractionRequest() : codec.ParseLine(line))
            .Append(new ActorStopActionAndStandCommand(ActorConstants.PlayerActorVirtualID)).ToArray();
    }
}
