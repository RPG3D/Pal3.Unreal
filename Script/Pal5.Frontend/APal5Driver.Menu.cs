using Pal.UI;
using Pal5.Core.Game;
using Pal5.Runtime;
using UnrealSharp;
using UnrealSharp.Engine;
using UnrealSharp.InputCore;
using UnrealSharp.UMG;

namespace ManagedSharpDemo;

public partial class APal5Driver
{
    private TitleMenuController? _titleCommands;

    private string HandleTitleAction(string action)
    {
        if (_titleMenu is not { } menu || _pauseMenu != null || _titleBuild != null ||
            _returnToLauncher) return "unavailable";
        _titleCommands ??= new TitleMenuController(
            () => { StartFromTitle(); return "ok"; },
            () => MenuAction("open"),
            () =>
            {
                _returnToLauncher = true;
                _titleMenu?.Dispose();
                _titleMenu = null;
            },
            () => MenuLayouts.ShowAbout(_titleMenu!.Widget,
                _data!.Profile.ScriptedTitle ? "仙剑奇侠传五前传" : "仙剑奇侠传五"));
        if (_titleCommands.Dispatch(action) is { } result) return result;

        switch (action.ToLowerInvariant())
        {
            case Pal5TitleMenu.Dlc: menu.SetStatus("扩展内容尚未开放。"); break;
            case Pal5TitleMenu.History: menu.SetStatus("仙剑起源尚未开放。"); break;
            case Pal5TitleMenu.Gallery: menu.SetStatus("前尘忆梦回廊尚未实现。"); break;
            case Pal5TitleMenu.Music:
                if (_titleDirector?.Context is not { } title || title.Data.TitleMusicId is not int theme)
                    return "unavailable";
                int id = title.MusicId == theme ? -1 : theme;
                title.PlayMusic(id, 90);
                if (id < 0) title.StopLastSound();
                _context?.PlayMusic(id, 90);
                menu.SetStatus(id < 0 ? "标题音乐已关闭" : "");
                return "ok";
            default: return "unknown-action";
        }
        return "unavailable";
    }

    private Pal5SaveStore? _saves;
    private AudioLevels _volumes = new();

    private void ApplyVolumes(bool persist)
    {
        _audio!.SetMusicGain(_volumes.BgmVolume);
        _audio.SetVoiceGain(_volumes.VoiceVolume);
        if (persist && !_saves!.WriteAudio(_volumes))
            UnrealSharp.Log.UnrealLogger.LogWarning("Pal5", "Cannot persist audio settings");
    }

    private void AutoSave()
    {
        try
        {
            if (!_story!.AutoSave()) return;
        }
        catch (Exception error)
        {
            UnrealSharp.Log.UnrealLogger.LogWarning("Pal5", $"Auto save failed: {error.Message}");
            return;
        }
        _hud?.PlayAutoSave();
    }

    private bool CanOpenMenu => _story?.Battle == null && !_sceneLoading && !_dismissSceneCover && !_actorLoading &&
        _titleBuild == null && !_capturePaused && _context is { Dialog: null, Choice: null, MoviePlaying: false } &&
        (_titleMenu != null || _context.Scene != null && _shownSceneVersion == _context.SceneVersion);

    private void OpenPause()
    {
        if (_pauseMenu != null || !CanOpenMenu) return;
        Pal5PauseMenu? menu = null;
        try
        {
            menu = new Pal5PauseMenu(_story!, _titleMenu != null);
            if (_titleMenu != null)
            {
                menu.Saves();
                _titleMenu.Widget.Visibility = ESlateVisibility.Collapsed;
            }
            else menu.Main();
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
        ClosePause();
        _loading?.Dispose();
        _loading = Pal5LoadingScreen.Create(_data, map.MapId, map.Name, map.DisplayName,
            zOrder: 240);
        _storyLoadingPrepared = _loading != null;
        _loadingSceneBase = 0f;
        _loadingSceneScale = 0.9f;
        _loading?.SetProgress(0.05f, "正在读取剧情");
        try
        {
            _story!.Restore(snapshot);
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
        ShowRestoredScene();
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
            if (string.Equals(action, "open", StringComparison.OrdinalIgnoreCase) && _pauseMenu == null)
            {
                OpenPause();
                return _pauseMenu == null ? "unavailable" : "ok";
            }
            if (_pauseMenu is not { } menu) return "closed";
            if (menu.Page == "main" && string.Equals(action, "perf_stats", StringComparison.OrdinalIgnoreCase))
            {
                PerformanceProfileHost.Cycle();
                menu.RefreshToggles();
                return "ok";
            }
            var result = menu.Controller.Dispatch(menu.Page, action);
            switch (result.Action)
            {
                case Pal5MenuAction.Practice: ClosePause(); break;
                case Pal5MenuAction.Main: menu.Main(); break;
                case Pal5MenuAction.Close: ClosePause(); break;
                case Pal5MenuAction.Settings: menu.Settings(_volumes, () => ApplyVolumes(true), _stick); break;
                case Pal5MenuAction.Presentation: return menu.PresentationAction(action);
                case Pal5MenuAction.Title: ClosePause(); StartStory(_data!, forceTitle: true); break;
                case Pal5MenuAction.Launcher: ClosePause(); _returnToLauncher = true; break;
                case Pal5MenuAction.Toggles: menu.RefreshToggles(); break;
                case Pal5MenuAction.Saves: menu.Saves(); break;
                case Pal5MenuAction.Selection: menu.ShowSelection(); break;
                case Pal5MenuAction.ScrollUp: menu.Scroll(true); break;
                case Pal5MenuAction.ScrollDown: menu.Scroll(false); break;
                case Pal5MenuAction.Confirm: menu.Message("再次点击写入存档，确认覆盖当前槽位。"); break;
                case Pal5MenuAction.Saved: menu.ShowSelection(saved: true); break;
                case Pal5MenuAction.Load:
                    _story!.Restore(result.Save!);
                    ShowRestoredScene();
                    break;
                case Pal5MenuAction.Stories: menu.Stories(); break;
                case Pal5MenuAction.StoryPage: menu.ShowStoryPage(); break;
                case Pal5MenuAction.StartStory:
                    if (result.Point?.Snapshot is not { } snapshot) return "error: 剧情点缺少采集快照";
                    return StartDirectStory(result.Point, snapshot);
            }
            return result.Status;
        }
        catch (Exception error) { return ReportMenuError(error); }
    }

    private void ShowRestoredScene()
    {
        // All reads, validation, and Lua preparation have succeeded. Only now
        // retire the current scene. Use the normal staged scene build even
        // when loading an earlier location within the same map.
        ClosePause();
        if (_titleMenu != null) StartFromTitle();
        _audio!.Dispose();
        _audio = new Pal5AudioPlayback(_data!);
        ApplyVolumes(false);
        _weather?.Dispose();
        _weather = new Pal5WeatherView(this);
        _tips.Clear();
        BindStoryEvents();
        _manualRoad = false;
        _remoteSeconds = 0;
        _shownSceneVersion = -1;
        _shownNameRevision = _context!.NameSeRevision;
        _shownCameraSeRevision = _context.CameraSeRevision;
        BeginSceneLoad();
        _audio.PlayMusic(_context.MusicId, _context.MusicVolume);
    }
}
