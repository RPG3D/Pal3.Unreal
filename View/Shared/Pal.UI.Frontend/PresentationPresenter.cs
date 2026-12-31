using PalUiFramework;
namespace Pal.UI.Frontend;

/// <summary>Values read back from the renderer. Null marks an unsupported mobile feature.</summary>
public readonly record struct PresentationValues(float Fps, int Antialiasing, int Shadows,
    int Width, int Height, float? Scale = null, bool? InsetShadows = null, bool? StickHidden = null);

public sealed class PresentationPresenter
{
    private readonly UiDocument _view;
    private readonly AudioLevels _audio;
    private readonly Action? _audioChanged;
    private readonly Func<PresentationValues> _read;
    private readonly Func<PresentationAction,bool> _apply;
    private readonly Action<bool>? _setStick;
    private (int Width, int Height, float? Scale)? _shownResolution;

    public PresentationPresenter(UiDocument view, AudioLevels audio, Action? audioChanged,
        Func<PresentationValues> read, Func<PresentationAction,bool> apply, Action<bool>? setStick = null,
        bool separateEffects = false)
    {
        _view = view;
        _audio = audio;
        _audioChanged = audioChanged;
        _read = read;
        _apply = apply;
        _setStick = setStick;
        if (separateEffects)
        {
            view.SetText("pal4_audio_bgm_label", "音乐");
            view.SetText("pal4_audio_voice_label", "音效");
            Status("音量与图形设置仅在本次运行内生效");
        }
        RefreshAudio();
        RefreshGraphics();
    }

    public string? Handle(string id)
    {
        string action = id.ToLowerInvariant();
        if (action == "pal4_audio_close") return "close";
        if (action == "pal4_presentation_resume") return "resume";
        if (_audio.Adjust(action))
        {
            RefreshAudio();
            _audioChanged?.Invoke();
            return "ok";
        }
        var current = _read();
        if (action == "pal4_presentation_stick_toggle")
        {
            if (_setStick == null || current.StickHidden is not bool hidden) return "unavailable";
            _setStick(!hidden);
            RefreshGraphics();
            Status(hidden ? "摇杆已显示" : "摇杆已隐藏，触摸与按键仍可操作");
            return "ok";
        }
        if (PresentationAction.Parse(action, current.Scale.HasValue) is not { } option) return null;
        bool applied = (option.Option != PresentationOption.InsetShadows || current.InsetShadows.HasValue)
            && _apply(option);
        RefreshGraphics();
        Status(applied ? "图形设置即时应用，仅本次运行有效" :
            option.Option == PresentationOption.FrameRateLimit ? "当前显示配置不支持所选帧率" : "当前渲染配置未接受这项设置");
        return applied ? "ok" : "unavailable";
    }

    public void Status(string message) => _view.SetText("pal4_presentation_status", message);

    private void RefreshAudio()
    {
        void Volume(string key, float value)
        {
            _view.SetProgress($"pal4_audio_{key}_bar", value);
            _view.SetText($"pal4_audio_{key}_value", $"{MathF.Round(value*100)}%");
        }
        Volume("bgm",_audio.BgmVolume);
        Volume("voice",_audio.VoiceVolume);
    }

    public void RefreshResolution(int width, int height, float? scale)
    {
        var next = (width,height,scale);
        if (_shownResolution == next) return;
        _shownResolution = next;
        string mode = scale.HasValue ? (scale > 0 ? $"{scale:0.##}× · " : "原生 · ") : "";
        _view.SetText("pal4_presentation_scale_value", $"{mode}{width}×{height}");
    }

    private void Choice(string name, bool selected) =>
        _view.SetOpacity("pal4_presentation_" + name, selected ? 1f : .58f);

    private void RefreshGraphics()
    {
        var state = _read();
        Choice("fps_30", state.Fps == 30);
        Choice("fps_60", state.Fps == 60);
        Choice("fps_90", state.Fps == 90);
        _view.SetText("pal4_presentation_fps_value", state.Fps > 0 ? $"{state.Fps:0.#} FPS" : "不限");
        Choice("aa_off", state.Antialiasing == 0);
        Choice("aa_fxaa", state.Antialiasing == 1);
        Choice("aa_taa", state.Antialiasing == 2);
        _view.SetText("pal4_presentation_aa_value", state.Antialiasing switch
        {
            0 => "关闭", 1 => "FXAA", 2 => "TAA", 3 => "MSAA", 4 => "TSR", _ => "其他"
        });
        Choice("shadows_off", state.Shadows == 0);
        Choice("shadows_on", state.Shadows == 1);
        _view.SetText("pal4_presentation_shadows_value", state.Shadows switch
        {
            0 => "关闭", 1 => "开启", _ => "默认"
        });
        if (state.Scale is float scale)
        {
            Choice("scale_1", MathF.Abs(scale-1) < .01f);
            Choice("scale_2", MathF.Abs(scale-2) < .01f);
        }
        if (state.InsetShadows is bool inset)
        {
            Choice("inset_off", !inset);
            Choice("inset_on", inset);
            _view.SetText("pal4_presentation_inset_value", inset ? "开启" : "关闭");
        }
        if (state.StickHidden is bool hidden)
        {
            _view.SetText("pal4_presentation_stick_toggle", hidden ? "已开启 · 点击显示摇杆" : "已关闭 · 点击隐藏摇杆");
            Choice("stick_toggle",hidden);
        }
        RefreshResolution(state.Width,state.Height,state.Scale);
    }
}
