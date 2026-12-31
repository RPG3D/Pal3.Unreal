using Pal.UI.Frontend;
using Pal.UI;
using UnrealSharp.PalUnreal;
using UnrealSharp.Engine;
using PalUnreal.UI;
using UnrealSharp.UMG;

namespace ManagedPalUnreal;

public sealed class PresentationMenu : IDisposable
{
    private const string LayoutPath = MenuLayouts.LayoutFolder + "PresentationMenu.json";
    private const string MobileScale = "r.MobileContentScaleFactor";
    private const string DesktopAA = "r.AntiAliasingMethod";
    private const string MobileAA = "r.Mobile.AntiAliasing";
    private const string DynamicShadows = "ShowFlag.DynamicShadows";
    private const string InsetShadows = "r.Mobile.SupportInsetShadows";
    private const string FrameRateLimit = "t.MaxFPS";

    private readonly PalWidget _widget;
    private readonly PresentationPresenter _presenter;
    private readonly PalTouchStick _stick;
    private static readonly bool _mobile = UGameplayStatics.PlatformName is "Android" or "IOS";
    private float _mobileScale;
    private bool _disposed;

    private PresentationMenu(PalWidget widget, AudioLevels settings, Action audioChanged,
        PalTouchStick stick, bool separateEffects)
    {
        _widget = widget;
        _stick = stick;
        _presenter = new(widget.Document, settings, audioChanged, ReadGraphics, Apply,
            hidden => stick.Hidden = hidden, separateEffects);
    }

    public static PresentationMenu? TryCreate(AudioLevels settings, Action audioChanged,
        PalTouchStick stick, bool separateEffects = false)
    {
        if (!UProjectFileLibrary.ReadText(Path.Combine(UProjectFileLibrary.ProjectDirectory, LayoutPath), out string json))
            return null;
        var viewport = UWidgetLayoutLibrary.ViewportSize;
        double dpi = Math.Max(.001, UWidgetLayoutLibrary.ViewportScale);
        var layout = PresentationLayout.Arrange(json, viewport.X / dpi, viewport.Y / dpi, _mobile, PalTouchStick.IsSupported);
        PalWidget? widget = PalWidget.Mount(layout, 150, PalUiFramework.UiInteraction.Modal);
        if (widget == null) return null;
        return new PresentationMenu(widget, settings, audioChanged, stick, separateEffects);
    }

    public bool TryConsumeAction(out string action)
    {
        var size = UWidgetLayoutLibrary.ViewportSize;
        _presenter.RefreshResolution((int)size.X, (int)size.Y, _mobile ? _mobileScale : null);
        if (_widget.ConsumeClickedButton(out var id))
        {
            action = id.ToString();
            return true;
        }

        action = string.Empty;
        return false;
    }

    public string? HandleAction(string id) => _presenter.Handle(id);

    private bool Apply(PresentationAction choice)
    {
        int value = choice.Value;
        string variable = choice.Option switch
        {
            PresentationOption.MobileScale => MobileScale,
            PresentationOption.AntiAliasing => DesktopAA,
            PresentationOption.DynamicShadows => DynamicShadows,
            PresentationOption.InsetShadows => InsetShadows,
            PresentationOption.FrameRateLimit => FrameRateLimit,
            _ => throw new ArgumentOutOfRangeException(nameof(choice))
        };
        return variable == FrameRateLimit ? TrySetFrameRate(value) : TrySetGraphicsVariable(variable, value);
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

    private PresentationValues ReadGraphics()
    {
        float fps = SystemLibrary.GetConsoleVariableFloatValue(FrameRateLimit);
        int pace = _mobile ? UGameUserSettings.FramePace : 0;
        if (pace > 0 && (fps <= 0 || pace < fps)) fps = pace;
        var size = UWidgetLayoutLibrary.ViewportSize;
        if (_mobile) _mobileScale = SystemLibrary.GetConsoleVariableFloatValue(MobileScale);
        return new(fps, SystemLibrary.GetConsoleVariableIntValue(_mobile ? MobileAA : DesktopAA),
            SystemLibrary.GetConsoleVariableIntValue(DynamicShadows), (int)size.X, (int)size.Y,
            _mobile ? _mobileScale : null, _mobile ? SystemLibrary.GetConsoleVariableBoolValue(InsetShadows) : null,
            PalTouchStick.IsSupported ? _stick.Hidden : null);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        PalWidget.RemoveJsonWidget(_widget);
    }
}
