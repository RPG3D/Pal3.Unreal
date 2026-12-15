using Pal4.Core.Game;
using Pal5.Core.Game;
using UnrealSharp;
using UnrealSharp.Engine;
using UnrealSharp.InputCore;
using UnrealSharp.UMG;

namespace ManagedSharpDemo;

public partial class APal5Driver
{
    private Pal5SaveStore? _saves;
    private Pal4AudioSettings _volumes = new();
    private (int Map, int Progress)? _autoSaved;

    private void ApplyVolumes(bool persist)
    {
        _audio!.SetMusicGain(_volumes.BgmVolume);
        _audio.SetVoiceGain(_volumes.VoiceVolume);
        if (persist && !_saves!.WriteAudio(_volumes))
            UnrealSharp.Log.UnrealLogger.LogWarning("Pal5", "Cannot persist audio settings");
    }

    private void AutoSave()
    {
        if (_autoStory || _director?.Error != null || _context is not { CanSave: true, Scene: { } scene }) return;
        var key = (scene.MapId, _context.StoryProgress);
        if (_autoSaved == key) return;
        _autoSaved = key; // A failed write must not cause per-frame retries.
        try { _saves!.Write(0, _director!.CaptureSave()); }
        catch (Exception error)
        {
            UnrealSharp.Log.UnrealLogger.LogWarning("Pal5", $"Auto save failed: {error.Message}");
        }
    }

    private bool CanOpenMenu => !_sceneLoading && !_dismissSceneCover && !_actorLoading &&
        _titleBuild == null && !_capturePaused && _context is { Dialog: null, Choice: null, MoviePlaying: false } &&
        (_titleMenu != null || _context.Scene != null && _shownSceneVersion == _context.SceneVersion);

    private void OpenPause()
    {
        if (_pauseMenu != null || !CanOpenMenu) return;
        Pal5PauseMenu? menu = null;
        try
        {
            menu = new Pal5PauseMenu(_saves!, _data!.StorySnapshots,
                _titleMenu != null, _titleMenu == null && _context!.CanSave && _director!.Error == null);
            if (_titleMenu != null)
            {
                menu.Saves();
                _titleMenu.Widget.Visibility = ESlateVisibility.Collapsed;
            }
            else menu.Main(_autoDialogue, _autoStory);
            _pauseMenu = menu;
            _hud?.SetVisible(false);
            _remoteSeconds = 0;
            if (UGameplayStatics.GetPlayerController(0) is { } pc) _stick.Tick(pc, false, false);
        }
        catch (Exception error)
        {
            menu?.Dispose();
            _titleMenu?.SetStatus("无法打开菜单。");
            UnrealSharp.Log.UnrealLogger.LogError("Pal5", $"Menu failed: {error}");
        }
    }

    private void ClosePause()
    {
        _pauseMenu?.Dispose();
        _pauseMenu = null;
        if (_titleMenu != null) _titleMenu.Widget.Visibility = ESlateVisibility.SelfHitTestInvisible;
        else _hud?.SetVisible(true);
    }

    private void TickPauseMenu()
    {
        var pc = UGameplayStatics.GetPlayerController(0);
        string? action = pc?.WasInputKeyJustPressed(Keys.Escape) == true ? "back" : _pauseMenu!.Click();
        if (action != null) { MenuAction(action); return; }
    }

    private string StartDirectStory(Pal5StoryPoint point, Pal5Save snapshot)
    {
        if (_data!.Maps.Find(point.Map) is not { } map) return "error: 未知剧情地图";
        _loading?.Dispose();
        _loading = Pal5LoadingScreen.Create(_data, map.MapId, map.Name, map.DisplayName,
            zOrder: 240);
        _storyLoadingPrepared = _loading != null;
        _loadingSceneBase = 0f;
        _loadingSceneScale = 0.9f;
        _loading?.SetProgress(0.05f, "正在读取剧情");
        Pal5LuaDirector ready;
        try
        {
            ready = Pal5LuaDirector.FromSave(_data, snapshot);
        }
        catch (Exception error)
        {
            _loading?.Dispose();
            _loading = null;
            _storyLoadingPrepared = false;
            _loadingSceneBase = 0f;
            _loadingSceneScale = 0.9f;
            UnrealSharp.Log.UnrealLogger.LogWarning("Pal5", $"Story snapshot load failed: {error}");
            if (CanOpenMenu)
            {
                OpenPause();
                _pauseMenu?.Stories();
                _pauseMenu?.Message("剧情点读取失败。");
            }
            else _titleMenu?.SetStatus("剧情点读取失败。");
            return "error: " + error.Message;
        }
        ResumeFrom(ready);
        return "ok";
    }

