namespace Pal5.Core.Game
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.IO;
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
        /// <summary>A synthetic gate value the chain applied to unlock the next script.</summary>
        public readonly record struct Pal5GateOverride(int Flag, int Value);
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

        /// <summary>Chapter/part of a mainline script, for outlines and reports.</summary>
        public static (int Chapter, int Part, string Variant)? Describe(Pal5GameData data, uint scriptId)
        {
            Pal5ScriptEntry? entry = data.Scripts.Find(scriptId);
            if (entry == null ||
                !entry.RelativePath.StartsWith("script/mainline/", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            Match match = OrderRegex.Match(entry.Name);
            if (match.Success)
            {
                return (int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture),
                    int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture),
                    match.Groups[3].Value);
            }

            match = SpecialRegex.Match(entry.Name);
            return match.Success
                ? (int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture), 1000, match.Groups[2].Value)
                : null;
        }

        /// <summary>The ordered mainline script list (id, name, chapter, part).</summary>
        public static IReadOnlyList<(uint Id, string Name, int Chapter, int Part, string Variant)> Mainline(
            Pal5GameData data) =>
            Ordered(data).Select(item => (item.Id, data.Scripts.Find(item.Id)?.Name ?? string.Empty,
                item.Chapter, item.Part, item.Variant)).ToList();

        public static uint? Next(Pal5GameData data, Pal5LuaDirector director, int flag5001,
            IReadOnlySet<uint>? skip = null)
        {
            // Prequel chapter flags do not encode script IDs. Only advance
            // automatically where a verified map event supplies the script.
            if (data.Profile == Pal5Profile.Prequel) return director.Context.StoryTrigger;
            IReadOnlySet<uint> executed = director.ExecutedScripts;
            bool Done(uint id) => executed.Contains(id) || skip?.Contains(id) == true;
            List<OrderedScript> ordered = Ordered(data);

            // Keep the story monotonic in chapter order. Flashback scripts
            // intentionally reset flag 5001 (m014_1 sets 28), which must not
            // make the driver replay chapter 7. A script that only ran inside
            // another script (m038_1 called by m037_6, m038_plus called by the
            // map script) is not a sequence marker: counting it would make the
            // chapter's auxiliary script hide its numbered parts.
            IReadOnlySet<uint> nested = director.NestedScripts;
            OrderedScript? reached = null;
            foreach (OrderedScript item in ordered)
            {
                if (!executed.Contains(item.Id) || nested.Contains(item.Id)) continue;
                // Auxiliary scripts (part 1000: _choose/_sign/_stop/_plus) run
                // in the middle of a chapter. They are candidates, but must not
                // become the chapter's "last executed" marker: that marker is
                // what hid m038_2..8 behind m038_plus, including after loading
                // a save (nested state is not persisted).
                if (item.Part >= 1000) continue;
                if (reached == null || Compare(item, reached) > 0) reached = item;
            }

            uint flagCandidate = ByProgress(flag5001);
            OrderedScript? byFlag = ordered.FirstOrDefault(item => item.Id == flagCandidate);
            // The 7000+flag shortcut only holds while chapters use the flat
            // 7000+ ids. From chapter 25 the ids move into the 9xxx range, so
            // flag 82 would point at m025_1 and skip m019_3..m024 entirely.
            // Accept the shortcut only for the current or next chapter; the
            // ordered list is authoritative otherwise.
            bool adjacent = byFlag != null && (reached == null || byFlag.Chapter <= reached.Chapter + 1);
            if (byFlag != null && adjacent && !Done(byFlag.Id) &&
                (reached == null || Compare(byFlag, reached) > 0))
            {
                return byFlag.Id;
            }

            foreach (OrderedScript item in ordered)
            {
                if (reached != null && Compare(item, reached) <= 0) continue;
                if (Done(item.Id)) continue;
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
        /// Returns the synthetic flag when one was written, so a chain report
        /// can tell an authored transition from a forced one.
        /// </summary>
        public static Pal5GateOverride? SatisfyGate(Pal5GameData data, Pal5ScriptContext context, uint scriptId)
        {
            Pal5ScriptEntry? entry = data.Scripts.Find(scriptId);
            if (entry == null) return null;
            byte[] source;
            try
            {
                source = data.Scripts.ReadSource(data.Vfs, scriptId);
            }
            catch (Exception error) when (error is IOException or FileNotFoundException)
            {
                return null;
            }

            string code = Pal5Gbk.Decode(source);
            var lines = code.Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                int dash = lines[i].IndexOf("--", StringComparison.Ordinal);
                if (dash >= 0) lines[i] = lines[i][..dash];
            }

            code = string.Join('\n', lines);
            Match gate = GateRegex.Match(code);
            if (!gate.Success || !int.TryParse(gate.Groups[1].Value, out int flagId) || flagId == data.Profile.StoryFlag)
                return null;
            if (context.FlagGet(flagId) != 0) return null;

            Match equals = EqualsRegex.Match(code, gate.Index + gate.Length);
            int expected = equals.Success && int.TryParse(equals.Groups[1].Value, out int value) ? value : 1;
            context.FlagSet(flagId, expected);
            Console.WriteLine($"[PAL5] auto gate flag {flagId}={expected} for script {scriptId}");
            return new Pal5GateOverride(flagId, expected);
        }
    }
}
