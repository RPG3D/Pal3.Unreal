using Pal.UI;
using Engine.Core.Abstraction;
using Engine.Diagnostics;
using Pal3.Core.Contract.Constants;
using GameHost.Contracts;
using Pal3.Game;
using Pal3.Game.Data;
using Pal3.Core.DataReader.Scn;
using Pal3.Game.Scene;
using Pal3.Game.Settings;
using Pal3.Game.State;
using UnrealSharp.Engine;
using UnrealSharp.CoreUObject;
using UnrealSharp.InputCore;
using UnrealSharp.RuntimeWidgetLayout;
using UnrealSharp.UMG;
using UnrealSharp.Core;

namespace ManagedSharpDemo
{
    internal sealed class Pal3StartMenu(PalTouchStick touchStick, Action requestReturnToLauncher)
    {
        private enum Page { Home, Pause, Scenes, Story, Saves }
        private static Page MainPage => Pal3Boot.WaitingForMenuStart ? Page.Home : Page.Pause;
        private static readonly PauseMenuController Pause = new(PauseAction.Diagnostics, PauseAction.MazeExits);
        public bool IsOpen => _widget != null;

        private readonly StoryMenuController _stories = new();
        private readonly SaveMenuController _slots = new(SaveManager.ManualSlotCount);
        private Dictionary<string, string>? _sceneAreaNames;
        private Dictionary<string, string> SceneAreaNames => _sceneAreaNames ??= ActivePal3.Profile.Scenes.SceneCpkNameInfos
            .Where(info => !string.IsNullOrWhiteSpace(info.sceneName))
            .ToDictionary(info => info.cpkName[..^4], info => info.sceneName, StringComparer.OrdinalIgnoreCase);
        internal static string[] Stories => ActivePal3.Session.Stories.Labels;
        // These shortcuts belong to the current edition, independently of the
        // full data-driven travel/world-map menus.
        internal static (string Label, string City, string Scene, int X, int Y)[] Scenes =>
            ActivePal3.IsPal3A ? SideScenes : OriginalScenes;
        private static readonly (string Label, string City, string Scene, int X, int Y)[] SideScenes =
        [
            ("唐家堡 · 登云麓", "Q01", "Q01", 190, 20),
            ("蜀山 · 回家", "q02", "qH", 91, 114),
            ("蜀山 · 绿萝嶂", "Q02", "HH", 342, 137),
        ];
        private static readonly (string Label, string City, string Scene, int X, int Y)[] OriginalScenes =
        [
            ("渝州 · 唐家堡方向", "q01", "b", 195, 212),
            ("渝州西南 · 客栈", "q01", "xa", 215, 47),
            ("宾化", "q02", "q02", 70, 209),
            ("镇江", "q03", "q03", 325, 165),
        ];

        private URuntimeJsonWidget? _widget;
        private PresentationMenu? _presentation;
        private Page _page;
        private (string City, string Scene)[]? _sceneEntries;
        private Task<(string City, string Scene)[]>? _sceneQuery;
        private bool _openScenesWhenReady;
        private string? _sceneArea;
        private bool _canTransition;
        private FText? _status;

