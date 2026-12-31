namespace Pal.Rendering;

/// <summary>A name within one source scope. Include the archive or mount in Path
/// if the same cache serves more than one source. Variant describes conversions
/// that change pixel data. Material animation is independent of this key.</summary>
public readonly record struct TextureKey(string Path, bool Mipmaps = true, bool Linear = false, string? Variant = null)
{
    public bool Equals(TextureKey other) =>
        Mipmaps == other.Mipmaps && Linear == other.Linear && Variant == other.Variant &&
        StringComparer.OrdinalIgnoreCase.Equals(Path, other.Path);

    public override int GetHashCode() => HashCode.Combine(
        Path == null ? 0 : StringComparer.OrdinalIgnoreCase.GetHashCode(Path), Mipmaps, Linear, Variant);
}

/// <summary>One owner, such as a scene or session. The owner calls Lookup,
/// Publish, Clear and Dispose on the host thread. A worker may prepare data,
/// but must marshal its completion back to the owner thread before publishing.
/// Each successful publication transfers one independently releasable resource.
/// Consumers borrow it through the end of this generation.</summary>
public sealed class TextureCache<T> : IDisposable
{
    private readonly Dictionary<TextureKey, T> _items = new();
    private readonly Func<T, bool> _valid;
    private readonly Action<T> _release;
    private long _generation;
    private bool _disposed;

    public int Loaded { get; private set; }
    public int Failed => _items.Count - Loaded;

    public TextureCache(Func<T, bool> valid, Action<T> release)
    {
        _valid = valid ?? throw new ArgumentNullException(nameof(valid));
        _release = release ?? throw new ArgumentNullException(nameof(release));
    }

    // A cached failure is a hit too. Missing resources are retried after Clear.
    public bool TryGet(TextureKey key, out T value)
    {
        if (_disposed) throw new ObjectDisposedException(nameof(TextureCache<T>));
        return _items.TryGetValue(key, out value!);
    }

    public Request Begin(TextureKey key)
    {
        if (_disposed) throw new ObjectDisposedException(nameof(TextureCache<T>));
        return new Request(this, key);
    }

    public readonly struct Request
    {
        private readonly TextureCache<T> _owner;
        private readonly TextureKey _key;
        private readonly long _generation;

        internal Request(TextureCache<T> owner, TextureKey key)
            => (_owner, _key, _generation) = (owner, key, owner._generation);

        public bool IsCurrent => !_owner._disposed && _generation == _owner._generation;

        /// <summary>Return the winning entry. Release late or redundant uploads
        /// immediately. A stale request never borrows from the replacement scene.</summary>
        public T Publish(T value)
        {
            bool valid = _owner._valid(value);
            if (IsCurrent && _owner._items.TryAdd(_key, value))
            {
                if (valid) _owner.Loaded++;
                return value;
            }
            if (valid) _owner._release(value);
            return IsCurrent && _owner._items.TryGetValue(_key, out var existing) ? existing : default!;
        }
    }

    public void Clear()
    {
        _generation++;
        if (_items.Count == 0) return;
        var values = _items.Values.ToArray();
        _items.Clear();
        Loaded = 0;
        // Detach all entries before calling the host, even when one release fails.
        List<Exception>? errors = null;
        foreach (var value in values)
        {
            try { if (_valid(value)) _release(value); }
            catch (Exception e) { (errors ??= new()).Add(e); }
        }
        if (errors != null) throw new AggregateException(errors);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Clear();
    }
}
