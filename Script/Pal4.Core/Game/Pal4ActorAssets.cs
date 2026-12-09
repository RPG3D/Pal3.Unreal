using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Pal4.Core.Archive;
using Pal4.Core.Formats;

namespace Pal4.Core.Game;

public sealed class Pal4ActorAssets : IDisposable
{
    private readonly Pal4CpkArchive _archive;
    private readonly string _actor;
    private readonly Dictionary<string, Pal4Animation?> _animations = new(StringComparer.OrdinalIgnoreCase);

    public Pal4ActorAssets(string archivePath, string actor)
    {
        _actor = actor;
        _archive = Pal4CpkArchive.Open(archivePath);
        try
        {
            Model = Pal4ActorModel.Read(ReadAsset(actor + ".dff") ??
                throw new FileNotFoundException($"PAL4 actor {actor} has no DFF in {archivePath}"));
        }
        catch
        {
            _archive.Dispose();
            throw;
        }
    }

    public Pal4ActorModel Model { get; }

    // DFF texture identifiers may end in a numeric suffix (e.g. "face.1").
    // Try the exact entry, then image suffixes; a dot alone is not a file type.
    public byte[]? ReadTexture(string name) => name.Length == 0 ? null :
        ReadAsset(name) ?? ReadAsset(name + ".png") ?? ReadAsset(name + ".dds");

    public Pal4Animation? GetAnimation(string animation)
    {
        if (!_animations.TryGetValue(animation, out Pal4Animation? clip))
        {
            clip = ReadAnimation(animation);
            _animations[animation] = clip;
        }

        return clip;
    }

    public IEnumerable<string> AnimationNames()
    {
        string prefix = _actor + "/";
        foreach (Pal4CpkEntry entry in _archive.Entries)
        {
            if (entry.IsFile && !entry.IsDeleted && entry.FullPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
                entry.FullPath.EndsWith(".anm", StringComparison.OrdinalIgnoreCase))
            {
                string name = entry.FullPath[prefix.Length..^4];
                if (!name.Contains('/')) yield return name;
            }
        }
    }

    // Loading the GPU atlas does not need to retain the original key arrays.
    public Pal4Animation? ReadAnimation(string animation)
    {
        byte[]? data = ReadAsset(animation + ".anm");
        Pal4Animation? clip = data != null ? Pal4Animation.Read(data) : null;
        if (clip != null && clip.Tracks.Count != Model.BoneCount)
        {
            throw new InvalidDataException($"PAL4 actor {_actor}/{animation} has {clip.Tracks.Count} ANM tracks for {Model.BoneCount} bones");
        }

        return clip;
    }

    private byte[]? ReadAsset(string name)
    {
        Pal4CpkEntry? entry = _archive.FindByPath($"{_actor}/{name}");
        return entry is { IsFile: true, IsDeleted: false } ? _archive.ReadAllBytes(entry) : null;
    }

    public void Dispose() => _archive.Dispose();
}

public sealed record Pal4ActorSection(DffMaterial Material, Vector2[] Uv, int[] Triangles, Vector3[] Positions, Vector3[] Normals);

public sealed partial class Pal4ActorModel
{
    private readonly DffFrame[] _frames;
    private readonly int[] _trackFrames;
    private readonly int[] _indexToFrame;
    private readonly Matrix4x4[] _inverseBind;
    private readonly List<ActorVertex[]> _vertices;
    private readonly List<Pal4ActorSection> _sections;
    private readonly List<WeldedMesh> _welded = new();
    private readonly IReadOnlyList<(string Name, int Frame)> _hooks;
    private readonly Matrix4x4[] _local;
    private readonly Matrix4x4[] _bindLocals;
    private readonly Matrix4x4[] _world;
    private readonly Matrix4x4[] _skin;
    private readonly int[] _frameOrder;

    private Pal4ActorModel(DffFrame[] frames, int[] trackFrames, int[] indexToFrame, Matrix4x4[] inverseBind,
        Pal4ActorSection[] sections, ActorVertex[][] vertices,
        IReadOnlyList<(string Name, int Frame)> hooks)
    {
        _frames = frames;
        _trackFrames = trackFrames;
        _indexToFrame = indexToFrame;
        _inverseBind = inverseBind;
        _vertices = new List<ActorVertex[]>(vertices);
        _sections = new List<Pal4ActorSection>(sections);
        _hooks = hooks;
        _local = new Matrix4x4[frames.Length];
        _bindLocals = frames.Select(DffTransforms.Local).ToArray();
        _world = new Matrix4x4[frames.Length];
        _skin = new Matrix4x4[inverseBind.Length];
        _frameOrder = BuildFrameOrder(frames);
        Sample(null, 0);

        // Cache the top of the bind-pose body before any animation or welded attachments.
        float top = float.NegativeInfinity;
        foreach (Pal4ActorSection section in sections)
        {
            foreach (Vector3 vertex in section.Positions)
            {
                if (float.IsFinite(vertex.Y) && vertex.Y > top) top = vertex.Y;
            }
        }
        HeadAnchorHeight = float.IsFinite(top) ? top : null;
    }

