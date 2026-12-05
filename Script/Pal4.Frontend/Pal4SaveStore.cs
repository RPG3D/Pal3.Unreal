using System.Text.Json;
using Pal4.Core.Game;
using UnrealSharp.SharpDemo;

namespace ManagedSharpDemo;

/// <summary>One port-native save slot on disk (auto slot 0, manual 1..N).</summary>
internal sealed record Pal4SaveSlotInfo(
    int Slot, bool Auto, DateTime SavedAtUtc, int PlaySeconds,
    string Scene, string Block, uint Progress)
{
    public string Label => Auto ? "自动存档" : $"槽位 {Slot}";
}

/// <summary>
/// Reads/writes the PAL4 port-native JSON saves under Saved/PAL4Saves.
/// The original Steam save/N.dat files stay read-only and are handled by
/// <see cref="Pal4SaveFile"/>; these slots are for in-game save/load.
/// </summary>
internal sealed class Pal4SaveStore
{
    public const int AutoSlot = 0;
    public const int ManualSlots = 20;

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        // System.Numerics.Vector3 exposes X/Y/Z as fields, not properties.
        IncludeFields = true,
    };

    private readonly string _directory;

    public Pal4SaveStore()
    {
        _directory = Path.Combine(UProjectFileLibrary.SavedDirectory, "PAL4Saves");
    }

    public string SlotPath(int slot) => Path.Combine(_directory, $"slot_{slot}.json");

    public bool Exists(int slot) => UProjectFileLibrary.FileExists(SlotPath(slot));

    public Pal4SaveSnapshot? Read(int slot)
    {
        try
        {
            string path = SlotPath(slot);
            if (!UProjectFileLibrary.ReadText(path, out string json)) return null;
            Pal4SaveSnapshot? snapshot = JsonSerializer.Deserialize<Pal4SaveSnapshot>(
                json, Options);
            if (snapshot == null || snapshot.Version != 1 ||
                string.IsNullOrWhiteSpace(snapshot.Scene) ||
                string.IsNullOrWhiteSpace(snapshot.Block) ||
                snapshot.Globals == null || snapshot.Inventory == null || snapshot.Npcs == null ||
                snapshot.ObjectVisible == null || snapshot.ObjectResearch == null)
            {
                return null;
            }

            return snapshot;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            UnrealSharp.Log.UnrealLogger.LogWarning(
                "Pal4", $"[pal4] cannot read save slot {slot}: {error.Message}");
            return null;
        }
    }

    public bool Write(int slot, Pal4SaveSnapshot snapshot)
    {
        string path = SlotPath(slot);
        try
        {
            // UE resolves the writable platform path and creates directories;
            // its atomic replace keeps an existing slot intact on failure.
            return UProjectFileLibrary.WriteTextAtomic(path, JsonSerializer.Serialize(snapshot, Options));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            UnrealSharp.Log.UnrealLogger.LogError(
                "Pal4", $"[pal4] cannot write save slot {slot}: {error.Message}");
            return false;
        }
    }

    public IReadOnlyList<Pal4SaveSlotInfo> List()
    {
        var slots = new List<Pal4SaveSlotInfo>(ManualSlots + 1);
        for (int slot = AutoSlot; slot <= ManualSlots; slot++)
        {
            Pal4SaveSnapshot? snapshot = Read(slot);
            if (snapshot == null) continue;
            uint progress = snapshot.Globals.Count > 0 ? snapshot.Globals[0] : 0;
            slots.Add(new Pal4SaveSlotInfo(slot, slot == AutoSlot, snapshot.SavedAtUtc,
                snapshot.PlaySeconds, snapshot.Scene, snapshot.Block, progress));
        }

        return slots;
    }
}
