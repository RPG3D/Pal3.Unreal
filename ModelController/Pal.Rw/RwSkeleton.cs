using System;
using System.IO;
using System.Numerics;
using System.Runtime.InteropServices;

namespace Pal4.Core.Formats;

/// <summary>Local key sampling shared by deformation, rigid attachments and matrix palettes.</summary>
public readonly record struct AnimationPose(Pal4Animation? Clip, float Time,
    Pal4Animation? Previous = null, float PreviousTime = 0, float Weight = 1)
{
    public Matrix4x4 Sample(int track, Matrix4x4 bind)
    {
        if (Clip == null || track < 0) return bind;
        if (Previous == null || Weight >= 1) return Clip.Sample(track, Time);
        if (Weight <= 0) return Previous.Sample(track, PreviousTime);
        return AnmKey.Interpolate(Previous.SampleKey(track, PreviousTime), Clip.SampleKey(track, Time),
            Weight, Time).Matrix();
    }
}

public sealed class RwSkeleton
{
    private readonly DffFrame[] _frames;
    private readonly int[] _track;
    private readonly int[] _order;
    private readonly Matrix4x4[] _bind;
    private readonly Matrix4x4[] _world;

    public RwSkeleton(DffFrame[] frames, int[] trackFrames, bool ignoreRoot = false)
    {
        _frames = frames;
        _track = new int[frames.Length];
        Array.Fill(_track, -1);
        for (int i = 0; i < trackFrames.Length; i++) _track[trackFrames[i]] = i;
        _bind = Array.ConvertAll(frames, DffTransforms.Local);
        if (ignoreRoot && frames.Length > 0) _bind[0] = Matrix4x4.Identity;
        _world = new Matrix4x4[frames.Length];
        _order = new int[frames.Length];
        var state = new byte[frames.Length];
        int next = 0;
        for (int i = 0; i < frames.Length; i++) Visit(i);

        void Visit(int i)
        {
            if (i >= frames.Length) throw new InvalidDataException("Invalid actor frame parent");
            if (state[i] == 2) return;
            if (state[i] == 1) throw new InvalidDataException("Cycle in actor frames");
            state[i] = 1;
            int parent = frames[i].Parent;
            if (parent >= 0 && parent != i) Visit(parent);
            _order[next++] = i;
            state[i] = 2;
        }
    }

    public ReadOnlySpan<int> FrameOrder => _order;
    public int Track(int frame) => _track[frame];
    public Matrix4x4 BindLocal(int frame) => _bind[frame];
    public Matrix4x4 World(int frame) => _world[frame];

    public void Evaluate(in AnimationPose pose)
    {
        foreach (int i in _order)
        {
            int parent = _frames[i].Parent;
            var local = pose.Sample(_track[i], _bind[i]);
            _world[i] = parent < 0 || parent == i ? local : local * _world[parent];
        }
    }

    // GPU-only actors need only the ancestor chain. Never read a different actor's last evaluated pose.
    public Matrix4x4 SampleSocket(int frame, in AnimationPose pose)
    {
        var result = Matrix4x4.Identity;
        for (int i = frame; i >= 0; i = _frames[i].Parent)
        {
            result *= pose.Sample(_track[i], _bind[i]);
            if (_frames[i].Parent == i) break;
        }
        return result;
    }

    public void WriteSkin(ReadOnlySpan<Matrix4x4> inverseBind, ReadOnlySpan<int> frames, Span<Matrix4x4> output)
    {
        for (int i = 0; i < inverseBind.Length; i++)
            output[i] = frames[i] < 0 ? inverseBind[i] : inverseBind[i] * _world[frames[i]];
    }
}

/// <summary>RGBA32F texture layout. Each row contains 64 row-major matrices.</summary>
public abstract class MatrixPalette
{
    public const int TextureWidth = 256;
    public int TextureRows { get; }
    public float[] PackedMatrices { get; }
    protected Span<Matrix4x4> Matrices => MemoryMarshal.Cast<float, Matrix4x4>(PackedMatrices.AsSpan());

    protected MatrixPalette(int count)
    {
        TextureRows = Math.Max(1, (count * 4 + TextureWidth - 1) / TextureWidth);
        PackedMatrices = new float[TextureRows * TextureWidth * 4];
    }
}
