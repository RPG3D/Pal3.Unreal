namespace Pal4.Core.Game
{
    using System;
    using System.Collections.Generic;
    using System.Numerics;

    /// <summary>One NPC's restorable state (transient moves/actions are dropped).</summary>
    public sealed record Pal4NpcSnapshot(
        string Name, Vector3 Position, float Angle, bool Visible);

    /// <summary>A playable party member, separate from the block's NPC table.</summary>
    public sealed record Pal4PlayerSnapshot(Vector3 Position, float Angle, bool Visible);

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
        string? DataBlock = null);
}
