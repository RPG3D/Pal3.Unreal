namespace ManagedSharpDemo;

using Pal4.Core.Game;
using Pal5.Core.Game;
using System.Text.Json;
using UnrealSharp.SharpDemo;

internal sealed class Pal5SaveStore(Pal5GameData data)
{
    public const int ManualSlots = 20;
    private readonly string _directory = Path.Combine(UProjectFileLibrary.SavedDirectory,
        data.Profile.GameId.ToUpperInvariant() + "Saves");

    private string Slot(int slot)
    {
        if (slot is < 0 or > ManualSlots) throw new ArgumentOutOfRangeException(nameof(slot));
        return Path.Combine(_directory, $"slot_{slot}.json");
    }

    public bool Exists(int slot) => UProjectFileLibrary.FileExists(Slot(slot));

    public Pal5Save Read(int slot)
    {
        if (!UProjectFileLibrary.ReadText(Slot(slot), out var json))
            throw new IOException("存档不存在或无法读取。");
        return Pal5Save.Parse(data, json);
    }

    public void Write(int slot, Pal5Save snapshot)
    {
        if (!UProjectFileLibrary.WriteTextAtomic(Slot(slot), snapshot.Serialize()))
            throw new IOException("写入存档失败，请检查可用空间。");
    }

    public string Describe(Pal5Save save)
    {
        string map = data.Config.MapName(save.Map) ?? data.Maps.Find(save.Map)?.DisplayName ?? $"地图 {save.Map}";
        string quest = data.Config.QuestName(save.MainQuest) ?? $"剧情 {save.Progress}";
        return $"{quest} · {map} · {save.SavedUtc.ToLocalTime():yyyy.MM.dd HH:mm}";
    }

    private string SettingsFile => Path.Combine(_directory, "audio.json");

    public Pal4AudioSettings ReadAudio()
    {
        try
        {
            if (UProjectFileLibrary.ReadText(SettingsFile, out var json) &&
                JsonSerializer.Deserialize<Pal4AudioSettings>(json) is { } settings)
            {
                settings.Clamp();
                return settings;
            }
        }
        catch (JsonException) { }
        return new();
    }

    public bool WriteAudio(Pal4AudioSettings settings) =>
        UProjectFileLibrary.WriteTextAtomic(SettingsFile, JsonSerializer.Serialize(settings));
}