        // Returns true when gameplay keyboard input should be suppressed this frame.
        public bool Tick(APlayerController pc, bool toggleRequested = false)
        {
            if (Pal3Boot.IsGameReady && Pal3Boot.Game.Scenes.IsLoading)
            {
                Close(pc);
                return true;
            }
            bool atTitle = Pal3Boot.WaitingForMenuStart;
            bool tab = toggleRequested || pc.WasInputKeyJustPressed(Keys.Tab);
            GameState? state = Pal3Boot.IsGameReady
                ? Pal3Boot.Game.Story.State.GetCurrentState() : null;
            if (state == GameState.VideoPlaying)
            {
                Close(pc);
                return false;
            }
            bool canTransition = atTitle || state == GameState.Gameplay;
            bool canOpen = canTransition || state is GameState.Cutscene or GameState.Combat;
            if (!canOpen)
            {
                bool wasOpen = _widget != null;
                Close(pc);
                return wasOpen;
            }

            if (_widget == null)
            {
                _canTransition = canTransition;
                if (atTitle && Pal3Boot.Game.Saves.LastLoadError is { } error)
                {
                    _status = FormatLoadError(error);
                    Show(pc, Page.Saves);
                }
                else if (atTitle || tab)
                {
                    Show(pc, MainPage);
                }
                return atTitle || _widget != null;
            }

            if (_presentation != null)
            {
                if (_presentation.TryConsumeAction(out string presentationAction))
                {
                    if (presentationAction is "pal4_audio_close" or "pal4_presentation_resume")
                    {
                        ClosePresentation(pc, presentationAction == "pal4_presentation_resume");
                        return true;
                    }

                    _presentation.HandleAction(presentationAction);
                }
                // The settings panel is modal: do not let clicks reach the menu behind it.
                return true;
            }

            string id = Pal3UiLayout.ConsumeClick(_widget);
            if (tab || id == "menu_tab")
            {
                if (!atTitle) Close(pc);
                else if (_page != Page.Home) Navigate(pc, Page.Home);
                return true;
            }

            if (_canTransition != canTransition)
            {
                _canTransition = canTransition;
                Navigate(pc, MainPage);
                return true;
            }

            bool enter = atTitle && _page == Page.Home && pc.WasInputKeyJustPressed(Keys.Enter);
            if (enter)
            {
                Launch(pc, "new game", Pal3Boot.StartFromMenu);
                return true;
            }

            if (pc.WasInputKeyJustPressed(Keys.Escape) || id == "menu_escape")
            {
                if (_page == Page.Scenes) BackFromScenes(pc);
                else if (_page != MainPage) Navigate(pc, MainPage);
                else if (!atTitle) Close(pc);
                return true;
            }

            if (!string.IsNullOrEmpty(id))
            {
                HandleClick(pc, id);
            }

            CompleteSceneQuery(pc);
            return true;
        }

