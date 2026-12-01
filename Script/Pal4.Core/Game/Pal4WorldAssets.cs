namespace Pal4.Core.Game
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Numerics;
    using Pal4.Core.Archive;
    using Pal4.Core.Formats;

    public readonly record struct BspMaterialBinding(string Diffuse, string Lightmap, string Name = "");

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
        /// Loads a DFF beside the BSP (menu overlays/backgrounds) into draw
        /// sections. Textures resolve relative to the BSP's archive prefix.
        /// </summary>
        public IReadOnlyList<BspDrawSection>? ReadDffSections(string path)
        {
            byte[]? bytes = ReadEntryBytes(path);
            return bytes == null ? null : BuildDffSections(DffReader.Read(bytes));
        }

        public IEnumerable<Pal4Background> ReadBackgrounds()
        {
            foreach (string suffix in new[] { "_sky.dff", "_clip.dff", "_clipNA.dff" })
            {
                Pal4CpkEntry? entry = _archive.FindByPath(Path[..^4] + suffix);
                if (entry is { IsFile: true, IsDeleted: false })
                {
                    yield return new Pal4Background(entry.FullPath, suffix == "_sky.dff",
                        BuildDffSections(DffReader.Read(_archive.ReadAllBytes(entry))));
                }
            }
        }

        internal static IReadOnlyList<BspDrawSection> BuildDffSections(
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
