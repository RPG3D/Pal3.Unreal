namespace Pal4.Core.Game;

/// <summary>
/// Full-screen CG effect ids from the shipped launch.exe declaration of
/// <c>giCGEffPlay</c>. The original keeps at most one active at a time and
/// <c>giCGEffStop</c> clears it. Only the types the PAL4 scripts actually use
/// are rendered by the port; the rest are recorded so Stop still works.
/// </summary>
public static class Pal4CgEffects
{
    public const int Grayscale = 0;
    public const int Invert = 1;
    public const int SoftBright = 2;
    public const int Mosaic = 3;
    public const int Emboss = 4;
    public const int MotionBlur = 5;
    public const int Bright = 6;
    public const int Glass = 7;
    public const int Posterize = 8;
    public const int Blur = 9;
    public const int Frame = 10;
    public const int OldTelevision = 11;
    public const int Nebula = 12;
    public const int WaterDistortion = 13;
    public const int RedScreen = 14;

    public static bool IsKnown(int effect) => effect is >= Grayscale and <= RedScreen;

    public static string Name(int effect) => effect switch
    {
        Grayscale => "grayscale",
        Invert => "invert",
        SoftBright => "soft-bright",
        Mosaic => "mosaic",
        Emboss => "emboss",
        MotionBlur => "motion-blur",
        Bright => "bright",
        Glass => "glass",
        Posterize => "posterize",
        Blur => "blur",
        Frame => "frame",
        OldTelevision => "old-tv",
        Nebula => "nebula",
        WaterDistortion => "water-distortion",
        RedScreen => "red-screen",
        _ => "unknown",
    };
}