    public int BoneCount => _trackFrames.Length;
    public IReadOnlyList<Pal4ActorSection> Sections => _sections;
    public float? HeadAnchorHeight { get; }

    /// <summary>
    /// Finds an attachment hook by geometry user data ("hook_RHWeapon",
    /// "hook_LHWeapon", ...). Shipped names carry a "Shape" suffix, so this is
    /// a prefix match.
    /// </summary>
    public bool TryGetHookFrame(string name, out int frame)
    {
        foreach ((string hook, int value) in _hooks)
        {
            if (hook.StartsWith(name, StringComparison.OrdinalIgnoreCase))
            {
                frame = value;
                return true;
            }
        }

        frame = -1;
        return false;
    }

    /// <summary>Current posed matrix of any frame, in actor/model space.</summary>
    public Matrix4x4 GetFrameWorld(int frame)
    {
        if (frame < 0 || frame >= _world.Length)
        {
            throw new ArgumentOutOfRangeException(nameof(frame));
        }

        return _world[frame];
    }

    /// <summary>
    /// Adds a rigid section that follows one frame (the hand hook). Positions
    /// and normals are in that frame's local space and are re-transformed by
    /// <see cref="Sample"/>; the source mesh is not skinned.
    /// </summary>
    public void AddWeldedSection(Pal4ActorSection section, Vector3[] positions, Vector3[] normals, int frame)
    {
        if (frame < 0 || frame >= _frames.Length)
        {
            throw new ArgumentOutOfRangeException(nameof(frame));
        }

        if (positions.Length != section.Positions.Length || normals.Length != section.Positions.Length)
        {
            throw new ArgumentException("Welded section sources must match the section vertex count.");
        }

        _welded.Add(new WeldedMesh(section, positions, normals, frame));
        _sections.Add(section);
    }

    private static int[] BuildFrameOrder(DffFrame[] frames)
    {
        var ordered = new List<int>(frames.Length);
        var state = new byte[frames.Length];
        for (int i = 0; i < frames.Length; i++)
        {
            Visit(i);
        }

        return ordered.ToArray();

        void Visit(int i)
        {
            if (state[i] == 2)
            {
                return;
            }

            if (state[i] == 1)
            {
                throw new InvalidDataException("Cycle in PAL4 actor frames");
            }

            state[i] = 1;
            int parent = frames[i].Parent;
            if (parent >= 0 && parent != i)
            {
                Visit(parent);
            }

            ordered.Add(i);
            state[i] = 2;
        }
    }

    public void Sample(Pal4Animation? clip, float time)
    {
        Array.Copy(_bindLocals, _local, _bindLocals.Length);

        if (clip != null)
        {
            for (int i = 0; i < _trackFrames.Length; i++)
            {
                _local[_trackFrames[i]] = clip.Sample(i, time);
            }
        }

        foreach (int frame in _frameOrder)
        {
            int parent = _frames[frame].Parent;
            _world[frame] = parent < 0 || parent == frame ? _local[frame] : _local[frame] * _world[parent];
        }

        for (int i = 0; i < _skin.Length; i++)
        {
            _skin[i] = _inverseBind[i] * _world[_indexToFrame[i]];
        }
        for (int section = 0; section < _vertices.Count; section++)
        {
            Vector3[] positions = _sections[section].Positions;
            Vector3[] normals = _sections[section].Normals;
            ActorVertex[] source = _vertices[section];
            for (int v = 0; v < source.Length; v++)
            {
                ActorVertex vertex = source[v];
                Vector3 position = default;
                Vector3 normal = default;
                if (vertex.Weights == Vector4.Zero)
                {
                    positions[v] = vertex.Position;
                    normals[v] = vertex.Normal;
                    continue;
                }

                for (int k = 0; k < 4; k++)
                {
                    float weight = vertex.Weights[k];
                    if (weight == 0)
                    {
                        continue;
                    }

                    Matrix4x4 matrix = _skin[(byte)(vertex.Indices >> (8 * k))];
                    position += Vector3.Transform(vertex.Position, matrix) * weight;
                    normal += Vector3.TransformNormal(vertex.Normal, matrix) * weight;
                }

                positions[v] = position;
                normals[v] = normal.LengthSquared() > 1e-8f ? Vector3.Normalize(normal) : vertex.Normal;
            }
        }

        foreach (WeldedMesh mesh in _welded)
        {
            Matrix4x4 matrix = _world[mesh.Frame];
            Vector3[] positions = mesh.Section.Positions;
            Vector3[] normals = mesh.Section.Normals;
            for (int v = 0; v < positions.Length; v++)
            {
                positions[v] = Vector3.Transform(mesh.Positions[v], matrix);
                Vector3 normal = Vector3.TransformNormal(mesh.Normals[v], matrix);
                normals[v] = normal.LengthSquared() > 1e-8f ? Vector3.Normalize(normal) : mesh.Normals[v];
            }
        }
    }

