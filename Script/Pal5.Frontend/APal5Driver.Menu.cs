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
    private Pal5StorySeek? _seek;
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
        var menu = new Pal5PauseMenu(_saves!, Pal5StoryPoint.For(_data!.Profile),
            _titleMenu != null, _titleMenu == null && _context!.CanSave && _director!.Error == null);
        try
        {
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
            menu.Dispose();
            _titleMenu?.SetStatus("无法打开菜单。");
            UnrealSharp.Log.UnrealLogger.LogError("Pal5", $"Menu failed: {error}");
        }
    }

    private void ClosePause()
    {
        _seek?.Dispose();
        _seek = null;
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
        if (_seek == null) return;
        try
        {
            if (_seek.Step() is { } ready) ResumeFrom(ready);
        }
        catch (Exception error)
        {
            _seek?.Dispose();
            _seek = null;
            ReportMenuError(error);
        }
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
            if (action == "open" && _pauseMenu == null)
            {
                OpenPause();
                return _pauseMenu == null ? "unavailable" : "ok";
            }
            if (_pauseMenu is not { } menu) return "closed";
            if (action is "back" or "pal4_audio_close" or "save_close" or "saves_back" or "story_close")
            {
                _seek?.Dispose();
                _seek = null;
                if (menu.FromTitle && menu.Page == "story") menu.Saves();
                else if (menu.FromTitle || menu.Page == "main") ClosePause();
                else menu.Main(_autoDialogue, _autoStory);
                return "ok";
            }
            if (_seek != null) return "busy";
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
                    _seek = new Pal5StorySeek(_data!, point);
                    menu.Message("正在准备剧情，可返回取消。");
                    return "ok";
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
        // Pal5StorySeek uses a throwaway AutoChoose context to replay the
        // original scripts. Once it becomes the live session, choices must
        // wait for the UI again (otherwise every dialogue option picks 1).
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
        _autoSaved = (_context.Scene!.MapId, _context.StoryProgress);
        BeginSceneLoad();
        _audio.PlayMusic(_context.MusicId, _context.MusicVolume);
    }
}
