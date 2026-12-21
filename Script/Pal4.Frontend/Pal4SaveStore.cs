using Pal4.Core.Game;
using Pal4.Core.UI;
using UnrealSharp.SharpDemo;

namespace ManagedSharpDemo;

/// <summary>
/// UE filesystem adapter for the shared PAL4 slot store under Saved/PAL4Saves.
/// Original Steam save/N.dat files stay read-only and are handled by
/// <see cref="Pal4SaveFile"/>; these slots are for in-game save/load.
/// </summary>
internal sealed class Pal4SaveStore
{
    public const int AutoSlot = Pal4SlotStore.AutoSlot;
    public const int ManualSlots = Pal4SlotStore.ManualSlots;

    private readonly Pal4SlotStore _store;

    public Pal4SaveStore()
    {
        _store = new Pal4SlotStore(Path.Combine(UProjectFileLibrary.SavedDirectory, "PAL4Saves"),
            new UeStorage(),
            message => UnrealSharp.Log.UnrealLogger.LogWarning("Pal4", "[pal4] " + message));
    }

    public string SlotPath(int slot) => _store.SlotPath(slot);
    public bool Exists(int slot) => _store.Exists(slot);
    public Pal4SaveSnapshot? Read(int slot) => _store.Read(slot);
    public bool Write(int slot, Pal4SaveSnapshot snapshot) => _store.Write(slot, snapshot);
    public IReadOnlyList<Pal4SaveSlotInfo> List() => _store.List();

    private sealed class UeStorage : IPal4SlotStorage
    {
        public bool Exists(string path) => UProjectFileLibrary.FileExists(path);

        public string ReadText(string path) =>
            UProjectFileLibrary.ReadText(path, out string json)
                ? json : throw new IOException("cannot read PAL4 save slot");

        public bool WriteTextAtomic(string path, string text) =>
            UProjectFileLibrary.WriteTextAtomic(path, text);
    }
}
