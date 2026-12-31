namespace Pal5.Core.Game;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Pal4.Core.Formats;
using Pal5.Core.Formats;

public sealed class Pal5StaticSection
{
    public DffMaterial Material { get; init; } = null!;
    public string? NormalMap { get; init; }
    public Vector3[] Positions { get; init; } = [];
    public Vector3[] Normals { get; init; } = [];
    public Vector2[] Uv { get; init; } = [];
    public int[] Triangles { get; init; } = [];
    public byte[] Alpha { get; init; } = [];
    public Vector2? Flow { get; init; }
    public Vector2[] ScanUv { get; init; } = [];
    public Vector3[] Tint { get; init; } = [];
    public Matrix4x4? BeamFrame { get; init; }
}

/// <summary>Retail DFF sections in PAL space. GPU resources belong to the host.</summary>
public static class Pal5StaticGeometry
{
    public static IEnumerable<Pal5StaticSection> BuildSections(byte[] bytes, DffGeometry geometry, Matrix4x4 frame,
        Dictionary<string, Vector2> tracks, bool titleFx = false)
    {
        var builders = new Dictionary<ushort, SectionBuilder>();
        foreach ((ushort a, ushort b, ushort c, ushort materialIndex) in geometry.Triangles)
        {
            if (materialIndex >= geometry.Materials.Count) continue;
            DffMaterial material = geometry.Materials[materialIndex];
            if (!builders.TryGetValue(materialIndex, out SectionBuilder? builder))
            {
                string? normal = Pal5DffSurface.Read(bytes, material, skinned: false).NormalMap;
                builder = new SectionBuilder(material, normal);
                builders.Add(materialIndex, builder);
            }

            builder.Add(a);
            builder.Add(b);
            builder.Add(c);
        }

        foreach (SectionBuilder builder in builders.Values)
        {
            // Confirmed additive light shafts. Do not infer blending from
            // low alpha alone: many other tagged meshes are cutouts.
            if (builder.Material.TextureName.Equals("zs_guang_01", StringComparison.OrdinalIgnoreCase))
                yield return builder.Build(geometry, Matrix4x4.Identity, null, frame);
            else
                yield return builder.Build(geometry, frame, Pal5UvAnimation.Speed(bytes, builder.Material, tracks), titleFx: titleFx);
        }
    }

    public static List<Pal5StaticSection> Combine(IEnumerable<Pal5StaticSection> sections, IEnumerable<Pal5StaticSection> beams)
    {
        var merged = new Dictionary<(string Texture, string Mask, uint Color, Vector2? Flow, string? Normal), Pal5StaticSection>();
        foreach (Pal5StaticSection section in sections)
        {
            if (section.Material.TextureName.Length == 0) continue;
            var key = (section.Material.TextureName, section.Material.AlphaTextureName, section.Material.Color, section.Flow, section.NormalMap);
            merged[key] = merged.TryGetValue(key, out Pal5StaticSection? existing)
                ? Merge(existing, section) : section;
        }

        return [.. merged.Values, .. beams];
    }

