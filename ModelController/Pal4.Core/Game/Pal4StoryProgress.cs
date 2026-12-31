namespace Pal4.Core.Game
{
    using System;

    /// <summary>Chapter and short quest title for one story-progress value.</summary>
    public readonly record struct Pal4StoryInfo(string Chapter, string Title);

    /// <summary>
    /// Main-quest chapter table from <c>database.cpk</c> (<c>Pal4db.db</c>):
    /// progress (global slot 0) -> chapter + four-character quest title.
    /// </summary>
    public static class Pal4StoryProgress
    {
        private sealed record Entry(uint Progress, string Chapter, string Title);

        private static readonly Entry[] Entries =
        [
            new(20600, "第一章", "入世"),
            new(20700, "第一章", "初涉红尘"),
            new(20900, "第一章", "初涉红尘"),
            new(21600, "第一章", "初涉红尘"),
            new(21700, "第一章", "初涉红尘"),
            new(21800, "第一章", "初涉红尘"),
            new(21900, "第一章", "初涉红尘"),
            new(21901, "第一章", "徒惹官非"),
            new(22100, "第一章", "礼请天河"),
            new(22300, "第一章", "礼请天河"),
            new(30101, "第一章", "迷香梦绕"),
            new(30200, "第一章", "迷香梦绕"),
            new(30201, "第一章", "迷香梦绕"),
            new(30300, "第一章", "女萝平妖"),
            new(30900, "第一章", "女萝平妖"),
            new(31000, "第一章", "女萝平妖"),
            new(31200, "第一章", "女萝平妖"),
            new(31300, "第一章", "女萝平妖"),
            new(31400, "第一章", "女萝平妖"),
            new(31500, "第一章", "女萝平妖"),
            new(40100, "第一章", "女萝平妖"),
            new(40300, "第一章", "少年行"),
            new(40301, "第一章", "少年行"),
            new(40500, "第一章", "少年行"),
            new(40800, "第一章", "风水惊变"),
            new(41000, "第一章", "风水惊变"),
            new(41602, "第一章", "风水惊变"),
            new(50200, "第一章", "风水惊变"),
            new(50300, "第一章", "弦歌问情"),
            new(50400, "第一章", "弦歌问情"),
            new(50402, "第一章", "弦歌问情"),
            new(51100, "第一章", "弦歌问情"),
            new(51200, "第一章", "弦歌问情"),
            new(51600, "第一章", "弦歌问情"),
            new(60200, "第一章", "寻仙昆仑"),
            new(60300, "第二章", "寻仙昆仑"),
            new(60700, "第二章", "寻仙昆仑"),
            new(60901, "第二章", "寻仙昆仑"),
            new(61001, "第二章", "寻仙昆仑"),
            new(61002, "第二章", "幻境试炼"),
            new(61003, "第二章", "幻境试炼"),
            new(61004, "第二章", "幻境试炼"),
            new(61300, "第二章", "幻境试炼"),
            new(70200, "第二章", "御剑逍遥"),
            new(70400, "第二章", "御剑逍遥"),
            new(70500, "第二章", "御剑逍遥"),
            new(70600, "第二章", "御剑逍遥"),
            new(70900, "第二章", "御剑逍遥"),
            new(71200, "第二章", "叹沧桑"),
            new(71400, "第二章", "叹沧桑"),
            new(71500, "第二章", "寒剑夜鸣"),
            new(71900, "第二章", "寒剑夜鸣"),
            new(72200, "第二章", "寒剑夜鸣"),
            new(80100, "第二章", "寒剑夜鸣"),
            new(80400, "第二章", "寒剑夜鸣"),
            new(80600, "第二章", "心事难明"),
            new(80700, "第二章", "心事难明"),
            new(80800, "第二章", "心事难明"),
            new(81000, "第二章", "三寒器"),
            new(90100, "第二章", "三寒器"),
            new(90300, "第二章", "三寒器"),
            new(90400, "第二章", "为祸一方"),
            new(90800, "第二章", "为祸一方"),
            new(90900, "第二章", "为祸一方"),
            new(90901, "第二章", "万家同庆"),
            new(91000, "第二章", "万家同庆"),
            new(91200, "第二章", "万家同庆"),
            new(91300, "第二章", "万家同庆"),
            new(91400, "第二章", "义结金兰"),
            new(100100, "第二章", "义结金兰"),
            new(100200, "第二章", "义结金兰"),
            new(100300, "第二章", "义结金兰"),
            new(100500, "第二章", "神农仆众"),
            new(100700, "第二章", "神农仆众"),
            new(101100, "第二章", "神农仆众"),
            new(101400, "第二章", "神农仆众"),
            new(101500, "第二章", "神农仆众"),
            new(110200, "第二章", "非愿"),
            new(110300, "第二章", "非愿"),
            new(110500, "第二章", "水中妖界"),
            new(110600, "第二章", "水中妖界"),
            new(110700, "第二章", "水中妖界"),
            new(110701, "第二章", "相争难休"),
            new(120100, "第二章", "相争难休"),
            new(120200, "第二章", "相争难休"),
            new(120300, "第三章", "相争难休"),
            new(120400, "第三章", "仙妖乱"),
            new(120401, "第三章", "仙妖乱"),
            new(120500, "第三章", "仙妖乱"),
            new(120501, "第三章", "仙妖乱"),
            new(120800, "第三章", "仙妖乱"),
            new(121100, "第三章", "往事"),
            new(130100, "第三章", "往事"),
            new(130200, "第三章", "往事"),
            new(130201, "第三章", "龙颜怒"),
            new(130500, "第三章", "龙颜怒"),
            new(130501, "第三章", "龙颜怒"),
            new(130600, "第三章", "是昔流芳"),
            new(130700, "第三章", "是昔流芳"),
            new(131000, "第三章", "是昔流芳"),
            new(131200, "第三章", "是昔流芳"),
            new(131300, "第三章", "是昔流芳"),
            new(131500, "第三章", "心愿"),
            new(140100, "第三章", "心愿"),
            new(140101, "第三章", "心愿"),
            new(140700, "第三章", "心愿"),
            new(140701, "第三章", "妖界之主"),
            new(141201, "第三章", "妖界之主"),
            new(141400, "第三章", "琼华重梦"),
            new(141700, "第三章", "焚心以火"),
            new(150200, "第三章", "焚心以火"),
            new(160200, "第三章", "君莫思归"),
            new(160400, "第四章", "君莫思归"),
            new(160500, "第四章", "步虚词终"),
            new(160800, "第四章", "欢乐苦短"),
            new(160900, "第四章", "欢乐苦短"),
            new(161000, "第四章", "死生悠茫"),
            new(161100, "第四章", "死生悠茫"),
            new(161200, "第四章", "终局"),
        ];

        /// <summary>Resolves the chapter/title; empty before the first script tick.</summary>
        public static Pal4StoryInfo Resolve(uint progress)
        {
            if (progress == 0)
            {
                return new Pal4StoryInfo(string.Empty, string.Empty);
            }
            if (progress < Entries[0].Progress)
                return new Pal4StoryInfo("序章", string.Empty);

            Entry current = Entries[0];
            foreach (Entry entry in Entries)
            {
                if (entry.Progress <= progress) current = entry;
                else break;
            }

            return new Pal4StoryInfo(current.Chapter, current.Title);
        }

        /// <summary>Shared chapter/quest/map label for the HUD and save slots.</summary>
        public static string Describe(uint progress, string? scene, string? block)
        {
            Pal4StoryInfo info = Resolve(progress);
            string story = info.Chapter;
            if (info.Title.Length > 0) story = story.Length > 0 ? story + " · " + info.Title : info.Title;
            string area = Pal4AreaNames.Resolve(scene, block, progress);
            if (area.Length == 0 && !string.IsNullOrEmpty(scene))
                area = string.IsNullOrEmpty(block) ? scene : scene + "/" + block;
            return area.Length == 0 ? story : story.Length == 0 ? area : story + " · " + area;
        }
    }
}
