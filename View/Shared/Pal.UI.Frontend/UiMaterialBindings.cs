using System.Numerics;
using System.Text.Json;
using PalUiFramework;

namespace Pal.UI.Frontend;

/// <summary>Maps a logical material to the host asset and its parameter names.</summary>
public sealed class UiShaderMapping
{
    public string Asset { get; }
    public string BaseTexture { get; }
    private readonly Dictionary<string, string> _names = new(StringComparer.Ordinal);
    public string Parameter(string name) => _names.TryGetValue(name, out string? native) ? native : name;

    public UiShaderMapping(string asset, string baseTexture, IReadOnlyDictionary<string, string>? names = null)
    {
        Asset = asset;
        BaseTexture = baseTexture;
        if (names != null) foreach (var pair in names) _names.Add(pair.Key, pair.Value);
    }

    private static readonly Lazy<JsonElement> Catalog = new(() =>
    {
        using var stream = typeof(UiShaderMapping).Assembly.GetManifestResourceStream("Pal.UI.Materials.json")
            ?? throw new InvalidOperationException("Missing UI material catalog");
        using var doc = JsonDocument.Parse(stream);
        return doc.RootElement.Clone();
    });

    public static UiShaderMapping Resolve(string name, string engine)
    {
        if (!Catalog.Value.TryGetProperty(name, out var entry) || !entry.TryGetProperty(engine, out var host))
            throw new NotSupportedException($"{name} has no {engine} UI shader");
        var result = new UiShaderMapping(host.GetProperty("asset").GetString()!, host.GetProperty("base").GetString()!);
        if (host.TryGetProperty("parameters", out var parameters))
            foreach (var p in parameters.EnumerateObject()) result._names.Add(p.Name, p.Value.GetString()!);
        return result;
    }
}

/// <summary>One binding per (texture key, material instance). The document releases bindings before its page returns borrowed textures.</summary>
public abstract class UiMaterialBindings<TTexture, TMaterial> : IDisposable where TTexture : class where TMaterial : class
{
    private sealed class Binding
    {
        public UiShaderMapping Mapping = null!;
        public TMaterial Material = null!;
        public Action<string> Changed = null!;
    }

    private readonly Dictionary<(uint Texture, UiMaterial Source), Binding> _bindings = new();
    private readonly Dictionary<uint, TTexture> _textures = new();
    private readonly Dictionary<string, UiShaderMapping> _mappings = new(StringComparer.Ordinal);
    private readonly Func<uint, TTexture> _resolve;
    private readonly string _engine;
    protected UiMaterialBindings(string engine, Func<uint, TTexture> resolve) => (_engine, _resolve) = (engine, resolve);
    protected abstract TMaterial Create(string asset);
    protected abstract void SetFloat(TMaterial material, string name, float value);
    protected abstract void SetVector(TMaterial material, string name, Vector4 value);
    protected abstract void SetTexture(TMaterial material, string name, TTexture texture);
    protected abstract void Release(TMaterial material);
    protected virtual UiShaderMapping Map(string name) => UiShaderMapping.Resolve(name, _engine);

    public TTexture Texture(uint key)
    {
        if (!_textures.TryGetValue(key, out var texture))
        {
            texture = _resolve(key) ?? throw new InvalidDataException($"Missing UI texture {key}");
            _textures.Add(key, texture);
        }
        return texture;
    }

    public TMaterial? Material(UiImageSource image) => image.Material == null ? null :
        _bindings[(image.Texture, image.Material)].Material;

    public void Attach(UiDocument document, IReadOnlyDictionary<string, UiImageSource> images,
        Action<string, TTexture, TMaterial?> bindWidget)
    {
        document.Disposed += Dispose;
        foreach (var pair in images)
        {
            if (!document.Layout.Elements.TryGetValue(pair.Key, out var node) || node.Kind != UiKind.Image)
                throw new InvalidDataException($"Unknown UI image '{pair.Key}'");
            var image = pair.Value;
            TTexture texture = Texture(image.Texture);
            if (image.Material is { } source)
            {
                document.BindMaterial(pair.Key, source);
                var key = (image.Texture, source);
                if (!_bindings.ContainsKey(key))
                {
                    if (!_mappings.TryGetValue(source.Name, out var mapping))
                        _mappings.Add(source.Name, mapping = Map(source.Name));
                    var binding = new Binding { Mapping = mapping, Material = Create(mapping.Asset) };
                    _bindings.Add(key, binding);
                    SetTexture(binding.Material, mapping.BaseTexture, texture);
                    binding.Changed = name => Apply(binding, source, name);
                    foreach (var name in source.Scalars.Keys) binding.Changed(name);
                    foreach (var name in source.Vectors.Keys) binding.Changed(name);
                    foreach (var name in source.Textures.Keys) binding.Changed(name);
                    source.Changed += binding.Changed;
                }
            }
            bindWidget(pair.Key, texture, Material(image));
        }
    }

    private void Apply(Binding target, UiMaterial source, string name)
    {
        string native = target.Mapping.Parameter(name);
        if (native == target.Mapping.BaseTexture)
            throw new InvalidOperationException($"{source.Name}.{name} conflicts with the primary texture");
        if (source.Scalars.TryGetValue(name, out float scalar)) SetFloat(target.Material, native, scalar);
        else if (source.Vectors.TryGetValue(name, out var vector)) SetVector(target.Material, native, vector);
        else SetTexture(target.Material, native, Texture(source.Textures[name]));
    }

    public void Dispose()
    {
        foreach (var pair in _bindings)
        {
            pair.Key.Source.Changed -= pair.Value.Changed;
            Release(pair.Value.Material);
        }
        _bindings.Clear();
        _textures.Clear();
        _mappings.Clear();
    }
}
