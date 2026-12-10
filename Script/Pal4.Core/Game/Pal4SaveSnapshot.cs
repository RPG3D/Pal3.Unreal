namespace Pal4.Core.Game
{
    using System;
    using System.Collections.Generic;
    using System.Numerics;
    using System.Linq;

    /// <summary>One NPC's restorable state (transient moves/actions are dropped).</summary>
    public sealed record Pal4NpcSnapshot(
        string Name, Vector3 Position, float Angle, bool Visible);

    /// <summary>A playable party member, separate from the block's NPC table.</summary>
    public sealed record Pal4PlayerSnapshot(Vector3 Position, float Angle, bool Visible);

    /// <summary>A moving FLOAT's authored program cursor and current pose.</summary>
    public sealed record Pal4PlatformMotionSnapshot(string Name, int Phase, int Leg, float Clock,
        Vector3 Position, Vector3 Rotation);

    /// <summary>Block-local platform programs and the current rider, when any.</summary>
    public sealed record Pal4FloatingSnapshot(IReadOnlyList<Pal4PlatformMotionSnapshot> Platforms, string? Rider);

    /// <summary>
    /// A port-native save of the PAL4 session. It is intentionally taken only
    /// while the player can act (no foreground script/dialog/movie): the block
    /// init is re-run on load and the saved globals/inventory/overrides are
    /// applied on top of it. VM stacks and periodic-script continuation
    /// positions are not serialized; the block init recreates its timers.
    /// </summary>
    public sealed record Pal4SaveSnapshot(
        int Version,
        DateTime SavedAtUtc,
        int PlaySeconds,
        int TempGameState,
        string Scene,
        string Block,
        Vector3 Position,
        float Angle,
        IReadOnlyList<uint> Globals,
        IReadOnlyDictionary<int, int> Inventory,
        IReadOnlyList<Pal4NpcSnapshot> Npcs,
        IReadOnlyDictionary<string, bool> ObjectVisible,
        IReadOnlyDictionary<string, bool> ObjectResearch,
        // Optional additions keep existing version-1 slots readable. Missing
        // party data retains the block init's state for those older slots.
        IReadOnlyDictionary<int, Pal4PlayerSnapshot>? Players = null,
        bool PlayerVisible = true,
        string? DataBlock = null,
        int? LeaderSlot = null,
        IReadOnlyList<bool>? Garb2 = null,
        Pal4FloatingSnapshot? FloatingPlatforms = null)
    {
        /// <summary>Reject incomplete/non-finite input before a restore mutates the session.</summary>
        public static bool IsUsable(Pal4SaveSnapshot? s)
        {
            static bool Finite(Vector3 p) => float.IsFinite(p.X)&&float.IsFinite(p.Y)&&float.IsFinite(p.Z);
            return s!=null&&s.Version==1&&!string.IsNullOrWhiteSpace(s.Scene)&&!string.IsNullOrWhiteSpace(s.Block)&&
                s.Globals!=null&&s.Globals.Count<=Pal4.Core.AngelScript.AsGlobalContext.SharedGlobalCount&&
                s.Inventory!=null&&s.Npcs!=null&&s.ObjectVisible!=null&&s.ObjectResearch!=null&&Finite(s.Position)&&float.IsFinite(s.Angle)&&
                s.Inventory.All(p=>p.Key>=0&&p.Value>=0)&&s.Npcs.All(n=>n!=null&&!string.IsNullOrEmpty(n.Name)&&Finite(n.Position)&&float.IsFinite(n.Angle))&&
                (s.LeaderSlot==null||s.LeaderSlot is >= 0 and <= 3)&&
                (s.Garb2==null||s.Garb2.Count==4)&&
                (s.FloatingPlatforms==null||s.FloatingPlatforms.Platforms!=null&&s.FloatingPlatforms.Platforms.Count<=4096&&
                 s.FloatingPlatforms.Platforms.All(p=>p!=null&&!string.IsNullOrWhiteSpace(p.Name)&&p.Phase is >=0 and <=6&&
                     p.Leg>=0&&float.IsFinite(p.Clock)&&p.Clock>=0&&Finite(p.Position)&&Finite(p.Rotation))&&
                 s.FloatingPlatforms.Platforms.Select(p=>p.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count()==s.FloatingPlatforms.Platforms.Count&&
                 (s.FloatingPlatforms.Rider==null||!string.IsNullOrWhiteSpace(s.FloatingPlatforms.Rider)))&&
                (s.Players==null||s.Players.All(p=>p.Value!=null&&Finite(p.Value.Position)&&float.IsFinite(p.Value.Angle)));
        }
    }
}
