using Pal.UI;
using UnrealSharp.SharpDemo;
using UnrealSharp.Engine;
using UnrealSharp.RuntimeWidgetLayout;
using UnrealSharp.UMG;

namespace ManagedSharpDemo;

internal sealed class PresentationMenu : IDisposable
{
    private const float Step = 0.1f;
    private const string LayoutPath = MenuLayouts.LayoutFolder + "Pal4PresentationMenu.json";
    private const string MobileScale = "r.MobileContentScaleFactor";
    private const string DesktopAA = "r.AntiAliasingMethod";
    private const string MobileAA = "r.Mobile.AntiAliasing";
    private const string DynamicShadows = "ShowFlag.DynamicShadows";
    private const string InsetShadows = "r.Mobile.SupportInsetShadows";
    private const string FrameRateLimit = "t.MaxFPS";

    private readonly URuntimeJsonWidget _widget;
    private readonly AudioLevels _settings;
    private readonly Action _audioChanged;
    private readonly PalTouchStick _stick;
    private static readonly bool _mobile = UGameplayStatics.PlatformName is "Android" or "IOS";
    private float _mobileScale;
    private (int Width, int Height, float Scale)? _shownResolution;
    private bool _disposed;

    private PresentationMenu(URuntimeJsonWidget widget, AudioLevels settings, Action audioChanged,
        PalTouchStick stick)
    {
        _widget = widget;
        _settings = settings;
        _audioChanged = audioChanged;
        _stick = stick;
    }

    public static PresentationMenu? TryCreate(AudioLevels settings, Action audioChanged,
        PalTouchStick stick, bool separateEffects = false)
    {
        if (!UProjectFileLibrary.ReadText(Path.Combine(UProjectFileLibrary.ProjectDirectory, LayoutPath), out string json))
            return null;
        var viewport = UWidgetLayoutLibrary.ViewportSize;
        double dpi = Math.Max(.001, UWidgetLayoutLibrary.ViewportScale);
        var layout = PresentationLayout.Arrange(json, viewport.X / dpi, viewport.Y / dpi, _mobile, PalTouchStick.IsSupported);
        URuntimeJsonWidget? widget = URuntimeJsonWidgetLibrary.CreateJsonWidget(layout, 150);
        if (widget == null) return null;
        if (separateEffects)
        {
            widget.SetElementText("pal4_audio_bgm_label", "音乐");
            widget.SetElementText("pal4_audio_voice_label", "音效");
            widget.SetElementText("pal4_presentation_status", "音量与图形设置仅在本次运行内生效");
        }
        var menu = new PresentationMenu(widget, settings, audioChanged, stick);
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

    public string? HandleAction(string id)
    {
        string action = id.ToLowerInvariant();
        return HandleAudioAction(action) ? "ok" : HandleGraphicsAction(action);
    }

    private bool HandleAudioAction(string action)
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
        RefreshAudio();
        _audioChanged();
        return true;
    }