        private void HandleClick(APlayerController pc, string id)
        {
            if (_page == Page.Pause)
            {
                switch (Pause.Resolve(id))
                {
                    case PauseAction.Resume: Close(pc); return;
                    case PauseAction.ToggleDialogue: id = "auto"; break;
                    case PauseAction.Diagnostics: id = "diagnostics"; break;
                    case PauseAction.Settings: id = "presentation"; break;
                    case PauseAction.Saves: id = "saves"; break;
                    case PauseAction.Stories: id = "story"; break;
                    case PauseAction.MazeExits: Navigate(pc, Page.Home); return;
                    case PauseAction.Title when _canTransition:
                        Launch(pc, "title", () => Pal3Boot.Game.Story.Execute(
                            new Pal3.Core.Command.SceCommands.GameSwitchToMainMenuCommand()));
                        return;
                    default: return;
                }
            }
            switch (id)
            {
                case "diagnostics":
                    DebugOverlay.IsOverlayVisible = !DebugOverlay.IsOverlayVisible;
                    Show(pc, _page);
                    return;
                case "auto":
                    Pal3Boot.AutoDialogueEnabled = !Pal3Boot.AutoDialogueEnabled;
                    Show(pc, _page);
                    return;
                case "presentation":
                    OpenPresentation(pc);
                    return;
                case "language":
                    string language = URuntimeJsonWidgetLibrary.Language.StartsWith("en", StringComparison.OrdinalIgnoreCase)
                        ? "zh-CN" : "en";
                    URuntimeJsonWidgetLibrary.SetLanguage(language);
                    return;
                case "variant":
                {
                    // Change the next launcher selection. The running session keeps its profile.
                    string current = GameHostServices.Catalog.SelectedGame.ToUpperInvariant();
                    string next = current.Equals("PAL3A", StringComparison.OrdinalIgnoreCase) ? "PAL3" : "PAL3A";
                    GameHostServices.Catalog.Select(next.ToLowerInvariant());
                    Show(pc, _page);
                    return;
                }
                case "resume": Navigate(pc, MainPage); return;
                case "exit_host":
                    requestReturnToLauncher();
                    Close(pc);
                    return;
            }
            if (!_canTransition) return;

            switch (id)
            {
                case "new": Launch(pc, "new game", Pal3Boot.StartFromMenu); return;
                case "scenes": OpenScenes(pc); return;
                case "story": _stories.Reset(); Navigate(pc, Page.Story); return;
                case "saves": Navigate(pc, Page.Saves); return;
                case "maze_entrance" or "maze_exit":
                    if (GetActiveMaze() is { } scene)
                    {
                        bool entrance = id == "maze_entrance";
                        Launch(pc, entrance ? "maze entrance" : "maze exit or story point",
                            () =>
                            {
                                var story = ActivePal3.Session.Story!;
                                story.RunSceneCommands(story.MazeRoute(scene, entrance));
                            });
                    }
                    return;
                case "scene_back": BackFromScenes(pc); return;
                case "story_back" or "saves_back": Navigate(pc, MainPage); return;
            }

            if (_page == Page.Scenes && _sceneEntries is { } entries)
            {
                if (_sceneArea == null && id.StartsWith("area_", StringComparison.Ordinal))
                {
                    string area = id[5..];
                    if (entries.Any(entry => entry.City == area))
                    {
                        _sceneArea = area;
                        _status = null;
                        Show(pc, Page.Scenes, rebuild: true);
                    }
                }
                else if (_sceneArea is { } city && id.StartsWith("scene_", StringComparison.Ordinal))
                {
                    string scene = id[6..];
                    if (entries.Contains((city, scene)))
                    {
                        var preset = Scenes.FirstOrDefault(entry => entry.City.Equals(city, StringComparison.OrdinalIgnoreCase)
                            && entry.Scene.Equals(scene, StringComparison.OrdinalIgnoreCase));
                        Launch(pc, $"{city}/{scene}", () =>
                        {
                            if (preset.City != null) Pal3Boot.SwitchScene(city, scene, preset.X, preset.Y);
                            else Pal3Boot.SwitchScene(city, scene);
                        });
                    }
                }
            }
            else if (_page == Page.Story)
            {
                string action = id is "prev" or "next" ? "story_" + id : id;
                switch (_stories.Dispatch(action, Stories.Length, out int index))
                {
                    case StoryAction.Page:
                        Navigate(pc, Page.Story);
                        break;
                    case StoryAction.Select:
                        string checkpoint = Stories[index];
                        Launch(pc, checkpoint, () => Pal3Boot.StartFromCheckpoint(checkpoint));
                        break;
                }
            }
            else if (_page == Page.Saves && _widget is { } widget)
            {
                var saves = Pal3Boot.Game.Saves;
                int previous = _slots.Selected;
                var action = _slots.Dispatch(id, ActivePal3.Session.Story?.CanSave == true,
                    id == "load_selected" && saves.SaveSlotExists(previous), saves.SaveSlotExists);
                switch (action)
                {
                    case SaveAction.Selected:
                        _status = null;
                        RefreshSaveSlotRow(widget, saves, previous);
                        RefreshSaveSlotRow(widget, saves, _slots.Selected);
                        RefreshSaveSelection(widget, saves);
                        RefreshStatus(widget);
                        break;
                    case SaveAction.Load:
                        Launch(pc, $"load slot {previous}", () => Pal3Boot.LoadFromSlot(previous));
                        break;
                    case SaveAction.Confirm:
                    case SaveAction.Save:
                        SaveSlot(pc, previous);
                        break;
                }
            }
        }

        private void SaveSlot(APlayerController pc, int slot)
        {
            try
            {
                if (_slots.Confirming)
                {
                    _status = Pal3UiText.Format("save.confirm_status", "再次点击存档 {Slot} 确认覆盖。",
                        Pal3UiText.Number("Slot", slot));
                }
                else
                {
                    Pal3Boot.SaveToSlot(slot);
                    _status = Pal3UiText.Format("save.written", "已写入存档 {Slot}。",
                        Pal3UiText.Number("Slot", slot));
                }
            }
            catch (Exception e)
            {
                _status = new FText(e.GetBaseException().Message);
                DebugOverlay.Error("[PAL3 save] " + e);
            }
            Show(pc, Page.Saves);
        }

        private void Navigate(APlayerController pc, Page page)
        {
            _openScenesWhenReady = false;
            _status = null;
            _slots.Select(_slots.Selected);
            Show(pc, page);
        }

