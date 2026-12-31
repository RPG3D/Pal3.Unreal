using System;
using System.Collections.Generic;
using System.Linq;
using Pal.UI;
using Pal4.Core.Game;

namespace Pal4.Core.UI;

/// <summary>Summary of a port-native JSON save. Original Steam slots have their own reader.</summary>
public sealed record Pal4SaveSlotInfo(int Slot, DateTime SavedAtUtc, int PlaySeconds,
    string Scene, string Block, uint Progress)
{
    public static Pal4SaveSlotInfo FromSnapshot(int slot, Pal4SaveSnapshot snapshot) =>
        new(slot, snapshot.SavedAtUtc, snapshot.PlaySeconds, snapshot.Scene, snapshot.Block,
            snapshot.Globals.Count > 0 ? snapshot.Globals[0] : 0);
}

public sealed class Pal4SaveMenuController(IEnumerable<Pal4SaveSlotInfo> entries, Func<int, bool> exists, bool fromTitle)
{
    public const int ManualSlots = 20;
    private readonly Dictionary<int, Pal4SaveSlotInfo> _entries = entries.ToDictionary(entry => entry.Slot);
    private readonly SaveMenuController _slots = new(ManualSlots);
    public int Selected => _slots.Selected;
    public bool Confirming => _slots.Confirming;
    public bool ShowOriginalSaves => fromTitle;

    public SaveAction Dispatch(string id, bool canSave) =>
        _slots.Dispatch(id, !fromTitle && canSave, _entries.ContainsKey(Selected), exists);

    public void Saved(int slot, Pal4SaveSnapshot snapshot)
    {
        _entries[slot] = Pal4SaveSlotInfo.FromSnapshot(slot, snapshot);
        _slots.Select(Selected);
    }

    public SaveSlotInfo GetSlotInfo(int slot, bool canSave)
    {
        if (slot is < 0 or > ManualSlots) throw new ArgumentOutOfRangeException(nameof(slot));
        bool auto = slot == SaveMenuController.AutoSlot;
        bool writable = _slots.CanWrite(slot, !fromTitle && canSave);
        string hint = auto ? "由系统自动写入" : fromTitle ? "进入游戏后可存档" : "角色可操作时可存档";
        string title = auto ? "自动存档" : $"存档 {slot}";
        if (!_entries.TryGetValue(slot, out var entry))
        {
            bool damaged = exists(slot);
            return new(slot, title, damaged ? "损坏或不兼容" : "空", slot == Selected, false, writable, hint,
                auto ? title : $"槽位 {slot}", damaged ? "损坏或不兼容" : "空存档");
        }

        string story = Pal4StoryProgress.Describe(entry.Progress, null, null);
        string map = Pal4AreaNames.Resolve(entry.Scene, entry.Block, entry.Progress);
        string date = entry.SavedAtUtc.ToLocalTime().ToString("yyyy.MM.dd HH:mm");
        string block = $"{entry.Scene}/{entry.Block}";
        int seconds = entry.PlaySeconds;
        string details = (story.Length > 0 ? story + "\n" : "") + (map.Length > 0 ? map + "\n" : "") +
            $"{block} · {entry.Progress}\n游玩 {seconds / 3600}:{seconds / 60 % 60:00}:{seconds % 60:00}\n{date}";
        return new(slot, title, $"{story} · {(map.Length == 0 ? block : map)} · {date}",
            slot == Selected, true, writable, hint, auto ? title : $"存档 {slot:00}", details);
    }
}
