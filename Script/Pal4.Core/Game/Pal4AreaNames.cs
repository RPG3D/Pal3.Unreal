namespace Pal4.Core.Game
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// Short area names parsed from the original 83 save titles, used to make
    /// the story HUD less terse (e.g. 青鸾峰 / 女萝岩七层东).
    /// </summary>
    public static class Pal4AreaNames
    {
        private sealed record Entry(string Scene, string Block, uint Progress, string Title);

        private static readonly Entry[] Entries =
        [
            new("Q01", "Q01", 10300, "青鸾峰"),
            new("M01", "1", 10600, "石沉溪洞"),
            new("M01", "3", 11400, "石沉溪洞"),
            new("M02", "3", 20200, "紫云架底部"),
            new("M03", "1", 20800, "湖边树林"),
            new("M03", "1", 21600, "湖边树林"),
            new("Q03", "Q03S", 21900, "寿阳城"),
            new("M04", "1", 22300, "柳府"),
            new("M05", "1", 30500, "八公山"),
            new("M06", "4", 31100, "女萝岩七层东"),
            new("M05", "1", 40300, "八公山"),
            new("M07", "1", 40500, "前厅"),
            new("M07", "8", 50100, "通道四"),
            new("M07", "9", 50100, "碗丘山"),
            new("Q04", "Q04C", 50200, "陈州城"),
            new("M08", "1", 50402, "千佛塔一层"),
            new("M08", "5", 50600, "千佛塔八层"),
            new("Q05", "Q05", 51600, "播仙镇"),
            new("M09", "1", 60600, "紫微道"),
            new("M09", "2", 60600, "白灏道"),
            new("M09", "3", 60800, "寂玄道"),
            new("M10", "1", 61003, "须臾幻境－酒"),
            new("Q06", "Q06Q", 61300, "前山"),
            new("Q06", "Q06Q", 70500, "前山"),
            new("M11", "1", 70700, "月牙河谷"),
            new("Q06", "Q06Q", 71200, "前山"),
            new("Q06", "Q06H", 72200, "后山禁地"),
            new("Q06", "Q06H", 80700, "后山禁地"),
            new("M12", "1", 81100, "醉花荫"),
            new("M01", "3", 90100, "石沉溪洞"),
            new("Q09", "Q09", 90300, "即墨"),
            new("M13", "1", 90500, "狐仙居"),
            new("Q06", "QN05", 100101, "云天河房间"),
            new("M14", "1", 100400, "烈焰洞"),
            new("M14", "2", 101400, "月幽之境"),
            new("Q06", "Q06Q", 110200, "前山"),
            new("M03", "3", 110400, "百翎洲"),
            new("M20", "1", 120200, "剑林"),
            new("Q06", "QN05", 120500, "云天河房间"),
            new("Q06", "Q06Q", 120800, "前山"),
            new("M15", "1", 130200, "不周山"),
            new("M15", "1", 130201, "不周山"),
            new("M15", "2", 130201, "盘龙镇柱"),
            new("M15", "2", 130500, "盘龙镇柱"),
            new("Q11", "Q11Z", 130600, "转轮镜台"),
            new("M16", "1", 131000, "放逐渊"),
            new("Q13", "Q13", 131200, "酆都"),
            new("Q09", "Q09", 131300, "即墨"),
            new("M17", "1", 131500, "封神陵外围"),
            new("M17", "3", 131500, "南宫一层"),
            new("M17", "4", 131500, "南宫二层"),
            new("M17", "5", 131500, "封神宫一层"),
            new("M12", "1", 140100, "醉花荫"),
            new("M17", "5", 140100, "封神宫一层"),
            new("Q06", "Q06Q", 140100, "前山"),
            new("Q14", "BN06", 140701, "幻瞑宫"),
            new("M18", "1", 141800, "幻瞑界外围"),
            new("Q14", "Q14B", 150300, "旋梦"),
            new("M01", "3", 160500, "石沉溪洞"),
            new("Q01", "Q01", 160500, "青鸾峰"),
            new("Q01", "Q01Y", 160700, "青鸾峰"),
            new("Q01", "Q01Y", 160900, "青鸾峰"),
            new("Q01", "Q01", 161000, "青鸾峰"),
            new("Q05", "Q05P", 161100, "播仙镇"),
            new("M19", "1", 161200, "前山"),
            new("M19", "2", 161200, "卷云台"),
        ];

        private static readonly Dictionary<string, string> SceneTitles =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["Q02"] = "太平村",
                ["Q08"] = "醉花荫",
                ["Q10"] = "居巢国",
            };

        public static string Resolve(string? scene, string? block, uint progress)
        {
            if (string.IsNullOrEmpty(scene))
            {
                return string.Empty;
            }

            Entry? blockMatch = null;
            Entry? sceneMatch = null;
            Entry? sceneFirst = null;
            foreach (Entry entry in Entries)
            {
                if (!entry.Scene.Equals(scene, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                sceneFirst ??= entry;
                if (entry.Progress <= progress &&
                    (sceneMatch == null || entry.Progress > sceneMatch.Progress))
                {
                    sceneMatch = entry;
                }

                if (!string.IsNullOrEmpty(block) &&
                    entry.Block.Equals(block, StringComparison.OrdinalIgnoreCase) &&
                    entry.Progress <= progress &&
                    (blockMatch == null || entry.Progress > blockMatch.Progress))
                {
                    blockMatch = entry;
                }
            }

            if (blockMatch != null) return blockMatch.Title;
            if (sceneMatch != null) return sceneMatch.Title;
            if (sceneFirst != null) return sceneFirst.Title;
            return SceneTitles.TryGetValue(scene, out string? fallback) ? fallback : string.Empty;
        }
    }
}
