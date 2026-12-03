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
            new("chaohu-entry", "八公山 · 迷宫入口（自由探索）", "M05", "1", 20900,
                X: 1525.3f, Y: -281.5f, Z: 1837.6f),
            // Save-derived checkpoints (2026-12-03): scene/block/progress/
            // position extracted from the original save slots. Blocks were
            // resolved by matching the saved LeaderPos against each block's
            // floor triangles (CLI `locate`).
            new("qingluan-house-wake", "青鸾峰 · 木屋（游戏开始）", "Q01", "Q01", 10300,
                X: -218.1f, Y: 62.03f, Z: 286.13f),
            new("qingluan-cave-chase", "石沉溪洞 · 追逐后", "M01", "3", 10600,
                X: 490.15f, Y: 41.68f, Z: 392.81f),
            new("qingluan-cave-exit", "石沉溪洞 · 洞穴深处", "M01", "3", 11400,
                X: 503.13f, Y: 42.24f, Z: 370.41f),
            new("ziyun-bottom", "紫云架底部", "M02", "3", 20200,
                X: 632.05f, Y: -850.43f, Z: -1506.07f),
            new("lakeside-woods", "湖边树林", "M03", "1", 20800,
                X: 1344.7f, Y: -28f, Z: 2110.56f),
            new("lakeside-deep", "湖边树林 · 深处", "M03", "1", 21600,
                X: -1298.58f, Y: -21.3f, Z: -444.59f),
            new("shouyang-city", "寿阳城", "Q03", "Q03S", 21900,
                X: 1281.92f, Y: -13.79f, Z: 977.08f),
            new("liu-residence", "柳府", "M04", "1", 22300,
                X: 1280.8f, Y: -0.67f, Z: 1024.12f),
            new("bagongshan", "八公山", "M05", "1", 30500,
                X: -2200.74f, Y: 829.42f, Z: -1371.73f),
            new("nvluoyan", "女萝岩七层东", "M06", "4", 31100,
                X: -238.08f, Y: 0.2f, Z: 322.53f),
            new("bagongshan-maze", "八公山 · 迷宫深处", "M05", "1", 40300,
                X: 2219.81f, Y: 576.27f, Z: -1231.62f),
            new("qianting", "前厅", "M07", "1", 40500,
                X: -397.4f, Y: 0.9f, Z: 1737.89f),
            new("tongdao4", "通道四", "M07", "8", 50100,
                X: -1289.46f, Y: 8.15f, Z: 1883.68f),
            new("wanqiushan", "碗丘山", "M07", "9", 50100,
                X: 403.17f, Y: -305.81f, Z: -2107.18f),
            new("chenzhou-city", "陈州城", "Q04", "Q04C", 50200,
                X: -1352.57f, Y: 65.63f, Z: 2408.95f),
            new("qianfota-1", "千佛塔一层", "M08", "1", 50402,
                X: 1265.15f, Y: 1f, Z: 125.74f),
            new("qianfota-8", "千佛塔八层", "M08", "5", 50600,
                X: 765.84f, Y: 242.42f, Z: 265.1f),
            new("boxianzhen", "播仙镇", "Q05", "Q05", 51600,
                X: 2175.7f, Y: 145.13f, Z: 853.9f),
            new("ziweidao", "紫微道", "M09", "1", 60600,
                X: -3224.46f, Y: -194.8f, Z: -1044.87f),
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
