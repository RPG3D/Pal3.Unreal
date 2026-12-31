namespace Pal.UI;

public enum PresentationOption { MobileScale, AntiAliasing, DynamicShadows, InsetShadows, FrameRateLimit }

/// <summary>Menu IDs map to display choices. Only the host knows how to apply one.</summary>
public readonly record struct PresentationAction(PresentationOption Option, int Value)
{
    public static PresentationAction? Parse(string action, bool mobile) => action switch
    {
        "pal4_presentation_scale_1" when mobile => new(PresentationOption.MobileScale, 1),
        "pal4_presentation_scale_2" when mobile => new(PresentationOption.MobileScale, 2),
        "pal4_presentation_aa_off" => new(PresentationOption.AntiAliasing, 0),
        "pal4_presentation_aa_fxaa" => new(PresentationOption.AntiAliasing, 1),
        "pal4_presentation_aa_taa" => new(PresentationOption.AntiAliasing, 2),
        "pal4_presentation_shadows_off" => new(PresentationOption.DynamicShadows, 0),
        "pal4_presentation_shadows_on" => new(PresentationOption.DynamicShadows, 1),
        "pal4_presentation_inset_off" when mobile => new(PresentationOption.InsetShadows, 0),
        "pal4_presentation_inset_on" when mobile => new(PresentationOption.InsetShadows, 1),
        "pal4_presentation_fps_30" => new(PresentationOption.FrameRateLimit, 30),
        "pal4_presentation_fps_60" => new(PresentationOption.FrameRateLimit, 60),
        "pal4_presentation_fps_90" => new(PresentationOption.FrameRateLimit, 90),
        _ => null
    };
}