    public static Pal4ActorModel Read(byte[] data)
    {
        IReadOnlyList<DffClump> clumps = DffReader.Read(data);
        if (clumps.Count != 1)
        {
            throw new InvalidDataException("Expected one skinned PAL4 actor clump");
        }

        DffClump clump = clumps[0];
        (int[] trackFrames, int[] indexToFrame) = ReadSkeleton(data, clump.Frames);
        Matrix4x4[]? inverseBind = null;
        var sections = new Dictionary<(string Texture, string Mask, uint Color), SectionBuilder>();
        foreach (DffAtomic atomic in clump.Atomics)
        {
            if (!atomic.Extensions.Any(extension => extension.Type == 0x1f))
            {
                continue;
            }

            DffGeometry geometry = clump.Geometries[atomic.Geometry];
            RwbsChunk skin = geometry.Extensions.FirstOrDefault(extension => extension.Type == 0x116) ??
                throw new InvalidDataException("Renderable PAL4 actor atomic has no skin");
            if (atomic.Frame != 0 || geometry.Vertices.Count != geometry.VertexCount || geometry.TexCoords.Count == 0)
            {
                throw new InvalidDataException("Unsupported PAL4 actor geometry attachment or vertex format");
            }

            (ActorVertex[] vertices, Matrix4x4[] matrices) = ReadSkin(data, skin, geometry, indexToFrame.Length);
            if (inverseBind == null)
            {
                inverseBind = matrices;
            }
            else if (!inverseBind.AsSpan().SequenceEqual(matrices))
            {
                throw new InvalidDataException("PAL4 actor uses more than one inverse bind table");
            }

            var offsets = new Dictionary<(ushort Material, ushort Index), int>();
            foreach (var triangle in geometry.Triangles)
            {
                DffMaterial material = geometry.Materials[triangle.Material];
                var key = (material.TextureName, material.AlphaTextureName, material.Color);
                if (!sections.TryGetValue(key, out SectionBuilder? builder))
                {
                    builder = new SectionBuilder(material);
                    sections.Add(key, builder);
                }

                AddVertex(triangle.A, triangle.Material, builder);
                AddVertex(triangle.B, triangle.Material, builder);
                AddVertex(triangle.C, triangle.Material, builder);
            }

            void AddVertex(ushort index, ushort material, SectionBuilder section)
            {
                if (!offsets.TryGetValue((material, index), out int offset))
                {
                    offset = section.Vertices.Count;
                    offsets.Add((material, index), offset);
                    section.Vertices.Add(vertices[index]);
                    section.Uv.Add(geometry.TexCoords[0][index]);
                }

                section.Indices.Add(offset);
            }
        }

        if (inverseBind == null || sections.Count == 0)
        {
            throw new InvalidDataException("PAL4 actor contains no visible skinned atomics");
        }

        var hooks = new List<(string Name, int Frame)>();
        foreach (DffAtomic atomic in clump.Atomics)
        {
            foreach (DffUserDataArray userData in clump.Geometries[atomic.Geometry].UserData)
            {
                if (userData.Format != 3) continue;
                foreach (string name in userData.Strings)
                {
                    if (name.Length > 0) hooks.Add((name, atomic.Frame));
                }
            }
        }

        return new Pal4ActorModel(clump.Frames.ToArray(), trackFrames, indexToFrame, inverseBind,
            sections.Values.Select(section => section.Build()).ToArray(),
            sections.Values.Select(section => section.Vertices.ToArray()).ToArray(), hooks);
    }

