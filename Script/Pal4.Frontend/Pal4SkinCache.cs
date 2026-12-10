using System.Diagnostics;
using System.Numerics;
using Pal4.Core.Formats;
using Pal4.Core.Game;
using UnrealSharp.CoreUObject;
using UnrealSharp.RuntimeSkinRenderer;

namespace ManagedSharpDemo;

internal sealed class Pal4SkinCache
{
    private const int MaxSceneBytes = 64 * 1024 * 1024;
    private const int MaxModelAnimationBytes = 20 * 1024 * 1024;
    private readonly Dictionary<(string Actor, int Sections), Preparation> _models = new();
    private CancellationTokenSource? _cancel;
    private int _bytes;

    public static bool Enabled { get; private set; } = true;

    public static void SelectGpu(bool enabled) => Enabled = enabled;

    public Preparation? BeginPrepare(Pal4ActorAssets assets, string actor, string idle)
    {
        // Prepare GPU data during loading even in CPU mode so comparisons can switch back.
        if (!URuntimeSkinComponent.SupportsRuntimeSkin()) return null;
        var key = (actor, assets.Model.Sections.Count);
        if (_models.TryGetValue(key, out Preparation? entry)) return entry;

        int budget = Math.Min(MaxModelAnimationBytes, MaxSceneBytes - _bytes);
        if (budget <= 0) return null;
        CancellationToken cancellation = (_cancel ??= new()).Token;
        var preparation = new Preparation(Task.Run(() => Prepare(assets, idle, budget, cancellation), cancellation));
        _models.Add(key, preparation);
        return preparation;
    }

    private static PreparedSkin Prepare(Pal4ActorAssets assets, string idle, int budget, CancellationToken cancellation)
    {
        var timer = Stopwatch.StartNew();
        var errors = new List<string>();
        string[] priority = [idle, "C01", "C02", "C03"];
        var data = assets.Model.PrepareSkin(
            priority.Concat(assets.AnimationNames().OrderBy(name => name, StringComparer.OrdinalIgnoreCase)),
            ReadClip, budget, cancellation);
        return new PreparedSkin(data, errors, timer.Elapsed.TotalMilliseconds);

        Pal4Animation? ReadClip(string name)
        {
            try { return assets.ReadAnimation(name); }
            catch (Exception error) when (error is IOException or InvalidDataException)
            {
                errors.Add($"{name}: {error.Message}");
                return null;
            }
        }
    }

    public bool TryFinish(Preparation? entry, string actor, out Skin? skin)
    {
        skin = null;
        if (entry == null) return true;
        if (entry.Work is { } work)
        {
            if (!work.IsCompleted) return false;
            // Drop the task when consumed so the temporary managed upload arrays
            // can be collected while the cache holds the native asset.
            entry.Work = null;
            try
            {
                PreparedSkin prepared = work.GetAwaiter().GetResult();
                foreach (string error in prepared.Errors)
                    UnrealSharp.Log.UnrealLogger.LogError("Pal4", $"[pal4] actor {actor} GPU skin clip {error}");
                if (prepared.Data is { Clips.Count: > 0 } data)
                    entry.Result = Upload(data, actor, prepared.Milliseconds);
            }
            catch (Exception error) when (error is IOException or InvalidDataException or OperationCanceledException)
            {
                UnrealSharp.Log.UnrealLogger.LogError("Pal4", $"[pal4] actor {actor} GPU skin preparation: {error.Message}");
            }
        }
        if (entry.Result is { Asset: { } asset } && asset.IsValid()) skin = entry.Result;
        return true;
    }

    private unsafe Skin? Upload(Pal4ActorSkin data, string actor, double loadMilliseconds)
    {
        int bytes = data.AnimationData.Length * sizeof(Vector4)
            + data.Vertices.Length * sizeof(Pal4SkinVertex) + data.Indices.Length * sizeof(int);
        if (bytes > MaxSceneBytes - _bytes || !float.IsFinite(data.Radius)) return null;

        var timer = Stopwatch.StartNew();
        var asset = UObject.NewObject<URuntimeSkinAsset>();
        fixed (Pal4SkinVertex* vertices = data.Vertices)
        fixed (int* indices = data.Indices)
        fixed (Vector4* animation = data.AnimationData)
        {
            if (!asset.UploadSkin((long)vertices, data.Vertices.Length, (long)indices, data.Indices.Length,
                (long)animation, data.AnimationData.Length, data.Clips.Count + 1, data.FrameCount, data.BoneCount,
                data.SectionIndexCounts, data.Radius))
            {
                return null;
            }
        }

        _bytes += bytes;
        UnrealSharp.Log.UnrealLogger.Log("Pal4",
            $"[pal4] actor {actor} GPU skin prepared {data.Clips.Count} clips, {bytes / 1024} KiB, worker={loadMilliseconds:F1} ms, submit={timer.Elapsed.TotalMilliseconds:F1} ms");
        return new Skin(asset, data.Clips, bytes);
    }

    /// <summary>Forget an unused outfit so its GPU budget is available to the replacement.</summary>
    public void ReleaseActor(string actor)
    {
        foreach (var key in _models.Keys.Where(key => string.Equals(key.Actor, actor, StringComparison.OrdinalIgnoreCase)).ToArray())
        {
            if (_models.Remove(key, out Preparation? entry) && entry.Result is { } skin)
                _bytes -= skin.Bytes;
        }
    }

    public void Clear()
    {
        _cancel?.Cancel();
        _cancel?.Dispose();
        _cancel = null;
        _models.Clear();
        _bytes = 0;
    }

    public sealed class Preparation(Task<PreparedSkin> work)
    {
        public Task<PreparedSkin>? Work = work;
        public Skin? Result;
    }

    public sealed record PreparedSkin(Pal4ActorSkin? Data, List<string> Errors, double Milliseconds);
    public sealed record Skin(URuntimeSkinAsset Asset, IReadOnlyDictionary<string, Pal4SkinClip> Clips, int Bytes);
}
