using System.Numerics;
using Pal4.Core.Game;

internal static class Pal4MainlineChecks
{
    public static void Run(Action<bool, string> check)
    {
        string? data = Environment.GetEnvironmentVariable("PAL4_DATA_PATH");
        if (string.IsNullOrEmpty(data)) return;
        if (Directory.Exists(Path.Combine(data, "gamedata"))) data = Path.Combine(data, "gamedata");
        using var library = new Pal4ScriptLibrary(Path.Combine(data, "script.cpk"));
        using var scenes = new Pal4SceneData(Path.Combine(data, "scenedata.cpk"));
        Pal4GameSession Start(string scene, string block, uint progress, string? detail = null)
        {
            var game = new Pal4GameSession(library) { SceneData = scenes };
            if (!game.StartAtStoryPoint(new("test", "test", scene, block, progress, DataBlock: detail)))
                throw new Exception("Fixture cannot start: " + scene + "/" + block);
            game.RunUntilIdle(20000);
            return game;
        }

        var cave = Start("M06", "1", 30500, "1B");
        cave.FireTrigger("ev_M06_1_3"); cave.RunUntilIdle(20000);
        check(cave.CanWalk && cave.GetSharedGlobal(0) == 30900 && cave.AbortCount == 0,
            "The non-prologue slot-90 call lets the authored M06 plot finish");

        var inn = Start("Q04", "CN03", 50300);
        inn.DebugSetPlayerPosition(new(10000, 0, 10000));
        check(inn.GetNpcInteractionTarget() == null, "NPC dialogue cannot start outside proximity");
        inn.TryGetNpcPose("4087", out var innkeeper);
        inn.DebugSetPlayerPosition(innkeeper.Position);
        check(inn.GetNpcInteractionTarget()?.Name == "4087" && inn.TryInteract(), "A visible nearby NPC uses its configured talk handler");
        inn.RunUntilIdle(20000);
        var prompt = inn.Prompts.Current!;
        check(prompt.Choices.SequenceEqual(new[] { "住宿", "交谈", "离开" }), "Inn host opens a decision without auto-selecting");
        inn.Prompts.Choose(prompt.Id, 0); inn.RunUntilIdle(1000);
        prompt = inn.Prompts.Current!;
        check(prompt.Text.Contains("300") && prompt.Kind == Pal4PromptKind.Confirmation,
            "Inn choice returns the original stay result and keeps the script's price confirmation");
        inn.Prompts.Choose(prompt.Id, 1); inn.RunUntilIdle(1000);
        check(inn.CanWalk && inn.GetSharedGlobal(0) == 50300, "Declining the real inn price keeps the old plot state");

        var wine = Start("M10", "1", 61002);
        var bottle = wine.Population.Objects.Single(o => o.Name == "wine001");
        wine.DebugSetPlayerPosition(bottle.Position + new Vector3(1000, 0, 0));
        check(!wine.TryTouchObject(bottle.Name), "Touch rewards require actual contact range");
        wine.DebugSetPlayerPosition(bottle.Position);
        check(wine.TryTouchObject(bottle.Name), "Type-10 touch dispatches a zero-argument authored pickup script");
        wine.RunUntilIdle(1000);
        check(wine.GetItemCount(3253) == 1 && !wine.IsObjectVisible(bottle.Name) && !wine.TryTouchObject(bottle.Name),
            "A touch pickup grants its actual item once and cannot be collected twice");

        var hazard = Start("Q06", "Q06Q", 70500);
        var fire = hazard.Population.Objects.Single(o => o.Name == "burning01");
        hazard.DebugSetPlayerPosition(fire.Position);
        check(!hazard.TryTouchObject(fire.Name) && hazard.IsObjectVisible(fire.Name) && hazard.CanWalk,
            "A recurring type-10 fire hazard is not hidden or dispatched as a one-shot reward");

        var machine = Start("M10", "10", 61005);
        var stone = machine.Population.Objects.Single(o => o.Name == "JA01");
        machine.DebugSetPlayerPosition(stone.Position);
        machine.TryTouchObject(stone.Name); machine.RunUntilIdle(1000);
        check(!machine.TryRunMachineScript("calTreasure", 999) && !machine.TryRunMachineScript("not-an-object", 0),
            "Machine shortcut accepts only a real configured script task");
        check(machine.TryRunMachineScript("calTreasure", 0), "Nested GOB task metadata retains the configured spawn callback");
        for (int i = 0; i < 600 && !machine.IsObjectVisible(stone.Name); i++) machine.Tick(1f / 60);
        check(machine.CanWalk && machine.IsParallelScriptRunning && machine.TryTouchObject(stone.Name),
            "The existing parallel VM lets the player catch a stone while the spawn script runs");
        for (int i = 0; i < 1000 && (!machine.CanWalk || machine.IsParallelScriptRunning); i++) machine.Tick(1f / 60);
        check(machine.GetItemCount(3126) == 2 && machine.FaultCount == 0, "Respawn plus touch preserve real inventory rewards");

        var pearl = Start("M06", "4", 31200);
        check(!pearl.TryUseEarthPearl(), "Earth pearl cannot be used without owning item 3067");
        var saved = pearl.CaptureSaveSnapshot() with { Inventory = new Dictionary<int, int> { [3067] = 1 } };
        pearl.StartAtStoryPoint(new("restore", "restore", saved.Scene, saved.Block, saved.Globals[0], Snapshot: saved));
        pearl.RunUntilIdle(1000);
        check(pearl.TryUseEarthPearl(), "Owned earth pearl starts the authored scene continuation");
        pearl.RunUntilIdle(20000);
        check(pearl.Scene == "M05" && pearl.GetSharedGlobal(0) == 31300, "EarthBall chooses its own exit and subsequent story progression");

        var travel = Start("Q06", "Q06Q", 70500);
        check(!travel.TryTravelByWorldMap("func2001"), "World-map selection cannot execute arbitrary scene functions");
        check(travel.TryTravelByWorldMap("M11"), "An authored world-map destination starts without reseeding progress");
        travel.RunUntilIdle(20000);
        check(travel.Scene == "M11" && travel.GetSharedGlobal(0) == 70700, "World-map entry executes the actual M11 arrival plot");
    }
}
