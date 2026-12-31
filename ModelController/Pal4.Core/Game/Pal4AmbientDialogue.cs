namespace Pal4.Core.Game;

using System;
using System.Collections.Generic;
using Pal4.Core.AngelScript;

/// <summary>Resolves simple, unvoiced exploration notices for the current leader.</summary>
public static class Pal4AmbientDialogue
{
    /// <summary>
    /// Some original exploration scripts move the current character back and
    /// then use a fixed Tianhe portrait and line. Adapt only self-contained
    /// single-line notices, never voiced or multi-actor story conversations.
    /// </summary>
    public static void Adapt(AsVm vm, int leaderSlot, string voice, ref string text, ref string? portrait)
    {
        if (voice.Length != 0 || portrait == null || leaderSlot < 0 || leaderSlot >= Pal4PartyMembers.All.Count)
            return;

        Pal4PartyMember? authored = null;
        foreach (Pal4PartyMember member in Pal4PartyMembers.All)
        {
            bool matchingPortrait = portrait.StartsWith(member.Model, StringComparison.OrdinalIgnoreCase) ||
                (member.Slot == 0 && portrait.StartsWith("102", StringComparison.OrdinalIgnoreCase));
            if (matchingPortrait && text.StartsWith(member.Name + "：", StringComparison.Ordinal))
            {
                authored = member;
                break;
            }
        }

        if (authored == null || authored.Slot == leaderSlot || !IsSimpleNotice(vm)) return;
        Pal4PartyMember leader = Pal4PartyMembers.All[leaderSlot];
        text = leader.Name + text.Substring(authored.Name.Length);
        // Every party member has a neutral A portrait, independent of the
        // original character's costume or expression variants.
        portrait = leader.Model + "A";
    }

    private static bool IsSimpleNotice(AsVm vm)
    {
        if (vm.Module is not { } module || vm.FunctionIndex < 0 || vm.FunctionIndex >= module.Functions.Count)
            return false;

        var calls = new List<string>(6);
        foreach (AsInstruction instruction in module.Functions[vm.FunctionIndex].Instructions)
        {
            AsOpcode opcode = (AsOpcode)instruction.Opcode;
            // A nested script can do anything, so do not infer its speaker.
            if (opcode is AsOpcode.Call or AsOpcode.CallBnd) return false;
            if (opcode != AsOpcode.CallSys) continue;
            if (instruction.Operands.Length < 4) return false;
            int operand = BitConverter.ToInt32(instruction.Operands, 0);
            long index = -(long)operand - 1;
            if (index < 0 || index >= vm.Context.Functions.Count) return false;
            if (index >= 54) calls.Add(vm.Context.Functions[(int)index].Name);
        }

        // The two observed layouts differ only in whether the character
        // speaks before or after walking away from the obstacle.
        return calls.Count == 6 && calls[0] == "giPlayerLock" && calls[5] == "giPlayerUnLock" &&
            ((calls[1] == "giPlayerCurrentWalkTo" && calls[2] == "giPlayerCurrentSetAng" &&
              calls[3] == "giSetPortrait" && calls[4] == "giTalk") ||
             (calls[1] == "giSetPortrait" && calls[2] == "giTalk" &&
              calls[3] == "giPlayerCurrentWalkTo" && calls[4] == "giPlayerCurrentSetAng"));
    }
}