    private string ReportMenuError(Exception error)
    {
        UnrealSharp.Log.UnrealLogger.LogWarning("Pal5", $"Menu action failed: {error}");
        _pauseMenu?.Message(error.Message);
        return "error: " + error.Message;
    }

    // The UI and GameHost automation both dispatch the original widget IDs.
    private string MenuAction(string action)
    {
        try
        {
            // Cooked FNames can reuse the display casing of another name (Slot_1).
            action = action.ToLowerInvariant();
            if (action == "open" && _pauseMenu == null)
            {
                OpenPause();
                return _pauseMenu == null ? "unavailable" : "ok";
            }
            if (_pauseMenu is not { } menu) return "closed";
            if (action is "back" or "pal4_audio_close" or "save_close" or "saves_back" or "story_close")
            {
                if (menu.FromTitle && menu.Page == "story") menu.Saves();
                else if (menu.FromTitle || menu.Page == "main") ClosePause();
                else menu.Main(_autoDialogue, _autoStory);
                return "ok";
            }
            if (action == "pal4_presentation_resume" || action == "pal4_menu_resume")
            {
                ClosePause();
                return "ok";
            }

            switch (menu.Page)
            {
                case "main":
                    switch (action)
                    {
                        case "pal4_menu_auto": _autoDialogue = !_autoDialogue; break;
                        case "pal4_menu_diagnostics": SetAutoStory(!_autoStory); break;
                        case "pal4_menu_saves": menu.Saves(); return "ok";
                        case "pal4_menu_story": menu.Stories(); return "ok";
                        case "pal4_menu_audio": menu.Settings(_volumes, () => ApplyVolumes(true), _stick); return "ok";
                        case "pal4_menu_maze": ClosePause(); _returnToLauncher = true; return "ok";
                        case "pal4_menu_mainmenu":
                            ClosePause();
                            StartStory(_data!, forceTitle: true);
                            return "ok";
                        default: return "unknown";
                    }
                    menu.RefreshToggles(_autoDialogue, _autoStory);
                    return "ok";
                case "settings": return menu.PresentationAction(action);
                case "saves":
                    if (action == "saves_original") { menu.Stories(); return "ok"; }
                    return menu.SaveAction(action, _director!.CaptureSave,
                        snapshot => ResumeFrom(Pal5LuaDirector.FromSave(_data!, snapshot)));
                case "story":
                    if (menu.StoryAction(action) is not { } point)
                        return action is "story_prev" or "story_next" ? "ok" : "unknown";
                    if (point.Snapshot is not { } snapshot)
                        return "error: 剧情点缺少采集快照";
                    ClosePause();
                    return StartDirectStory(point, snapshot);
                default: return "unknown";
            }
        }
        catch (Exception error) { return ReportMenuError(error); }
    }

    private void ResumeFrom(Pal5LuaDirector ready)
    {
        // All reads, validation, and Lua preparation have succeeded. Only now
        // retire the current scene. Use the normal staged scene build even
        // when loading an earlier location within the same map.
        ClosePause();
        if (_titleMenu != null) StartFromTitle();
        _director!.Dispose();
        _audio!.Dispose();
        _audio = new Pal5AudioPlayback(_data!);
        ApplyVolumes(false);
        _weather?.Dispose();
        _weather = new Pal5WeatherView(this);
        _director = ready;
        _context = ready.Context;
        // Restored snapshots are free-roam states. Live sessions must wait
        // for UI choices instead of auto-picking the first option.
        _context.AutoChoose = false;
        _context.ChoiceSelector = null;
        BindStoryAudio();
        _autoStory = false;
        _startedStoryScripts.Clear();
        _nextStoryScript = null;
        _manualRoad = false;
        _remoteSeconds = _dialogShownTime = 0;
        _shownSceneVersion = -1;
        _shownNameRevision = _context.NameSeRevision;
        _shownCameraSeRevision = _context.CameraSeRevision;
        _autoSaved = (_context.Scene!.MapId, _context.StoryProgress);
        BeginSceneLoad();
        _audio.PlayMusic(_context.MusicId, _context.MusicVolume);
    }
}