        private void BackFromScenes(APlayerController pc)
        {
            if (_sceneArea == null)
            {
                Navigate(pc, Page.Home);
                return;
            }

            _sceneArea = null;
            _status = null;
            Show(pc, Page.Scenes, rebuild: true);
        }

        private string BuildSceneLayout()
        {
            var entries = _sceneEntries ?? throw new InvalidOperationException("场景目录尚未加载。");
            var destinations = _sceneArea is { } area
                ? entries.Where(entry => entry.City == area)
                    .Select(entry => ($"scene_{entry.Scene}", entry.Scene.ToUpperInvariant())).ToArray()
                : entries.Select(entry => entry.City).Distinct()
                    .OrderBy(city => city[0] == 'q' ? 0 : 1).ThenBy(city => city, StringComparer.Ordinal)
                    .Select(city => ($"area_{city}", SceneAreaNames.GetValueOrDefault(city) ?? city.ToUpperInvariant())).ToArray();
            string title = _sceneArea is { } city ? $"切换场景 · {SceneAreaLabel(city)}" : "切换 PAL3 场景";
            return Pal3TravelMenuLayout.Build(title, destinations, "scene_back", "返回", "没有可切换的场景",
                new { Tab = "menu_tab", Escape = "menu_escape" });
        }

        private string SceneAreaLabel(string city) => SceneAreaNames.TryGetValue(city, out string? name)
            ? $"{name} {city.ToUpperInvariant()}" : city.ToUpperInvariant();

        private void OpenScenes(APlayerController pc)
        {
            _sceneArea = null;
            if (_sceneEntries != null)
            {
                Navigate(pc, Page.Scenes);
                return;
            }

            if (_sceneQuery == null)
            {
                // Resolve services on the game thread. The provider caches the background query for this session.
                var resources = Pal3Boot.Game.Resources;
                _sceneQuery = resources.ListSceneEntriesAsync();
            }
            _openScenesWhenReady = true;
            _status = null;
            if (_widget is { } widget)
            {
                RefreshHome(widget);
                RefreshStatus(widget);
            }
        }

        private void CompleteSceneQuery(APlayerController pc)
        {
            if (_sceneQuery is not { IsCompleted: true } query) return;
            _sceneQuery = null;
            bool openScenes = _openScenesWhenReady && _widget != null && _page == Page.Home;
            _openScenesWhenReady = false;
            try
            {
                _sceneEntries = query.GetAwaiter().GetResult();
                if (openScenes) Navigate(pc, Page.Scenes);
            }
            catch (Exception error)
            {
                DebugOverlay.Error("[PAL3 scene catalog] " + error);
                if (openScenes)
                    _status = Pal3UiText.Format("menu.query_failed", "地图查询失败 · {Reason}",
                        Pal3UiText.Text("Reason", new FText(error.GetBaseException().Message)));
            }
            if (_widget is { } widget && _page == Page.Home)
            {
                RefreshHome(widget);
                RefreshStatus(widget);
            }
        }

        private static void AddSceneQuerySpinner(URuntimeJsonWidget widget)
        {
            if (widget.WidgetTree.RootWidget is not UCanvasPanel root ||
                root.GetChildAt(0) is not UBorder { Content: UCanvasPanel panel } ||
                panel.GetChildAt(0) is not UWidgetSwitcher pages ||
                pages.GetWidgetAtIndex(0) is not UCanvasPanel home ||
                home.GetChildAt(home.ChildrenCount - 1) is not UCanvasPanel holder ||
                holder.Slot is not UCanvasPanelSlot holderSlot)
                return;

            var spinner = UObject.NewObject<UCircularThrobber>(widget.WidgetTree);
            spinner.Radius = 12f;
            spinner.Period = 0.8f;
            spinner.Visibility = ESlateVisibility.HitTestInvisible;
            holder.AddChildToCanvas(spinner).Size = holderSlot.Size;
        }

        private void Launch(APlayerController pc, string target, Action action)
        {
            try
            {
                Pal3Automation.RunTransition(target, action);
            }
            catch (Exception e)
            {
                _status = FormatLoadError(e.GetBaseException().Message);
                Show(pc, _page);
                return;
            }
            Close(pc);
        }

