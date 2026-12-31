namespace Pal4.Core.Game;

using System;
using System.Collections.Generic;

public sealed record Pal4PartyMember(int Slot, string Name, string Model);

/// <summary>Script slots and their PALActor models; model numbers are not consecutive.</summary>
public static class Pal4PartyMembers
{
    public static IReadOnlyList<Pal4PartyMember> All { get; } = Array.AsReadOnly(new[]
    {
        new Pal4PartyMember(0, "云天河", "101"),
        new Pal4PartyMember(1, "韩菱纱", "103"),
        new Pal4PartyMember(2, "柳梦璃", "106"),
        new Pal4PartyMember(3, "慕容紫英", "105"),
    });

    public static string ModelFor(int slot, bool garb2) => slot switch
    {
        0 => garb2 ? "102" : "101",
        1 => garb2 ? "104" : "103",
        2 => garb2 ? "107" : "106",
        3 => "105",
        _ => throw new ArgumentOutOfRangeException(nameof(slot)),
    };
}
