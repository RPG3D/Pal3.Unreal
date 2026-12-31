namespace ManagedPalUnreal;

using System.Diagnostics;
using Pal.Rendering;
using ManagedPalUnreal.Rendering;
using Pal5.Core.Game;
using UnrealSharp.CoreUObject;
using UnrealSharp.Engine;
using UnrealSharp.RuntimeAssets;

/// <summary>The VFS resolves names and casing. Only paths, options, metadata
/// and UE references cross the managed boundary for file textures.</summary>
internal static class Pal5NativeTexture
{
    public static UTexture2D? Load(Pal5GameData data, string? path, out FRuntimeTextureInfo info,
        FRuntimeTextureOptions options = default)
    {
        info = default;
        if (path == null) return null;
        string resolved;
        using (Pal5LoadProfile.Measure("Pal5.Load.Resolve", path)) resolved = data.Vfs.Resolve(path);
        bool tga = path.EndsWith(".tga", StringComparison.OrdinalIgnoreCase);
        using var measure = Pal5LoadProfile.Measure(tga ? "Pal5.Load.TgaSync" : "Pal5.Load.DdsSync", path);
        return tga
            ? URuntimeTextureLibrary.LoadTGA(resolved, options, out info)
            : URuntimeTextureLibrary.LoadDDS(resolved, options, out info);
    }

    public static UTexture2D? Region(Pal5GameData data, string atlas, FVector4 region,
        bool normalized, List<UTexture2D> owned, out FRuntimeTextureInfo info)
    {
        var texture = Load(data, data.UiImagePath(atlas), out info,
            new() { Region = region, NormalizedRegion = normalized });
        if (texture != null) owned.Add(texture);
        return texture;
    }
}

/// <summary>One owner per map or cast. Prefetch at most two unbound images.
/// Only the caller's existing upload budget can turn them into UTextures.</summary>
internal sealed class Pal5DdsBatch(Pal5DdsBatch? scene = null) : IDisposable
{
    private readonly Dictionary<string, (int Handle, long Start, TextureCache<Pal5TextureInfo>.Request Upload)>
        _pending = new(StringComparer.OrdinalIgnoreCase);
    private readonly TextureCache<Pal5TextureInfo> _loaded = new(
        info => info.Texture != null, info => UnrealTextureBackend.Release(info.Texture!));
    public int Count => _loaded.Loaded;
    public int Compressed { get; private set; }
    public int Pending => _pending.Count;

    // Actors are built after the scene and released before it. Borrow only
    // completed, successful surface uploads with the same decode options.
    private bool TryGet(string path, out Pal5TextureInfo info) =>
        _loaded.TryGet(new TextureKey(path), out info) ||
        (scene != null && scene._loaded.TryGet(new TextureKey(path), out info) && info.Texture != null);

    public void Prefetch(Pal5GameData data, string? path)
    {
        if (path == null || Pending >= 2 || TryGet(path, out _) || _pending.ContainsKey(path)) return;
        string resolved;
        using (Pal5LoadProfile.Measure("Pal5.Load.Resolve", path)) resolved = data.Vfs.Resolve(path);
        using var measure = Pal5LoadProfile.Measure("Pal5.Load.DdsBegin", path);
        long start = Stopwatch.GetTimestamp();
        var upload = _loaded.Begin(new TextureKey(path));
        int handle = URuntimeTextureLibrary.BeginLoadDDS(resolved, new() { AllowCompressed = true });
        if (handle != 0) _pending.Add(path, (handle, start, upload));
    }

    public bool Ready(string? path)
    {
        if (path == null || !_pending.TryGetValue(path, out var request)) return true;
        using var measure = Pal5LoadProfile.Measure("Pal5.Load.DdsPoll", path);
        var texture = URuntimeTextureLibrary.FinishLoadDDS(request.Handle, out bool ready, out var info);
        if (!ready) return false;
        Pal5LoadProfile.RecordLatency("Pal5.Load.DdsLatency", path, request.Start);
        _pending.Remove(path);
        Store(request.Upload, path, texture, info);
        return true;
    }

    public Pal5TextureInfo Get(Pal5GameData data, string? path)
    {
        if (path == null) return default;
        if (TryGet(path, out var cached)) return cached;
        // A synchronous request (e.g. a scripted spawn) can overtake a prefetch.
        if (_pending.Remove(path, out var request)) URuntimeTextureLibrary.CancelLoadDDS(request.Handle);
        var upload = _loaded.Begin(new TextureKey(path));
        var texture = Pal5NativeTexture.Load(data, path, out var info, new() { AllowCompressed = true });
        return Store(upload, path, texture, info);
    }

    // Inspect the prepared mips while they are still CPU-accessible. Retain
    // the atlas exactly like other DDS files, never read it back from the GPU.
    public UTexture2D? GetAtlas(Pal5GameData data, string? path, FVector4[] regions,
        byte minAlpha, int padding, out IList<FVector4> bounds)
    {
        bounds = regions;
        if (path == null) return null;
        if (TryGet(path, out var cached)) return cached.Texture;
        if (_pending.Remove(path, out var request)) URuntimeTextureLibrary.CancelLoadDDS(request.Handle);
        using var measure = Pal5LoadProfile.Measure("Pal5.Load.Atlas", path);
        var upload = _loaded.Begin(new TextureKey(path));
        var texture = URuntimeTextureLibrary.LoadDDSAtlas(data.Vfs.Resolve(path), regions,
            minAlpha, padding, out var measured, out var info);
        if (measured?.Count == regions.Length) bounds = measured;
        return Store(upload, path, texture, info).Texture;
    }

    private Pal5TextureInfo Store(TextureCache<Pal5TextureInfo>.Request upload, string path, UTexture2D? texture,
        FRuntimeTextureInfo info)
    {
        int before = Count;
        var result = upload.Publish(new Pal5TextureInfo(texture, info.UsesAlphaCutout, info.UsesAlphaBlend));
        if (info.BlockCompressed && Count > before) Compressed++;
        if (texture == null && upload.IsCurrent)
            UnrealSharp.Log.UnrealLogger.LogWarning("Pal5", $"[pal5] unreadable DDS '{path}'");
        return result;
    }

    public void Clear()
    {
        foreach (var request in _pending.Values) URuntimeTextureLibrary.CancelLoadDDS(request.Handle);
        _pending.Clear();
        _loaded.Clear();
        Compressed = 0;
    }

    public void Dispose()
    {
        Clear();
        _loaded.Dispose();
    }
}
