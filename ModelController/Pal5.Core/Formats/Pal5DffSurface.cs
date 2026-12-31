using System;
using System.IO;
using System.Linq;
using Pal4.Core.Formats;

namespace Pal5.Core.Formats;

// Keep PAL5's interpretation out of the shared RenderWare reader. Material
// names and texture atlases alone do not identify a shader permutation.
public readonly record struct Pal5DffSurface(string? NormalMap, float Bump, float Specular,
    float Exponent, bool MaterialFloor, bool AlphaSpecular, bool SoftEdge, bool AlphaIsSpecularOnly)
{
    // A skinned world object can have the same MatFX lighting as a
    // character but take its shadow floor from ENV (e.g. the chest).
    public bool UseSkinShader => MaterialFloor || NormalMap != null;

    public static Pal5DffSurface Read(byte[] bytes, DffMaterial material, bool skinned = true)
    {
        string flags = string.Empty;
        string? normal = null;
        float bump = 0;
        foreach (var extension in material.Extensions)
        {
            try
            {
                if (skinned && extension.Type == 0x11f)
                {
                    var label = RwbsMaterials.ReadUserDataArrays(bytes, new[] { extension })
                        .FirstOrDefault(a => a.Name == "prt")?.Strings.FirstOrDefault();
                    int end = label?.IndexOf(']') ?? -1;
                    if (label != null && label.StartsWith('[') && end > 0)
                        flags = label[1..end];
                }
                else if (extension.Type == 0x120 && extension.PayloadLength >= 20)
                {
                    // MatFX bump effect with an embedded texture reference.
                    // Other MatFX layouts can also use 0x120.
                    var reader = new RwbsPayloadReader(bytes, extension);
                    if (reader.ReadU32() != 1 || reader.ReadU32() != 1) continue;
                    float coefficient = reader.ReadF32();
                    if (!float.IsFinite(coefficient) || reader.ReadU32() != 0 || reader.ReadU32() != 1) continue;
                    var texture = RwbsReader.RequireChunk(bytes, extension.PayloadOffset + 20, extension.EndOffset, 6);
                    var name = RwbsMaterials.ReadTextureNames(bytes, texture).Name;
                    if (string.IsNullOrWhiteSpace(name)) continue;
                    normal = name;
                    bump = coefficient;
                }
            }
            catch (InvalidDataException)
            {
                // Optional metadata must not prevent loading the diffuse mesh.
            }
        }

        if (material.TextureName.Length == 0) return default;
        bool materialFloor = flags.Contains('+');
        var surface = material.SurfaceProperties;
        // PAL5 actor PS c13, matched against fabric, leather and jewellery.
        float specular = normal != null && float.IsFinite(surface.Y) ? Math.Clamp(surface.Y, 0, 1) * 10 : 0;
        float exponent = normal != null && float.IsFinite(surface.X) ? 100 * (1 - Math.Clamp(surface.X, 0, 1)) : 0;
        // Prequel main-character bodies use the 'b' shader variant: their
        // diffuse alpha stores a gloss/specular mask rather than coverage
        // (e.g. Xiahou's arm/coat sections sample 34-75% of alpha below 200). Keep those
        // surfaces opaque and modulate specular by alpha instead of clipping
        // them. The '*' fringe variant still uses alpha as coverage.
        bool softEdge = (materialFloor || normal != null) && flags.Contains('*');
        bool alphaIsSpecularOnly = normal != null && flags.Contains('b') && !flags.Contains('*');
        bool alphaSpecular = normal != null && (flags.Contains('a') || flags.Contains('b'));
        return new(normal, bump, specular, exponent, materialFloor, alphaSpecular, softEdge,
            alphaIsSpecularOnly);
    }
}
