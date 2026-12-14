namespace Pal5.Core.Game;

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;

// Only expose verified playable handoffs. A flag alone cannot distinguish
// the village and the mountain, or reconstruct the party and quest state.
public sealed record Pal5StoryPoint(int Map, int Progress, string Label, uint? DebugExit = null)
{
    public static IReadOnlyList<Pal5StoryPoint> For(Pal5Profile profile) =>
        profile == Pal5Profile.Prequel ? Prequel : Original;

    private static readonly Pal5StoryPoint[] Original =
    [
        new(14, 2, "苍木山 · 找马成换岗"),
        new(24, 6, "狂风寨 · 雨柔醒来，出寨采药", 30001),
        new(7, 6, "猿啼峰 · 山脚会合"),
        new(7, 7, "猿啼峰 · 与雨柔一同上山"),
        new(7, 9, "猿啼峰 · 取得凤鸣草，下山"),
        new(24, 11, "狂风寨 · 去大厅查看"),
        new(24, 12, "狂风寨 · 去山门迎战唐家"),
        new(14, 13, "苍木山 · 下山去青荷镇还笛", 30005),
        new(5, 13, "青荷镇 · 到唐府还笛"),
        new(5, 14, "青荷镇 · 到酒坊买酒"),
        new(5, 15, "青荷镇 · 夜探唐府"),
        new(11, 17, "酒窖 · 寻找好酒"),
        new(11, 18, "酒窖 · 从密道离开", 30079),
        new(20, 19, "灌木原野 · 寻找黄狗"),
        // 各章起点：由 `Pal5.Cli story --report` 的 checkpoint 候选生成
        // （每章第一个可存档且有地图事件可继续的段末），2026-12-14 由 check-saves 验证。
        new(5, 22, "第5章 · 临险境塞翁失马·一 · 青荷镇"),
        new(65, 26, "第6章 · 入魔窟楚相断蛇·一 · 人界山洞"),
        new(14, 29, "第7章 · 穷心计上官寻衅·一 · 苍木山"),
        new(5, 32, "第8章 · 举山寨云凡求亲·一 · 青荷镇"),
        new(102, 35, "第9章 · 闻惊变净天再现·二 · 青荷镇"),
        new(31, 37, "第10章 · 布迷雾恶林劫囚·一 · 荒石岗"),
        new(34, 39, "第11章 · 查疫情丹枫秋色·一 · 开封"),
        new(16, 44, "第12章 · 觅霜刃长离剑鸣·二 · 藏幽窟"),
        new(34, 46, "第13章 · 游汴京溪云初起·一 · 开封"),
        new(103, 52, "第14章 · 望雪岭落日沉阁·一 · 折剑山庄"),
        new(12, 56, "第15章 · 逃无路终入蜀地·一 · 雪石路"),
        new(47, 60, "第16章 · 寻庇护始探仙山·一 · 蜀山七宫"),
        new(21, 71, "第17章 · 平纷争初试身手·二 · 霹雳荒原"),
        new(103, 74, "第18章 · 破雷劫渐显锋芒·一 · 折剑山庄"),
        new(7, 82, "第19章 · 问故人重游旧地·二 · 猿啼峰"),
        new(29, 85, "第20章 · 语前事难解因缘·一 · 蜀山"),
        new(15, 90, "第21章 · 闯禁地影消澜现·一 · 蜀山禁洞"),
        new(47, 95, "第22章 · 向魔境心越神驰·一 · 蜀山七宫"),
        new(41, 105, "第23章 · 向魔境心越神驰·六 · 血池废墟"),
        new(42, 112, "第24章 · 勘罗网薄情钟情·一 · 祭都"),
        new(29, 117, "第25章 · 窃密议道图苗疆·一 · 蜀山"),
        new(35, 123, "第26章 · 探神境彼岸幽溟·三 · 巫月神殿"),
        new(17, 128, "第27章 · 雾中影青木疑梦·一 · 青木幻域"),
        new(18, 131, "第28章 · 雾中影青木疑梦·三 · 青木居入口"),
        new(35, 135, "第29章 · 戏三怪小计脱困·一 · 巫月神殿"),
        new(22, 142, "第30章 · 聚五灵大梦回魂·一 · 霹雳荒原"),
        new(43, 147, "第31章 · 终世离覆天难挽·二 · 二十年前覆天顶"),
        new(15, 150, "第32章 · 碎女娲灵石可期·一 · 蜀山禁洞"),
        new(29, 152, "第33章 · 决逆天一往无悔·一 · 蜀山"),
        new(47, 158, "第34章 · 得神器不见芳踪·一 · 蜀山七宫"),
        new(66, 166, "第35章 · 惜蒹葭惜语刹那·二 · 女娲祭坛"),
        new(109, 171, "第36章 · 恨伶仃恨灼永劫·二 · 净天总坛"),
        new(29, 173, "第37章 · 恨伶仃恨灼永劫·四 · 蜀山"),
        new(50, 177, "第38章 · 补界痕待续仙缘·终 · 战乱蜀山"),
    ];
    private static readonly Pal5StoryPoint[] Prequel =
    [
        new(1065, 12, "明州 · 街头卖艺"),
        new(1065, 13, "明州 · 返回夏侯府"),
        // 2026-12-14: the CLI chain now enters the hall door (12011 id=1,
        // which calls m001_5); the next beat needs sleeping at the bed.
        new(1066, 14, "夏侯府 · 回府后接见"),
        new(1066, 15, "夏侯府 · 正厅见过父亲"),
    ];
}

