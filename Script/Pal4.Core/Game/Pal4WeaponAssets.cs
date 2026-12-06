using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Pal4.Core.Archive;
using Pal4.Core.Formats;

namespace Pal4.Core.Game;

/// <summary>
/// Loads one held weapon from <c>palweapon.cpk</c> and welds its visible
/// geometry to a character hand hook. The original engine aligns the weapon's
/// own <c>hook_hand</c> frame with the character's <c>hook_RHWeapon</c> (or
/// <c>hook_LHWeapon</c>) frame, then rotates the clump root: +90 degrees around
/// X for every hand, an extra 180 around Z for the right hand, and -90 around X
/// for LINSHA's left hand (IDA 0x443050 / 0x4432f0).
/// </summary>
public sealed class Pal4WeaponAssets : IDisposable
{
    private readonly Pal4CpkArchive _archive;
    private readonly string _model;

    public Pal4WeaponAssets(string archivePath, string model)
    {
        _model = model;
        _archive = Pal4CpkArchive.Open(archivePath);
        try
        {
            Pal4CpkEntry? entry = FindAsset(model + ".dff")
                ?? throw new FileNotFoundException($"PAL4 weapon '{model}' has no DFF");
            Weapon = Pal4WeaponModel.Read(_archive.ReadAllBytes(entry));
        }
        catch
        {
            _archive.Dispose();
            throw;
        }
    }

    public Pal4WeaponModel Weapon { get; }

    public byte[]? ReadTexture(string name)
    {
        if (name.Length == 0) return null;
        Pal4CpkEntry? entry = FindAsset(name) ?? FindAsset(name + ".png") ?? FindAsset(name + ".dds");
        return entry != null ? _archive.ReadAllBytes(entry) : null;
    }

    private Pal4CpkEntry? FindAsset(string name)
    {
        Pal4CpkEntry? entry = _archive.FindByPath($"{_model}/{name}");
        return entry is { IsFile: true, IsDeleted: false } ? entry : null;
    }

    public void Dispose() => _archive.Dispose();
}

public sealed record Pal4WeaponSection(Pal4ActorSection Section, string Texture);

public sealed class Pal4WeaponModel
{
    private readonly DffFrame[] _frames;
    private readonly Matrix4x4 _hookLocal;
    private readonly List<Part> _parts;

    private Pal4WeaponModel(DffFrame[] frames, Matrix4x4 hookLocal, List<Part> parts)
    {
        _frames = frames;
        _hookLocal = hookLocal;
        _parts = parts;
    }

    /// <summary>
    /// Builds hook-local sections and attaches them to <paramref name="actor"/>.
    /// The returned sections name the palweapon textures the caller must upload.
    /// </summary>
    public IReadOnlyList<Pal4WeaponSection> Attach(Pal4ActorModel actor, string hookName,
        bool rightHand, bool linsha)
    {
        if (!actor.TryGetHookFrame(hookName, out int frame)) return Array.Empty<Pal4WeaponSection>();

        Matrix4x4 inverse = Matrix4x4.Invert(_hookLocal, out Matrix4x4 inverted)
            ? inverted
            : throw new InvalidDataException("PAL4 weapon hook matrix is singular");
        // Post-concatenated rotations: root = inverse(hook) * RX(angle) * RZ(180).
        float angle = rightHand ? 90f : (linsha ? -90f : 90f);
        Matrix4x4 root = inverse * Matrix4x4.CreateRotationX(angle * (MathF.PI / 180f));
        if (rightHand)
        {
            root *= Matrix4x4.CreateRotationZ(MathF.PI);
        }

        var result = new List<Pal4WeaponSection>(_parts.Count);
        foreach (Part part in _parts)
        {
            Matrix4x4 transform = FrameWorld(part.Frame) * root;
            var positions = new Vector3[part.Positions.Length];
            var normals = new Vector3[part.Positions.Length];
            for (int i = 0; i < positions.Length; i++)
            {
                positions[i] = Vector3.Transform(part.Positions[i], transform);
                Vector3 normal = Vector3.TransformNormal(part.Normals[i], transform);
                normals[i] = normal.LengthSquared() > 1e-8f ? Vector3.Normalize(normal) : part.Normals[i];
            }

            var section = new Pal4ActorSection(part.Material, part.Uv, part.Triangles,
                new Vector3[positions.Length], new Vector3[positions.Length]);
            actor.AddWeldedSection(section, positions, normals, frame);
            result.Add(new Pal4WeaponSection(section, part.Material.TextureName));
        }

        return result;
    }

