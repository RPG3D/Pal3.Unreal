using System.Numerics;

namespace Pal5.Rendering;

public static class Pal5MaterialRules
{
    // Do not classify opaque props or a waterwheel (shuiche) as a flowing surface.
    public static bool IsWaterCard(string name, bool cutout, bool translucent)
    {
        if (!cutout && !translucent) return false;
        foreach (var token in name.ToLowerInvariant().Split('_'))
        {
            int end = token.Length;
            while (end > 0 && token[end - 1] is >= '0' and <= '9') end--;
            if (token[..end] is "pubu" or "shuilongpubu" or "shui" or "shuilongshui" or
                "water" or "liushui" or "hailang" or "bowen" or "shuibowen") return true;
        }
        return false;
    }

    public static Vector2 FlowSpeed(Vector2? authored, string name)
    {
        if (authored.HasValue) return authored.Value;
        bool fast = name.Contains("pubu", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("water", StringComparison.OrdinalIgnoreCase);
        return fast ? new Vector2(.06f, .16f) : new Vector2(.025f, .012f);
    }
}
