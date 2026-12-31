namespace Pal3.Core;

/// <summary>Registers legacy code pages when the host runtime exposes a provider (Unity uses Mono I18N).</summary>
public static class PalEncoding
{
    public static void RegisterCodePages()
    {
        Pal.Compat.TextEncodingCompat.RegisterCodePages();
    }
}
