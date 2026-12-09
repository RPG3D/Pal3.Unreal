using Pal3.Game.Settings;
using UnrealSharp.Engine;
using UnrealSharp.RuntimeWidgetLayout;
using UnrealSharp.UMG;

namespace ManagedSharpDemo;

/// <summary>
/// PAL3/PAL3A counterpart of the PAL4 presentation menu: audio levels, mobile
/// renderer options, frame pacing and the touch-stick visibility toggle.
/// </summary>
internal sealed class Pal3PresentationMenu : IDisposable
{
    private const float Step = 0.1f;
    private const string LayoutPath = "Script/Pal3.Frontend/Layouts/Pal3PresentationMenu.json";
    private const string MobileScale = "r.MobileContentScaleFactor";
    private const string DesktopAA = "r.AntiAliasingMethod";
    private const string MobileAA = "r.Mobile.AntiAliasing";
    private const string DynamicShadows = "ShowFlag.DynamicShadows";
    private const string InsetShadows = "r.Mobile.SupportInsetShadows";
    private const string FrameRateLimit = "t.MaxFPS";

    private readonly URuntimeJsonWidget _widget;
    private readonly GameSettings _settings;
    private readonly Pal3TouchStick _stick;
    private readonly bool _mobile = UGameplayStatics.PlatformName is "Android" or "IOS";
    private float _mobileScale;
    private (int Width, int Height, float Scale)? _shownResolution;
    private bool _disposed;

    private Pal3PresentationMenu(URuntimeJsonWidget widget, GameSettings settings, Pal3TouchStick stick)
    {
        _widget = widget;
        _settings = settings;
        _stick = stick;
    }

    public static Pal3PresentationMenu? TryCreate(GameSettings settings, Pal3TouchStick stick)
    {
        URuntimeJsonWidget? widget = URuntimeJsonWidgetLibrary.CreateJsonWidgetFromFile(LayoutPath, 110, true);
        if (widget == null) return null;
        var menu = new Pal3PresentationMenu(widget, settings, stick);
        menu.RefreshAudio();
        menu.RefreshGraphics();
        menu.RefreshStick();
        return menu;
    }

    public bool TryConsumeAction(out string action)
    {
        RefreshResolution();
        if (_widget.ConsumeClickedButton(out var id))
        {
            action = id.ToString();
            return true;
        }

        action = string.Empty;
        return false;
    }

    public bool HandleAudioAction(string action)
    {
        switch (action)
        {
            case "pal3_audio_bgm_minus": _settings.SetMusicVolume(_settings.MusicVolume - Step); break;
            case "pal3_audio_bgm_plus": _settings.SetMusicVolume(_settings.MusicVolume + Step); break;
            case "pal3_audio_sfx_minus": _settings.SetSfxVolume(_settings.SfxVolume - Step); break;
            case "pal3_audio_sfx_plus": _settings.SetSfxVolume(_settings.SfxVolume + Step); break;
            default: return false;
        }

        RefreshAudio();
        return true;
    }

    public string? HandleGraphicsAction(string action)
    {
        if (action == "pal3_presentation_stick_toggle")
        {
            _stick.Hidden = !_stick.Hidden;
            RefreshStick();
            _widget.SetElementText("pal3_presentation_status",
                _stick.Hidden ? "摇杆已隐藏，触摸与按键仍可操作" : "摇杆已显示");
            return "ok";
        }

        (string? variable, int value) = action switch
        {
            "pal3_presentation_scale_1" when _mobile => (MobileScale, 1),
            "pal3_presentation_scale_2" when _mobile => (MobileScale, 2),
            "pal3_presentation_aa_off" => (DesktopAA, 0),
            "pal3_presentation_aa_fxaa" => (DesktopAA, 1),
            "pal3_presentation_aa_taa" => (DesktopAA, 2),
            "pal3_presentation_shadows_off" => (DynamicShadows, 0),
            "pal3_presentation_shadows_on" => (DynamicShadows, 1),
            "pal3_presentation_inset_off" when _mobile => (InsetShadows, 0),
            "pal3_presentation_inset_on" when _mobile => (InsetShadows, 1),
            "pal3_presentation_fps_30" => (FrameRateLimit, 30),
            "pal3_presentation_fps_60" => (FrameRateLimit, 60),
            "pal3_presentation_fps_90" => (FrameRateLimit, 90),
            _ => (null, 0)
        };
        if (variable == null) return null;

        bool applied = variable == FrameRateLimit ? TrySetFrameRate(value) : TrySetGraphicsVariable(variable, value);
        _widget.SetElementText("pal3_presentation_status", applied
            ? "图形设置即时应用，仅本次运行有效"
            : variable == FrameRateLimit ? "当前显示配置不支持所选帧率" : "当前渲染配置未接受这项设置");
        RefreshGraphics();
        return applied ? "ok" : "unavailable";
    }

    private bool TrySetGraphicsVariable(string variable, int value)
    {
        SystemLibrary.ExecuteConsoleCommand($"{variable} {value}");
        // The editor can use the mobile renderer while running on desktop.
        if (variable == DesktopAA) SystemLibrary.ExecuteConsoleCommand($"{MobileAA} {value}");

        string effectiveVariable = variable == DesktopAA && _mobile ? MobileAA : variable;
        return variable == MobileScale
            ? SystemLibrary.GetConsoleVariableFloatValue(MobileScale) == value
            : SystemLibrary.GetConsoleVariableIntValue(effectiveVariable) == value;
    }