    private string? HandleGraphicsAction(string action)
    {
        if (action == "pal4_presentation_stick_toggle")
        {
            _stick.Hidden = !_stick.Hidden;
            RefreshStick();
            _widget.SetElementText("pal4_presentation_status",
                _stick.Hidden ? "摇杆已隐藏，触摸与按键仍可操作" : "摇杆已显示");
            return "ok";
        }

        (string? variable, int value) = action switch
        {
            "pal4_presentation_scale_1" when _mobile => (MobileScale, 1),
            "pal4_presentation_scale_2" when _mobile => (MobileScale, 2),
            "pal4_presentation_aa_off" => (DesktopAA, 0),
            "pal4_presentation_aa_fxaa" => (DesktopAA, 1),
            "pal4_presentation_aa_taa" => (DesktopAA, 2),
            "pal4_presentation_shadows_off" => (DynamicShadows, 0),
            "pal4_presentation_shadows_on" => (DynamicShadows, 1),
            "pal4_presentation_inset_off" when _mobile => (InsetShadows, 0),
            "pal4_presentation_inset_on" when _mobile => (InsetShadows, 1),
            "pal4_presentation_fps_30" => (FrameRateLimit, 30),
            "pal4_presentation_fps_60" => (FrameRateLimit, 60),
            "pal4_presentation_fps_90" => (FrameRateLimit, 90),
            _ => (null, 0)
        };
        if (variable == null) return null;

        bool applied = variable == FrameRateLimit ? TrySetFrameRate(value) : TrySetGraphicsVariable(variable, value);
        _widget.SetElementText("pal4_presentation_status", applied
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
        _widget.SetElementProgress("pal4_audio_bgm_bar", _settings.BgmVolume);
        _widget.SetElementProgress("pal4_audio_voice_bar", _settings.VoiceVolume);
        _widget.SetElementText("pal4_audio_bgm_value", Percent(_settings.BgmVolume));
        _widget.SetElementText("pal4_audio_voice_value", Percent(_settings.VoiceVolume));
    }

    private static string Percent(float volume) => $"{MathF.Round(volume * 100f)}%";

    private void RefreshStick()
    {
        bool supported = PalTouchStick.IsSupported;
        if (!supported) return;

        _widget.SetElementText("pal4_presentation_stick_toggle",
            _stick.Hidden ? "已开启 · 点击显示摇杆" : "已关闭 · 点击隐藏摇杆");
        SetChoice("pal4_presentation_stick_toggle", _stick.Hidden);
    }

    private void RefreshGraphics()
    {
        float fps = SystemLibrary.GetConsoleVariableFloatValue(FrameRateLimit);
        int pace = _mobile ? UGameUserSettings.FramePace : 0;
        if (pace > 0 && (fps <= 0 || pace < fps)) fps = pace;
        SetChoice("pal4_presentation_fps_30", fps == 30f);
        SetChoice("pal4_presentation_fps_60", fps == 60f);
        SetChoice("pal4_presentation_fps_90", fps == 90f);
        _widget.SetElementText("pal4_presentation_fps_value", fps > 0 ? $"{fps:0.#} FPS" : "不限");

        int aa = SystemLibrary.GetConsoleVariableIntValue(_mobile ? MobileAA : DesktopAA);
        SetChoice("pal4_presentation_aa_off", aa == 0);
        SetChoice("pal4_presentation_aa_fxaa", aa == 1);
        SetChoice("pal4_presentation_aa_taa", aa == 2);
        _widget.SetElementText("pal4_presentation_aa_value", aa switch
        {
            0 => "关闭", 1 => "FXAA", 2 => "TAA", 3 => "MSAA", 4 => "TSR", _ => "其他"
        });

        int shadows = SystemLibrary.GetConsoleVariableIntValue(DynamicShadows);
        SetChoice("pal4_presentation_shadows_off", shadows == 0);
        SetChoice("pal4_presentation_shadows_on", shadows == 1);
        _widget.SetElementText("pal4_presentation_shadows_value", shadows switch
        {
            0 => "关闭", 1 => "开启", _ => "默认"
        });

        if (_mobile)
        {
            _mobileScale = SystemLibrary.GetConsoleVariableFloatValue(MobileScale);
            SetChoice("pal4_presentation_scale_1", _mobileScale == 1f);
            SetChoice("pal4_presentation_scale_2", _mobileScale == 2f);
            bool inset = SystemLibrary.GetConsoleVariableBoolValue(InsetShadows);
            SetChoice("pal4_presentation_inset_off", !inset);
            SetChoice("pal4_presentation_inset_on", inset);
            _widget.SetElementText("pal4_presentation_inset_value", inset ? "开启" : "关闭");
        }

        RefreshResolution();
    }

    private void RefreshResolution()
    {
        var viewport = UWidgetLayoutLibrary.ViewportSize;
        var resolution = (Width: (int)viewport.X, Height: (int)viewport.Y, Scale: _mobileScale);
        if (resolution == _shownResolution) return;

        _shownResolution = resolution;
        string mode = _mobile ? (_mobileScale > 0f ? $"{_mobileScale:0.##}× · " : "原生 · ") : "";
        _widget.SetElementText("pal4_presentation_scale_value", $"{mode}{resolution.Width}×{resolution.Height}");
    }

    private void SetChoice(string id, bool selected) => _widget.SetElementRenderOpacity(id, selected ? 1f : 0.58f);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        URuntimeJsonWidgetLibrary.RemoveJsonWidget(_widget);
    }
}