    private static (int[] TrackFrames, int[] IndexToFrame) ReadSkeleton(byte[] data, IReadOnlyList<DffFrame> frames)
    {
        var byId = new Dictionary<uint, int>();
        (uint Id, uint Index)[]? bones = null;
        for (int frame = 0; frame < frames.Count; frame++)
        {
            RwbsChunk? chunk = frames[frame].Extensions.FirstOrDefault(extension => extension.Type == 0x11e);
            if (chunk == null)
            {
                continue;
            }

            var reader = new RwbsPayloadReader(data, chunk);
            reader.ReadU32(); // HAnim version
            uint id = reader.ReadU32();
            uint count = reader.ReadU32();
            if (!byId.TryAdd(id, frame) || count > 255)
            {
                throw new InvalidDataException("Invalid PAL4 HAnim bone map");
            }

            if (count > 0)
            {
                if (bones != null)
                {
                    throw new InvalidDataException("Expected one HAnim hierarchy per PAL4 actor");
                }

                reader.ReadBytes(8);
                reader.RequireCount(count, 12);
                bones = new (uint, uint)[(int)count];
                for (int i = 0; i < bones.Length; i++)
                {
                    bones[i] = (reader.ReadU32(), reader.ReadU32());
                    reader.ReadU32(); // Hierarchy flags
                }
            }

            reader.RequireEnd();
        }

        if (bones == null)
        {
            throw new InvalidDataException("PAL4 actor has no HAnim hierarchy");
        }

        var trackFrames = new int[bones.Length];
        var indexToFrame = Enumerable.Repeat(-1, bones.Length).ToArray();
        for (int i = 0; i < bones.Length; i++)
        {
            (uint id, uint index) = bones[i];
            if (index >= indexToFrame.Length || !byId.TryGetValue(id, out int frame) || indexToFrame[index] >= 0)
            {
                throw new InvalidDataException($"Invalid PAL4 HAnim bone {id} at index {index}");
            }

            trackFrames[i] = frame;
            indexToFrame[index] = frame;
        }

        return (trackFrames, indexToFrame);
    }

    private static (ActorVertex[] Vertices, Matrix4x4[] InverseBind) ReadSkin(
        byte[] data, RwbsChunk chunk, DffGeometry geometry, int boneCount)
    {
        var reader = new RwbsPayloadReader(data, chunk);
        uint flags = reader.ReadU32();
        if ((flags & 0xff) != boneCount)
        {
            throw new InvalidDataException("PAL4 Skin matrix count does not match HAnim");
        }

        reader.ReadBytes((int)((flags >> 8) & 0xff)); // Used-bone list is informational
        reader.RequireCount(geometry.VertexCount, 20);
        var vertices = new ActorVertex[geometry.VertexCount];
        var indices = new uint[vertices.Length];
        for (int i = 0; i < indices.Length; i++)
        {
            indices[i] = reader.ReadU32();
        }

        for (int i = 0; i < vertices.Length; i++)
        {
            var weights = new Vector4(reader.ReadF32(), reader.ReadF32(), reader.ReadF32(), reader.ReadF32());
            float total = 0;
            for (int k = 0; k < 4; k++)
            {
                if (!float.IsFinite(weights[k]) || weights[k] < 0 ||
                    (weights[k] > 0 && (byte)(indices[i] >> (k * 8)) >= boneCount))
                {
                    throw new InvalidDataException($"Invalid PAL4 skin influence at vertex {i}");
                }

                total += weights[k];
            }

            vertices[i] = new ActorVertex(DffTransforms.Vector(geometry.Vertices[i]),
                i < geometry.Normals.Count ? DffTransforms.Vector(geometry.Normals[i]) : Vector3.UnitY,
                indices[i], total > 0 ? weights / total : weights);
        }

        var inverseBind = new Matrix4x4[boneCount];
        for (int i = 0; i < inverseBind.Length; i++)
        {
            Vector3 right = DffTransforms.Vector(reader.ReadVec3());
            reader.ReadU32(); // RenderWare matrix padding
            Vector3 up = DffTransforms.Vector(reader.ReadVec3());
            reader.ReadU32();
            Vector3 at = DffTransforms.Vector(reader.ReadVec3());
            reader.ReadU32();
            Vector3 position = DffTransforms.Vector(reader.ReadVec3());
            reader.ReadU32();
            inverseBind[i] = DffTransforms.Affine(right, up, at, position);
        }

        return (vertices, inverseBind);
    }

    private readonly record struct ActorVertex(Vector3 Position, Vector3 Normal, uint Indices, Vector4 Weights);

    private sealed record WeldedMesh(
        Pal4ActorSection Section, Vector3[] Positions, Vector3[] Normals, int Frame);

    private sealed class SectionBuilder(DffMaterial material)
    {
        public List<ActorVertex> Vertices { get; } = new();
        public List<Vector2> Uv { get; } = new();
        public List<int> Indices { get; } = new();

        public Pal4ActorSection Build() =>
            new(material, Uv.ToArray(), Indices.ToArray(), new Vector3[Vertices.Count], new Vector3[Vertices.Count]);
    }
}
