namespace Pal5.Core.Game;

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;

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
    ];
    private static readonly Pal5StoryPoint[] Prequel =
    [
        new(1065, 12, "明州 · 街头卖艺"),
        new(1065, 13, "明州 · 返回夏侯府"),
    ];
}

// Run only the original Lua, without binding a renderer or audio. This
// preserves the active game if an installed script fails or the user cancels.
public sealed class Pal5StorySeek(Pal5GameData data, Pal5StoryPoint target) : IDisposable
{
    private Pal5LuaDirector? _run;
    private int _steps;
    private readonly HashSet<(int, int)> _visited = new();

    public Pal5LuaDirector? Step()
    {
        _run ??= new Pal5LuaDirector(new Pal5ScriptContext(data), fastForward: true);
        var context = _run.Context;
        long start = Stopwatch.GetTimestamp();
        do
        {
            if (++_steps > 30000) throw new InvalidDataException("剧情点准备超时。");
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
            if (!_visited.Add((map, context.StoryProgress)) || next == null || !_run.StartScript(next.Value))
                throw new InvalidDataException("原版地图事件无法到达该剧情点。");
            context.PlayerStop();
        } while (Stopwatch.GetElapsedTime(start).TotalMilliseconds < 6);
        return null;
    }

    public void Dispose() => _run?.Dispose();
}
