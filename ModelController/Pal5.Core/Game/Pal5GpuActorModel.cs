using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Pal4.Core.Formats;
using Pal5.Core.Formats;

namespace Pal5.Core.Game;

public sealed record Pal5GpuSection(Pal5ActorSection Section, uint[] PackedIndices, Vector4[] Weights,
    int MatrixBase, string PartName, string Flags)
{
    public bool Skinned => Section.IsSkinned;
}

public sealed partial class Pal5ActorModel
{
    internal static Pal5GpuActorModel ReadPalette(byte[] data)
    {
        var model = Read(data);
        var sections = new List<Pal5GpuSection>(model.Sections.Count);
        int next = 0;
        foreach (var part in model.Sections)
        {
            // This model is private to the factory. Replace CPU output with immutable bind vertices.
            var source = part.Vertices;
            for (int i = 0; i < source.Length; i++)
            {
                part.Positions[i] = source[i].Position;
                part.Normals[i] = source[i].Normal;
            }
            bool skin = part.Surface.UseSkinShader;
            // Keep only the split streams. Holding part would retain a second interleaved copy of every vertex.
            var bind = new Pal5ActorSection
            {
                Material = part.Material, Surface = part.Surface, Uv = part.Uv, Triangles = part.Triangles,
                Positions = part.Positions, Normals = part.Normals,
                InverseBind = part.InverseBind, AttachmentFrame = part.AttachmentFrame
            };
            sections.Add(new(bind, Array.ConvertAll(source, v => v.Indices), Array.ConvertAll(source, v => v.Weights),
                next, skin ? Pal5MaterialPart.Name(data, part.Material) : string.Empty,
                skin ? Pal5MaterialPart.Flags(data, part.Material) : string.Empty));
            next += part.IsSkinned ? part.InverseBind.Length : 1;
        }
        return new Pal5GpuActorModel(model._skeleton, model._indexToFrame, model._sockets, sections, next);
    }
}

public sealed class Pal5GpuActorModel : MatrixPalette
{
    private readonly RwSkeleton _skeleton;
    private readonly int[] _frames;
    private readonly Dictionary<int, int> _sockets;
    public int BoneCount => _frames.Length;
    public IReadOnlyList<Pal5GpuSection> Sections { get; }
    public float BindRadius { get; }

    public static Pal5GpuActorModel Read(byte[] data) => Pal5ActorModel.ReadPalette(data);

    internal Pal5GpuActorModel(RwSkeleton skeleton, int[] frames, Dictionary<int, int> sockets,
        IReadOnlyList<Pal5GpuSection> sections, int count) : base(count)
    {
        _skeleton = skeleton;
        _frames = frames;
        _sockets = sockets;
        Sections = sections;
        BindRadius = MathF.Sqrt(sections.SelectMany(s => s.Section.Positions).Select(v => v.LengthSquared()).DefaultIfEmpty().Max());
        Evaluate(null, 0);
    }

    public bool TrySocket(int slot, Pal4Animation? clip, float time, out Matrix4x4 pose)
    {
        pose = Matrix4x4.Identity;
        if (!_sockets.TryGetValue(slot, out int frame)) return false;
        pose = _skeleton.SampleSocket(frame, new AnimationPose(clip, time));
        return true;
    }

    public void Evaluate(Pal4Animation? clip, float time)
    {
        _skeleton.Evaluate(new AnimationPose(clip, time));
        for (int i = 0; i < Sections.Count; i++)
        {
            var part = Sections[i];
            var section = part.Section;
            if (part.Skinned)
                _skeleton.WriteSkin(section.InverseBind, _frames, Matrices.Slice(part.MatrixBase));
            else
                Matrices[part.MatrixBase] = section.AttachmentFrame < 0
                    ? Matrix4x4.Identity : _skeleton.World(section.AttachmentFrame);
        }
    }
}