        private static FText FormatLoadError(string reason)
        {
            reason = reason.Replace('\n', ' ').Replace('\r', ' ');
            return Pal3UiText.Format("menu.load_failed", "加载失败 · {Reason}",
                Pal3UiText.Text("Reason", new FText(reason.Length > 46 ? reason[..46] + "…" : reason)));
        }

        private void Show(APlayerController pc, Page page, bool rebuild = false)
        {
            bool standalone = page is Page.Saves or Page.Scenes or Page.Pause;
            bool opening = rebuild || _widget == null ||
                (page != _page && (standalone || _page is Page.Saves or Page.Scenes or Page.Pause));
            try
            {
                if (opening)
                {
                    string? layoutPath = Environment.GetEnvironmentVariable("PAL3_MENU_LAYOUT");
                    var nextWidget = page switch
                    {
                        Page.Pause => MenuLayouts.Create("Pal4GameMenu.xml", "Pal4GameMenuTheme.json"),
                        Page.Saves => URuntimeJsonWidgetLibrary.CreateJsonWidget(Pal3SaveMenuLayout.Json, 100),
                        Page.Scenes => URuntimeJsonWidgetLibrary.CreateJsonWidget(BuildSceneLayout(), 100),
                        _ => Pal3UiLayout.Create("Pal3StartMenu", 100, interactive: true, overridePath: layoutPath)
                    };
                    if (nextWidget == null) throw new InvalidOperationException("无法显示 PAL3 菜单。");
                    RemoveWidget();
                    _widget = nextWidget;
                    if (!standalone) AddSceneQuerySpinner(nextWidget);
                    if (page is Page.Saves or Page.Scenes) Pal3UiLayout.ConfigureMenuScroll(nextWidget);
                    if (page == Page.Saves) _slots.Select(SaveManager.AutoSaveSlotIndex);
                }

                var widget = _widget;
                if (widget == null) return;

                switch (page)
                {
                    case Page.Pause:
                        RefreshPause(widget);
                        break;
                    case Page.Home:
                        RefreshHome(widget);
                        break;
                    case Page.Story:
                        RefreshStory(widget);
                        break;
                    case Page.Saves:
                        RefreshSaves(widget);
                        break;
                }

                if (!standalone)
                {
                    string pageId = page switch
                    {
                        Page.Home => "home_page",
                        Page.Story => "story_page",
                        _ => throw new ArgumentOutOfRangeException(nameof(page))
                    };
                    if (!widget.SetSwitcherPage("menu_pages", pageId))
                        throw new InvalidOperationException($"Missing PAL3 menu page '{pageId}' in menu_pages.");
                }

                _page = page;
                RefreshStatus(widget);
            }
            catch (Exception e)
            {
                if (opening) Close(pc);
                DebugOverlay.Error("[PAL3 menu] " + e);
            }
        }

        private void RefreshStatus(URuntimeJsonWidget widget)
        {
            if (_page == Page.Pause)
            {
                if (_status != null) widget.SetElementTextValue("pal4_menu_heading", _status);
                return;
            }
            widget.SetElementTextValue("menu_status", _status ?? FText.None);
            widget.SetElementVisible("menu_status", _status != null);
        }

        public void RemoveWidget()
        {
            _openScenesWhenReady = false;
            if (_widget == null) return;
            URuntimeJsonWidgetLibrary.RemoveJsonWidget(_widget);
            _widget = null;
        }

        /// <summary>
        /// Re-renders the current page. Used by the remote automation channel to exercise
        /// the refresh path (button handlers call Show() the same way).
        /// </summary>
        public void Refresh()
        {
            APlayerController? pc = UGameplayStatics.GetPlayerController(0);
            if (pc != null) Show(pc, _widget == null ? MainPage : _page);
        }