// Run only the original Lua, without binding a renderer or audio. This
// preserves the active game if an installed script fails or the user cancels.
public sealed class Pal5StorySeek(Pal5GameData data, Pal5StoryPoint target) : IDisposable
{
    private Pal5LuaDirector? _run;
    private int _steps;
    private readonly HashSet<(int, int)> _visited = new();
    private readonly HashSet<(int Map, uint Script, string Args)> _doors = new();

    public Pal5LuaDirector? Step()
    {
        _run ??= new Pal5LuaDirector(new Pal5ScriptContext(data) { AutoChoose = true }, fastForward: true);
        var context = _run.Context;
        long start = Stopwatch.GetTimestamp();
        do
        {
            // Late chapters replay the whole mainline (~60k+ fast-forward ticks).
            if (++_steps > 200000) throw new InvalidDataException("剧情点准备超时。");
            _run.Update(1f / 30);
            if (_run.Error != null) throw new InvalidDataException("剧情脚本执行失败。", _run.Error);
            if (!_run.Finished) continue;
            context.CloseDialog();
            context.CompleteCameraLerp();
            if (!context.CanSave || context.Scene == null)
                throw new InvalidDataException("脚本未交还控制权。");

            int map = context.Scene.MapId;
            if (map == target.Map && context.StoryProgress == target.Progress)
            {
                _run.FastForward = false;
                var ready = _run;
                _run = null;
                return ready;
            }

            uint? next = context.StoryTrigger ?? context.ExitTrigger;
            double[]? doorArguments = null;
            bool viaDoor = false;
            if (next == null && data.Profile == Pal5Profile.Prequel && context.Scene is { } doorScene)
            {
                // The prequel advances through walk-in map events (doors such
                // as Map_*_to_*). Try each registered door once per map.
                foreach (var candidate in context.Events)
                {
                    string doorName = data.Scripts.Find(candidate.Script)?.Name ?? string.Empty;
                    if (!doorName.StartsWith("Map_", StringComparison.OrdinalIgnoreCase)) continue;
                    string key = candidate.Arguments == null
                        ? string.Empty
                        : string.Join(",", candidate.Arguments.Select(a => a.ToString("R")));
                    if (!_doors.Add((doorScene.MapId, candidate.Script, key))) continue;
                    next = candidate.Script;
                    doorArguments = candidate.Arguments;
                    viaDoor = true;
                    break;
                }
            }

            bool viaFlow = false;
            if (next == null)
            {
                viaFlow = true;
                // Later chapters hand off through map events whose script id
                // is not 7000+flag, so no hint is registered for the seek.
                // Fall back to the ordered mainline flow (the same path the
                // chain and in-game automatic progression use).
                next = Pal5StoryFlow.Next(data, _run!, context.StoryProgress);
                if (next is uint story)
                {
                    if (context.StoryTrigger != story)
                        Pal5StoryFlow.SatisfyGate(data, context, story);
                    if (context.StoryTrigger != story &&
                        Pal5MapResolver.Resolve(data, story, map) is int storyMap && map != storyMap)
                        context.MapChange(0, storyMap);
                }
            }
            // A chapter can run several zero-dialog helper scripts at the same
            // (map, flag); the ordered flow is monotonic, so only event-driven
            // advances need the repeat guard.
            bool fresh = viaFlow || viaDoor || _visited.Add((map, context.StoryProgress));
            if (!fresh || next == null || !_run.StartScript(next.Value, doorArguments))
                throw new InvalidDataException("原版地图事件无法到达该剧情点。");
            context.PlayerStop();
        } while (Stopwatch.GetElapsedTime(start).TotalMilliseconds < 6);
        return null;
    }

    public void Dispose() => _run?.Dispose();
}
