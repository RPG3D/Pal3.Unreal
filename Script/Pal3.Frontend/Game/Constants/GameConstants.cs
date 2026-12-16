// ---------------------------------------------------------------------------------------------
//  Copyright (c) 2021-2025, Jiaqi (0x7c13) Liu. All rights reserved.
//  See LICENSE file in the project root for license information.
// ---------------------------------------------------------------------------------------------

namespace Pal3.Game.Constants
{
    using Core.DataReader.Scn;

    public enum Language
    {
        SimplifiedChinese = 0,
        TraditionalChinese,
    }

    public static class GameConstants
    {
        // Transitional bridge for the legacy Game services. The host owns one
        // active session. Core and Runtime receive their profile explicitly.
        private static Runtime.Pal3Session? _session;
        public static Runtime.Pal3Session Session => _session ??
            throw new System.InvalidOperationException("No PAL3 session is running.");
        public static Core.Pal3Profile Profile => Session.Profile;
        public static bool IsPal3A => Profile.IsPal3A;
        public static string AppName => Profile.AppName;
        public static string AppNameCNShort => IsPal3A ? "仙三外" : "仙劍三";
        public static string AppNameCNFull => Profile.Title;

        public static void Bind(Runtime.Pal3Session session)
        {
            if (_session != null) throw new System.InvalidOperationException("A PAL3 session is already running.");
            _session = session;
        }

        public static void Unbind(Runtime.Pal3Session session)
        {
            if (_session != session) return;
            _session = null;
        }

        public const string CompanyName = "Jackil";

        public const string AppIdentifierPrefix = "com" + "." + CompanyName;

        public static string AppIdentifier => AppIdentifierPrefix + "." + AppName;

        public static string ContactInfo => AppNameCNFull + "(复刻版) " + "讨论Q群：252315306 B站@柒才";

        public const string TestingType = "Alpha";

        public const string GithubRepoOwner = "0x7c13";

        public const string GithubRepoName = "Pal3.Unity";
    }

    // Scene lighting follows GameBox data. Do not apply the former Unity scene tint overrides.
    internal static class LightingConstants
    {
        // Must match MPC_Pal3Lighting and the OpenPAL3 vertex shader table.
        public const int VertexLightCapacity = 16;

        // OpenPAL3 keeps CVD material emission in three dungeons even at night.
        public static float GetPropEmission(ScnSceneInfo scene) =>
            scene.LightMap == 1 && scene.CityName.ToLowerInvariant() is not ("m19" or "m20" or "m25")
                ? 0f : 0.7f;
    }
}
