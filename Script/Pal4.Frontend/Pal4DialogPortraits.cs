using Pal4.Core.Archive;
using Pal4.Core.UI;
using UnrealSharp.CoreUObject;
using UnrealSharp.Engine;
using UnrealSharp.Log;

namespace ManagedSharpDemo;

internal sealed class Pal4DialogPortraits : IDisposable
{
    private readonly Pal4CpkArchive _archive;
    private readonly Pal4PortraitCatalog _catalog;
    private readonly Dictionary<string, UTexture2D> _atlases = new(StringComparer.OrdinalIgnoreCase);

    public Pal4DialogPortraits(string path)
    {
        _archive = Pal4CpkArchive.Open(path);
        try
        {
            _catalog = Pal4PortraitCatalog.Load(_archive);
        }
        catch
        {
            _archive.Dispose();
            throw;
        }
    }

    public DialogPortrait? Resolve(string? name, bool left)
    {
        if (!_catalog.TryGet(name, out Pal4PortraitSlice portrait)) return null;
        try
        {
            if (!_atlases.TryGetValue(portrait.AtlasPath, out UTexture2D? texture) || !texture.IsValid())
            {
                if (_archive.FindByPath(portrait.AtlasPath) is not { } entry) return null;
                texture = RenderingLibrary.ImportBufferAsTexture2D(_archive.ReadAllBytes(entry));
                if (texture == null) return null;
                _atlases[portrait.AtlasPath] = texture;
            }

            float width = texture.SizeX;
            float height = texture.SizeY;
            if (portrait.X + (long)portrait.Width > width || portrait.Y + (long)portrait.Height > height) return null;
            return new DialogPortrait(texture, !left, portrait.X / width, portrait.Y / height,
                (portrait.X + portrait.Width) / width, (portrait.Y + portrait.Height) / height);
        }
        catch (Exception error) when (error is IOException or InvalidDataException)
        {
            UnrealLogger.LogWarning("Pal4", $"[pal4] cannot load portrait '{name}': {error.Message}");
            return null;
        }
    }

    public void Dispose() => _archive.Dispose();
}
