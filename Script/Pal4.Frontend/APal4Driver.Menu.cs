using Pal.UI;
using Pal4.Core.Game;
using Pal4.Core.UI;
using UnrealSharp.Engine;
using UnrealSharp.InputCore;
using UnrealSharp.RuntimeWidgetLayout;
using UnrealSharp.UMG;

namespace ManagedSharpDemo;

public partial class APal4Driver
{
    private static readonly PauseMenuController PauseCommands = new(PauseAction.Diagnostics, PauseAction.MazeExits);
    private TitleMenuController? _titleCommands;

    private string HandleTitleAction(string action)
    {
        if (_titleMenu == null || _saveMenu != null || _storyMenu != null || _loadMenu != null ||
            ReturnToLauncherRequested) return "unavailable";
        _titleCommands ??= new TitleMenuController(
            StartNewGame,
            () => OpenNativeSaveMenu(returnToGameMenu: false) ? "ok" : "unavailable",
            () => ReturnToLauncherRequested = true,
            () => MenuLayouts.ShowAbout(_titleMenu!, "仙剑奇侠传四"));
        if (_titleCommands.Dispatch(action) is { } result) return result;
        switch (action.ToLowerInvariant())
        {
            case "title_story":
                OpenStoryMenu();
                return "ok";
            case "btnmovie" or "btninfomation" or "btnquest" or "btnpicture":
                _titleMenu.SetElementText("title_error", "该功能尚未接入");
                return "unavailable";
            default: return "unknown-action";
        }
    }

    private string StartNewGame()
    {
        _pendingNativeLoadSlot = null;
        try
        {
            if (!StartSession())
            {
                // Waiting for the mobile data permission: the session did not
                // start, so drop the pinned loading screen again.
                CloseSceneLoading();
                return "waiting";
            }
        }
        catch (Exception error)
        {
            ReleaseSession();
            _titleMenu?.SetElementText("title_error", error.Message);
            UnrealSharp.Log.UnrealLogger.LogError("Pal4", "[pal4] start failed: " + error);
            return "start-failed";
        }

        _music?.Stop();
        RemoveTitleMenu();
        RestoreGameplayInput();
        return "ok";
    }

    private bool TickGameMenu(Pal4GameSession game, bool openFromTouch)
    {
        if (_presentationMenu is { } presentation)
        {
            // The game menu stays behind the panel; drop any clicks/Tab action
            // it captured so closing the panel cannot replay a stale command.
            if (_gameMenu is { } behind)
            {
                while (behind.ConsumeClickedButton(out _)) { }
            }

            if (presentation.TryConsumeAction(out string action)) HandleGameMenuAction(game, action);
            return true;
        }
        if (_gameMenu is { } menu)
        {
            if (menu.ConsumeClickedButton(out var action)) HandleGameMenuAction(game, action.ToString());
            return true;
        }
        return game.Block != null && UGameplayStatics.GetPlayerController(0) is { } controller &&
            (controller.WasInputKeyJustPressed(Keys.Tab) || openFromTouch) &&
            HandleGameMenuAction(game, "open") == "ok";
    }

    private string HandleGameMenuAction(Pal4GameSession game, string action)
    {
        switch (PauseCommands.Resolve(action))
        {
            case PauseAction.Open when _gameMenu == null && game.Block != null && game.PendingMovie == null:
                try
                {
                    _gameMenu = MenuLayouts.Create("Pal4GameMenu.xml", "Pal4GameMenuTheme.json");
                    RefreshAutoDialogueLabel(game);
                    // Keep the menu button in sync with RC diagnostics commands.
                    RefreshDiagnosticsLabel();
                    return "ok";
                }
                catch (Exception error)
                {
                    RemoveGameMenu();
                    RestoreGameplayInput();
                    UnrealSharp.Log.UnrealLogger.LogError("Pal4", "[pal4] cannot open in-game menu: " + error.Message);
                    return "menu-failed";
                }
            case PauseAction.ToggleDialogue when _gameMenu != null:
                game.AutoDialogueEnabled = !game.AutoDialogueEnabled;
                RefreshAutoDialogueLabel(game);
                return "ok";
            case PauseAction.Diagnostics when _gameMenu != null:
                SetDiagnosticsVisible(!_diagnosticsVisible);
                return "ok";
            case PauseAction.Saves when _gameMenu != null:
                if (!OpenNativeSaveMenu(returnToGameMenu: true)) return "unavailable";
                RemoveGameMenu();
                return "ok";
            case PauseAction.Stories when _gameMenu != null:
                // Reuse the title-screen checkpoint list; the world is paused
                // while it is open and a selection restarts the session.
                RemoveGameMenu();
                OpenStoryMenu();
                return "ok";
            case PauseAction.MazeExits when _gameMenu != null:
                // PAL3-style "maze exit or story point": the same list with
                // the block's scene-transfer events on top, then checkpoints.
                RemoveGameMenu();
                OpenStoryMenu(withMazeExits: true);
                return "ok";
            case PauseAction.Settings when _gameMenu != null:
                _presentationMenu ??= PresentationMenu.TryCreate(AudioSettings,
                    () => ApplyAudioSettings(save: true), _touchStick);
                return _presentationMenu != null ? "ok" : "unavailable";
            case PauseAction.CloseSettings when _presentationMenu != null:
                ClosePresentationMenu();
                return "ok";
            case PauseAction.Resume when _gameMenu != null || _presentationMenu != null:
                RemoveGameMenu();
                RestoreGameplayInput();
                return "ok";
            case PauseAction.Title when _gameMenu != null:
                RemoveGameMenu();
                ReturnToPal4Title();
                return "ok";
            default:
                if (_presentationMenu is { } settings)
                    return settings.HandleAction(action) ?? "unavailable";
                return "unavailable";
        }
    }

