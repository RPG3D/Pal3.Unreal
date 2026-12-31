using System.Numerics;

namespace PalUiFramework;

/// <summary>Page-local image key. The texture and parameter textures are borrowed from the host.</summary>
public sealed class UiImageSource
{
    public uint Texture { get; }
    public UiMaterial? Material { get; }
    public UiImageSource(uint texture, UiMaterial? material = null) => (Texture, Material) = (texture, material);
}

/// <summary>A logical material instance. Sharing an instance explicitly shares its animation state.</summary>
public sealed class UiMaterial
{
    public const string Prefix = "Material.";
    public string Name { get; }
    // Mutate on the owning UI thread. Only the changed parameter crosses the engine boundary.
    public event Action<string>? Changed;
    // Cache the channel name at registration so sampling a track never slices a string.
    private readonly Dictionary<string, string> _channels = new(StringComparer.Ordinal);
    private readonly Dictionary<string, float> _scalars = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Vector4> _vectors = new(StringComparer.Ordinal);
    private readonly Dictionary<string, uint> _textures = new(StringComparer.Ordinal);
    public IReadOnlyDictionary<string, float> Scalars => _scalars;
    public IReadOnlyDictionary<string, Vector4> Vectors => _vectors;
    public IReadOnlyDictionary<string, uint> Textures => _textures;

    public UiMaterial(string name) => Name = !string.IsNullOrWhiteSpace(name)
        ? name : throw new ArgumentException("Missing UI material name.", nameof(name));

    public void SetFloat(string name, float value) => Set(_scalars, name, value);
    public void SetVector(string name, Vector4 value) => Set(_vectors, name, value);
    public void SetTexture(string name, uint texture) => Set(_textures, name, texture);

    private void Set<T>(Dictionary<string, T> values, string name, T value) where T : IEquatable<T>
    {
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("Missing parameter name.", nameof(name));
        bool known = values.TryGetValue(name, out var previous);
        if (known && value.Equals(previous)) return;
        if (!known)
        {
            if (_scalars.ContainsKey(name) || _vectors.ContainsKey(name) || _textures.ContainsKey(name))
                throw new ArgumentException($"Conflicting types for {Name}.{name}");
            if (typeof(T) != typeof(uint)) _channels.Add(Prefix + name, name);
        }
        values[name] = value;
        try { Changed?.Invoke(name); }
        catch
        {
            // A failed texture lookup must not suppress a later retry with the same key.
            if (known) values[name] = previous!;
            else { values.Remove(name); _channels.Remove(Prefix + name); }
            throw;
        }
    }

    public bool TryRead(string property, out UiValue value)
    {
        value = default;
        if (!_channels.TryGetValue(property, out var name)) return false;
        if (_scalars.TryGetValue(name, out float scalar)) value = new UiValue(scalar);
        else if (_vectors.TryGetValue(name, out var vector)) value = new UiValue(vector);
        else return false;
        return true;
    }

    public bool TryWrite(string property, UiValue value)
    {
        if (!_channels.TryGetValue(property, out var name)) return false;
        if (value.Width == 1 && _scalars.ContainsKey(name)) SetFloat(name, value.Data.X);
        else if (value.Width == 4 && _vectors.ContainsKey(name)) SetVector(name, value.Data);
        else return false;
        return true;
    }
}
