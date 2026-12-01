namespace Pal4.Core.Game
{
    using System.Collections.Generic;

    /// <summary>
    /// A curated title-screen story checkpoint. <see cref="Progress"/> is the
    /// shared global slot 0 value the scene init branches on; the optional
    /// position/angle is used when the init script does not place the player.
    /// </summary>
    public sealed record Pal4StoryPoint(
        string Id,
        string Label,
        string Scene,
        string Block,
        uint Progress,
        float? X = null,
        float? Y = null,
        float? Z = null,
        float? Angle = null);

    /// <summary>
    /// Story points verified with the CLI against the shipped scripts.
    /// X/Y/Z are PAL4 world coordinates; UE maps them with (z, -x, y).
    /// </summary>
    public static class Pal4StoryPoints
    {
        public static readonly IReadOnlyList<Pal4StoryPoint> All =
        [
            new("qingluan-opening", "青鸾峰 · 开场（重放开场对白）", "M01", "1", 10300),
            new("qingluan-after-opening", "青鸾峰 · 开场对白后", "M01", "1", 10400,
                X: -452.81f, Y: 39.92f, Z: 2484.2f),
            new("qingluan-after-cave", "青鸾峰 · 石沉溪洞往返后", "M01", "1", 11100,
                X: -130f, Y: -128.4f, Z: -1095f),
            new("qingluan-after-tomb", "青鸾峰 · 墓室脱出后", "M01", "3", 11400,
                X: 130f, Y: -128f, Z: -948f),
            new("qingluan-house", "青鸾峰 · 木屋（墓室后）", "Q01", "Q01", 11400,
                X: -467.6f, Y: 61.7f, Z: -176.5f),
            new("qingluan-descent", "青鸾峰 · 树屋过场后（下山）", "M02", "1", 20200,
                X: -30f, Y: -140f, Z: 143f),
            // Q02_Q02_init runs the village-gate cutscene when slot 0 is 20200;
            // func2001 then advances it to 20300.
            new("taiping-entry", "太平村 · 初入（村口过场）", "Q02", "Q02", 20200,
                X: -411.3f, Y: 221.4f, Z: 1477.6f),
            // The villager chase (func2002) ends at 20600 and drops the player
            // just north of the exit trigger ev_Q02_Q02_14 -> M03/1.
            new("taiping-exit", "太平村 · 离开（被赶出后）", "Q02", "Q02", 20600,
                X: -1942f, Y: -79.8f, Z: -1838f),
            new("chaohu-entry", "巢湖 · 迷宫入口", "M05", "1", 20900,
                X: 1525.3f, Y: -281.5f, Z: 1837.6f),
        ];

        public static Pal4StoryPoint? Find(string id)
        {
            foreach (Pal4StoryPoint point in All)
            {
                if (string.Equals(point.Id, id, System.StringComparison.OrdinalIgnoreCase)) return point;
            }

            return null;
        }
    }
}