    /// <summary>
    /// Returns to the PAL4 title (not the GameHost launcher): closes overlays,
    /// disposes the session (world meshes, entities, player, camera, CPKs) and
    /// rebuilds the title menu plus its ZJM backdrop.
    /// </summary>
    private void ReturnToPal4Title()
    {
        CloseStoryMenu();
        CloseLoadMenu(restoreTitle: false);
        CloseNativeSaveMenu();
        ReleaseSession();
        ShowTitleMenu();
    }

    private void RefreshAutoDialogueLabel(Pal4GameSession game)
    {
        using var label = game.AutoDialogueEnabled
            ? URuntimeJsonWidgetLibrary.GetLocalizedText("pal4.menu.auto_on", "自动对话 · 开")
            : URuntimeJsonWidgetLibrary.GetLocalizedText("pal4.menu.auto_off", "自动对话 · 关");
        _gameMenu?.SetElementTextValue("pal4_menu_auto", label);
    }

    private void RemoveGameMenu()
    {
        ClosePresentationMenu();
        if (_gameMenu == null) return;
        URuntimeJsonWidgetLibrary.RemoveJsonWidget(_gameMenu);
        _gameMenu = null;
    }

    private bool OpenNativeSaveMenu(bool returnToGameMenu)
    {
        if (_saveMenu != null) return false;
        _saveStore ??= new Pal4SaveStore();
        try
        {
            var controller = new Pal4SaveMenuController(_saveStore.List(), _saveStore.Exists, fromTitle: _game == null);
            _saveMenu = SaveMenuView.Create(Pal4SaveStore.ManualSlots, 120);
            _saveController = controller;
            _saveView = new SaveMenuView(_saveMenu, Pal4SaveStore.ManualSlots,
                slot => controller.GetSlotInfo(slot, _game is { CanSave: true }));
            _saveMenu.SetElementVisible("saves_original", controller.ShowOriginalSaves);
            _saveView.Refresh(controller.Selected);
        }
        catch (Exception error)
        {
            CloseNativeSaveMenu();
            UnrealSharp.Log.UnrealLogger.LogError("Pal4", "[pal4] cannot open save menu: " + error);
            return false;
        }

        _saveReturnToGameMenu = returnToGameMenu && _game != null;
        return true;
    }

    private void CloseNativeSaveMenu()
    {
        _saveView = null;
        _saveController = null;
        if (_saveMenu != null) URuntimeJsonWidgetLibrary.RemoveJsonWidget(_saveMenu);
        _saveMenu = null;
    }

    private void TickNativeSaveMenu(Pal4GameSession? game)
    {
        if (_saveMenu != null && _saveMenu.ConsumeClickedButton(out var clicked))
            HandleSaveAction(game, clicked.ToString());
    }

    private string HandleSaveAction(Pal4GameSession? game, string id)
    {
        if (_saveMenu is not { } menu || _saveController is not { } controller || _saveView is not { } view)
            return "no-menu";
        var action = controller.Dispatch(id, game is { CanSave: true });
        int slot = controller.Selected;
        switch (action)
        {
            case SaveAction.Back:
                CloseNativeSaveMenu();
                if (_saveReturnToGameMenu && game != null)
                {
                    _saveReturnToGameMenu = false;
                    HandleGameMenuAction(game, "open");
                }
                else RestoreInputAfterSaveMenu();
                break;
            case SaveAction.OtherSource:
                if (!controller.ShowOriginalSaves) return "unavailable";
                CloseNativeSaveMenu();
                OpenSaveMenu();
                break;
            case SaveAction.ScrollUp:
            case SaveAction.ScrollDown:
                view.Scroll(action == SaveAction.ScrollUp);
                break;
            case SaveAction.Selected:
                view.Refresh(slot);
                menu.SetElementText("menu_status", "");
                break;
            case SaveAction.Empty:
                view.Refresh(slot);
                menu.SetElementText("menu_status", _saveStore!.Exists(slot) ? "存档损坏或不兼容。" : "该槽位没有存档。");
                return "empty";
            case SaveAction.Load:
                view.Refresh(slot);
                LoadNativeSlot(slot);
                break;
            case SaveAction.ReadOnly:
                menu.SetElementText("menu_status", "当前状态不能存档。");
                return "read-only";
            case SaveAction.Confirm:
                view.Refresh(slot, confirming: true);
                menu.SetElementText("menu_status", $"再次点击“确认覆盖存档”覆盖槽位 {slot}。");
                return "confirm";
            case SaveAction.Save:
                return SaveNativeSlot(game!, slot);
            default: return "unknown";
        }
        return "ok";
    }

