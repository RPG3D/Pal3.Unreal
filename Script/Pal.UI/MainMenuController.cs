namespace Pal.UI;

/// <summary>Each game supplies its startup, storage and launcher lifecycle.</summary>
public sealed class TitleMenuController(Func<string> newGame, Func<string> loadGame,
    Action quitGame, Action about)
{
    // Null leaves additional retail buttons (music, gallery, story shortcuts)
    // to the current game. Enter/Escape and automation use the same commands.
    public string? Dispatch(string id)
    {
        switch (id.ToLowerInvariant())
        {
            case "title_new" or "btnnewgame": return newGame();
            case "title_load" or "btnloadgame": return loadGame();
            case "title_quit" or "title_return" or "btnexit":
                quitGame();
                return "ok";
            case "title_about" or "btnaboutpal":
                about();
                return "ok";
            default: return null;
        }
    }
}

public enum PauseAction
{
    Unknown, Open, Resume, ToggleDialogue, Saves, Stories, Settings, CloseSettings, Title,
    Diagnostics, AutoStory, MazeExits, Launcher
}

/// <summary>The two configurable buttons have different meanings in each game.</summary>
public sealed class PauseMenuController(PauseAction diagnosticsButton, PauseAction mazeButton)
{
    public PauseAction Resolve(string id) => id.ToLowerInvariant() switch
    {
        "open" => PauseAction.Open,
        "pal4_menu_resume" or "pal4_presentation_resume" => PauseAction.Resume,
        "pal4_menu_auto" => PauseAction.ToggleDialogue,
        "pal4_menu_saves" or "pal4_menu_save" or "pal4_menu_load" => PauseAction.Saves,
        "pal4_menu_story" => PauseAction.Stories,
        "pal4_menu_audio" => PauseAction.Settings,
        "pal4_audio_close" => PauseAction.CloseSettings,
        "pal4_menu_mainmenu" => PauseAction.Title,
        "pal4_menu_diagnostics" => diagnosticsButton,
        "pal4_menu_maze" => mazeButton,
        _ => PauseAction.Unknown,
    };
}
