namespace Pal5.Core.Formats
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Net;
    using System.Numerics;
    using System.Text.RegularExpressions;
    using Pal5.Core.Archive;

    public sealed record Pal5Enemy(int Id, int ModelId, string Name, int Hp, Vector3 Scale)
    {
        // msdata rows used by CreateMonster point to teams, not directly to
        // the combatants. Keep repeated choices, e.g. 5702 -> 2, 5, 2.
        public int[] FieldTeams { get; init; } = Array.Empty<int>();
    }
    public sealed record Pal5PartyMember(int ModelId, string Name, int WeaponModel);
    public sealed record Pal5Team(int Id, int[] Members, uint Victory, uint Defeat, bool Boss)
    {
        // Lua may consume a one-shot trigger before battle.Begin. Without a
        // retreat continuation we must resolve its outcome before returning.
        public bool AllowsEscape => AllowsFieldEscape && Victory == 0 && Defeat == 0;
        public bool AllowsFieldEscape => !Boss && EscapeRate > 0;
        internal int EscapeRate { get; init; }
    }

    /// <summary>
    /// Small GBK config tables shipped under <c>Config/Data</c>: NPC id to
    /// model/name, dialogue strings, audio path lists and terrain texture ids.
    /// </summary>
    public sealed class Pal5ConfigTables
    {
        private static readonly Regex RowRegex = new(@"<row\b(?<attrs>[^>]*)/?>", RegexOptions.Compiled);
        private static readonly Regex IdRegex = new(@"\bid=""(?<value>[^""]*)""", RegexOptions.Compiled);
        private static readonly Regex NumberRegex = new(@"编号=""(?<value>[^""]*)""", RegexOptions.Compiled);
        private static readonly Regex BattleEndRegex = new(@"\s结束脚本=""(?<value>[^""]*)""", RegexOptions.Compiled);
        private readonly Dictionary<int, Pal5Team> _teams = new();
        private readonly Dictionary<int, Pal5Enemy> _enemies = new();
        private readonly Dictionary<int, Pal5PartyMember> _party = new();
        public Pal5PartyMember? PartyMember(int slot) => _party.GetValueOrDefault(slot);

        // Older saves used the ordinal NPC row as the party model. Repair
        // only that default, preserving explicit variants and unknown slots.
        public int PartyModel(int slot, int savedModel = 0)
        {
            int legacy = BitOperations.IsPow2(slot) ? NpcModel(BitOperations.Log2((uint)slot) + 1) ?? slot : slot;
            if (savedModel > 0 && savedModel != legacy) return savedModel;
            return PartyMember(slot)?.ModelId ?? legacy;
        }
        public Pal5Team? BattleTeam(int id) => _teams.GetValueOrDefault(id);
        internal IEnumerable<Pal5Enemy> Enemies => _enemies.Values;
        public Pal5Enemy? Enemy(int id) => _enemies.GetValueOrDefault(id);
        private static readonly Regex NpcModelRegex = new(@"模型id=""(?<value>[^""]*)""", RegexOptions.Compiled);
        private static readonly Regex NpcIdleRegex = new(@"默认动作=""(?<value>[^""]*)""", RegexOptions.Compiled);
        private static readonly Regex ScaleX = new(@"x缩放=""(?<value>[^""]*)""", RegexOptions.Compiled);
        private static readonly Regex ScaleY = new(@"y缩放=""(?<value>[^""]*)""", RegexOptions.Compiled);
        private static readonly Regex ScaleZ = new(@"z缩放=""(?<value>[^""]*)""", RegexOptions.Compiled);
        private static readonly Regex NpcNameRegex = new(@"名称=""(?<value>[^""]*)""", RegexOptions.Compiled);
        // Interaction/touch script bound to an NPC config row (8001..). The
        // leading whitespace avoids 创建脚本id / ai脚本id.
        private static readonly Regex NpcScriptRegex = new(@"\s脚本id=""(?<value>[^""]*)""", RegexOptions.Compiled);
        private static readonly Regex StrRegex = new(@"\bstr=""(?<value>[^""]*)""", RegexOptions.Compiled);
        private static readonly Regex QuestNameRegex = new(@"\s名字=""(?<value>[^""]*)""", RegexOptions.Compiled);
        private static readonly Regex DescriptionRegex = new(@"说明=""(?<value>[^""]*)""", RegexOptions.Compiled);
        private readonly Dictionary<int, string> _questNames = new();
        public string? QuestName(int id) => _questNames.GetValueOrDefault(id);
        private readonly Dictionary<int, string> _questHints = new();
        private static readonly Regex MapIdRegex = new(@"地图id=""(?<value>[^""]*)""", RegexOptions.Compiled);
        private static readonly Regex MapNameRegex = new(@"名称=""(?<value>[^""]*)""", RegexOptions.Compiled);
        private static readonly Regex MapLinkRegex = new(@"地图(?<index>[1-5])=""(?<value>[^""]*)""", RegexOptions.Compiled);

        public Dictionary<int, Vector3> NpcScales { get; } = new();
        public Dictionary<int, int> NpcIdleAnimations { get; } = new();
        public Dictionary<int, int> NpcModels { get; } = new();
        public Dictionary<int, uint> NpcScripts { get; } = new();
        public Dictionary<int, string> NpcNames { get; } = new();
        public Dictionary<int, string> Strings { get; } = new();
        public Dictionary<int, string> MapNames { get; } = new();
        public Dictionary<int, string> MusicPaths { get; } = new();
        public Dictionary<int, string> SoundPaths { get; } = new();
        public Dictionary<string, int> TerrainTextureIds { get; } = new(StringComparer.OrdinalIgnoreCase);
        public List<string> TerrainTextureNames { get; } = new();
        public IReadOnlyDictionary<int, Pal5GrassTexture> GrassTextures { get; private set; } =
            new Dictionary<int, Pal5GrassTexture>();

        public static Pal5ConfigTables Load(Pal5Vfs vfs)
        {
            var tables = new Pal5ConfigTables();
            tables.LoadNpcData(vfs);
            tables.LoadStrings(vfs);
            tables.LoadScriptStrings(vfs);
            tables.LoadMapNames(vfs);
            tables.LoadQuestHints(vfs);
            tables.LoadBattles(vfs);
            tables.LoadParty(vfs);
            tables.LoadPathList(vfs, "/Config/Data/music.lst", tables.MusicPaths);
            tables.LoadPathList(vfs, "/Config/Data/sound.lst", tables.SoundPaths);
            tables.LoadTerrainTextures(vfs);
            tables.GrassTextures = Pal5GrassTexture.Load(vfs);
            return tables;
        }

        public int? NpcModel(int npcId) => NpcModels.TryGetValue(npcId, out int id) ? id : null;

        public uint? NpcScript(int npcId) => NpcScripts.TryGetValue(npcId, out uint id) && id > 0 ? id : null;

        public string? NpcName(int npcId) => NpcNames.TryGetValue(npcId, out string? name) ? name : null;

        public string? String(int id) => Strings.TryGetValue(id, out string? text) ? text : null;

        public string? MapName(int mapId) => MapNames.TryGetValue(mapId, out string? name) ? name : null;

        private readonly Dictionary<int, int> _terrainMaterials = new();
        public int TerrainMaterial(int textureId) => _terrainMaterials.GetValueOrDefault(textureId, -1);

        public string? TerrainTexture(int textureId) =>
            textureId >= 0 && textureId < TerrainTextureNames.Count ? TerrainTextureNames[textureId] : null;

        private void LoadNpcData(Pal5Vfs vfs)
        {
            if (!vfs.Exists("/Config/Data/npcdata.xml")) return;
            string text = Pal5Gbk.Decode(vfs.ReadAllBytes("/Config/Data/npcdata.xml"));
            foreach (Match row in RowRegex.Matches(text))
            {
                string attrs = row.Groups["attrs"].Value;
                if (!TryAttribute(NumberRegex, attrs, out int id)) continue;
                NpcScales[id] = ReadScale(attrs);
                if (TryAttribute(NpcIdleRegex, attrs, out int idle)) NpcIdleAnimations[id] = idle;
                if (TryAttribute(NpcModelRegex, attrs, out int model)) NpcModels[id] = model;
                if (TryAttribute(NpcScriptRegex, attrs, out int script) && script > 0) NpcScripts[id] = (uint)script;
                if (TryAttribute(NpcNameRegex, attrs, out string name)) NpcNames[id] = WebUtility.HtmlDecode(name);
            }
        }

        private void LoadStrings(Pal5Vfs vfs)
        {
            if (!vfs.Exists("/Config/Data/str.xml")) return;
            string text = Pal5Gbk.Decode(vfs.ReadAllBytes("/Config/Data/str.xml"));
            foreach (Match row in RowRegex.Matches(text))
            {
                string attrs = row.Groups["attrs"].Value;
                if (!TryAttribute(IdRegex, attrs, out int id)) continue;
                if (TryAttribute(StrRegex, attrs, out string value)) Strings[id] = WebUtility.HtmlDecode(value);
            }
        }

        // Both games keep short prompts and options in a separate, GBK
        // numeric table. Section names group the rows but are not part of the ID.
        private void LoadScriptStrings(Pal5Vfs vfs)
        {
            const string path = "/Config/Data/stringlist.ini";
            if (!vfs.Exists(path)) return;
            foreach (string line in Pal5Gbk.Decode(vfs.ReadAllBytes(path)).Split('\n'))
            {
                int separator = line.IndexOf('=');
                if (separator <= 0 || !int.TryParse(line.AsSpan(0, separator).Trim(),
                        NumberStyles.None, CultureInfo.InvariantCulture, out int id)) continue;
                // Keep any '=' in the text and prefer str.xml if a mod supplies both.
                Strings.TryAdd(id, line[(separator + 1)..].Trim());
            }
        }

        public string? QuestHint(int id) => _questHints.TryGetValue(id, out var hint) ? hint : null;

        // Retail percentages include fractional values (e.g. 26.46).
        private static Vector3 ReadScale(string attrs)
        {
            float Scale(Regex key) => TryAttribute(key, attrs, out string raw) &&
                float.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out float value) &&
                float.IsFinite(value) && value > 0 ? value / 100f : 1f;
            return new(Scale(ScaleX), Scale(ScaleY), Scale(ScaleZ));
        }

        // cdata is keyed by the party bit, not the NPC row or mesh ID.
        private void LoadParty(Pal5Vfs vfs)
        {
            const string characters = "/Config/Data/cdata.xml", weapons = "/Config/Data/weapon.xml";
            if (!vfs.Exists(characters)) return;
            var item = new Regex(@"\s武器=""(?<value>\d+)""");
            var models = new Dictionary<int, int>();
            string weaponData = vfs.Exists(weapons) ? Pal5Gbk.Decode(vfs.ReadAllBytes(weapons)) : string.Empty;
            foreach (Match row in RowRegex.Matches(weaponData))
                if (TryAttribute(NumberRegex, row.Value, out int id) &&
                    TryAttribute(NpcModelRegex, row.Value, out int model) && model > 0)
                    models[id] = model;
            foreach (Match row in RowRegex.Matches(Pal5Gbk.Decode(vfs.ReadAllBytes(characters))))
            {
                if (!TryAttribute(NumberRegex, row.Value, out int slot) || !BitOperations.IsPow2(slot) ||
                    !TryAttribute(NpcModelRegex, row.Value, out int model) || model <= 0) continue;
                TryAttribute(NpcNameRegex, row.Value, out string name);
                TryAttribute(item, row.Value, out int weapon);
                _party[slot] = new(model, WebUtility.HtmlDecode(name), models.GetValueOrDefault(weapon));
            }
        }

        private void LoadBattles(Pal5Vfs vfs)
        {
            const string path = "/Config/Data/mstteam.xml";
            if (!vfs.Exists(path)) return;
            var members = new Regex(@"\s怪物[1-5]=""(?<id>\d+)""");
            var defeat = new Regex(@"\s失败脚本=""(?<value>\d+)""");
            var escape = new Regex(@"\s逃跑成功率=""(?<value>\d+)""");
            foreach (Match row in RowRegex.Matches(Pal5Gbk.Decode(vfs.ReadAllBytes(path))))
            {
                string attrs = row.Groups["attrs"].Value;
                if (!TryAttribute(NumberRegex, attrs, out int team)) continue;
                TryAttribute(BattleEndRegex, attrs, out int win);
                TryAttribute(defeat, attrs, out int lose);
                var ids = new List<int>(5);
                foreach (Match m in members.Matches(attrs))
                    if (int.TryParse(m.Groups["id"].Value, out int id) && id > 0) ids.Add(id);
                bool boss = attrs.Contains("挑战=\"1\"", StringComparison.Ordinal);
                TryAttribute(escape, attrs, out int rate);
                _teams[team] = new(team, ids.ToArray(), (uint)Math.Max(0, win), (uint)Math.Max(0, lose), boss)
                {
                    EscapeRate = rate
                };
            }
            const string monsters = "/Config/Data/msdata.xml";
            if (!vfs.Exists(monsters)) return;
            var health = new Regex(@"\shp=""(?<value>[^""]*)""");
            var group = new Regex(@"\s怪物组[1-3]=""(?<id>\d+)""");
            foreach (Match row in RowRegex.Matches(Pal5Gbk.Decode(vfs.ReadAllBytes(monsters))))
            {
                string attrs = row.Groups["attrs"].Value;
                if (!TryAttribute(NumberRegex, attrs, out int id) ||
                    !TryAttribute(NpcModelRegex, attrs, out int model) || model <= 0) continue;
                TryAttribute(health, attrs, out int hp);
                TryAttribute(NpcNameRegex, attrs, out string name);
                var choices = new List<int>(3);
                foreach (Match match in group.Matches(attrs))
                    if (int.TryParse(match.Groups["id"].Value, out int choice) &&
                        BattleTeam(choice) is { Members.Length: > 0 }) choices.Add(choice);
                _enemies[id] = new(id, model, WebUtility.HtmlDecode(name), hp, ReadScale(attrs))
                    { FieldTeams = choices.ToArray() };
            }
        }

        private void LoadQuestHints(Pal5Vfs vfs)
        {
            const string path = "/Config/Data/journal.xml";
            if (!vfs.Exists(path)) return;
            string text = Pal5Gbk.Decode(vfs.ReadAllBytes(path));
            foreach (Match row in RowRegex.Matches(text))
            {
                string attrs = row.Groups["attrs"].Value;
                if (!TryAttribute(NumberRegex, attrs, out int id)) continue;
                if (TryAttribute(QuestNameRegex, attrs, out string name))
                    _questNames[id] = WebUtility.HtmlDecode(name).Trim();
                if (TryAttribute(DescriptionRegex, attrs, out string hint) && !string.IsNullOrWhiteSpace(hint))
                    _questHints[id] = WebUtility.HtmlDecode(hint).Trim();
            }
        }

        private void LoadMapNames(Pal5Vfs vfs)
        {
            if (!vfs.Exists("/Config/Data/map.xml")) return;
            string text = Pal5Gbk.Decode(vfs.ReadAllBytes("/Config/Data/map.xml"));
            foreach (Match row in RowRegex.Matches(text))
            {
                string attrs = row.Groups["attrs"].Value;
                if (!TryAttribute(MapIdRegex, attrs, out int _)) continue;
                if (!TryAttribute(MapNameRegex, attrs, out string name)) continue;
                name = WebUtility.HtmlDecode(name);
                // map.xml rows describe an area and list its scene maps in
                // 地图1..地图5; scene_map 24 (kuangfengzhai) belongs to area 1
                // (狂风寨), so index the listed ids, not the area id.
                foreach (Match link in MapLinkRegex.Matches(attrs))
                {
                    if (int.TryParse(link.Groups["value"].Value, out int mapId) && mapId > 0)
                        MapNames[mapId] = name;
                }
            }
        }

        private void LoadPathList(Pal5Vfs vfs, string vfsPath, Dictionary<int, string> target)
        {
            if (!vfs.Exists(vfsPath)) return;
            string text = Pal5Gbk.Decode(vfs.ReadAllBytes(vfsPath));
            foreach (string rawLine in text.Split('\n'))
            {
                string line = rawLine.Trim().TrimEnd('\r');
                if (line.Length == 0) continue;
                int comma = line.IndexOf(',');
                if (comma <= 0) continue;
                if (!int.TryParse(line[..comma].Trim(), out int id)) continue;
                target[id] = line[(comma + 1)..].Trim().Replace('\\', '/');
            }
        }

        private void LoadTerrainTextures(Pal5Vfs vfs)
        {
            const string path = "/Config/Data/T_textureConfig.ini";
            if (!vfs.Exists(path)) return;
            string text = Pal5Gbk.Decode(vfs.ReadAllBytes(path));
            string section = string.Empty;
            int? textureId = null, materialId = null;
            foreach (string rawLine in text.Split('\n'))
            {
                string line = rawLine.Trim().TrimEnd('\r');
                if (line.Length == 0) continue;
                if (line.StartsWith('[') && line.EndsWith(']'))
                {
                    if (section.Length > 0 && textureId is int previous)
                    {
                        AddTerrainTexture(section, previous, materialId);
                    }

                    section = line[1..^1].Trim();
                    textureId = materialId = null;
                    continue;
                }

                int equals = line.IndexOf('=');
                if (equals <= 0) continue;
                if (!int.TryParse(line[(equals + 1)..].Trim(), out int parsed)) continue;
                switch (line[..equals].Trim())
                {
                    case "TextureID": textureId = parsed; break;
                    case "MaterialID": materialId = parsed; break;
                }
            }

            if (section.Length > 0 && textureId is int last) AddTerrainTexture(section, last, materialId);
        }

        private void AddTerrainTexture(string name, int textureId, int? materialId)
        {
            if (materialId.HasValue) _terrainMaterials[textureId] = materialId.Value;
            TerrainTextureIds[name] = textureId;
            while (TerrainTextureNames.Count <= textureId) TerrainTextureNames.Add(string.Empty);
            TerrainTextureNames[textureId] = name;
        }

        private static bool TryAttribute(Regex regex, string attributes, out int value)
        {
            value = 0;
            Match match = regex.Match(attributes);
            return match.Success && int.TryParse(match.Groups["value"].Value, NumberStyles.Integer,
                CultureInfo.InvariantCulture, out value);
        }

        private static bool TryAttribute(Regex regex, string attributes, out string value)
        {
            Match match = regex.Match(attributes);
            value = match.Success ? match.Groups["value"].Value : string.Empty;
            return match.Success;
        }
    }
}
