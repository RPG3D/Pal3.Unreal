namespace ManagedSharpDemo;

using Pal.UI;
using Pal5.Core.Game;
using Pal5.Runtime;
using System.Text.Json;
using UnrealSharp.SharpDemo;

internal sealed class Pal5SaveStore(Pal5GameData data) : IPal5SaveFiles
{
    private readonly string _directory = Path.Combine(UProjectFileLibrary.SavedDirectory,
        data.Profile.GameId.ToUpperInvariant() + "Saves");

    public bool Exists(string name) => UProjectFileLibrary.FileExists(Path.Combine(_directory, name));

    public string Read(string name) =>
        UProjectFileLibrary.ReadText(Path.Combine(_directory, name), out string json)
            ? json : throw new IOException("存档不存在或无法读取。");

    public void WriteAtomic(string name, string text)
    {
        if (!UProjectFileLibrary.WriteTextAtomic(Path.Combine(_directory, name), text))
            throw new IOException("写入存档失败，请检查可用空间。");
    }

    private string SettingsFile => Path.Combine(_directory, "audio.json");

    public AudioLevels ReadAudio()
    {
        try
        {
            if (UProjectFileLibrary.ReadText(SettingsFile, out var json) &&
                JsonSerializer.Deserialize<AudioLevels>(json) is { } settings)
            {
                settings.Clamp();
                return settings;
            }
        }
        catch (JsonException) { }
        return new();
    }

    public bool WriteAudio(AudioLevels settings) =>
        UProjectFileLibrary.WriteTextAtomic(SettingsFile, JsonSerializer.Serialize(settings));
}