    public static Pal5StaticSection? BuildFoliageSection(Pal5GameData data, DffGeometry geometry, Matrix4x4 frame)
    {
        uint? tag = null;
        float scale = 1f;
        foreach (DffUserDataArray userData in geometry.UserData)
        {
            foreach (string value in userData.Strings)
            {
                int at = value.IndexOf("{t", StringComparison.Ordinal);
                if (at >= 0)
                {
                    int end = value.IndexOf('}', at + 2);
                    if (end > at + 2 && uint.TryParse(value[(at + 2)..end], out uint id)) tag = id;
                }

                int scaleAt = value.IndexOf("{s", StringComparison.Ordinal);
                if (scaleAt >= 0)
                {
                    int end = value.IndexOf('}', scaleAt + 2);
                    if (end > scaleAt + 2 && float.TryParse(value[(scaleAt + 2)..end],
                            System.Globalization.NumberStyles.Float,
                            System.Globalization.CultureInfo.InvariantCulture, out float pct))
                    {
                        scale = Math.Clamp(pct / 100f, 0.05f, 4f);
                    }
                }
            }
        }

        if (tag is not uint cardId) return null;
        Pal5UvFrame? card = data.UvList.ResolveCard(cardId);
        if (card == null) return null;

        int count = geometry.Vertices.Count;
        var positions = new Vector3[count];
        var normals = new Vector3[count];
        var uv = new Vector2[count];
        Vector3 min = new(float.MaxValue), max = new(float.MinValue);
        foreach (var vertex in geometry.Vertices)
        {
            var p = new Vector3(vertex.X, vertex.Y, vertex.Z);
            min = Vector3.Min(min, p);
            max = Vector3.Max(max, p);
        }

        Vector3 extent = max - min;
        int uAxis = extent.X >= extent.Y && extent.X >= extent.Z ? 0 : extent.Y >= extent.Z ? 1 : 2;
        int vAxis = uAxis == 0 ? (extent.Y >= extent.Z ? 1 : 2) : uAxis == 1 ? (extent.X >= extent.Z ? 0 : 2) : (extent.X >= extent.Y ? 0 : 1);
        Vector3 center = (min + max) * 0.5f;
        for (int i = 0; i < count; i++)
        {
            var p = new Vector3(geometry.Vertices[i].X, geometry.Vertices[i].Y, geometry.Vertices[i].Z);
            Vector3 relative = (p - center) * scale;
            p = center + relative;
            Vector3 n = i < geometry.Normals.Count
                ? new Vector3(geometry.Normals[i].X, geometry.Normals[i].Y, geometry.Normals[i].Z)
                : Vector3.UnitY;
            positions[i] = Vector3.Transform(p, frame);
            n = Vector3.TransformNormal(n, frame);
            normals[i] = n.LengthSquared() > 1e-8f ? Vector3.Normalize(n) : Vector3.UnitY;
            float u = (Pal.Compat.MathUtil.V3(p, uAxis) - Pal.Compat.MathUtil.V3(min, uAxis)) / MathF.Max(0.0001f, Pal.Compat.MathUtil.V3(max, uAxis) - Pal.Compat.MathUtil.V3(min, uAxis));
            float v = (Pal.Compat.MathUtil.V3(p, vAxis) - Pal.Compat.MathUtil.V3(min, vAxis)) / MathF.Max(0.0001f, Pal.Compat.MathUtil.V3(max, vAxis) - Pal.Compat.MathUtil.V3(min, vAxis));
            uv[i] = new Vector2(card.U0 + (card.U1 - card.U0) * u, card.V0 + (card.V1 - card.V0) * v);
        }

        var triangles = new int[geometry.Triangles.Count * 3];
        for (int i = 0; i < geometry.Triangles.Count; i++)
        {
            triangles[i * 3] = geometry.Triangles[i].A;
            triangles[i * 3 + 1] = geometry.Triangles[i].B;
            triangles[i * 3 + 2] = geometry.Triangles[i].C;
        }

        return new Pal5StaticSection
        {
            Material = new DffMaterial(0xff888888, card.Atlas, string.Empty, string.Empty, Array.Empty<RwbsChunk>()),
            Positions = positions,
            Normals = normals,
            Uv = uv,
            Triangles = triangles,
        };
    }

    private static Pal5StaticSection Merge(Pal5StaticSection a, Pal5StaticSection b)
    {
        if (a.Positions.Length == 0) return b;
        if (b.Positions.Length == 0) return a;
        var positions = new Vector3[a.Positions.Length + b.Positions.Length];
        var normals = new Vector3[positions.Length];
        var uv = new Vector2[positions.Length];
        a.Positions.CopyTo(positions, 0);
        b.Positions.CopyTo(positions, a.Positions.Length);
        a.Normals.CopyTo(normals, 0);
        b.Normals.CopyTo(normals, a.Normals.Length);
        a.Uv.CopyTo(uv, 0);
        b.Uv.CopyTo(uv, a.Uv.Length);
        var triangles = new int[a.Triangles.Length + b.Triangles.Length];
        a.Triangles.CopyTo(triangles, 0);
        for (int i = 0; i < b.Triangles.Length; i++) triangles[a.Triangles.Length + i] = b.Triangles[i] + a.Positions.Length;
        return new Pal5StaticSection
        {
            Material = a.Material,
            NormalMap = a.NormalMap,
            Flow = a.Flow,
            Alpha = [.. a.Alpha, .. b.Alpha],
            ScanUv = [.. a.ScanUv, .. b.ScanUv],
            Tint = [.. a.Tint, .. b.Tint],
            Positions = positions,
            Normals = normals,
            Uv = uv,
            Triangles = triangles,
        };
    }

