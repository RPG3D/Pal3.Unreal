using System.ComponentModel;

namespace PalUiFramework;

/// <summary>One-way, typed projections. The page owns the subscription, and
/// UiDocument owns the last successful value for each control channel.</summary>
public sealed class UiBinding<T> : IDisposable
{
    private readonly UiDocument _page;
    private readonly List<Action<T>> _updates = new();
    private INotifyPropertyChanged? _source;
    private bool _disposed;

    internal UiBinding(UiDocument page)
    {
        _page = page;
        page.Disposed += Dispose;
    }

    private UiBinding<T> Add(string id, Action<T> update)
    {
        if (_disposed) throw new ObjectDisposedException(nameof(UiBinding<T>));
        if (!_page.Layout.Elements.ContainsKey(id)) throw new KeyNotFoundException($"No UI element named '{id}'");
        _updates.Add(update);
        return this;
    }

    public UiBinding<T> Text(string id, Func<T, string> get) => Add(id, item => _page.SetText(id, get(item)));
    public UiBinding<T> Visible(string id, Func<T, bool> get) => Add(id, item => _page.SetVisible(id, get(item)));
    public UiBinding<T> Enabled(string id, Func<T, bool> get) => Add(id, item => _page.SetButtonEnabled(id, get(item)));
    public UiBinding<T> Progress(string id, Func<T, float> get) => Add(id, item => _page.SetProgress(id, get(item)));
    public UiBinding<T> Opacity(string id, Func<T, float> get) => Add(id, item => _page.SetOpacity(id, get(item)));

    public void Update(T model)
    {
        if (_disposed) return;
        for (int i = 0; i < _updates.Count && !_disposed; ++i) _updates[i](model);
    }

    public void Observe(T model)
    {
        if (_disposed) throw new ObjectDisposedException(nameof(UiBinding<T>));
        if (model is not INotifyPropertyChanged source)
            throw new ArgumentException("Observe requires INotifyPropertyChanged", nameof(model));
        if (_source != null) _source.PropertyChanged -= Changed;
        _source = source;
        source.PropertyChanged += Changed;
        Update(model);
    }

    private void Changed(object? sender, PropertyChangedEventArgs args)
    {
        if (_source is T current) Update(current);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _page.Disposed -= Dispose;
        if (_source != null) _source.PropertyChanged -= Changed;
        _source = null;
        _updates.Clear();
    }
}

public sealed partial class UiDocument
{
    public UiBinding<T> Bind<T>() => _disposed
        ? throw new ObjectDisposedException(nameof(UiDocument)) : new UiBinding<T>(this);
}
