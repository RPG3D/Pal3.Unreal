namespace Pal4.Core.Game;

/// <summary>Atmosphere selected by the original engine outside the GOB list.</summary>
public static class Pal4SceneAtmosphere
{
    // M04's night capture binds Weather/smoke3.1 and draws 400 particles with
    // w_fog_L3's colours and sizes. It is absent from GameObjs.gob.
    // Keep this known scene policy explicit: giOpenWeather and other original
    // weather selections are not implemented by this fallback.
    public static string? WeatherEffect(string? scene, bool night) =>
        night && string.Equals(scene, "M04", System.StringComparison.OrdinalIgnoreCase)
            ? "w_fog_L3" : null;
}
