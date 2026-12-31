using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Pal4.Core.Formats;

namespace Pal4.Core.Game;

public sealed record Pal4GpuSection(Pal4ActorSection Section, uint[] PackedIndices, Vector4[] Weights,
    int MatrixBase, int AttachmentFrame = -1)
{
    public bool Skinned => AttachmentFrame < 0;
    public bool Weapon => !Skinned;
}

public sealed partial class Pal4ActorModel
{
    /// <summary>Snapshot bind vertices after welding. CPU deformation buffers remain independent.</summary>
    public Pal4GpuActorModel CreatePalette()
    {
        var parts = new List<Pal4GpuSection>(_sections.Count);
        for (int i = 0; i < _vertices.Count; i++)
        {
            var source = _vertices[i];
            var section = _sections[i] with
            {
                Positions = Array.ConvertAll(source, v => v.Position),
                Normals = Array.ConvertAll(source, v => v.Normal)
            };
            parts.Add(new(section, Array.ConvertAll(source, v => v.Indices), Array.ConvertAll(source, v => v.Weights), 0));
        }
        int next = _inverseBind.Length;
        foreach (var mesh in _welded)
        {
            var section = mesh.Section with { Positions = mesh.Positions, Normals = mesh.Normals };
            parts.Add(new(section, new uint[mesh.Positions.Length], new Vector4[mesh.Positions.Length], next++, mesh.Frame));
        }
        return new Pal4GpuActorModel(new RwSkeleton(_frames, _trackFrames), _indexToFrame, _inverseBind, parts, next);
    }
}

/// <summary>Shared model scratch. Upload the palette immediately after evaluation for each actor.</summary>
public sealed class Pal4GpuActorModel : MatrixPalette
{
    private readonly RwSkeleton _skeleton;
    private readonly int[] _frames;
    private readonly Matrix4x4[] _inverseBind;

    internal Pal4GpuActorModel(RwSkeleton skeleton, int[] frames, Matrix4x4[] inverseBind,
        IReadOnlyList<Pal4GpuSection> sections, int count) : base(count)
    {
        _skeleton = skeleton;
        _frames = frames;
        _inverseBind = inverseBind;
        Sections = sections;
        BodySectionCount = sections.Count(s => s.Skinned);
        BindRadius = MathF.Sqrt(sections.SelectMany(s => s.Section.Positions).Select(v => v.LengthSquared()).DefaultIfEmpty().Max());
        Evaluate(default);
    }

    public int BoneCount => _frames.Length;
    public float BindRadius { get; }
    public int BodySectionCount { get; }
    public IReadOnlyList<Pal4GpuSection> Sections { get; }

    public void Evaluate(in AnimationPose pose)
    {
        _skeleton.Evaluate(pose);
        _skeleton.WriteSkin(_inverseBind, _frames, Matrices);
        for (int i = BodySectionCount; i < Sections.Count; i++)
        {
            var part = Sections[i];
            Matrices[part.MatrixBase] = _skeleton.World(part.AttachmentFrame);
        }
    }
}