    private bool TrySetFrameRate(int fps)
    {
        int previousPace = _mobile ? UGameUserSettings.FramePace : 0;
        if (_mobile)
        {
            // Mobile presentation pacing is independent of the game thread cap.
            SystemLibrary.ExecuteConsoleCommand($"r.SetFramePace {fps}");
            if (UGameUserSettings.FramePace != fps)
            {
                if (previousPace > 0) SystemLibrary.ExecuteConsoleCommand($"r.SetFramePace {previousPace}");
                return false;
            }
        }

        SystemLibrary.ExecuteConsoleCommand($"{FrameRateLimit} {fps}");
        if (SystemLibrary.GetConsoleVariableFloatValue(FrameRateLimit) == fps) return true;

        if (previousPace > 0) SystemLibrary.ExecuteConsoleCommand($"r.SetFramePace {previousPace}");
        return false;
    }

    private void RefreshAudio()
    {
        _widget.SetElementProgress("pal3_audio_bgm_bar", _settings.MusicVolume);
        _widget.SetElementProgress("pal3_audio_sfx_bar", _settings.SfxVolume);
        _widget.SetElementText("pal3_audio_bgm_value", Percent(_settings.MusicVolume));
        _widget.SetElementText("pal3_audio_sfx_value", Percent(_settings.SfxVolume));
    }

    private static string Percent(float volume) => $"{MathF.Round(volume * 100f)}%";

    private void RefreshStick()
    {
        bool supported = Pal3TouchStick.IsSupported;
        _widget.SetElementVisible("pal3_presentation_stick_label", supported);
        _widget.SetElementVisible("pal3_presentation_stick_toggle", supported);
        if (!supported) return;

        _widget.SetElementText("pal3_presentation_stick_toggle",
            _stick.Hidden ? "摇杆显隐 · 隐藏" : "摇杆显隐 · 显示");
        SetChoice("pal3_presentation_stick_toggle", !_stick.Hidden);
    }

    private void RefreshGraphics()
    {
        float fps = SystemLibrary.GetConsoleVariableFloatValue(FrameRateLimit);
        int pace = _mobile ? UGameUserSettings.FramePace : 0;
        if (pace > 0 && (fps <= 0 || pace < fps)) fps = pace;
        SetChoice("pal3_presentation_fps_30", fps == 30f);
        SetChoice("pal3_presentation_fps_60", fps == 60f);
        SetChoice("pal3_presentation_fps_90", fps == 90f);
        _widget.SetElementText("pal3_presentation_fps_value", fps > 0 ? $"{fps:0.#} FPS" : "不限");

        int aa = SystemLibrary.GetConsoleVariableIntValue(_mobile ? MobileAA : DesktopAA);
        SetChoice("pal3_presentation_aa_off", aa == 0);
        SetChoice("pal3_presentation_aa_fxaa", aa == 1);
        SetChoice("pal3_presentation_aa_taa", aa == 2);
        _widget.SetElementText("pal3_presentation_aa_value", aa switch
        {
            0 => "关闭", 1 => "FXAA", 2 => "TAA", 3 => "MSAA", 4 => "TSR", _ => "其他"
        });

        int shadows = SystemLibrary.GetConsoleVariableIntValue(DynamicShadows);
        SetChoice("pal3_presentation_shadows_off", shadows == 0);
        SetChoice("pal3_presentation_shadows_on", shadows == 1);
        _widget.SetElementText("pal3_presentation_shadows_value", shadows switch
        {
            0 => "关闭", 1 => "开启", _ => "默认"
        });

        _widget.SetElementVisible("pal3_presentation_scale_1", _mobile);
        _widget.SetElementVisible("pal3_presentation_scale_2", _mobile);
        _widget.SetElementVisible("pal3_presentation_inset_off", _mobile);
        _widget.SetElementVisible("pal3_presentation_inset_on", _mobile);
        if (_mobile)
        {
            _mobileScale = SystemLibrary.GetConsoleVariableFloatValue(MobileScale);
            SetChoice("pal3_presentation_scale_1", _mobileScale == 1f);
            SetChoice("pal3_presentation_scale_2", _mobileScale == 2f);
            bool inset = SystemLibrary.GetConsoleVariableBoolValue(InsetShadows);
            SetChoice("pal3_presentation_inset_off", !inset);
            SetChoice("pal3_presentation_inset_on", inset);
            _widget.SetElementText("pal3_presentation_inset_value", inset ? "开启" : "关闭");
        }
        else
        {
            _widget.SetElementText("pal3_presentation_inset_value", "仅移动端");
        }

        RefreshResolution();
    }

    private void RefreshResolution()
    {
        var viewport = UWidgetLayoutLibrary.ViewportSize;
        var resolution = (Width: (int)viewport.X, Height: (int)viewport.Y, Scale: _mobileScale);
        if (resolution == _shownResolution) return;

        _shownResolution = resolution;
        string mode = !_mobile ? "仅移动端" : _mobileScale > 0f ? $"{_mobileScale:0.##}×" : "原生";
        _widget.SetElementText("pal3_presentation_scale_value", $"{mode} · {resolution.Width}×{resolution.Height}");
    }

    private void SetChoice(string id, bool selected) => _widget.SetElementRenderOpacity(id, selected ? 1f : 0.58f);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        URuntimeJsonWidgetLibrary.RemoveJsonWidget(_widget);
    }
}
