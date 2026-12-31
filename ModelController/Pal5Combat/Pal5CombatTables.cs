using System.Globalization;
using System.Text.RegularExpressions;
using Pal5.Core.Archive;
using Pal5.Core.Formats;
using Pal5.Core.Game;

namespace Pal5.Combat;

public sealed class Pal5HeroRow
{
    public int SlotId;
    public uint ModelId;
    public string Name = string.Empty;
    public int Level = 1;
    public int Str;
    public int Con;
    public int Spd;
    public int Mag;
    public int Luck;
    public int InitialHit;
    public int InitialDodge;
    public int InitialBlock;
    public int InitialCrit;
    public int InitialCombo;
    public int WeaponId;
}

public sealed class Pal5LevelRow
{
    public int Level;
    public int Exp;
    public int[,] Stats = new int[4, 5]; // [charIndex 0..3, 0=力 1=体 2=速 3=术 4=运]
}

public sealed class Pal5MonsterRow
{
    public int Id;
    public string Name = string.Empty;
    public uint ModelId;
    public int DefaultAnimation = 200;
    /// <summary>Retail msdata x/y/z缩放 percentages converted to multipliers.</summary>
    public float ScaleX = 1f;
    public float ScaleY = 1f;
    public float ScaleZ = 1f;
    public float UniformScale => (ScaleX + ScaleY + ScaleZ) / 3f;
    public int Level = 1;
    public float Hp = 100f;
    public float PhysicalAttack = 15f;
    public float MagicAttack = 5f;
    public float Defense = 5f;
    public float MagicDefense = 5f;
    public float Speed = 30f;
    public float Hit = 100f;
    public float Dodge;
    public float Block;
    public float CritRate;
    public float ComboRate;
    public int WeakElement;
    public int SelfElement;
    public int AttackElement;
    public int Exp;
    public int Money;
    public int AiScript;
    public int Drop1;
    public int Drop2;
    /// <summary>Roaming-monster template rows (e.g. 5701) map to 3 battle team variants.</summary>
    public int[] GroupTeams = new int[3];
    public bool IsRoamTemplate => GroupTeams[0] > 0 || GroupTeams[1] > 0 || GroupTeams[2] > 0;
}

public sealed class Pal5TeamRow
{
    public int Id;
    public int StartScript;
    public int EndScript;
    public int FailScript;
    public float EscapeRate;
    public int[] Monsters = new int[5];
    public int[] Positions = new int[5];
    public int Rotation;
    public bool BossFlag;
    public string Composition = string.Empty;
}

public sealed class Pal5SkillRow
{
    public int Id;
    public string Name = string.Empty;
    public int Type;
    public int Element;
    public float Mp;
    public float Power;
    public float QiGain;
    public int Target;
    public int Side;
    public int UseType;
}

public sealed class Pal5StateRow
{
    public int Id;
    public string Name = string.Empty;
    public int Effect;
}

/// <summary>
/// PAL5 combat tables parsed from Config/Data/*.xml. Kept in DotNetPal's
/// shared adapter project so SharpDemo's read-only Pal5ConfigTables is untouched.
/// </summary>
public sealed class Pal5CombatTables
{
    private static readonly Regex RowRegex = new(@"<row\b(?<attrs>[^>]*)/?>", RegexOptions.Compiled);
    private static readonly Regex AttrRegex = new(@"([^\s=]+)=""([^""]*)""", RegexOptions.Compiled);

    public Dictionary<int, Pal5HeroRow> Heroes { get; } = new();
    public Dictionary<uint, Pal5MonsterRow> Monsters { get; } = new();
    public Dictionary<int, Pal5TeamRow> Teams { get; } = new();
    public Dictionary<int, Pal5SkillRow> Skills { get; } = new();
    public Dictionary<int, Pal5StateRow> States { get; } = new();
    public Dictionary<int, Pal5LevelRow> Levels { get; } = new();
    public Dictionary<int, int> HeroSlotToCharIndex { get; } = new();

    public static Pal5CombatTables Load(Pal5GameData data)
    {
        var tables = new Pal5CombatTables();
        tables.LoadHeroes(data.Vfs);
        tables.LoadLevels(data.Vfs);
        tables.LoadMonsters(data.Vfs);
        tables.LoadTeams(data.Vfs);
        tables.LoadSkills(data.Vfs);
        tables.LoadStates(data.Vfs);
        return tables;
    }