        // Exercise the same pause actions via RC without synthesizing Slate input.
        public bool MenuAction(string action)
        {
            var pc = UGameplayStatics.GetPlayerController(0);
            if (pc == null || !Pal3Boot.IsGameReady || Pal3Boot.Game.Scenes.IsLoading) return false;
            if (action == "open") return _widget != null || Tick(pc, toggleRequested: true) && _widget != null;
            if (_widget == null) return false;
            if (action == "resume" && !Pal3Boot.WaitingForMenuStart) { Close(pc); return true; }
            if (_presentation != null)
            {
                if (action == "pal4_audio_close") ClosePresentation(pc, false);
                else if (_presentation.HandleAction(action) == null) return false;
                return true;
            }
            if (_page != Page.Pause || Pause.Resolve(action) == PauseAction.Unknown) return false;
            HandleClick(pc, action);
            return true;
        }

        private void OpenPresentation(APlayerController pc)
        {
            if (_presentation != null) return;
            GameSettings settings = Pal3Boot.Game.Settings;
            // The second audio channel in PAL3 is effects, as neither edition has voiced lines.
            var levels = new AudioLevels { BgmVolume = settings.MusicVolume, VoiceVolume = settings.SfxVolume };
            _presentation = PresentationMenu.TryCreate(levels, () =>
            {
                settings.SetMusicVolume(levels.BgmVolume);
                settings.SetSfxVolume(levels.VoiceVolume);
            }, touchStick, separateEffects: true);
            if (_presentation == null)
            {
                _status = new FText("无法显示表现设置。");
                Show(pc, _page);
            }
        }

        private void ClosePresentation(APlayerController pc, bool resume)
        {
            _presentation?.Dispose();
            _presentation = null;
            if (resume) Close(pc);
        }

        public void Close(APlayerController pc)
        {
            _presentation?.Dispose();
            _presentation = null;
            if (_widget == null) return;
            RemoveWidget();
            _status = null;
            _slots.Select(_slots.Selected);
            _page = Page.Home;
            _sceneArea = null;
            pc.ShowMouseCursor = false;
            WidgetLibrary.SetInputMode_GameOnly(pc, flushInput: true);
        }

        private void RefreshPause(URuntimeJsonWidget widget)
        {
            Pal3UiText.Set(widget, "pal4_menu_auto", "menu.auto_state", "自动对话 · {State}",
                Pal3UiText.Text("State", OnOff(Pal3Boot.AutoDialogueEnabled)));
            Pal3UiText.Set(widget, "pal4_menu_diagnostics", "menu.diagnostics_state", "诊断面板 · {State}",
                Pal3UiText.Text("State", OnOff(DebugOverlay.IsOverlayVisible)));
            Pal3UiText.Set(widget, "pal4_menu_maze", "menu.more", "更多 · 场景与迷宫");
            Pal3UiText.Set(widget, "pal4_menu_saves", "menu.saves", "存档与读档");
            Pal3UiText.Set(widget, "pal4_menu_story", "menu.story", "剧情点");
            Pal3UiText.Set(widget, "pal4_menu_audio", "menu.presentation", "表现设置");
            Pal3UiText.Set(widget, "pal4_menu_resume", "common.resume", "返回游戏");
            Pal3UiText.Set(widget, "pal4_menu_mainmenu", "menu.back_title", "返回主菜单");
            foreach (string id in new[] { "pal4_menu_saves", "pal4_menu_story", "pal4_menu_mainmenu" })
                widget.SetElementRenderOpacity(id, _canTransition ? 1f : .42f);
        }

