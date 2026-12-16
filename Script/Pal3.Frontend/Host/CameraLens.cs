namespace Pal3.Presentation
{
    public class Camera : Component
    {
        public float fieldOfView;
        public float nearClipPlane, farClipPlane;
    }

    public static class RenderSettings
    {
        public static bool fog = false;
        public static Color fogColor = Color.gray;
        // PAL3A scenes enable linear fog via SceneEnableFogCommand (unused by PAL3).
        public static FogMode fogMode = FogMode.Linear;
        public static float fogDensity = 0.01f;
        public static float fogStartDistance = 0f;
        public static float fogEndDistance = 300f;
    }

    public enum FogMode { Linear = 1, Exponential = 2, ExponentialSquared = 3 }
}
