namespace Pal4.Core.Game
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Text.Json;
    using Pal4.Core.UI;
    using Pal.UI;

    /// <summary>Minimal host filesystem contract for PAL4 port-native save slots.</summary>
    public interface IPal4SlotStorage
    {
        bool Exists(string path);
        string ReadText(string path);
        bool WriteTextAtomic(string path, string text);
    }

    /// <summary>System.IO storage used by Unity and Godot; UE supplies its own adapter.</summary>
    public sealed class SystemPal4SlotStorage : IPal4SlotStorage
    {
        public static readonly SystemPal4SlotStorage Instance = new();

        public bool Exists(string path) => File.Exists(path);

        public string ReadText(string path) => File.ReadAllText(path);

        public bool WriteTextAtomic(string path, string text)
        {
            string? directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrWhiteSpace(directory)) Directory.CreateDirectory(directory);
            string temporary = path + ".tmp";
            File.WriteAllText(temporary, text);
            Pal.Compat.MathUtil.MoveFile(temporary, path, overwrite: true);
            return true;
        }
    }

    /// <summary>
    /// Shared PAL4 JSON save-slot store: slot naming/range, validation, atomic
    /// writes and slot listing. Platform directories and logging stay in views.
    /// </summary>
    public sealed class Pal4SlotStore
    {
        public const int AutoSlot = SaveMenuController.AutoSlot;
        public const int ManualSlots = Pal4SaveMenuController.ManualSlots;

        private static readonly JsonSerializerOptions Options = new()
        {
            WriteIndented = true,
            IncludeFields = true,
        };

        private readonly string _directory;
        private readonly IPal4SlotStorage _storage;
        private readonly Action<string>? _reportWarning;

        public string DirectoryPath => _directory;

        public Pal4SlotStore(string directory, IPal4SlotStorage? storage = null,
            Action<string>? reportWarning = null)
        {
            _directory = directory;
            _storage = storage ?? SystemPal4SlotStorage.Instance;
            _reportWarning = reportWarning;
        }

        public string SlotPath(int slot) =>
            slot is >= AutoSlot and <= ManualSlots
                ? Path.Combine(_directory, "slot_" + slot + ".json")
                : throw new ArgumentOutOfRangeException(nameof(slot));

        public bool Exists(int slot) => _storage.Exists(SlotPath(slot));

        public Pal4SaveSnapshot? Read(int slot)
        {
            try
            {
                string path = SlotPath(slot);
                if (!_storage.Exists(path)) return null;
                string? json = _storage.ReadText(path);
                if (string.IsNullOrEmpty(json)) return null;
                Pal4SaveSnapshot? snapshot = JsonSerializer.Deserialize<Pal4SaveSnapshot>(json, Options);
                return Pal4SaveSnapshot.IsUsable(snapshot) ? snapshot : null;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or
                                          JsonException or NotSupportedException)
            {
                _reportWarning?.Invoke("cannot read PAL4 save slot " + slot + ": " + error.Message);
                return null;
            }
        }

        public bool Write(int slot, Pal4SaveSnapshot snapshot)
        {
            try
            {
                string path = SlotPath(slot);
                string json = JsonSerializer.Serialize(snapshot, Options);
                if (_storage.WriteTextAtomic(path, json)) return true;
                _reportWarning?.Invoke("cannot write PAL4 save slot " + slot);
                return false;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or
                                          JsonException or NotSupportedException)
            {
                _reportWarning?.Invoke("cannot write PAL4 save slot " + slot + ": " + error.Message);
                return false;
            }
        }

        public IReadOnlyList<Pal4SaveSlotInfo> List()
        {
            var slots = new List<Pal4SaveSlotInfo>(ManualSlots + 1);
            for (int slot = AutoSlot; slot <= ManualSlots; slot++)
            {
                Pal4SaveSnapshot? snapshot = Read(slot);
                if (snapshot != null) slots.Add(Pal4SaveSlotInfo.FromSnapshot(slot, snapshot));
            }
            return slots;
        }
    }
}