    private static Dictionary<string, string> ParseAttrs(string attrs)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (Match match in AttrRegex.Matches(attrs))
            result[match.Groups[1].Value] = System.Net.WebUtility.HtmlDecode(match.Groups[2].Value);
        return result;
    }

    private static string Attr(Dictionary<string, string> row, string key) =>
        row.TryGetValue(key, out string? value) ? value.Trim() : string.Empty;

    private static int Int(Dictionary<string, string> row, string key, int fallback = 0) =>
        int.TryParse(Attr(row, key), NumberStyles.Integer, CultureInfo.InvariantCulture, out int value)
            ? value : fallback;

    private static uint UInt(Dictionary<string, string> row, string key, uint fallback = 0) =>
        uint.TryParse(Attr(row, key), NumberStyles.Integer, CultureInfo.InvariantCulture, out uint value)
            ? value : fallback;

    private static float Float(Dictionary<string, string> row, string key, float fallback = 0f) =>
        float.TryParse(Attr(row, key), NumberStyles.Float, CultureInfo.InvariantCulture, out float value)
            ? value : fallback;

    private static float ScalePercent(Dictionary<string, string> row, string key)
    {
        float value = Float(row, key);
        return float.IsFinite(value) && value > 0f ? value / 100f : 1f;
    }

    private string? ReadText(Pal5Vfs vfs, string path)
    {
        try
        {
            if (!vfs.Exists(path)) return null;
            return Pal5Gbk.Decode(vfs.ReadAllBytes(path));
        }
        catch (Exception)
        {
            return null;
        }
    }

    private void LoadHeroes(Pal5Vfs vfs)
    {
        string? text = ReadText(vfs, "/Config/Data/cdata.xml");
        if (text == null) return;
        int order = 0;
        foreach (Match match in RowRegex.Matches(text))
        {
            Dictionary<string, string> row = ParseAttrs(match.Groups["attrs"].Value);
            int slot = Int(row, "编号");
            if (slot <= 0) continue;
            order++;
            var hero = new Pal5HeroRow
            {
                SlotId = slot,
                ModelId = UInt(row, "模型id"),
                Name = Attr(row, "名称"),
                Level = Int(row, "等级", 1),
                Str = Int(row, "力"),
                Con = Int(row, "体"),
                Spd = Int(row, "速"),
                Mag = Int(row, "术"),
                Luck = Int(row, "运"),
                InitialHit = Int(row, "初始命中率", 10),
                InitialDodge = Int(row, "初始闪避率", 5),
                InitialBlock = Int(row, "初始格挡率", 10),
                InitialCrit = Int(row, "初始爆击率", 10),
                InitialCombo = Int(row, "初始连击率", 10),
                WeaponId = Int(row, "武器"),
            };
            Heroes[slot] = hero;
            HeroSlotToCharIndex[slot] = order;
        }
    }

    private void LoadLevels(Pal5Vfs vfs)
    {
        string? text = ReadText(vfs, "/Config/Data/level.xml");
        if (text == null) return;
        foreach (Match match in RowRegex.Matches(text))
        {
            Dictionary<string, string> row = ParseAttrs(match.Groups["attrs"].Value);
            int level = Int(row, "等级lv");
            if (level <= 0) level = Int(row, "等级");
            if (level <= 0) continue;
            var data = new Pal5LevelRow { Level = level, Exp = Int(row, "所需经验") };
            for (int c = 0; c < 4; c++)
            {
                int n = c + 1;
                data.Stats[c, 0] = Int(row, $"力{n}");
                data.Stats[c, 1] = Int(row, $"体{n}");
                data.Stats[c, 2] = Int(row, $"速{n}");
                data.Stats[c, 3] = Int(row, $"术{n}");
                data.Stats[c, 4] = Int(row, $"运{n}");
            }
            Levels[level] = data;
        }
    }

    private void LoadMonsters(Pal5Vfs vfs)
    {
        string? text = ReadText(vfs, "/Config/Data/msdata.xml");
        if (text == null) return;
        foreach (Match match in RowRegex.Matches(text))
        {
            Dictionary<string, string> row = ParseAttrs(match.Groups["attrs"].Value);
            int id = Int(row, "编号");
            if (id <= 0) continue;
            var monster = new Pal5MonsterRow
            {
                Id = id,
                Name = Attr(row, "名称"),
                ModelId = UInt(row, "模型id"),
                DefaultAnimation = Int(row, "默认动作", 200),
                ScaleX = ScalePercent(row, "x缩放"),
                ScaleY = ScalePercent(row, "y缩放"),
                ScaleZ = ScalePercent(row, "z缩放"),
                Level = Int(row, "等级", 1),
                Hp = Float(row, "hp", 100f),
                PhysicalAttack = Float(row, "物攻", 15f),
                MagicAttack = Float(row, "仙攻", 5f),
                Defense = Float(row, "防御", 5f),
                MagicDefense = Float(row, "仙防", 5f),
                Speed = Float(row, "身法", 30f),
                Hit = Float(row, "命中", 100f),
                Dodge = Float(row, "闪避"),
                Block = Float(row, "招架"),
                CritRate = Float(row, "爆击率"),
                ComboRate = Float(row, "连击率"),
                WeakElement = Int(row, "弱点属性"),
                SelfElement = Int(row, "自身属性"),
                AttackElement = Int(row, "物攻属性"),
                Exp = Int(row, "exp"),
                Money = Int(row, "钱"),
                AiScript = Int(row, "ai脚本id"),
                Drop1 = Int(row, "掉落1id"),
                Drop2 = Int(row, "掉落2id"),
            };
            for (int g = 0; g < 3; g++)
                monster.GroupTeams[g] = Int(row, $"怪物组{g + 1}");
            Monsters[(uint)id] = monster;
        }
    }

    private void LoadTeams(Pal5Vfs vfs)
    {
        string? text = ReadText(vfs, "/Config/Data/mstteam.xml");
        if (text == null) return;
        foreach (Match match in RowRegex.Matches(text))
        {
            Dictionary<string, string> row = ParseAttrs(match.Groups["attrs"].Value);
            int id = Int(row, "编号");
            if (id <= 0) continue;
            var team = new Pal5TeamRow
            {
                Id = id,
                StartScript = Int(row, "开始脚本"),
                EndScript = Int(row, "结束脚本"),
                FailScript = Int(row, "失败脚本"),
                EscapeRate = Float(row, "逃跑成功率"),
                Rotation = Int(row, "旋转角度"),
                BossFlag = Attr(row, "挑战") == "1",
                Composition = Attr(row, "组成"),
            };
            for (int i = 0; i < 5; i++)
            {
                team.Monsters[i] = Int(row, $"怪物{i + 1}");
                team.Positions[i] = Int(row, $"位置{i + 1}");
            }
            Teams[id] = team;
        }
    }

    private void LoadSkills(Pal5Vfs vfs)
    {
        string? text = ReadText(vfs, "/Config/Data/skill.xml");
        if (text == null) return;
        foreach (Match match in RowRegex.Matches(text))
        {
            Dictionary<string, string> row = ParseAttrs(match.Groups["attrs"].Value);
            int id = Int(row, "编号");
            if (id <= 0) continue;
            Skills[id] = new Pal5SkillRow
            {
                Id = id,
                Name = Attr(row, "名称"),
                Type = Int(row, "类型"),
                Element = Int(row, "属性"),
                Mp = Float(row, "mp"),
                Power = Float(row, "威力"),
                QiGain = Float(row, "回气"),
                Target = Int(row, "对象"),
                Side = Int(row, "敌我"),
                UseType = Int(row, "使用方式"),
            };
        }
    }

    private void LoadStates(Pal5Vfs vfs)
    {
        string? text = ReadText(vfs, "/Config/Data/state.xml");
        if (text == null) return;
        foreach (Match match in RowRegex.Matches(text))
        {
            Dictionary<string, string> row = ParseAttrs(match.Groups["attrs"].Value);
            int id = Int(row, "编号");
            if (id < 0) continue;
            States[id] = new Pal5StateRow { Id = id, Name = Attr(row, "名称"), Effect = Int(row, "特效") };
        }
    }
}
