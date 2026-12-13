namespace ManagedSharpDemo;

using Pal5.Core.Game;
using UnrealSharp.CoreUObject;
using UnrealSharp.Engine;
using UnrealSharp.RuntimeTexture;

/// <summary>The VFS resolves names and casing. Only paths, options, metadata
/// and UE references cross the managed boundary for file textures.</summary>
internal static class Pal5NativeTexture
{
    public static UTexture2D? Load(Pal5GameData data, string? path, out FRuntimeTextureInfo info,
        FRuntimeTextureOptions options = default)
    {
        info = default;
        if (path == null) return null;
        string resolved = data.Vfs.Resolve(path);
        return path.EndsWith(".tga", StringComparison.OrdinalIgnoreCase)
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
    private readonly Dictionary<string, int> _pending = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Pal5TextureInfo> _loaded = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<UTexture2D> _owned = new();
    public int Count => _owned.Count;
    public int Compressed { get; private set; }
    public int Pending => _pending.Count;

    // Actors are built after the scene and released before it. Borrow only
    // completed, successful surface uploads with the same decode options.
    private bool TryGet(string path, out Pal5TextureInfo info) =>
        _loaded.TryGetValue(path, out info) ||
        (scene != null && scene._loaded.TryGetValue(path, out info) && info.Texture != null);

    public void Prefetch(Pal5GameData data, string? path)
    {
        if (path == null || Pending >= 2 || TryGet(path, out _) || _pending.ContainsKey(path)) return;
        int handle = URuntimeTextureLibrary.BeginLoadDDS(data.Vfs.Resolve(path), new() { AllowCompressed = true });
        if (handle != 0) _pending.Add(path, handle);
    }

    public bool Ready(string? path)
    {
        if (path == null || !_pending.TryGetValue(path, out int handle)) return true;
        var texture = URuntimeTextureLibrary.FinishLoadDDS(handle, out bool ready, out var info);
        if (!ready) return false;
        _pending.Remove(path);
        Store(path, texture, info);
        return true;
    }

    public Pal5TextureInfo Get(Pal5GameData data, string? path)
    {
        if (path == null) return default;
        if (TryGet(path, out var cached)) return cached;
        // A synchronous request (e.g. a scripted spawn) can overtake a prefetch.
        if (_pending.Remove(path, out int handle)) URuntimeTextureLibrary.CancelLoadDDS(handle);
        var texture = Pal5NativeTexture.Load(data, path, out var info, new() { AllowCompressed = true });
        return Store(path, texture, info);
    }

    private Pal5TextureInfo Store(string path, UTexture2D? texture, FRuntimeTextureInfo info)
    {
        if (texture != null)
        {
            _owned.Add(texture);
            if (info.BlockCompressed) Compressed++;
        }
        else UnrealSharp.Log.UnrealLogger.LogWarning("Pal5", $"[pal5] unreadable DDS '{path}'");
        return _loaded[path] = new Pal5TextureInfo(texture, info.UsesAlphaCutout, info.UsesAlphaBlend);
    }

    public void Dispose()
    {
        foreach (int handle in _pending.Values) URuntimeTextureLibrary.CancelLoadDDS(handle);
        _pending.Clear();
        foreach (var texture in _owned) URuntimeTextureLibrary.ReleaseTexture(texture);
        _owned.Clear();
        _loaded.Clear();
        Compressed = 0;
    }
}