        private void RefreshHome(URuntimeJsonWidget widget)
        {
            if (_openScenesWhenReady) Pal3UiText.Set(widget, "scenes", "menu.querying", "正在查询地图…");
            else Pal3UiText.Set(widget, "scenes", "menu.scenes", "切换 PAL3 场景");
            widget.SetElementVisible("scene_scan_spinner", _openScenesWhenReady);
            bool atTitle = Pal3Boot.WaitingForMenuStart;
            bool isPal3A = Pal3.Game.Constants.GameConstants.IsPal3A;
            Pal3UiText.Set(widget, "home_title",
                isPal3A ? "game.title.a" : "game.title",
                Pal3.Game.Constants.GameConstants.AppNameCNFull);
            if (atTitle) BindLogo(widget, "menu_logo");
            else
            {
                widget.SetElementVisible("menu_logo", false);
                Pal3UiText.Set(widget, "home_title", "menu.more", "更多 · 场景与迷宫");
                Pal3UiText.Set(widget, "resume", "common.back", "返回");
            }
            string hintKey = PalTouchStick.IsSupported
                ? (atTitle ? "menu.hint_touch_title" : "menu.hint_touch_game")
                : (atTitle ? "menu.hint_keyboard_title" : "menu.hint_keyboard_game");
            string hint = PalTouchStick.IsSupported
                ? (atTitle ? "开始游戏后点右上角图标打开菜单" : "点击返回回到游戏菜单")
                : (atTitle ? "开始游戏后按 Tab 打开菜单" : "Tab 返回游戏");
            Pal3UiText.Set(widget, "home_hint", hintKey, hint);
            Pal3UiText.Set(widget, "diagnostics", "menu.diagnostics_state", "诊断面板 · {State}",
                Pal3UiText.Text("State", OnOff(DebugOverlay.IsOverlayVisible)));
            Pal3UiText.Set(widget, "auto", "menu.auto_state", "自动对话 · {State}",
                Pal3UiText.Text("State", OnOff(Pal3Boot.AutoDialogueEnabled)));
            {
                string variant = GameHostServices.Catalog.SelectedGame.ToUpperInvariant();
                bool available = GameHostServices.Catalog.IsAvailable(variant);
                string state = variant;
                if (!variant.Equals(Pal3.Game.Constants.GameConstants.AppName, StringComparison.OrdinalIgnoreCase))
                    state += " · 返回游戏列表后生效";
                if (!available) state += " · 未安装";
                Pal3UiText.Set(widget, "variant", "menu.variant_state", "游戏版本 · {State}",
                    Pal3UiText.Text("State", state));
            }
            widget.SetElementVisible("exit_host", true);
            Pal3UiText.Set(widget, "exit_host", "host.back_to_list", "返回游戏列表");
            widget.SetElementVisible("presentation", true);
            Pal3UiText.Set(widget, "presentation", "menu.presentation", "表现设置");
            widget.SetElementVisible("resume", !atTitle);
            widget.SetElementVisible("new", _canTransition);
            widget.SetElementVisible("saves", _canTransition);
            widget.SetElementVisible("scenes", _canTransition);
            widget.SetElementVisible("story", _canTransition);
            bool canSkipMaze = GetActiveMaze() != null;
            widget.SetElementVisible("maze_entrance", canSkipMaze);
            widget.SetElementVisible("maze_exit", canSkipMaze);
        }

        // Menu logo: the same UILib artwork the loading screen uses (11.tga for PAL3,
        // 12.tga for PAL3A), so the active game variant is recognisable at a glance.
        // The logo lives in an atlas, so the crop rectangle has to be cached with the
        // texture: re-applying the full (0,0,1,1) range on a later menu refresh would
        // show the whole atlas instead of the logo.
        private static ITexture2D? _logoTexture;
        private static string _logoVariant = string.Empty;
        private static (float Left, float Top, float Right, float Bottom) _logoUv;

        /// <summary>Drops the per-session logo cache (called on session reset).</summary>
        public static void ResetStatics()
        {
            _logoTexture = null;
            _logoVariant = string.Empty;
            _logoUv = default;
        }

        internal static bool BindLogo(URuntimeJsonWidget widget, string id)
        {
            try
            {
                string variant = ActivePal3.AppName;
                if (_logoTexture == null || _logoVariant != variant)
                {
                    var sprite = Pal3Boot.Game.Resources.GetLogoSprite(useCache: false);
                    if (sprite is UeSprite art)
                    {
                        _logoUv = art.GetTextureUVs();
                        _logoTexture = art.Texture;
                        _logoVariant = variant;
                    }
                    sprite?.Destroy();
                }
                if (_logoVariant == variant && _logoTexture is Pal3Texture { UeTexture: { } native } &&
                    widget.SetElementImage(id, native, _logoUv.Left, _logoUv.Top, _logoUv.Right, _logoUv.Bottom))
                {
                    widget.SetElementVisible(id, true);
                    return true;
                }
            }
            catch (Exception error)
            {
                UnrealSharp.Log.UnrealLogger.LogWarning("Pal3", $"Could not load the menu logo: {error.Message}");
            }
            widget.SetElementVisible(id, false);
            return false;
        }

