using Pal4.Core.Game;
using UnrealSharp.Log;
using UnrealSharp.RuntimeWidgetLayout;
using UnrealSharp.SharpDemo;

namespace ManagedSharpDemo;

/// <summary>
/// The in-game sound settings panel: one slider for music plus every non-voice
/// sample and one for dialogue voice. The runtime JSON widget has no slider
/// element, so each row uses -/+ buttons around a progress bar.
/// </summary>
internal sealed class Pal4AudioMenu : IDisposable
{
    private const float Step = 0.1f;
    private const string LayoutPath = "Script/Pal4.Frontend/Layouts/Pal4AudioMenu.json";

    private readonly URuntimeJsonWidget _widget;
    private readonly Pal4AudioSettings _settings;
    private readonly Action _changed;
    private bool _disposed;

    private Pal4AudioMenu(URuntimeJsonWidget widget, Pal4AudioSettings settings, Action changed)
    {
        _widget = widget;
        _settings = settings;
        _changed = changed;
    }

    public static Pal4AudioMenu? TryCreate(Pal4AudioSettings settings, Action changed)
    {
        string path = Path.Combine(UProjectFileLibrary.ProjectDirectory, LayoutPath);
        if (!UProjectFileLibrary.ReadText(path, out string json))
        {
            UnrealLogger.LogWarning("Pal4", $"[pal4] cannot read audio menu layout '{path}'");
            return null;
        }

        URuntimeJsonWidget? widget = URuntimeJsonWidgetLibrary.CreateJsonWidget(json, 110);
        if (widget == null) return null;
        var menu = new Pal4AudioMenu(widget, settings, changed);
        menu.Refresh();
        return menu;
    }

    /// <summary>Handles one frame of clicks; false means the panel was closed.</summary>
    public bool Tick()
    {
        if (_disposed) return false;
        while (_widget.ConsumeClickedButton(out var id))
        {
            string action = id.ToString();
            if (action == "pal4_audio_close") return false;
            HandleAction(action);
        }

        return true;
    }

    /// <summary>Adjusts one row; also used by the RC <c>menu-action</c> route.</summary>
    public bool HandleAction(string action)
    {
        switch (action)
        {
            case "pal4_audio_bgm_minus": _settings.BgmVolume -= Step; break;
            case "pal4_audio_bgm_plus": _settings.BgmVolume += Step; break;
            case "pal4_audio_voice_minus": _settings.VoiceVolume -= Step; break;
            case "pal4_audio_voice_plus": _settings.VoiceVolume += Step; break;
            default: return false;
        }

        _settings.Clamp();
        Refresh();
        _changed();
        return true;
    }

    private void Refresh()
    {
        _widget.SetElementProgress("pal4_audio_bgm_bar", _settings.BgmVolume);
        _widget.SetElementProgress("pal4_audio_voice_bar", _settings.VoiceVolume);
        _widget.SetElementText("pal4_audio_bgm_value", Percent(_settings.BgmVolume));
        _widget.SetElementText("pal4_audio_voice_value", Percent(_settings.VoiceVolume));
    }

    private static string Percent(float volume) => $"{MathF.Round(volume * 100f)}%";

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        URuntimeJsonWidgetLibrary.RemoveJsonWidget(_widget);
    }
}
