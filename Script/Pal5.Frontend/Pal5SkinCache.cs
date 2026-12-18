namespace ManagedSharpDemo;

using System.Numerics;
using UnrealSharp;
using Pal5.Core.Game;
using UnrealSharp.CoreUObject;
using UnrealSharp.RuntimeSkinRenderer;

// Map-local. Jobs read immutable DFF data and loose ANM files only. UE objects
// and GPU resources are created on the game thread when the result is consumed.
internal sealed class Pal5SkinCache
{
    private const int SceneBudget = 96 * 1024 * 1024;
    private const int ModelBudget = 12 * 1024 * 1024;
    private CancellationTokenSource? _cancel;
    public int Bytes { get; private set; }
    public bool Enabled = true;

    internal sealed record Skin(URuntimeSkinAsset Asset, IReadOnlyDictionary<int, int> Clips, int Bytes);

    internal sealed class Job(Task<Pal5ActorSkin?> work)
    {
        public Task<Pal5ActorSkin?>? Work = work;
        public Skin? Result;
    }

    internal sealed class PlacementJob(Task<IReadOnlyList<Pal5ActorSkin>?> work)
    {
        public Task<IReadOnlyList<Pal5ActorSkin>?>? Work = work;
        public IReadOnlyList<Skin>? Results;
    }

    public Job? Begin(Pal5GameData data, Pal5ActorModel model, uint id, int[] actions)
    {
        if (!Enabled) return null;
        int budget = Math.Min(ModelBudget, SceneBudget - Bytes);
        if (budget <= 0 || !URuntimeSkinComponent.SupportsRuntimeSkin()) return null;
        var token = (_cancel ??= new()).Token;
        return new Job(Task.Run(() => model.PrepareSkin(data, id, actions, budget, token), token));
    }

    public PlacementJob? BeginPlacements(Pal5GameData data, Pal5ActorModel model, uint id, int[] actions,
        IReadOnlyList<Matrix4x4> placements)
    {
        if (!Enabled || placements.Count == 0) return null;
        int budget = Math.Min(ModelBudget, SceneBudget - Bytes);
        if (budget <= 0 || !URuntimeSkinComponent.SupportsRuntimeSkin()) return null;
        Matrix4x4[] copy = placements.ToArray();
        var token = (_cancel ??= new()).Token;
        return new PlacementJob(Task.Run(() => model.PrepareSkins(data, id, actions, budget, copy, token), token));
    }

    public IReadOnlyList<Skin>? FinishPlacements(PlacementJob job, uint id)
    {
        if (job.Results != null) return job.Results;
        if (job.Work is not { } task) return null;
        if (!task.IsCompleted) return null;
        job.Work = null;
        List<Skin>? results = null;
        try
        {
            if (task.GetAwaiter().GetResult() is { Count: > 0 } prepared)
            {
                results = new List<Skin>(prepared.Count);
                foreach (Pal5ActorSkin data in prepared)
                {
                    Skin? uploaded = Upload(data);
                    if (uploaded == null) break;
                    results.Add(uploaded);
                }
                if (results.Count == prepared.Count)
                {
                    job.Results = results;
                    return results;
                }
            }
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            UnrealSharp.Log.UnrealLogger.LogWarning("Pal5", $"[pal5] placed skin {id} using CPU: {e.Message}");
        }
        if (results != null)
            foreach (Skin skin in results) Release(skin);
        return null;
    }

    public Skin? Finish(Job job, uint id)
    {
        if (job.Work is { } task)
        {
            if (!task.IsCompleted) return null;
            job.Work = null;
            try
            {
                if (task.GetAwaiter().GetResult() is { } prepared)
                    job.Result = Upload(prepared);
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                UnrealSharp.Log.UnrealLogger.LogWarning("Pal5", $"[pal5] skin {id} using CPU: {e.Message}");
            }
        }
        return job.Result is { } result && result.Asset.IsValid() ? result : null;
    }

    private unsafe Skin? Upload(Pal5ActorSkin data)
    {
        int bytes = checked(data.Rows.Length * sizeof(System.Numerics.Vector4) +
            data.Vertices.Length * sizeof(Pal5SkinVertex) + data.Indices.Length * sizeof(int));
        if (bytes > SceneBudget - Bytes || sizeof(Pal5SkinVertex) != 52) return null;

        var asset = UObject.NewObject<URuntimeSkinAsset>();
        fixed (Pal5SkinVertex* vertices = data.Vertices)
        fixed (int* indices = data.Indices)
        fixed (System.Numerics.Vector4* animation = data.Rows)
        {
            if (!asset.UploadSkin((long)vertices, data.Vertices.Length, (long)indices, data.Indices.Length,
                (long)animation, data.Rows.Length, data.ClipCount, data.FrameCount, data.PaletteCount,
                data.SectionCounts, data.Radius)) return null;
        }
        Bytes += bytes;
        return new Skin(asset, data.Clips, bytes);
    }

    /// <summary>Returns an uploaded asset's accounting when no component bound it.</summary>
    public void Release(Skin skin)
    {
        if (skin.Bytes > 0) Bytes = Math.Max(0, Bytes - skin.Bytes);
    }

    public void Clear()
    {
        _cancel?.Cancel();
        _cancel?.Dispose();
        _cancel = null;
        Bytes = 0;
    }
}
