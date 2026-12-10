using System.Numerics;
using System.Text.Json;
using Pal4.Core.Archive;
using Pal4.Core.Game;
using Pal4.Core.UI;
using System.Linq;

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

        var taiping = Start("M02", "3", 20200);
        bool playedEntryMusic = false;
        taiping.Log += message => playedEntryMusic |= message == "[game] music 'p24'";
        check(taiping.FireTrigger("ev_M02_3_1"), "The lower Ziyun exit starts the Taiping Village entrance event");
        taiping.RunUntilIdle(20000);
        check(taiping.Scene == "Q02" && taiping.Block == "Q02" && taiping.CanWalk &&
              taiping.GetSharedGlobal(0) == 20300 && playedEntryMusic && taiping.CurrentMusic == "p02",
            $"Taiping Village restores its area music after the entrance cutscene (BGM {taiping.CurrentMusic ?? "none"})");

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

        // giWorldMapSetState + giShowWorldMap: worldMap.init unlocks the
        // authored destinations for the current story progress, the map
        // blocks until a pick, and the queued function performs the travel.
        var map = Start("Q06", "Q06Q", 90100);
        check(map.CanOpenWorldMap, "御剑 opens the map on foot in a non-maze scene");
        check(map.RequestWorldMap() && map.WorldMapOpen, "world map request opens the interactive map");
        check(map.WorldMapStates.TryGetValue("M11", out int m11State) && m11State > 0,
            "worldMap.init unlocks M11 through giWorldMapSetState");
        check(!map.SelectWorldMapDestination("M19") && map.WorldMapOpen,
            "A locked destination is rejected without closing the map");
        check(map.SelectWorldMapDestination("M11") && !map.WorldMapOpen,
            "An unlocked destination closes the map and queues its authored travel");
        map.RunUntilIdle(20000);
        check(map.Scene == "M11" && map.GetSharedGlobal(0) >= 90100,
            $"The queued world-map destination executes worldMap.M11 (scene={map.Scene} " +
            $"progress={map.GetSharedGlobal(0)} open={map.WorldMapOpen} walk={map.CanWalk} " +
            $"aborts={map.AbortCount} faults={map.FaultCount})");

        var mapCancel = Start("Q06", "Q06Q", 90100);
        check(mapCancel.RequestWorldMap(), "world map opens for cancellation");
        mapCancel.CloseWorldMap();
        check(!mapCancel.WorldMapOpen && mapCancel.CanWalk, "Closing the world map restores player control");

        var ending = Start("Q06", "Q06Q", 70500);
        ending.Vm.Context.Functions.Single(entry => entry.Name == "giGotoLogo").Invoke(ending.Vm);
        check(ending.GotoLogoRequested, "giGotoLogo asks the frontend to rebuild the title menu");
        ending.AcknowledgeGotoLogo();
        check(!ending.GotoLogoRequested, "The title request is consumed once");

        var lineup = Start("Q06", "Q06Q", 70500);
        lineup.DebugShowParty();
        check(Pal4PartyMembers.All.Where(member => member.Slot != 0).All(member =>
                lineup.TryGetPlayerPose(member.Slot, out Pal4CharacterPose pose) && pose.Visible),
            "The party-show diagnostic exposes all non-leader models for inspection");

        // giEffectAttachToPlayer/DetachFromPlayer: the original uses these for
        // player-bound auras (M14 H_TL03.2 on Mengli). The handler must consume
        // (int, string&, bool) and keep the effect following that party slot.
        var aura = Start("Q06", "Q06Q", 70500);
        Pal4EffectPlay? attachedAura = null;
        var stoppedAnchors = new HashSet<string>();
        aura.EffectPlayRequested += request => attachedAura = request;
        aura.EffectStopRequested += anchor => stoppedAnchors.Add(anchor);
        var attachEffect = aura.Vm.Context.Functions.Single(entry => entry.Name == "giEffectAttachToPlayer");
        aura.Vm.PushU32(1);
        aura.Vm.PushU32((uint)aura.Vm.PushObject("H_TL03.2"));
        aura.Vm.PushU32(0);
        attachEffect.Invoke(aura.Vm);
        check(attachedAura is { Name: "H_TL03.2", Anchor: "attach:player:0:L", Loop: true },
            "giEffectAttachToPlayer binds the authored aura to the requested party slot");
        var detachEffect = aura.Vm.Context.Functions.Single(entry => entry.Name == "giEffectDetachFromPlayer");
        aura.Vm.PushU32(0);
        detachEffect.Invoke(aura.Vm);
        check(stoppedAnchors.Contains("attach:player:0:L") &&
            stoppedAnchors.Contains("attach:player:0:R"),
            "giEffectDetachFromPlayer stops both hand slots");

        check(Pal4WorldMapLayout.TitleForDestination("Q02") == "太平村",
            "The world map names Q02 as 太平村");
        check(Pal4WorldMapLayout.TitleForButton("taipingcun") == "太平村",
            "The Taiping village map button carries its Chinese name");
        check(Pal4WorldMapLayout.TitleForDestination("M11") == "月牙河谷",
            "The world map names M11 as 月牙河谷");

        using (var ui = Pal4CpkArchive.Open(Path.Combine(data, "ui.cpk")))
        {
            Pal4WorldMapLayout layout = Pal4WorldMapLayout.Build(ui, 1280, 720);
            check(layout.Json.Contains("wm_confirm_yes"),
                "The map layout carries the yes/no confirmation overlay");
            using var layoutJson = JsonDocument.Parse(layout.Json);
            bool named = layoutJson.RootElement.GetProperty("root").GetProperty("children")
                .EnumerateArray()
                .Any(element => element.TryGetProperty("text", out var text) &&
                                text.GetString() == "太平村");
            check(named, "The map layout draws the Chinese Taiping village label");
        }
    }
}