    // Some shipped buildings have a single NaN normal. Reconstruct only bad
    // vertices from their adjacent faces; a NaN would invalidate the entire batch.
    private static void RepairNormals(Vector3[] positions, Vector3[] normals, List<int> indices)
    {
        for (int i = 0; i < normals.Length; i++)
        {
            if (float.IsFinite(normals[i].LengthSquared())) continue;
            Vector3 sum = default;
            for (int j = 0; j < indices.Count; j += 3)
            {
                int a = indices[j], b = indices[j + 1], c = indices[j + 2];
                if (a == i || b == i || c == i)
                    sum += Vector3.Cross(positions[b] - positions[a], positions[c] - positions[a]);
            }
            float length = sum.LengthSquared();
            normals[i] = length > 1e-8f && float.IsFinite(length) ? Vector3.Normalize(sum) : Vector3.UnitY;
        }
    }

    private sealed class SectionBuilder(DffMaterial material, string? normalMap)
    {
        public DffMaterial Material { get; } = material;
        public Dictionary<ushort, int> Offsets { get; } = new();
        public List<ushort> Ordered { get; } = new();
        public List<int> Indices { get; } = new();

        public void Add(ushort index)
        {
            if (!Offsets.TryGetValue(index, out int offset))
            {
                offset = Ordered.Count;
                Offsets.Add(index, offset);
                Ordered.Add(index);
            }

            Indices.Add(offset);
        }

        public Pal5StaticSection Build(DffGeometry geometry, Matrix4x4 frame, Vector2? flow,
            Matrix4x4? beamFrame = null, bool titleFx = false)
        {
            int count = Ordered.Count;
            bool scan = titleFx && geometry.TexCoords.Count > 1 &&
                Material.TextureName.Equals("saomiaoguang", StringComparison.OrdinalIgnoreCase);
            Vector2[] scanUv = scan ? new Vector2[count] : [];
            Vector3[] tint = titleFx && flow.HasValue ? new Vector3[count] : [];
            byte[] alpha = flow.HasValue || beamFrame.HasValue ? new byte[count] : [];
            var positions = new Vector3[count];
            var normals = new Vector3[count];
            var uv = new Vector2[count];
            bool repair = false;
            for (int offset = 0; offset < count; offset++)
            {
                ushort vertexIndex = Ordered[offset];
                if (alpha.Length > 0)
                    alpha[offset] = vertexIndex < geometry.VertexColors.Count
                        ? (byte)(geometry.VertexColors[vertexIndex] >> 24) : (byte)255;
                Vector3 p = new(geometry.Vertices[vertexIndex].X, geometry.Vertices[vertexIndex].Y, geometry.Vertices[vertexIndex].Z);
                Vector3 n = vertexIndex < geometry.Normals.Count
                    ? new Vector3(geometry.Normals[vertexIndex].X, geometry.Normals[vertexIndex].Y, geometry.Normals[vertexIndex].Z)
                    : Vector3.UnitY;
                p = Vector3.Transform(p, frame);
                n = Vector3.TransformNormal(n, frame);
                float length = n.LengthSquared();
                if (!float.IsFinite(length)) repair = true;
                else if (length > 1e-8f) n = Vector3.Normalize(n);
                if (scan) scanUv[offset] = geometry.TexCoords[1][vertexIndex];
                if (tint.Length > 0)
                {
                    // D3D9 fixed-function cards modulate by prelight. The dual-UV
                    // disc uses the retail light constants from call 7543 instead.
                    uint rgba = vertexIndex < geometry.VertexColors.Count ? geometry.VertexColors[vertexIndex] : uint.MaxValue;
                    Vector3 rgb = new(rgba & 255, (rgba >> 8) & 255, (rgba >> 16) & 255);
                    rgb /= 255f;
                    if (scan)
                    {
                        float sun = Math.Max(0, Vector3.Dot(n, new Vector3(0.1660457f, 0.601815f, 0.7811835f)));
                        rgb = Vector3.Min(Vector3.One, new Vector3(0.4705882f) + sun * new Vector3(0.729412f, 0.694118f, 0.717647f));
                    }
                    tint[offset] = rgb * rgb;
                }
                positions[offset] = p;
                normals[offset] = n;
                uv[offset] = geometry.TexCoords[0][vertexIndex];
            }

            if (repair) RepairNormals(positions, normals, Indices);

            return new Pal5StaticSection
            {
                Material = Material,
                NormalMap = normalMap,
                Alpha = alpha,
                Flow = flow,
                BeamFrame = beamFrame,
                ScanUv = scanUv,
                Tint = tint,
                Positions = positions,
                Normals = normals,
                Uv = uv,
                Triangles = Indices.ToArray(),
            };
        }
    }

}
