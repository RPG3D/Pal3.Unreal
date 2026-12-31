using Pal3.Core;
using Pal3.Core.Contract.Enums;
using Pal3.Core.DataReader.Cpk;
using Pal3.Core.DataReader.Nav;
using Pal3.Core.DataReader.Scn;
using Pal3.Core.FileSystem;
using Pal3.Core.Command.SceCommands;
using Pal3.Game.Command.Extensions;

namespace Pal3.Runtime;

/// <summary>PAL3 stores rooms in separate city archives. PAL3A uses
/// scn.cpk/SCN/city/city_room.scn and a separate archive of scripts.</summary>
public static class Pal3SceneCatalog
{
    public static (string City, string Scene)[] List(Pal3Profile profile, ICpkFileSystem files) =>
        List(profile, files.Search(".scn"), path => files.FileExists(path));

    public static (string City, string Scene)[] List(Pal3Profile profile, IEnumerable<string> paths, Func<string,bool> exists)
    {
        var entries = new HashSet<(string City, string Scene)>();
        var scripts = new Dictionary<string,bool>();
        foreach (string path in paths)
        {
            if (!path.EndsWith(".scn", StringComparison.OrdinalIgnoreCase)) continue;
            string[] parts = path.Split(CpkConstants.DirectorySeparatorChar);
            if (parts.Length != (profile.IsPal3A ? 4 : 2) || parts[0].Length <= 4 || parts[^1].Length <= 4) continue;
            string city = (profile.IsPal3A ? parts[2] : parts[0][..^4]).ToLowerInvariant();
            string scene = parts[^1][..^4].ToLowerInvariant();
            if (city.Length == 0) continue;
            if (profile.IsPal3A)
            {
                if (!scene.StartsWith(city + "_", StringComparison.Ordinal)) continue;
                scene = scene[(city.Length+1)..];
            }
            if (scene.Length == 0 || !path.Equals(profile.Files.GetScnFileVirtualPath(city,scene), StringComparison.OrdinalIgnoreCase))
                continue;
            if (!scripts.TryGetValue(city, out bool found))
                scripts.Add(city, found = exists(profile.Files.GetSceneSceFileVirtualPath(city)));
            if (found) entries.Add((city,scene));
        }
        return entries.OrderBy(e => e.City,StringComparer.Ordinal).ThenBy(e => e.Scene,StringComparer.Ordinal).ToArray();
    }

    public static (int X, int Y, int Layer) Spawn(Pal3Session session, string city, string scene,
        Func<string,ScnFile> readDescription, Func<string,NavFile> readNavigation)
    {
        var paths = session.Profile.Files;
        var description = readDescription(paths.GetScnFileVirtualPath(city,scene));
        var info = description.SceneInfo;
        var nav = readNavigation(paths.GetNavFileVirtualPath(info.CityName,info.Model));
        foreach (var preset in session.Stories.SceneEntries)
            if (city.Equals(preset.City,StringComparison.OrdinalIgnoreCase) && scene.Equals(preset.Scene,StringComparison.OrdinalIgnoreCase))
                return (preset.X,preset.Y,0);
        return Find(description,nav);
    }

    public static (int X, int Y, int Layer) Find(ScnFile scene, NavFile nav)
    {
        for (int layerIndex = 0; layerIndex < nav.Layers.Length; layerIndex++)
        {
            var layer = nav.Layers[layerIndex];
            var triggers = scene.ObjectInfos
                .Where(obj => obj.LayerIndex == layerIndex &&
                    obj.Type is (SceneObjectType.AutoTrigger or SceneObjectType.Door) &&
                    !obj.TileMapTriggerRect.IsEmpty)
                .Select(obj => obj.TileMapTriggerRect).ToArray();
            int centerX = layer.Width / 2;
            int centerY = layer.Height / 2;
            long bestDistance = long.MaxValue;
            int bestX = 0, bestY = 0;

            for (int y = 0; y < layer.Height; y++)
            for (int x = 0; x < layer.Width; x++)
            {
                var tile = layer.Tiles[x + y * layer.Width];
                if (!tile.IsWalkable() || !float.IsFinite(tile.GameBoxYPosition)) continue;
                long dx = x - centerX, dy = y - centerY;
                long distance = dx * dx + dy * dy;
                if (distance >= bestDistance || triggers.Any(rect => rect.IsPointInsideRect(x, y))) continue;

                bestDistance = distance;
                bestX = x;
                bestY = y;
            }

            if (bestDistance != long.MaxValue) return (bestX, bestY, layerIndex);
        }

        throw new InvalidOperationException("该场景找不到可行走的落点。");
    }
}

public sealed partial class Pal3StoryController
{
    public void SwitchScene(string city, string scene, int x, int y, int layer, bool fromTitle)
    {
        if (Host.IsSceneLoading || IsRestoring || _sequence != null)
            throw new InvalidOperationException("正在切换场景，请稍后重试。");
        if (fromTitle)
        {
            Execute(new CameraFollowPlayerCommand(0));
            Execute(new ResetGameStateCommand());
            Team.AddActor(0);
        }
        Execute(new PlayerEnableInputCommand(0));
        RunSceneCommands([
            new SceneLoadCommand(city, scene),
            new ActorActivateCommand(-1, 1),
            new ActorSetNavLayerCommand(-1, layer),
            new ActorSetTilePositionCommand(-1, x, y),
            new ActorEnablePlayerControlCommand(-1),
            new CameraFollowPlayerCommand(1),
            new CameraFadeInCommand(),
            new PlayerEnableInputCommand(1)
        ]);
    }
}
