namespace Pal.Rendering;

/// <summary>For host resources that can outlive the scene through managed UI
/// or actor bindings. The host thread retires resources after their managed
/// owner dies. Explicit release and session teardown take precedence.</summary>
public sealed class OwnerTrackedResources<T> where T : class
{
    private readonly Action<T> _release;
    private readonly Action _requestCollection;

    public OwnerTrackedResources(Action<T> release, Action requestCollection)
    {
        _release = release ?? throw new ArgumentNullException(nameof(release));
        _requestCollection = requestCollection ?? throw new ArgumentNullException(nameof(requestCollection));
    }

    private readonly Dictionary<T, WeakReference<object>> _owners = new();
    private readonly List<T> _releasedAssets = new();
    private int _lastCollection = CollectionCount;
    private int? _sceneCollection;

    private static int CollectionCount => GC.CollectionCount(0) + GC.CollectionCount(GC.MaxGeneration);

    public void Track(object owner, T? asset)
    {
        if (asset != null)
            _owners.Add(asset, new WeakReference<object>(owner));
    }

    public void Release(T? asset)
    {
        if (asset != null && _owners.Remove(asset))
            _release(asset);
    }

    public void RequestCollectionAfterNextFullGc()
    {
        _sceneCollection = GC.CollectionCount(GC.MaxGeneration);
    }

    public void Tick()
    {
        int collection = CollectionCount;
        bool sceneCollectionFinished = _sceneCollection is int previous &&
            GC.CollectionCount(GC.MaxGeneration) != previous;
        if (collection == _lastCollection && !sceneCollectionFinished) return;
        _lastCollection = collection;

        foreach (var (asset, owner) in _owners)
        {
            if (!owner.TryGetTarget(out _))
                _releasedAssets.Add(asset);
        }

        foreach (var asset in _releasedAssets)
            Release(asset);
        _releasedAssets.Clear();

        if (sceneCollectionFinished)
        {
            _sceneCollection = null;
            _requestCollection();
        }
    }

    public void Clear()
    {
        _sceneCollection = null;
        if (_owners.Count == 0) return;
        var assets = _owners.Keys.ToArray();
        _owners.Clear();
        foreach (var asset in assets) _release(asset);
        _requestCollection();
    }
}
