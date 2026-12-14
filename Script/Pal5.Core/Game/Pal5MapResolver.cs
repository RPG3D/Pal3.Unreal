namespace Pal5.Core.Game
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.IO;
    using System.Text.RegularExpressions;
    using Pal5.Core.Formats;

    /// <summary>
    /// Picks the map a mainline cutscene is authored for. Most scripts load
    /// their map themselves (the first map.Change call); a few are entered
    /// through a gameplay trigger that changes the map before the script runs,
    /// which the story-only port skips. For those, match the script's own
    /// coordinates against the terrain: the camera eye sits just above the
    /// ground, which discriminates between overlapping 5120x5120 maps.
    /// </summary>
    public static class Pal5MapResolver
    {
        private static readonly Regex MapChangeRegex = new(
            @"map\.Change(?:NoScript)?\s*\(\s*\d+\s*,\s*(\d+)\s*\)", RegexOptions.Compiled);

        private static readonly Regex CameraRegex = new(
            @"camera\.ChangeCameraStatic\s*\(\s*(-?\d+(?:\.\d+)?)\s*,\s*(-?\d+(?:\.\d+)?)\s*,\s*(-?\d+(?:\.\d+)?)\s*,",
            RegexOptions.Compiled);

        private static readonly Regex NpcRegex = new(
            @"npc\.Create\s*\(\s*-?\d+(?:\.\d+)?\s*,\s*-?\d+(?:\.\d+)?\s*,\s*(-?\d+(?:\.\d+)?)\s*,\s*(-?\d+(?:\.\d+)?)\s*\)",
            RegexOptions.Compiled);

        private static readonly Dictionary<(string Root, uint Script, int Current), int> Cache = new();

        public static int? Resolve(Pal5GameData data, uint scriptId, int currentMap)
        {
            var key = (data.Vfs.Root, scriptId, currentMap);
            if (Cache.TryGetValue(key, out int cached)) return cached > 0 ? cached : null;

            if (data.Scripts.Find(scriptId) == null) return null;
            string source;
            try
            {
                source = Pal5Gbk.Decode(data.Scripts.ReadSource(data.Vfs, scriptId));
            }
            catch (Exception error) when (error is IOException or FileNotFoundException)
            {
                // Listed but absent on disk (e.g. 7097 m026_back.lua in the
                // Steam distribution). The chain skips it; keep the resolver
                // from turning that into a fatal error.
                Cache[key] = 0;
                return null;
            }

            string code = StripComments(source);

            // Scripts that change the map in their opening lines load it
            // themselves; switching ahead would parse the same terrain twice.
            Match change = MapChangeRegex.Match(code);
            if (change.Success && change.Index < 2000)
            {
                Cache[key] = 0;
                return null;
            }

            Match camera = CameraRegex.Match(code);
            if (!camera.Success)
            {
                Cache[key] = 0;
                return null;
            }

            float eyeY = Float(camera.Groups[2].Value);
            Match npc = NpcRegex.Match(code);
            float px = npc.Success ? Float(npc.Groups[1].Value) : Float(camera.Groups[1].Value);
            float pz = npc.Success ? Float(npc.Groups[2].Value) : Float(camera.Groups[3].Value);

            // Changing away from a map that already contains this scene is
            // risky: 5120x5120 maps overlap and a similar height can win by
            // accident. Keep the current map when the camera is a plausible
            // distance above its ground.
            float? currentHeight = HeightAt(data, currentMap, px, pz);
            if (currentHeight is float current && MathF.Abs(current - eyeY) <= 300f && current <= eyeY + 30f)
            {
                Cache[key] = 0;
                return null;
            }

            int bestMap = 0;
            float bestScore = float.MaxValue;
            foreach (Pal5MapInfo info in data.Maps.ById.Values)
            {
                if (info.Name.StartsWith("battlemap_", StringComparison.OrdinalIgnoreCase))
                    continue;

                if (HeightAt(data, info.MapId, px, pz) is not float height) continue;
                float score = MathF.Abs(height - eyeY);
                if (height > eyeY + 30f) score += 1000f; // camera buried in the ground
                if (score < bestScore)
                {
                    bestScore = score;
                    bestMap = info.MapId;
                }
            }

            if (bestMap == 0 || bestScore > 500f)
            {
                Cache[key] = 0;
                return null;
            }

            Cache[key] = bestMap;
            return bestMap;
        }

        private static float? HeightAt(Pal5GameData data, int mapId, float x, float z)
        {
            Pal5MapInfo? info = data.Maps.Find(mapId);
            if (info == null) return null;
            foreach ((int row, int column) in data.MapBlocks(info.Name))
            {
                Pal5TerrainFile terrain;
                try
                {
                    terrain = Pal5TerrainFile.Read(
                        data.Vfs.ReadAllBytes($"/Map/{info.Name}/{info.Name}_{row}_{column}.mp"));
                }
                catch (Exception)
                {
                    continue;
                }

                if (terrain.HeightAt(x, z) is float height) return height;
            }

            return null;
        }

        private static float Float(string value) =>
            float.Parse(value, NumberStyles.Float, CultureInfo.InvariantCulture);

        private static string StripComments(string source)
        {
            var lines = source.Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                int comment = lines[i].IndexOf("--", StringComparison.Ordinal);
                if (comment >= 0) lines[i] = lines[i][..comment];
            }

            return string.Join('\n', lines);
        }
    }
}