        private static ScnSceneInfo? GetActiveMaze() =>
            Pal3Boot.HasPlayerControl() && ActivePal3.Session.Story?.CurrentScene is { } scene &&
            ActivePal3.Session.Stories.HasMazeRoutes(scene) ? scene : null;

        private void RefreshStory(URuntimeJsonWidget widget)
        {
            for (int i = 0; i < StoryMenuController.Rows; i++)
            {
                string id = $"story_{i}";
                int index = _stories.Index(i, Stories.Length);
                widget.SetElementVisible(id, index >= 0);
                if (index >= 0)
                    widget.SetElementText(id, Stories[index].Replace("\n\n", " · ").Replace('\n', ' '));
            }
            var page = _stories.Current(Stories.Length);
            widget.SetElementVisible("prev", page.HasPrevious);
            widget.SetElementVisible("next", page.HasNext);
            widget.SetElementText("story_page_number", $"{page.Index + 1} / {page.Count}");
        }

        private void RefreshSaves(URuntimeJsonWidget widget)
        {
            var saves = Pal3Boot.Game.Saves;
            for (int slot = SaveManager.AutoSaveSlotIndex; slot <= SaveManager.ManualSlotCount; slot++)
                RefreshSaveSlotRow(widget, saves, slot);
            RefreshSaveSelection(widget, saves);
        }

        private void RefreshSaveSlotRow(URuntimeJsonWidget widget, SaveManager saves, int slot)
        {
            string selection = slot == _slots.Selected ? "> " : "";
            using var summary = saves.SaveSlotExists(slot)
                ? new FText($"{saves.GetSaveSlotLastWriteTime(slot):MM-dd HH:mm}")
                : Pal3UiText.Get("save.empty", "空");
            using var name = GetSaveSlotName(slot);
            Pal3UiText.Set(widget, $"slot_{slot}", "save.row", "{Selection}{SlotName}  ·  {Summary}",
                Pal3UiText.Text("Selection", new FText(selection)),
                Pal3UiText.Text("SlotName", name), Pal3UiText.Text("Summary", summary));
        }

        private void RefreshSaveSelection(URuntimeJsonWidget widget, SaveManager saves)
        {
            int slot = _slots.Selected;
            bool exists = saves.SaveSlotExists(slot);
            bool canSave = _slots.CanWrite(slot, ActivePal3.Session.Story?.CanSave == true);
            using var name = GetSaveSlotName(slot);
            widget.SetElementTextValue("selected_slot_title", name);
            if (exists)
                Pal3UiText.Set(widget, "selected_slot_status", "save.saved_at", "保存于 {Time}",
                    Pal3UiText.Text("Time", new FText($"{saves.GetSaveSlotLastWriteTime(slot):MM-dd HH:mm}")));
            else Pal3UiText.Set(widget, "selected_slot_status", "save.empty_slot", "空存档");
            widget.SetElementVisible("load_selected", exists);
            widget.SetElementVisible("save_selected", canSave);
            if (_slots.Confirming) Pal3UiText.Set(widget, "save_selected", "save.confirm", "确认覆盖存档");
            else Pal3UiText.Set(widget, "save_selected", "save.write", "写入存档");
            widget.SetElementVisible("save_hint", !canSave);
            if (slot == SaveManager.AutoSaveSlotIndex)
                Pal3UiText.Set(widget, "save_hint", "save.auto_hint", "由游戏自动写入");
            else Pal3UiText.Set(widget, "save_hint", "save.control_hint", "角色可操作时可存档");
        }

        private static FText GetSaveSlotName(int slot) => slot == SaveManager.AutoSaveSlotIndex
            ? Pal3UiText.Get("save.auto", "自动存档")
            : Pal3UiText.Format("save.slot", "存档 {Slot}", Pal3UiText.Number("Slot", slot));

        private static FText OnOff(bool on) => on
            ? Pal3UiText.Get("common.on", "开启") : Pal3UiText.Get("common.off", "关闭");
    }
}
