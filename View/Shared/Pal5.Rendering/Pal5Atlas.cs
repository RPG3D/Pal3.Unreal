using Pal4.Core.Formats;
using Pal5.Core.Formats;

namespace Pal5.Rendering;

/// <summary>Compute the same alpha-bearing atlas bounds for managed uploads
/// and headless sampling. Both rectangles and results are in texture space.</summary>
public static class Pal5Atlas
{
    public static float[] Measure(DdsImage image, float[] regions, byte minAlpha, int padding)
    {
        var result = (float[])regions.Clone();
        Measure(image, regions, result, minAlpha, padding);
        return result;
    }

    internal static void Measure(DdsImage decoded, float[] regions, float[] bounds, byte minAlpha, int padding)
    {
        int width = decoded.Width, height = decoded.Height;
        int mipCount = 1;
        while ((1 << mipCount) <= Math.Max(width, height)) mipCount++;

        var alphaLevels = new List<byte[]>(mipCount);
        var level0 = new byte[width * height];
        for (int i = 0; i < level0.Length; i++) level0[i] = decoded.Pixels[i * 4 + 3];
        alphaLevels.Add(level0);
        int prevW = width, prevH = height;
        byte[] prev = level0;
        for (int level = 1; level < mipCount; level++)
        {
            int w = Math.Max(1, width >> level), h = Math.Max(1, height >> level);
            var current = new byte[w * h];
            for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int sx = x * 2, sy = y * 2;
                int sum = prev[sy * prevW + sx];
                int count = 1;
                if (sx + 1 < prevW) { sum += prev[sy * prevW + sx + 1]; count++; }
                if (sy + 1 < prevH)
                {
                    sum += prev[(sy + 1) * prevW + sx]; count++;
                    if (sx + 1 < prevW) { sum += prev[(sy + 1) * prevW + sx + 1]; count++; }
                }
                current[y * w + x] = (byte)(sum / count);
            }
            alphaLevels.Add(current);
            prev = current;
            prevW = w; prevH = h;
        }

        for (int region = 0; region < bounds.Length / 4; region++)
        {
            float u1 = regions[region * 4], v1 = regions[region * 4 + 1];
            float u2 = regions[region * 4 + 2], v2 = regions[region * 4 + 3];
            if (!(u1 >= 0f && v1 >= 0f && u2 <= 1f && v2 <= 1f && u1 < u2 && v1 < v2)) continue;
            if (float.IsNaN(u1 + v1 + u2 + v2)) continue;

            float minX = 1f, minY = 1f, maxX = 0f, maxY = 0f;
            for (int level = 0; level < mipCount; level++)
            {
                int w = Math.Max(1, width >> level), h = Math.Max(1, height >> level);
                int scanX0 = Math.Max(0, (int)MathF.Floor(u1 * w - 0.5f));
                int scanY0 = Math.Max(0, (int)MathF.Floor(v1 * h - 0.5f));
                int scanX1 = Math.Min(w, (int)MathF.Ceiling(u2 * w + 0.5f));
                int scanY1 = Math.Min(h, (int)MathF.Ceiling(v2 * h + 0.5f));
                byte threshold = level == 0 && minAlpha > 0 ? (byte)1 : minAlpha;
                int hitMinX = w, hitMinY = h, hitMaxX = 0, hitMaxY = 0;
                byte[] alpha = alphaLevels[level];
                for (int y = scanY0; y < scanY1; y++)
                {
                    int row = y * w;
                    for (int x = scanX0; x < scanX1; x++)
                    {
                        if (alpha[row + x] < threshold) continue;
                        if (x < hitMinX) hitMinX = x;
                        if (y < hitMinY) hitMinY = y;
                        if (x + 1 > hitMaxX) hitMaxX = x + 1;
                        if (y + 1 > hitMaxY) hitMaxY = y + 1;
                    }
                }
                if (hitMinX >= hitMaxX) continue;
                double guard = level == 0 ? Math.Max(0.5, padding) : 0.5;
                minX = MathF.Min(minX, (float)((hitMinX - guard) / w));
                minY = MathF.Min(minY, (float)((hitMinY - guard) / h));
                maxX = MathF.Max(maxX, (float)((hitMaxX + guard) / w));
                maxY = MathF.Max(maxY, (float)((hitMaxY + guard) / h));
            }
            if (minX < maxX && minY < maxY)
            {
                bounds[region * 4] = MathF.Max(u1, minX);
                bounds[region * 4 + 1] = MathF.Max(v1, minY);
                bounds[region * 4 + 2] = MathF.Min(u2, maxX);
                bounds[region * 4 + 3] = MathF.Min(v2, maxY);
            }
        }
    }
}