    /// <summary>
    /// Frame chain up to (but excluding) the clump root. The caller replaces the
    /// root matrix with the inverse hook transform, matching the original
    /// engine's InvertTransform + rotations.
    /// </summary>
    private Matrix4x4 FrameWorld(int frame)
    {
        Matrix4x4 world = Matrix4x4.Identity;
        for (int current = frame, depth = 0; current >= 0 && _frames[current].Parent >= 0; depth++)
        {
            if (depth > _frames.Length)
            {
                throw new InvalidDataException("PAL4 weapon frame hierarchy contains a cycle");
            }

            world *= DffTransforms.Local(_frames[current]);
            current = _frames[current].Parent;
        }

        return world;
    }

    internal static Pal4WeaponModel Read(byte[] data)
    {
        IReadOnlyList<DffClump> clumps = DffReader.Read(data);
        if (clumps.Count != 1)
        {
            throw new InvalidDataException("Expected one PAL4 weapon clump");
        }

        DffClump clump = clumps[0];
        int hookFrame = -1;
        foreach (DffAtomic atomic in clump.Atomics)
        {
            foreach (DffUserDataArray userData in clump.Geometries[atomic.Geometry].UserData)
            {
                if (userData.Format != 3) continue;
                foreach (string name in userData.Strings)
                {
                    if (name.StartsWith("hook_hand", StringComparison.OrdinalIgnoreCase))
                    {
                        hookFrame = atomic.Frame;
                    }
                }
            }
        }

        if (hookFrame < 0)
        {
            throw new InvalidDataException("PAL4 weapon has no hook_hand marker");
        }

        var parts = new List<Part>();
        foreach (DffAtomic atomic in clump.Atomics)
        {
            DffGeometry geometry = clump.Geometries[atomic.Geometry];
            if (IsHookGeometry(geometry) || geometry.TexCoords.Count == 0 ||
                geometry.Vertices.Count != geometry.VertexCount || geometry.Triangles.Count == 0)
            {
                continue;
            }

            var sections = new Dictionary<(string Texture, string Mask, uint Color), PartBuilder>();
            foreach (var triangle in geometry.Triangles)
            {
                DffMaterial material = geometry.Materials[triangle.Material];
                var key = (material.TextureName, material.AlphaTextureName, material.Color);
                if (!sections.TryGetValue(key, out PartBuilder? builder))
                {
                    builder = new PartBuilder(material, atomic.Frame);
                    sections.Add(key, builder);
                }

                AddVertex(triangle.A, builder);
                AddVertex(triangle.B, builder);
                AddVertex(triangle.C, builder);
            }

            parts.AddRange(sections.Values.Select(builder => builder.Build()));

            void AddVertex(ushort index, PartBuilder builder)
            {
                if (!builder.SourceIndices.TryGetValue(index, out int offset))
                {
                    offset = builder.Positions.Count;
                    builder.SourceIndices.Add(index, offset);
                    builder.Positions.Add(DffTransforms.Vector(geometry.Vertices[index]));
                    builder.Normals.Add(index < geometry.Normals.Count
                        ? DffTransforms.Vector(geometry.Normals[index])
                        : Vector3.UnitY);
                    builder.Uv.Add(geometry.TexCoords[0][index]);
                }

                builder.Indices.Add(offset);
            }
        }

        if (parts.Count == 0)
        {
            throw new InvalidDataException("PAL4 weapon contains no visible geometry");
        }

        return new Pal4WeaponModel(clump.Frames.ToArray(),
            DffTransforms.Local(clump.Frames[hookFrame]), parts);
    }

    private static bool IsHookGeometry(DffGeometry geometry)
    {
        foreach (DffUserDataArray userData in geometry.UserData)
        {
            if (userData.Format != 3) continue;
            foreach (string name in userData.Strings)
            {
                if (name.StartsWith("hook_", StringComparison.OrdinalIgnoreCase)) return true;
            }
        }

        return false;
    }

    private sealed record Part(
        DffMaterial Material, int Frame, Vector3[] Positions, Vector3[] Normals, System.Numerics.Vector2[] Uv,
        int[] Triangles);

    private sealed class PartBuilder(DffMaterial material, int frame)
    {
        public DffMaterial Material { get; } = material;
        public Dictionary<ushort, int> SourceIndices { get; } = new();
        public List<Vector3> Positions { get; } = new();
        public List<Vector3> Normals { get; } = new();
        public List<System.Numerics.Vector2> Uv { get; } = new();
        public List<int> Indices { get; } = new();

        public Part Build() => new(Material, frame, Positions.ToArray(), Normals.ToArray(), Uv.ToArray(),
            Indices.ToArray());
    }
}
