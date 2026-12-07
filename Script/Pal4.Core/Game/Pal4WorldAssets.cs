namespace Pal4.Core.Game
{
    using System;
    using System.Buffers.Binary;
    using System.Collections.Generic;
    using System.IO;
    using System.Numerics;
    using Pal4.Core.Archive;
    using Pal4.Core.Formats;

    public readonly record struct BspMaterialBinding(string Diffuse, string Lightmap, string Name = "");

    /// <summary>
    /// Scene fog from the world block's <c>&lt;block&gt;_fog</c> (21 bytes):
    /// enabled byte, BGRA color, mode (3 = linear), start/end distances and
    /// a density factor. PAL4 fades distant geometry into the fog color.
    /// </summary>
    public readonly record struct Pal4FogSettings(bool Enabled, float R, float G, float B,
        float Start, float End, float Density, int Mode = 0)
    {
        public static Pal4FogSettings None => new(false, 1f, 1f, 1f, 0f, 0f, 0f, 0);
    }

    public readonly record struct BspDrawVertex(Vec3f Position, Vec3f Normal, Vector2 Uv0, Vector2 Uv1);
    public sealed record Pal4Background(string Path, bool IsSky, IReadOnlyList<BspDrawSection> Sections);

    public sealed class BspDrawSection
    {
        internal BspDrawSection(BspMaterialBinding material)
        {
            Material = material;
        }

        public BspMaterialBinding Material { get; }
        public List<BspDrawVertex> Vertices { get; } = new();
        public List<int> Indices { get; } = new();

        /// <summary>Creates a horizontal translucent quad for a water-mist layer.</summary>
        public static BspDrawSection CreateHorizontalQuad(Vector3 center, float halfX, float halfZ,
            float uMax, float vMax)
        {
            var section = new BspDrawSection(default);
            var normal = new Vec3f(0, 1, 0);
            section.Vertices.Add(new BspDrawVertex(
                new Vec3f(center.X - halfX, center.Y, center.Z - halfZ), normal,
                new Vector2(0, 0), new Vector2(0, 0)));
            section.Vertices.Add(new BspDrawVertex(
                new Vec3f(center.X + halfX, center.Y, center.Z - halfZ), normal,
                new Vector2(uMax, 0), new Vector2(0, 0)));
            section.Vertices.Add(new BspDrawVertex(
                new Vec3f(center.X + halfX, center.Y, center.Z + halfZ), normal,
                new Vector2(uMax, vMax), new Vector2(0, 0)));
            section.Vertices.Add(new BspDrawVertex(
                new Vec3f(center.X - halfX, center.Y, center.Z + halfZ), normal,
                new Vector2(0, vMax), new Vector2(0, 0)));
            section.Indices.AddRange(new[] { 0, 1, 2, 0, 2, 3 });
            return section;
        }
    }

    /// <summary>Opens a single BSP and resolves textures relative to its block within the world archive.</summary>
    public sealed class Pal4WorldAssets : IDisposable
    {
        private readonly Pal4CpkArchive _archive;
        private readonly Dictionary<string, Pal4CpkEntry> _textures = new(StringComparer.OrdinalIgnoreCase);

        private Pal4WorldAssets(Pal4CpkArchive archive, Pal4CpkEntry bsp)
        {
            _archive = archive;
            Path = bsp.FullPath;
            World = BspReader.Read(archive.ReadAllBytes(bsp));
            string prefix = Path[..(Path.LastIndexOf('/') + 1)];
            foreach (Pal4CpkEntry entry in archive.Entries)
            {
                if (entry.IsFile && !entry.IsDeleted &&
                    entry.FullPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
                    (entry.FullPath.EndsWith(".dds", StringComparison.OrdinalIgnoreCase) ||
                     entry.FullPath.EndsWith(".png", StringComparison.OrdinalIgnoreCase)))
                {
                    _textures.TryAdd(entry.FullPath[prefix.Length..], entry);
                }
            }

            Pal4CpkEntry? config = archive.FindByPath(Path[..^4] + "_ltMap.cfg");
            Lighting = config == null
                ? BspLightmapSettings.Identity
                : BspLightmapSettings.Read(archive.ReadAllBytes(config));
        }

        public string Path { get; }
        public BspWorld World { get; }
        public BspLightmapSettings Lighting { get; }

        public static Pal4WorldAssets? Open(string archivePath, string bspPath)
        {
            Pal4CpkArchive archive = Pal4CpkArchive.Open(archivePath);
            try
            {
                Pal4CpkEntry? bsp = archive.FindByPath(bspPath);
                if (bsp != null && bsp.IsFile && !bsp.IsDeleted)
                {
                    return new Pal4WorldAssets(archive, bsp);
                }
            }
            catch
            {
                archive.Dispose();
                throw;
            }

            archive.Dispose();
            return null;
        }

        public byte[]? ReadTextureData(string name)
        {
            name = name.Replace('\\', '/');
            if (_textures.TryGetValue(name, out Pal4CpkEntry? exact))
            {
                return _archive.ReadAllBytes(exact);
            }

            if (name.EndsWith(".dds", StringComparison.OrdinalIgnoreCase) ||
                name.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
            {
                name = name[..^4];
            }
            return _textures.TryGetValue(name + ".dds", out Pal4CpkEntry? entry) ||
                _textures.TryGetValue(name + ".png", out entry)
                ? _archive.ReadAllBytes(entry)
                : null;
        }

        /// <summary>Reads an arbitrary entry (e.g. a `.uva`) from the same archive.</summary>
        public byte[]? ReadEntryBytes(string path)
        {
            Pal4CpkEntry? entry = _archive.FindByPath(path.Replace('\\', '/'));
            return entry is { IsFile: true, IsDeleted: false } ? _archive.ReadAllBytes(entry) : null;
        }

        /// <summary>
        /// True for the W#### water textures used by the explicit water DFFs.
        /// BSP material names are NOT reliable (SHUI/CHUAN turned out to be
        /// tree trunks and wooden piers), so only the DFF overlay is water.
        /// </summary>
        public static bool IsWaterTexture(string name) =>
            name.Length == 5 && (name[0] == 'w' || name[0] == 'W') &&
            name[1] >= '0' && name[1] <= '9' && name[2] >= '0' && name[2] <= '9' &&
            name[3] >= '0' && name[3] <= '9' && name[4] >= '0' && name[4] <= '9';

        /// <summary>The block's translucent water DFF beside the BSP, if any.</summary>
        public string? WaterOverlayPath
        {
            get
            {
                string candidate = Path[..^4] + "_water.dff";
                return _archive.FindByPath(candidate) is { IsFile: true, IsDeleted: false }
                    ? candidate
                    : null;
            }
        }

        /// <summary>Water surface meshes (rivers/lakes/waterfalls) for this block.</summary>
        public IReadOnlyList<BspDrawSection>? ReadWaterSections() =>
            WaterOverlayPath is { } path ? ReadDffSections(path) : null;

        /// <summary>
        /// The separate still-water surface shipped by some blocks
        /// (<c>&lt;block&gt;_shui.dff</c>, e.g. Q08's lake and Q06Q's lotus
        /// pond). It is not listed in the water UVA dictionary; its w0001
        /// texture carries graded alpha.
        /// </summary>
        public string? WaterSurfacePath
        {
            get
            {
                string candidate = Path[..^4] + "_shui.dff";
                return _archive.FindByPath(candidate) is { IsFile: true, IsDeleted: false }
                    ? candidate
                    : null;
            }
        }

        /// <summary>Still-water (lake/pond) sections beside the animated water DFF.</summary>
        public IReadOnlyList<BspDrawSection>? ReadWaterSurfaceSections() =>
            WaterSurfacePath is { } path ? ReadDffSections(path) : null;

        /// <summary>Optional UV animation dictionary beside the water DFF.</summary>
        public byte[]? ReadWaterUva() => ReadEntryBytes(Path[..^4] + "_water.uva");

        /// <summary>Linear scene fog parameters beside the BSP, if present.</summary>
        public Pal4FogSettings ReadFog()
        {
            byte[]? bytes = ReadEntryBytes(Path[..^4] + "_fog");
            if (bytes is not { Length: >= 21 } || bytes[0] == 0)
            {
                return Pal4FogSettings.None;
            }

            // 21-byte layout: enabled, BGRA color, mode, start, end, density.
            byte blue = bytes[1];
            byte green = bytes[2];
            byte red = bytes[3];
            float start = BinaryPrimitives.ReadSingleLittleEndian(bytes.AsSpan(9));
            float end = BinaryPrimitives.ReadSingleLittleEndian(bytes.AsSpan(13));
            float density = BinaryPrimitives.ReadSingleLittleEndian(bytes.AsSpan(17));
            int mode = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(5));
            if (!float.IsFinite(start) || !float.IsFinite(end) || !float.IsFinite(density))
            {
                return Pal4FogSettings.None;
            }

            return new Pal4FogSettings(true, red / 255f, green / 255f, blue / 255f,
                start, end, Math.Max(0f, density), mode);
        }

        /// <summary>
        /// Loads a DFF beside the BSP (menu overlays/backgrounds) into draw
        /// sections. Textures resolve relative to the BSP's archive prefix.
        /// </summary>
        public IReadOnlyList<BspDrawSection>? ReadDffSections(string path)
        {
            byte[]? bytes = ReadEntryBytes(path);
            return bytes == null ? null : BuildDffSections(DffReader.Read(bytes));
        }

        public IEnumerable<Pal4Background> ReadBackgrounds(string? vegetation = null)
        {
            string block = Path[..^4];
            // Q08 has overlapping vegetation along the river. Keep both
            // authored layers elsewhere, including the large Q01 clip mesh.
            vegetation ??= block.Equals("Q08/Q08", StringComparison.OrdinalIgnoreCase) ? "clipNA" : "all";
            foreach (string suffix in vegetation switch
            {
                "0" or "off" or "none" => new[] { "_sky.dff" },
                "clip" => new[] { "_sky.dff", "_clip.dff" },
                "clipNA" => new[] { "_sky.dff", "_clipNA.dff", "_clip.dff" },
                _ => new[] { "_sky.dff", "_clip.dff", "_clipNA.dff" },
            })
            {
                Pal4CpkEntry? entry = _archive.FindByPath(block + suffix);
                if (entry is { IsFile: true, IsDeleted: false })
                {
                    yield return new Pal4Background(entry.FullPath, suffix == "_sky.dff",
                        BuildDffSections(DffReader.Read(_archive.ReadAllBytes(entry))));
                    if (vegetation == "clipNA" && suffix == "_clipNA.dff") yield break;
                }
            }
        }

        public static IReadOnlyList<BspDrawSection> BuildDffSections(
            IReadOnlyList<DffClump> clumps, bool discardRootTranslation = false)
        {
            var sections = new Dictionary<BspMaterialBinding, SectionBuilder>();
            int vertexBase = 0;
            foreach (DffClump clump in clumps)
            {
                foreach (DffAtomic atomic in clump.Atomics)
                {
                    DffGeometry geometry = clump.Geometries[atomic.Geometry];
                    if (geometry.Vertices.Count != geometry.VertexCount)
                    {
                        throw new InvalidDataException("PAL4 background geometry has no base positions");
                    }

                    Matrix4x4 world = DffTransforms.World(clump.Frames, atomic.Frame, discardRootTranslation);
                    foreach (var triangle in geometry.Triangles)
                    {
                        DffMaterial material = geometry.Materials[triangle.Material];
                        string texture = material.TextureName.ToUpperInvariant();
                        var binding = new BspMaterialBinding(texture, string.Empty, material.UserDataName);
                        if (!sections.TryGetValue(binding, out SectionBuilder? section))
                        {
                            section = new SectionBuilder(binding);
                            sections.Add(binding, section);
                        }

                        AddVertex(triangle.A, section);
                        AddVertex(triangle.B, section);
                        AddVertex(triangle.C, section);
                    }

                    vertexBase += geometry.Vertices.Count;

                    void AddVertex(ushort index, SectionBuilder section)
                    {
                        Vector3 position = Vector3.Transform(DffTransforms.Vector(geometry.Vertices[index]), world);
                        Vector3 normal = index < geometry.Normals.Count
                            ? Vector3.TransformNormal(DffTransforms.Vector(geometry.Normals[index]), world)
                            : Vector3.UnitY;
                        section.AddVertex(vertexBase + index, new BspDrawVertex(
                            new Vec3f(position.X, position.Y, position.Z), new Vec3f(normal.X, normal.Y, normal.Z),
                            geometry.TexCoords.Count != 0 ? geometry.TexCoords[0][index] : default, default));
                    }
                }
            }

            var result = new List<BspDrawSection>(sections.Count);
            foreach (SectionBuilder builder in sections.Values)
            {
                result.Add(builder.Section);
            }

            return result;
        }

        public IReadOnlyList<BspDrawSection> BuildSections()
        {
            var byMaterial = new Dictionary<BspMaterialBinding, SectionBuilder>();
            int vertexBase = 0;
            foreach (BspSector sector in World.Sectors)
            {
                foreach (var triangle in sector.Triangles)
                {
                    BspMaterial material = World.Materials[triangle.Material];
                    var binding = new BspMaterialBinding(material.Surface.TextureName.ToUpperInvariant(),
                        sector.TexCoords.Length >= 2 ? material.LightmapName.ToUpperInvariant() : string.Empty);
                    if (!byMaterial.TryGetValue(binding, out SectionBuilder? builder))
                    {
                        builder = new SectionBuilder(binding);
                        byMaterial.Add(binding, builder);
                    }

                    builder.AddVertex(sector, vertexBase, triangle.A);
                    builder.AddVertex(sector, vertexBase, triangle.B);
                    builder.AddVertex(sector, vertexBase, triangle.C);
                }

                vertexBase += sector.Vertices.Length;
            }

            var sections = new List<BspDrawSection>(byMaterial.Count);
            foreach (SectionBuilder builder in byMaterial.Values)
            {
                sections.Add(builder.Section);
            }

            return sections;
        }

        public void Dispose() => _archive.Dispose();

        private sealed class SectionBuilder
        {
            private readonly Dictionary<int, int> _vertices = new();

            public SectionBuilder(BspMaterialBinding material)
            {
                Section = new BspDrawSection(material);
            }

            public BspDrawSection Section { get; }

            public void AddVertex(BspSector sector, int vertexBase, int index)
            {
                AddVertex(vertexBase + index, new BspDrawVertex(
                    sector.Vertices[index],
                    sector.Normals.Length != 0 ? sector.Normals[index] : default,
                    sector.TexCoords.Length >= 1 ? sector.TexCoords[0][index] : default,
                    sector.TexCoords.Length >= 2 ? sector.TexCoords[1][index] : default));
            }

            public void AddVertex(int key, BspDrawVertex vertex)
            {
                if (!_vertices.TryGetValue(key, out int localIndex))
                {
                    localIndex = Section.Vertices.Count;
                    _vertices.Add(key, localIndex);
                    Section.Vertices.Add(vertex);
                }

                Section.Indices.Add(localIndex);
            }
        }
    }
}
