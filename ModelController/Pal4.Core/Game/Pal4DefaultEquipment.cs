using System;
using System.Collections.Generic;

namespace Pal4.Core.Game;

/// <summary>One held weapon: a <c>palweapon.cpk</c> clump and its hand hook.</summary>
public sealed record Pal4HoldWeapon(string Model, string Hook, bool RightHand);

/// <summary>
/// Temporary role-to-weapon table used until the inventory/equipment system is
/// ported. The original equips items from the database <c>Equip</c> table and
/// reads the live equipment slots, so this table only exists to keep story
/// scenes visually armed. Models are the hand clumps (not the UI icon models:
/// LINSHA's 峨嵋刺 uses <c>WL01</c>, not <c>WL01UI</c>).
/// </summary>
public static class Pal4DefaultEquipment
{
    public static IReadOnlyList<Pal4HoldWeapon> WeaponsFor(string modelId) => modelId switch
    {
        "101" or "102" => new[] { new Pal4HoldWeapon("WTA", "hook_LHWeapon", false) },   // 木剑
        "103" or "104" => new[]                                                          // 峨嵋刺, both hands
        {
            new Pal4HoldWeapon("WL01", "hook_RHWeapon", true),
            new Pal4HoldWeapon("WL01", "hook_LHWeapon", false),
        },
        "105" => new[] { new Pal4HoldWeapon("WT05", "hook_RHWeapon", true) },   // 铸云铁
        "106" or "107" => new[] { new Pal4HoldWeapon("WM01", "hook_LHWeapon", false) },  // 雕花箜篌
        _ => Array.Empty<Pal4HoldWeapon>(),
    };

    /// <summary>Party slot for a party model id, or null for generic NPCs.</summary>
    public static int? SlotForModel(string modelId) => modelId switch
    {
        "101" or "102" => 0,
        "103" or "104" => 1,
        "106" or "107" => 2,
        "105" => 3,
        _ => null,
    };

    /// <summary>
    /// The original left-hand rotation is -90 degrees only for LINSHA; every
    /// other role uses +90 (BaseObjectNamedWeapon::Setup CompareRoleToLinsha).
    /// </summary>
    public static bool IsLinsha(string modelId) => modelId is "103" or "104";
}
