using Pal.Rendering;
using Pal3.Core.DataReader.Cpk;

namespace Pal3.Rendering;

/// <summary>One mounted game session. UI and actors can borrow textures across map changes.</summary>
public class Pal3TextureSet<T> : IDisposable where T : class
{
    public delegate T? DecodeImage(byte[] data, out bool hasAlpha);

    private readonly Func<string, bool> _exists;
    private readonly Func<string, byte[]?> _read;
    private readonly DecodeImage _decode;
    private readonly Action<string> _report;
    private readonly T _white;
    private readonly Action<T> _release;
    private readonly TextureCache<(T? Texture, bool Alpha)> _textures;
    private bool _disposed;

    public int Loaded => _textures.Loaded;
    public int Failed => _textures.Failed;

    public Pal3TextureSet(Func<string, bool> exists, Func<string, byte[]?> read, DecodeImage decode,
        T white, Action<T> release, Action<string> report)
    {
        _exists = exists;
        _read = read;
        _decode = decode;
        _white = white;
        _release = release;
        _report = report;
        _textures = new(entry => entry.Texture != null, entry => release(entry.Texture!));
    }

    private static string PathFor(string directory, string name)
    {
        const char sep = CpkConstants.DirectorySeparatorChar;
        string folder = directory.Replace('/', sep).Trim(sep);
        string file = name.Trim().Replace('/', sep).TrimStart(sep);
        return folder.Length == 0 ? file : folder + sep + file;
    }

    public static string ReplaceExtension(string path, string extension) =>
        Pal3TexturePath.ReplaceExtension(path, extension);

    public bool IsTgaSource(string directory, string name) =>
        !string.IsNullOrWhiteSpace(name) && !_exists(ReplaceExtension(PathFor(directory, name), ".dds"));

    public T[]? LoadSky(Pal3.Core.Pal3Profile profile, uint id) =>
        Pal3Sky.Load<T>(profile, id, _exists, (folder, name) =>
        {
            T texture = GetTexture(folder, name);
            return ReferenceEquals(texture, _white) ? null : texture;
        });

    public T GetTexture(string directory, string name) => GetTexture(directory, name, out _);

    public T GetTexture(string directory, string name, out bool hasAlpha)
    {
        if (_disposed) throw new ObjectDisposedException(nameof(Pal3TextureSet<T>));
        hasAlpha = false;
        if (string.IsNullOrWhiteSpace(name)) return _white;
        string path = PathFor(directory, name);
        string dds = ReplaceExtension(path, ".dds");
        // TGA and BMP names may resolve to one DDS. A missing optional DDS
        // must not suppress a different source file in the same directory.
        var original = new TextureKey(path);
        if (!_textures.TryGet(original, out var entry))
        {
            var preferred = new TextureKey(dds);
            bool knownDds = preferred != original && _textures.TryGet(preferred, out entry);
            if (knownDds && entry.Texture != null)
            {
                hasAlpha = entry.Alpha;
                return entry.Texture;
            }
            var source = dds;
            byte[]? bytes = !knownDds && _exists(dds) ? _read(dds) : null;
            if (bytes == null && preferred != original)
            {
                source = path;
                if (_exists(path)) bytes = _read(path);
            }
            bool alpha = false;
            var request = _textures.Begin(new TextureKey(source));
            T? texture = bytes == null ? null : _decode(bytes, out alpha);
            if (bytes != null && texture == null) _report($"[Pal3] texture decode failed: {source}");
            entry = request.Publish((texture, texture != null && alpha));
        }
        hasAlpha = entry.Alpha;
        return entry.Texture ?? _white;
    }

    public void Clear() => _textures.Clear();

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _textures.Dispose(); }
        finally { _release(_white); }
    }
}

public static class Pal3TexturePath
{
    public static string ReplaceExtension(string path, string extension)
    {
        int dot = path.LastIndexOf('.');
        return dot > path.LastIndexOf(CpkConstants.DirectorySeparatorChar) ? path[..dot] + extension : path + extension;
    }
}
