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