    private void RestoreInputAfterSaveMenu()
    {
        if (_game != null)
        {
            RestoreGameplayInput();
            return;
        }

        if (UGameplayStatics.GetPlayerController(0) is { } titlePc)
        {
            // Back at the title: keep UMG input alive for the title buttons.
            WidgetLibrary.SetInputModeGameAndUI(titlePc, null, EMouseLockMode.DoNotLock,
                hideCursorDuringCapture: false, flushInput: true);
            titlePc.ShowMouseCursor = true;
        }
    }

    private string SaveNativeSlot(Pal4GameSession game, int slot)
    {
        // Both the UI and the direct RC command can reach this write. A running
        // platform VM can allow movement but its continuation cannot be saved.
        if (!game.CanSave) return "not-controllable";
        _saveStore ??= new Pal4SaveStore();
        Pal4SaveSnapshot snapshot = game.CaptureSaveSnapshot();
        if (!_saveStore.Write(slot, snapshot))
        {
            _saveView?.Refresh(_saveController!.Selected);
            _saveMenu?.SetElementText("menu_status", "写入存档失败，请查看日志。");
            return "failed";
        }

        AddDiagnosticLog($"[save] slot {slot} {snapshot.Scene}/{snapshot.Block} progress={snapshot.Globals[0]}");
        _saveController!.Saved(slot, snapshot);
        _saveView!.Refresh(_saveController.Selected, written: slot);
        _saveMenu?.SetElementText("menu_status", $"已保存到槽位 {slot}。");
        return "ok";
    }

    private void OpenStoryMenu(bool withMazeExits = false)
    {
        if (_storyMenu != null) return;
        _storyEntries.Clear();
        if (withMazeExits && _game is { } session)
        {
            foreach (Pal4MazeExit exit in session.FindMazeExits())
            {
                _storyEntries.Add(($"迷宫出口 → {exit.Scene}/{exit.Block}", null, exit));
            }
        }

        foreach (Pal4StoryPoint point in Pal4StoryPoints.All)
        {
            _storyEntries.Add((point.Label, point, null));
        }

        try
        {
            _storyMenu = StoryMenuView.Create(110);
        }
        catch (Exception error)
        {
            UnrealSharp.Log.UnrealLogger.LogError("Pal4", "[pal4] cannot open story menu: " + error.Message);
            _titleMenu?.SetElementText("title_error", "无法打开剧情点列表：" + error.Message);
            return;
        }

        _storyView = new StoryMenuView(_storyMenu);
        _storyPages.Reset();
        RefreshStoryMenu();
    }

    private void RefreshStoryMenu()
    {
        if (_storyView == null) return;
        if (_storyView.Refresh(_storyPages.Current(_storyEntries.Count), row =>
        {
            int index = _storyPages.Index(row, _storyEntries.Count);
            return index < 0 ? null : _storyEntries[index].Label;
        }))
            _storyMenu!.SetElementText("story_error", "");
    }

    private void TickStoryMenu()
    {
        if (_storyMenu != null && _storyMenu.ConsumeClickedButton(out var clicked))
            HandleStoryAction(clicked.ToString());
    }

    private string HandleStoryAction(string id)
    {
        switch (_storyPages.Dispatch(id, _storyEntries.Count, out int index))
        {
            case StoryAction.Back:
                CloseStoryMenu();
                if (_game != null) RestoreGameplayInput();
                break;
            case StoryAction.Page:
                RefreshStoryMenu();
                break;
            case StoryAction.Select:
                var (label, point, exit) = _storyEntries[index];
                if (exit != null)
                {
                    CloseStoryMenu();
                    if (_game is { } session && session.UseMazeExit(exit))
                    {
                        StopDialogVoice();
                        RestoreGameplayInput();
                    }
                    else
                    {
                        UnrealSharp.Log.UnrealLogger.LogWarning("Pal4", $"[pal4] maze exit '{label}' could not start");
                        return "unavailable";
                    }
                }
                else if (point != null) TryStartStoryPoint(point);
                break;
            default: return "unknown";
        }
        return "ok";
    }

    private void CloseStoryMenu()
    {
        if (_storyMenu == null) return;
        URuntimeJsonWidgetLibrary.RemoveJsonWidget(_storyMenu);
        _storyMenu = null;
        _storyView = null;
    }
}
