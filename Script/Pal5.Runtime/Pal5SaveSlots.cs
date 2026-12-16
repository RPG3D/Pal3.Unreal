using Pal5.Core.Game;

namespace Pal5.Runtime;

/// <summary>Files are relative to the current game's writable save directory.</summary>
public interface IPal5SaveFiles
{
    bool Exists(string name);
    string Read(string name);
    void WriteAtomic(string name, string text);
}

public sealed class Pal5SaveSlots(Pal5GameData data, IPal5SaveFiles files)
{
    public const int ManualSlots = 20;

    private static string Name(int slot) => slot is >= 0 and <= ManualSlots
        ? $"slot_{slot}.json" : throw new ArgumentOutOfRangeException(nameof(slot));

    public bool Exists(int slot) => files.Exists(Name(slot));
    public Pal5Save Read(int slot) => Pal5Save.Parse(data, files.Read(Name(slot)));
    internal void Write(int slot, Pal5Save save) => files.WriteAtomic(Name(slot), save.Serialize());

    public string Describe(Pal5Save save)
    {
        string map = data.Config.MapName(save.Map) ?? data.Maps.Find(save.Map)?.DisplayName ?? $"地图 {save.Map}";
        string quest = data.Config.QuestName(save.MainQuest) ?? $"剧情 {save.Progress}";
        return $"{quest} · {map} · {save.SavedUtc.ToLocalTime():yyyy.MM.dd HH:mm}";
    }
}
