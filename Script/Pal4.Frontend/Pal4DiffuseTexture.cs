using Pal4.Core.Formats;
using UnrealSharp.Engine;
using UnrealSharp.RuntimeAssets;
using UnrealSharp.SharpDemo;

namespace ManagedSharpDemo;

internal readonly record struct Pal4DiffuseTexture(UTexture2D Texture, bool Cutout, bool Translucent = false)
{
    private static readonly Lazy<byte[]> LakeColorMap = new(BuildLakeColorMap);

    // Cumulative game-thread counts, including repeated uploads on scene changes.
    private static int _compressed, _decoded, _lake;
    internal static string Summary => $"dds bc={_compressed} nativeRgba={_decoded} lakeRgba={_lake}";

    public static Pal4DiffuseTexture Upload(byte[] bytes, bool generateMips = false, bool legacyLakeBlend = false)
    {
        if (bytes.AsSpan().StartsWith("DDS "u8))
        {
            if (!legacyLakeBlend)
            {
                var options = new FRuntimeTextureOptions { AllowCompressed = true, TopMipOnly = !generateMips };
                var native = URuntimeTextureLibrary.LoadDDSFromBytes(bytes, options, out var info)
                    ?? throw new InvalidDataException("Cannot upload PAL4 DDS texture");
                if (info.BlockCompressed) _compressed++;
                else _decoded++;
                return new Pal4DiffuseTexture(native, info.UsesAlphaCutout, info.UsesAlphaBlend);
            }

            // The legacy lake blend needs a per-pixel colour correction before mip generation.
            DdsImage image = DdsReader.Read(bytes);
            AdjustLakeColor(image.Pixels);
            _lake++;

            UTexture2D texture = (generateMips
                ? UPal3AssetHelper.CreateMippedTextureFromRgba(image.Width, image.Height, image.Pixels)
                : UPal3AssetHelper.CreateTextureFromRgba(image.Width, image.Height, image.Pixels))
                ?? throw new InvalidDataException("Cannot upload PAL4 DDS texture");
            return new Pal4DiffuseTexture(texture, image.UsesAlphaCutout, image.UsesAlphaBlend);
        }

        UTexture2D imported = RenderingLibrary.ImportBufferAsTexture2D(bytes) ??
            throw new InvalidDataException("Cannot import PAL4 image");
        return new Pal4DiffuseTexture(imported, Cutout: true);
    }

    public UMaterialInterface CreateMaterial(bool blendAlpha = false) =>
        Pal4SurfaceMaterial.Create(Cutout, Texture, translucent: blendAlpha && Translucent);

    private static void AdjustLakeColor(Span<byte> rgba)
    {
        byte[] colors = LakeColorMap.Value;
        for (int i = 0; i < rgba.Length; i += 4)
        {
            int offset = rgba[i + 3] * 256;
            rgba[i] = colors[offset + rgba[i]];
            rgba[i + 1] = colors[offset + rgba[i + 1]];
            rgba[i + 2] = colors[offset + rgba[i + 2]];
        }
    }

    private static byte[] BuildLakeColorMap()
    {
        // Preserve authored coverage. Approximate the D3D9 display-space
        // source contribution over a dark riverbed before UE's linear blend.
        var colors = new byte[256 * 256];
        for (int alpha = 0; alpha < 256; alpha++)
        {
            float coverage = alpha / 255f;
            for (int channel = 0; channel < 256; channel++)
            {
                if (alpha is 0 or 255)
                {
                    colors[alpha * 256 + channel] = (byte)channel;
                    continue;
                }
                float encoded = channel / 255f * coverage;
                float linear = encoded <= 0.04045f ? encoded / 12.92f
                    : MathF.Pow((encoded + 0.055f) / 1.055f, 2.4f);
                float source = linear / coverage;
                float corrected = source <= 0.0031308f ? source * 12.92f
                    : 1.055f * MathF.Pow(source, 1f / 2.4f) - 0.055f;
                colors[alpha * 256 + channel] = (byte)Math.Clamp(MathF.Round(corrected * 255f), 0, 255);
            }
        }
        return colors;
    }
}
