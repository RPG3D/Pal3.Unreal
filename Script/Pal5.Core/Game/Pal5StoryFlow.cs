namespace Pal5.Core.Game
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Linq;
    using System.Text.RegularExpressions;
    using Pal5.Core.Formats;

    /// <summary>
    /// Story-only progression: pick the next mainline cutscene after one ends.
    /// Most scripts advance flag 5001, which equals (scriptId - 7000); choice
    /// branches keep 5001 and gate the next script with another flag (5002,
    /// 8000...). Retail reaches those through map EVT triggers, so the port
    /// falls back to the next sequential mainline id and satisfies its gate.
    /// </summary>
    public static class Pal5StoryFlow
    {
        private static readonly Regex MainlineRegex = new(
            @"^(m\d+_\d+)(?:_[a-z0-9]+)?$", RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly Regex OrderRegex = new(
            @"^m(\d+)_(\d+)(?:_([a-z0-9]+))?$", RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly Regex SpecialRegex = new(
            @"^m(\d+)_([a-z][a-z0-9_]*)$", RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private sealed record OrderedScript(uint Id, int Chapter, int Part, string Variant);

        private static readonly Dictionary<string, List<OrderedScript>> OrderCache = new();

        private static readonly Regex GateRegex = new(
            @"flag\.GetValue\(\s*(\d+)\s*\)", RegexOptions.Compiled);

        private static readonly Regex EqualsRegex = new(
            @"==\s*(\d+)", RegexOptions.Compiled);

        private static bool IsStoryName(string name) =>
            !name.Contains("_touch", StringComparison.OrdinalIgnoreCase) &&
            (MainlineRegex.IsMatch(name) || SpecialRegex.IsMatch(name));

        public static bool IsMainline(Pal5GameData data, uint scriptId)
        {
            Pal5ScriptEntry? entry = data.Scripts.Find(scriptId);
            return entry != null &&
                   entry.RelativePath.StartsWith("script/mainline/", StringComparison.OrdinalIgnoreCase) &&
                   IsStoryName(entry.Name);
        }

        private static string? Family(Pal5GameData data, uint scriptId)
        {
            Pal5ScriptEntry? entry = data.Scripts.Find(scriptId);
            if (entry == null) return null;
            Match match = MainlineRegex.Match(entry.Name);
            return match.Success ? match.Groups[1].Value : null;
        }

        internal static uint ByProgress(int progress) => (uint)(7000 + Math.Max(0, progress));

        public static uint? Next(Pal5GameData data, Pal5LuaDirector director, int flag5001)
        {
            // Prequel chapter flags do not encode script IDs. Only advance
            // automatically where a verified map event supplies the script.
            if (data.Profile == Pal5Profile.Prequel) return director.Context.StoryTrigger;
            var executed = director.ExecutedScripts;
            List<OrderedScript> ordered = Ordered(data);

            // Keep the story monotonic in chapter order. Flashback scripts
            // intentionally reset flag 5001 (m014_1 sets 28), which must not
            // make the driver replay chapter 7.
            OrderedScript? reached = null;
            foreach (OrderedScript item in ordered)
            {
                if (!executed.Contains(item.Id)) continue;
                if (reached == null || Compare(item, reached) > 0) reached = item;
            }

            uint flagCandidate = ByProgress(flag5001);
            OrderedScript? byFlag = ordered.FirstOrDefault(item => item.Id == flagCandidate);
            if (byFlag != null && !executed.Contains(byFlag.Id) &&
                (reached == null || Compare(byFlag, reached) > 0))
            {
                return byFlag.Id;
            }

            foreach (OrderedScript item in ordered)
            {
                if (reached != null && Compare(item, reached) <= 0) continue;
                if (executed.Contains(item.Id)) continue;
                return item.Id;
            }

            return null;
        }

        private static List<OrderedScript> Ordered(Pal5GameData data)
        {
            if (OrderCache.TryGetValue(data.Vfs.Root, out List<OrderedScript>? cached)) return cached;
            var list = new List<OrderedScript>();
            foreach (Pal5ScriptEntry entry in data.Scripts.Entries.Values)
            {
                if (!entry.RelativePath.StartsWith("script/mainline/", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (entry.Name.Contains("_touch", StringComparison.OrdinalIgnoreCase))
                    continue;
                Match match = OrderRegex.Match(entry.Name);
                if (match.Success)
                {
                    list.Add(new OrderedScript(entry.Id,
                        int.Parse(match.Groups[1].Value), int.Parse(match.Groups[2].Value),
                        match.Groups[3].Value));
                    continue;
                }

                match = SpecialRegex.Match(entry.Name);
                if (match.Success)
                {
                    list.Add(new OrderedScript(entry.Id,
                        int.Parse(match.Groups[1].Value), 1000, match.Groups[2].Value));
                }
            }

            list.Sort((a, b) => Compare(a, b));
            OrderCache[data.Vfs.Root] = list;
            return list;
        }

        private static int Compare(OrderedScript a, OrderedScript b)
        {
            int result = a.Chapter.CompareTo(b.Chapter);
            if (result != 0) return result;
            result = a.Part.CompareTo(b.Part);
            if (result != 0) return result;
            return string.Compare(a.Variant, b.Variant, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Choice scripts store the selected option in a flag other than 5001.
        /// Auto-pick the first option, then accept the next script's gate so
        /// the cutscene chain can continue without the EVT/gameplay layer.
        /// </summary>
        public static void SatisfyGate(Pal5GameData data, Pal5ScriptContext context, uint scriptId)
        {
            Pal5ScriptEntry? entry = data.Scripts.Find(scriptId);
            if (entry == null) return;
            string code = Pal5Gbk.Decode(data.Scripts.ReadSource(data.Vfs, scriptId));
            var lines = code.Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                int dash = lines[i].IndexOf("--", StringComparison.Ordinal);
                if (dash >= 0) lines[i] = lines[i][..dash];
            }

            code = string.Join('\n', lines);
            Match gate = GateRegex.Match(code);
            if (!gate.Success || !int.TryParse(gate.Groups[1].Value, out int flagId) || flagId == data.Profile.StoryFlag)
                return;
            if (context.FlagGet(flagId) != 0) return;

            Match equals = EqualsRegex.Match(code, gate.Index + gate.Length);
            int expected = equals.Success && int.TryParse(equals.Groups[1].Value, out int value) ? value : 1;
            context.FlagSet(flagId, expected);
            Console.WriteLine($"[PAL5] auto gate flag {flagId}={expected} for script {scriptId}");
        }
    }
}
