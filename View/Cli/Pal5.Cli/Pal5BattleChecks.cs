using System.Numerics;
using Pal5.Core.Game;
using Pal5.Runtime;

namespace Pal5.Cli;

internal static class Pal5BattleChecks
{
    private sealed class NoWrites : IPal5SaveFiles
    {
        public bool Exists(string name) => false;
        public string Read(string name) => throw new InvalidOperationException();
        public void WriteAtomic(string name, string text) => throw new InvalidOperationException("Battle saved");
    }

    private static void Check(bool ok, string detail)
    {
        if (!ok) throw new InvalidDataException("Battle: " + detail);
    }

    public static int Run(Pal5GameData data)
    {
        using var story = new Pal5StoryController(data, new NoWrites()) { InteractiveBattles = true };
        CheckFieldEncounters(story);
        story.Restore(data.StorySnapshots[0].Snapshot!);
        var leadActor = story.Context.Players[story.Context.MainPlayerId];
        story.TickExploration(new(Vector2.UnitY), .03f);
        var beforePractice = leadActor.Position;
        var practiceFrame = story.TickExploration(new(Vector2.UnitY, Practice: true), .03f);
        Check(practiceFrame.StartedBattle && story.Battle?.Practice == true && leadActor.Position == beforePractice &&
            leadActor.Animation == leadActor.IdleAnimation, "practice takes priority and stops locomotion");
        Check(story.LeaveBattle(), "return from practice");
        story.Restore(data.StorySnapshots[data.Profile == Pal5Profile.Prequel ? 7 : 2].Snapshot!);
        var authored = story.Context.Npcs.Values.Where(n => n.Roamer != null).Select(n => n.Handle).Order().ToArray();
        Check(story.Context.SpawnTestRoamers() == 3 &&
            story.Context.Npcs.Values.Count(n => n.Handle >= 900000 && n.Roamer != null) >= 3,
            "debug spawns use native roamer state");
        var saved = Pal5Save.Parse(data, story.Director.CaptureSave().Serialize());
        Check(authored.Length > 0 && saved.Monsters!.Select(m => m.Actor.Id).Order().SequenceEqual(authored) &&
            saved.Npcs.All(n => n.Id < 900000), "debug spawns never enter normal save slots");
        foreach (int id in new[] { 1203, 1206, 595, 596, 597 })
            Check(data.LoadSound(id) is { Length: > 44 }, $"combat sound {id}");
        var first = data.StorySnapshots[0].Snapshot!;
        story.Restore(first);
        var menu = new Pal5MenuController(story, false);
        Check(!story.Practice(int.MaxValue) && story.Battle == null, "unknown team");
        Check(menu.Dispatch("main", "battle_practice").Action == Pal5MenuAction.Practice, "practice");
        var b = story.Battle!;
        var origin = story.Context.Players[story.Context.MainPlayerId].Position;
        Check(Vector3.Distance(b.Hero.Pose.Position, origin) < 1, "practice stays at the party");
        Check(!story.CanControl && !story.CanSave && !story.AutoSave() && !story.Practice() &&
            !story.StartScript(7002), "exploration suspended");
        Console.WriteLine($"practice {b.Hero.Name} {b.Hero.Pose.Position} vs {b.Target.Name} {b.Target.Pose.Position}");
        if (data.Profile == Pal5Profile.Original)
        {
            CheckInterrupts(b);
            Check(b.Target is { IsBoss: true, MaxHealth: 3200 } && b.Hero.MaxHealth == 180,
                "solo boss health budget");
            b.Reset(11);
            b.Tick(.05f, new(Vector2.Zero, BattleAction.Skill));
            Check(b.SkillRefreshed && b.SkillCooldown == 0, "skill refresh");
            b.Tick(.1f, new(Vector2.Zero, BattleAction.Skill));
            Check(b.Hero.Time > .1f && b.SkillRefreshed, "refresh cannot skip an action or roll again");
            foreach (var (seed, expected) in new[] { (11, BattlePhase.Red), (18, BattlePhase.Yellow) })
            {
                b.Reset(seed);
                for (int i = 0; i < 100 && b.Threat == null; i++) b.Tick(.05f, default);
                Check(b.BossRefreshed && b.Threat?.Phase == expected &&
                    b.RedCooldown == 0 && b.YellowCooldown == 0, $"boss refresh {expected}");
            }
            foreach (int fps in new[] { 30, 60, 90 })
                foreach (var defence in new[] { BattleAction.Parry, BattleAction.Dodge })
                {
                    b.Reset(seed: 42);
                    var rolls = new Random(42);
                    int hits = 0, yellows = 0, reds = 0, blocked = 0;
                    bool queued = false;
                    for (int i = 0; i < fps * 50 && hits < 12; i++)
                    {
                        var threat = b.Threat;
                        var phase = threat?.Phase;
                        bool fire = !queued && threat is { Warning: >= .70f };
                        if (fire) queued = true;
                        int before = b.Hero.Health;
                        float red = b.RedCooldown, gold = b.YellowCooldown;
                        b.Tick(1f / fps, new(Vector2.Zero, fire ? defence : BattleAction.None));
                        if (threat == null && b.Threat is { } cast)
                        {
                            int roll = rolls.Next(100);
                            float remaining = roll < 15 ? gold : red;
                            bool cooling = remaining > 1f / fps + 1f / 60;
                            if (roll < 50 && cooling) blocked++;
                            if (remaining == 0 || cooling || roll >= 50)
                            {
                                var expectedPhase = cooling || roll >= 50 ? BattlePhase.White :
                                    roll < 15 ? BattlePhase.Yellow : BattlePhase.Red;
                                Check(cast.Phase == expectedPhase, $"{fps} Hz roll {roll} at hit {hits + 1}: {cast.Phase}");
                            }
                            if (!b.BossRefreshed && cast.Phase == BattlePhase.Red)
                                Check(b.RedCooldown is > 3.95f and <= 4, "red cooldown");
                            if (!b.BossRefreshed && cast.Phase == BattlePhase.Yellow)
                                Check(b.YellowCooldown is > 7.95f and <= 8, "yellow cooldown");
                        }
                        if (threat != null && b.Threat == null)
                        {
                            bool yellow = phase == BattlePhase.Yellow;
                            if (yellow) yellows++;
                            if (phase == BattlePhase.Red) reds++;
                            var expected = defence == BattleAction.Dodge ? BattleEvent.Evaded :
                                yellow ? BattleEvent.Hurt : BattleEvent.Deflected;
                            Check(queued && b.Feedback == expected && (b.Hero.Health < before) == (expected == BattleEvent.Hurt),
                                $"{fps} Hz {defence} hit {hits} expected {expected}, got {b.Feedback}");
                            queued = false;
                            hits++;
                        }
                    }
                    Check(hits == 12 && blocked > 0 && yellows > 0 && reds > 0 && yellows + reds < hits,
                        $"telegraphs at {fps} Hz: {hits} attacks, {yellows} yellow, {reds} red");
                }
            foreach (var action in new[] { BattleAction.Parry, BattleAction.Dodge })
            foreach (var phase in new[] { BattlePhase.White, BattlePhase.Red, BattlePhase.Yellow })
            foreach (var progress in new[] { .55f, .60f, .86f, .91f })
            {
                int seed = Enumerable.Range(0, 100).First(i => new Random(i).Next(100) switch
                {
                    < 15 => phase == BattlePhase.Yellow, < 50 => phase == BattlePhase.Red, _ => phase == BattlePhase.White
                });
                b.Reset(seed);
                for (int i = 0; i < 300 && (b.Threat?.Warning ?? 0) < progress; i++) b.Tick(1f / 60, default);
                var enemy = b.Threat!;
                bool inside = progress is >= .60f and <= .90f;
                Check(enemy != null && enemy.Phase == phase && enemy.DefenseWindow == inside, $"window {phase} {progress}");
                b.Tick(1f / 60, new(Vector2.Zero, action));
                for (int i = 0; i < 60 && b.Threat != null; i++) b.Tick(1f / 60, default);
                bool success = inside && (action == BattleAction.Dodge || phase != BattlePhase.Yellow);
                var reason = success ? DefenseMiss.None : action == BattleAction.Parry && phase == BattlePhase.Yellow
                    ? DefenseMiss.Unparryable : progress < .6f ? DefenseMiss.Early : DefenseMiss.Late;
                Check(b.Miss == reason, $"defense feedback {reason}");
                Check(b.Defense == action && (b.DamageTaken == 0) == success &&
                    b.DamageTaken == b.Hero.MaxHealth - b.Hero.Health, $"resolution {phase} {progress} {action}");
                if (action == BattleAction.Parry)
                {
                    Check(b.Stamina == 100 && b.ParryCooldown == (success ? 0 : 1), "parry cost and outcome");
                    if (!success)
                    {
                        for (int i = 0; i < 59; i++) b.Tick(1f / 60, default);
                        Check(!b.CanParry, "missed parry penalty");
                        b.Tick(1f / 60, default);
                        Check(b.CanParry, "parry ready after one second");
                    }
                }
                else
                {
                    Check(b.ParryCooldown == 0 && b.Stamina is >= 80 and < 85 &&
                        b.CanPursue == success, "only a well-timed roll grants pursuit");
                    if (success)
                    {
                        int before = b.Target.Health;
                        b.Tick(1f / 60, new(Vector2.Zero, BattleAction.Attack));
                        for (int i = 0; i < 32; i++) b.Tick(1f / 60, default);
                        Check(b.Target.Health == before - 20 && !b.CanPursue,
                            $"one immediate follow-up after {phase} at {progress}");
                    }
                }
            }
            b.Reset(42);
            for (int i = 0; i < 7; i++)
            {
                b.Tick(1f / 60, new(-Vector2.UnitY, BattleAction.Dodge));
                if (i == 6)
                {
                    Check(b.Feedback == BattleEvent.Exhausted && b.Stamina == 10 &&
                        b.Hero.Free, "out of stamina blocks roll");
                    break;
                }
                // 30 ticks between starts recover 5 points while rolling.
                Check(b.Hero.Phase == BattlePhase.Dodge && b.Stamina == 80 - 15 * i,
                    $"roll {i + 1}: {b.Hero.Phase} stamina={b.Stamina}");
                for (int frame = 0; frame < 29; frame++) b.Tick(1f / 60, default);
            }
            b.Tick(1f / 60, new(Vector2.Zero, BattleAction.Skill));
            b.Tick(1f / 60, new(Vector2.Zero, BattleAction.Dodge));
            Check(b.Hero.Phase == BattlePhase.Skill && b.Feedback == BattleEvent.Exhausted,
                "insufficient stamina must not cancel the skill");
            for (int i = 0; i < 58; i++) b.Tick(1f / 60, default);
            Check(b.Stamina == 20, "recover 10 stamina per second");
            b.Tick(1f / 60, new(Vector2.Zero, BattleAction.Dodge));
            Check(b.Hero.Phase == BattlePhase.Dodge && b.Stamina == 0, "allow exact cost");
            b.Reset(seed: 42);
            Check(b.Stamina == 100 && b.CanParry, "retry restores resources");
            for (int i = 0; i < 300 && b.Threat is not { Warning: >= .85f }; i++) b.Tick(1f / 60, default);
            b.Tick(1f / 60, new(Vector2.Zero, BattleAction.Parry));
            b.Tick(.24f, new(Vector2.Zero, BattleAction.Attack));
            Check(b.Feedback == BattleEvent.Deflected, "a buffered attack must not erase parry feedback");
            b.Tick(.15f, default);
            Check(b.Target.MaxHealth - b.Target.Health == 40, "opening doubles counterattack damage");
            for (int i = 0; i < 14; i++) b.Tick(.1f, default);
            int hpBefore = b.Target.Health;
            b.Tick(.24f, new(Vector2.Zero, BattleAction.Attack));
            Check(hpBefore - b.Target.Health == 20, "vulnerability expires");
            b.Reset(seed: 7);
            b.Tick(.05f, new(Vector2.Zero, BattleAction.Parry));
            for (int i = 0; i < 40 && b.Hero.Health == b.Hero.MaxHealth; i++) b.Tick(.1f, default);
            Check(b.Hero.Health < b.Hero.MaxHealth, "an early parry must expire");
            b.Reset(seed: 7);
            b.Tick(.05f, new(Vector2.Zero, BattleAction.Skill));
            for (int i = 0; i < 12; ++i) b.Tick(.1f, new(Vector2.Zero, BattleAction.Skill));
            Check(b.SkillCooldown is > 2 and < 3 && b.Target.Health < b.Target.MaxHealth, "skill hit and cooldown");
        }
        Check(story.LeaveBattle() && story.CanControl && story.Context.Players[story.Context.MainPlayerId].Position == origin,
            "practice leaves party unchanged");
        if (data.Profile == Pal5Profile.Prequel)
        {
            // The ambush consumes its trigger before starting the fight.
            // Only the victory continuation advances the rescue to step 2.
            story.Context.FlagSet(12565, 1);
            story.Context.FlagSet(12566, 0);
            Check(story.StartScript(13605, false), "start ambush");
            for (int i = 0; i < 1200 && !story.Director.Finished && story.Battle == null; ++i)
            {
                story.Context.CloseDialog();
                story.Director.Update(1f / 30);
            }
            Check(story.Battle is { CanEscape: false, Team.Id: 218 }, "mandatory rescue");
            b = story.Battle!;
            Check(Retreat(story) > Pal5Battle.ChaseRadius && !b.Escaped && !story.CanSave &&
                story.Director.AwaitingBattle, "no incomplete rescue save");
            b.Reset(42);
            FightToEnd(story);
            story.Director.RunToCompletion();
            Check(b.Won && story.CanSave && story.Director.ExecutedScripts.Contains(13602u) &&
                story.Context.FlagGet(12565) == 2 && story.Context.FlagGet(15086) == 0, "rescue continuation");
            story.Restore(story.Director.CaptureSave());
            Check(story.CanControl && story.Context.FlagGet(12565) == 2, "restored rescue");
            story.Restore(data.StorySnapshots[4].Snapshot!);
            Check(story.Practice(1), "prequel practice with party");
            b = story.Battle!;
            Check(!b.Enemies.Any(e => e.IsBoss) && b.Hero.Pose.ModelId == story.Context.Players[2].ModelId && b.Reserves == 1 &&
                b.Hero.Skill != BattleSkill.SpiritSpin && b.Hero.Pose.RefItems == null, "prequel slot 2 is not Yurou");
            for (int i = 0; i < 500 && b.Reserves > 0; i++) b.Tick(.1f, default);
            Check(b.CanAct && b.Hero.Pose.ModelId == story.Context.Players[16].ModelId &&
                story.LeaveBattle() && story.Context.MainPlayerId == 2, "prequel relay keeps story leader");
            var director = story.Director;
            Check(story.StartScript(7007, false), "Xiahou residence");
            for (int i = 0; i < 16000 && !director.Finished && story.Battle == null; i++)
            {
                story.Context.CloseDialog();
                director.Update(1f / 30);
            }
            Check(story.Battle?.Team.Id == 1 && director.AwaitingBattle, $"first wave: {director.Error}");
            Check(story.LeaveBattle(skip: true), "first wave exit");
            for (int i = 0; i < 90 && story.Battle == null; i++) director.Update(1f / 30);
            Check(story.Battle?.Team.Id == 2 && director.AwaitingBattle, "second wave");
            story.Restore(first);
            Check(story.Battle == null && story.CanControl, "restore clears pending battle");
        }
        else
        {
            CheckPartySlots(story);
            CheckBlockedApproach(story);
            story.Restore(data.StorySnapshots[2].Snapshot!);
            var entry = story.Context.Players[1].Position;
            Check(story.Practice(1), "field monster");
            b = story.Battle!;
            Retreat(story);
            Check(b.Escaped && story.CanControl && story.Context.Players[1].Position == entry,
                "practice retreat restores entry point");
            Check(story.Practice(502), "boss boundary");
            b = story.Battle!;
            float farthest = Retreat(story);
            Check(!b.CanEscape && !b.Over && Math.Abs(farthest - Pal5Battle.ArenaRadius) < 1 &&
                story.LeaveBattle(), $"boss boundary {farthest}");
            story.Context.PlayerSetMainPlayer(2);
            Check(story.Practice(501), "Yurou practice");
            b = story.Battle!;
            CheckInterrupts(b);
            b.Reset(42);
            Check(b.Reserves == 1 && b.Hero.Skill == BattleSkill.SpiritSpin && b.Enemies.Count > 1 &&
                b.Hero.Pose.RefItems?.GetValueOrDefault(49) == 6071, "Yurou umbrella and party");
            var spin = Pal4.Core.Formats.Pal4Animation.Read(data.LoadAnimation(2, 33, out _)!);
            var model = Pal5ActorModel.Read(data.LoadModel(2, out _)!);
            Check(spin.Tracks.Count == model.BoneCount && model.TrySocket(49, spin, .5f, out _) &&
                data.EffectTable.Has(542) && data.EffectTable.Has(550),
                "Yurou spin assets");
            var start = b.Hero.Pose.Position;
            b.Tick(.1f, new(Vector2.Zero, BattleAction.Skill));
            Check(b.Hero.Pose.Animation == 33, "Yurou attack clip");
            b.Tick(.1f, new(Vector2.Zero, BattleAction.Dodge));
            for (int i = 0; i < 6; ++i) b.Tick(.1f, default);
            Check(b.Enemies.All(e => e.Health == e.MaxHealth), "dodge cancels the spin before impact");
            b.Reset(42);
            for (int i = 0; i < 10; ++i) b.Tick(.1f, new(Vector2.Zero, BattleAction.Skill));
            Check(b.Hero.Pose.Position == start && b.SkillCooldown is > 2.9f and < 3.1f &&
                b.Enemies.All(e => e.Health == e.MaxHealth - 44), "one stationary full-party hit");
            Check(story.LeaveBattle() && story.Context.MainPlayerId == 2, "practice leaves Yurou in charge");
            CheckVictoryRecovery(story);
            CheckLeash(story);
            foreach (var (point, script, team, next, gateFps) in new[] {
                (0, 7002u, 501, 7003u, 0), (2, 7007u, 502, 7008u, 0),
                (2, 7007u, 502, 7008u, 60), (2, 7007u, 502, 7008u, 10) })
            {
                story.Restore(data.StorySnapshots[point].Snapshot!);
                var director = story.Director;
                story.Context.MovieRequested += _ => story.Context.EndMovie();
                if (gateFps > 0)
                {
                    if (gateFps == 10)
                    {
                        // Even with a monster on top of the summit trigger, Lua goes first.
                        for (int i = 0; i < 20; i++) story.TickExploration(default, .1f);
                        story.Context.NpcSetPos(6, 2763, 2569);
                    }
                    story.Context.PlayerSetPos(2763, 2569);
                    Check(story.TickExploration(default, 1f / 30).Script == script, "summit map event");
                }
                else Check(story.StartScript(script, false), "start script");
                for (int i = 0; i < 16000 && !director.Finished && story.Battle == null; i++)
                {
                    story.Context.CloseDialog();
                    director.Update(1f / (gateFps > 0 ? gateFps : 30));
                }
                Check(story.Battle?.Team.Id == team && director.AwaitingBattle && !director.Finished &&
                    !director.ExecutedScripts.Contains(next), $"script {script} holds {team}, error={director.Error}");
                b = story.Battle!;
                Check(!b.CanEscape, $"mandatory encounter {team}");
                var heroStart = b.Hero.Pose.Position;
                var enemyStart = b.Target.Pose.Position;
                var party = story.Context.Players[story.Context.MainPlayerId];
                var partyStart = party.Position;
                Console.WriteLine($"script {script} gateFps={gateFps} -> team {team}: {heroStart} vs {b.Remaining} at {enemyStart}");
                if (team == 502)
                {
                    var stage = story.Context.Npcs[51].Position;
                    Check(!party.Visible && Vector3.Distance(stage, partyStart) > 500, "hidden party is away from the summit");
                    foreach (var p in new[] { heroStart, enemyStart })
                        Check(Vector3.Distance(p, stage) < 230 && Math.Abs(p.Y - stage.Y) < 15 &&
                            story.Context.Scene!.WalkGrid!.Allows(new(p.X, p.Z)), $"summit floor {p}");
                    Check(Vector3.Distance(heroStart, enemyStart) > 100, "space for the opening attack");
                }
                var lead = b.Hero;
                if (team == 502)
                {
                    if (gateFps == 60) CheckInwardDodge(b);
                    Check(b.Reserves == 1, "hidden reserve at the summit");
                    story.UpdateBattle(.1f, new(Vector2.Zero, BattleAction.Skill));
                    for (int i = 0; i < 400 && !lead.Dead; i++) story.UpdateBattle(.1f, default);
                    int hp = b.Target.Health;
                    Check(lead.Dead && !b.Over && !b.CanAct && !story.LeaveBattle() && hp < b.Target.MaxHealth,
                        "lead death must not end the encounter");
                    for (int i = 0; i < 15 && b.Hero == lead; i++)
                        story.UpdateBattle(.1f, new(Vector2.Zero, BattleAction.Skill));
                    Check(b.CanAct && b.Reserves == 0 && b.Hero.Skill == BattleSkill.SpiritSpin &&
                        b.Poses[0] == b.Hero.Pose && b.Hero.Pose.Position == lead.Pose.Position &&
                        b.Hero.Health == b.Hero.MaxHealth && b.SkillCooldown == 0 && b.Target.Health == hp &&
                        story.Context.MainPlayerId == 1 && director.AwaitingBattle, "summit handoff");
                }
                for (int i = 0; i < 600 && !b.Over; i++) story.UpdateBattle(.1f, default);
                Check(b.Defeated && director.AwaitingBattle && !director.ExecutedScripts.Contains(next), $"defeat {team}");
                if (team == 502) Check(!story.LeaveBattle(), "no implicit victory on defeat");
                b.Reset(seed: team);
                Check(b.Hero == lead && !lead.Dead && b.Poses[0] == lead.Pose && b.Reserves == (team == 502 ? 1 : 0) &&
                    b.Hero.Pose.Position == heroStart && b.Target.Pose.Position == enemyStart &&
                    party.Position == partyStart, "retry preserves the arena and Lua party");
                if (gateFps == 60)
                {
                    for (int i = 0; i < 400 && b.Hero == lead; i++) story.UpdateBattle(.1f, default);
                    Check(b.CanAct && b.Hero.Skill == BattleSkill.SpiritSpin, "retry restores reserve");
                }
                bool secondPhase = FightToEnd(story);
                Check(secondPhase == (team == 502), "boss phase change");
                Check(b.Won && story.Battle == null && !director.AwaitingBattle && director.ExecutedScripts.Contains(next),
                    $"win {team} hp={b.Hero.Health}, left={b.Remaining}, hero={b.Hero.Pose.Position}, target={b.Target.Pose.Position}");
                director.RunToCompletion();
                Check(story.CanControl && story.Context.StoryProgress == (team == 501 ? 6 : 9), $"control after {team}");
            }
        }
        Console.WriteLine("Combat OK " + data.Profile.GameId);
        return 0;
    }

    private static void CheckFieldEncounters(Pal5StoryController story)
    {
        bool prequel = story.Data.Profile == Pal5Profile.Prequel;
        int handle = prequel ? 323 : 6;
        var save = story.Data.StorySnapshots[prequel ? 7 : 2].Snapshot!;
        void Tick()
        {
            story.Director.Update(1f / 30);
            story.TickExploration(default, 1f / 30);
        }
        void Reload() => story.Restore(Pal5Save.Parse(story.Data, story.Director.CaptureSave().Serialize()));
        foreach (bool escape in new[] { true, false })
        {
            story.Restore(save);
            var c = story.Context;
            var npc = c.Npcs[handle];
            Check(c.Npcs.Values.Count(n => n.Roamer != null) == (prequel ? 31 : 14) &&
                npc.PatrolPoints?.Count == (prequel ? 2 : 3) && !story.CanInteract(npc), "original field layout");
            var route = npc.PatrolPoints!.ToArray();
            if (!prequel)
                Check(story.Data.Config.Enemy(npc.NpcId)!.FieldTeams.SequenceEqual(new[] { 2, 5, 2 }),
                    "keep duplicate field team entries");
            var originalPlayer = c.Players[c.MainPlayerId].Position;
            var start = npc.Position;
            for (int i = 0; i < 80; i++) Tick();
            Check(npc.Animation == 201 && Vector3.Distance(start, npc.Position) > 10, "authored patrol");
            var position = npc.Position;
            float animationSpeed = npc.AnimationSpeed;
            Reload();
            c = story.Context;
            npc = c.Npcs[handle];
            Check(animationSpeed == (prequel ? 3f : 1f) && npc.AnimationSpeed == animationSpeed,
                "patrol animation speed survives reload");
            Check(npc.Position == position && npc.PatrolPoints!.SequenceEqual(route) &&
                c.Flags.OrderBy(x => x.Key).SequenceEqual(save.Flags.OrderBy(x => x.Key)), "patrol save");
            for (int i = 0; i < 50; i++) Tick();
            var approach = c.Scene!.MoveAndSlide(npc.Position, npc.Facing * (prequel ? 64 : 80));
            c.PlayerSetPos(approach.X, approach.Z);
            bool chased = false;
            for (int i = 0; i < 120 && story.Battle == null; i++)
            {
                Tick();
                chased |= npc.Roamer!.Mode == Pal5RoamMode.Chase;
            }
            Check(chased && story.Battle is { FieldMonster: not null, Practice: false } &&
                !story.Director.AwaitingBattle && !story.CanSave, $"field contact {handle}");
            var b = story.Battle!;
            var source = b.FieldMonster!;
            Check(story.Data.Config.Enemy(source.NpcId)!.FieldTeams.Contains(b.Team.Id), "retail encounter group");
            if (escape)
            {
                Retreat(story);
                Check(b.Escaped && story.CanControl && source.Visible && c.Npcs.ContainsKey(source.Handle),
                    "retreat leaves the field actor alive");
                for (int i = 0; i < 75; i++) Tick();
                Check(story.Battle == null && source.Roamer!.Mode != Pal5RoamMode.Chase, "safe disengage");
                continue;
            }
            b.Reset(42);
            FightToEnd(story);
            Check(b.Won && story.CanControl && c.StoryProgress == save.Progress, "field win");
            Reload();
            var restored = story.Context.Npcs.GetValueOrDefault(source.Handle);
            if (prequel)
            {
                Check(restored is { Visible: false, Roamer.RespawnIn: > 0 }, "respawn delay survives load");
                story.Context.PlayerSetPos(originalPlayer.X, originalPlayer.Z);
                Check(restored!.Roamer!.RespawnIn == 150, "authored refresh time");
                for (int i = 0; i < 1502; i++)
                {
                    story.Director.Update(.1f);
                    story.TickExploration(default, .1f);
                }
                Check(restored.Visible && restored.Roamer.RespawnIn == 0 && story.CanControl, "respawn");
            }
            else Check(restored == null, "defeated monster stays gone");
            Console.WriteLine($"field map={save.Map} actor={source.Handle} template={source.NpcId} team={b.Team.Id} OK");
        }
        story.Restore(story.Data.StorySnapshots[prequel ? 8 : 0].Snapshot!);
        Check(story.Context.Npcs.Values.Count(n => n.Roamer != null) == (prequel ? 0 : 1),
            "night / first visit layout");
        if (prequel) return;

        // Replay a real retreat endpoint, without rolling another encounter.
        // Rejoining the trail must obey the movement budget and reach the rescue.
        var road = story.Context;
        road.PlayerSetPos(3246.7, 1722.2);
        var hero = road.Players[road.MainPlayerId];
        uint? gate = null;
        for (int i = 0; i < 240 && gate == null; i++)
        {
            var before = hero.Position;
            gate = story.Director.MovePlayer(Vector2.UnitY, 1f / 30);
            var delta = hero.Position - before;
            Check(new Vector2(delta.X, delta.Z).Length() <= story.Data.Profile.ManualMoveSpeed / 30 + .001f,
                "trail snapped after retreat");
        }
        Check(gate == 7002, "rescue reachable after retreat");
    }

    private static void CheckPartySlots(Pal5StoryController story)
    {
        var data = story.Data;
        story.Restore(data.StorySnapshots[27].Snapshot!);
        Check(story.Practice(502), "three-member party");
        var b = story.Battle!;
        b.Reset(5);
        for (int i = 0; i < 1000 && b.Reserves > 0; i++) b.Tick(.1f, default);
        Check(b.Hero is { Name: "龙幽", Pose.ModelId: 8 } && story.LeaveBattle(), "slot 4 relay");

        var save = data.StorySnapshots[92].Snapshot!;
        var old = save with { Players = save.Players.Select(p => p.Id is 4 or 8 ? p with { Model = p.Id } : p).ToArray() };
        story.Restore(Pal5Save.Parse(data, old.Serialize()));
        Check(story.Context.MainPlayerId == 8 && story.Practice(502) &&
            story.Battle!.Hero is { Name: "小蛮", Pose.ModelId: 4 } && story.LeaveBattle(), "slot 8 legacy leader");
        story.Context.PlayerRemove(4);
        story.Context.PlayerAdd(4, 0, 0);
        var updated = story.Director.CaptureSave();
        Check(updated.Players.Single(p => p.Id == 4).Model == 8 &&
            updated.Players.Single(p => p.Id == 8).Model == 4, "party add and save");
    }

    private static void CheckInterrupts(Pal5Battle b)
    {
        const float step = 1f / 60;
        foreach (var action in new[] { BattleAction.Dodge, BattleAction.Parry })
        {
            Check(BattleInput.Prefer(action, BattleAction.Skill) == action &&
                BattleInput.Prefer(BattleAction.Attack, action) == action &&
                BattleInput.Prefer(action, BattleAction.Attack) == action, "defense before or after attack");
        }
        foreach (var action in new[] { BattleAction.Dodge, BattleAction.Parry })
        foreach (bool afterHit in new[] { false, true })
        {
            b.Reset(42);
            b.Tick(step, new(Vector2.Zero, BattleAction.Skill));
            for (int i = 0; i < 60 && b.Hero.Time + step < b.Hero.Impact; i++) b.Tick(step, default);
            if (afterHit) b.Tick(step, default);
            // Two input samples before the same simulation step. The later
            // attack must not overwrite the defense even on the impact tick.
            b.Tick(step / 2, new(Vector2.Zero, action));
            b.Tick(step / 2, new(Vector2.Zero, BattleAction.Skill));
            Check(b.Hero.Phase == (action == BattleAction.Dodge ? BattlePhase.Dodge : BattlePhase.Parry) &&
                b.SkillCooldown > 0, $"{action} interrupts {b.Hero.SkillName}, afterHit={afterHit}");
            for (int i = 0; i < 21; i++) b.Tick(step, default);
            Check(b.Enemies.All(e => e.MaxHealth - e.Health == (afterHit ? b.Hero.Skill.Damage : 0)),
                "cancellation must preserve exactly the hits already resolved");
        }
        b.Reset(42);
        b.Tick(step, new(Vector2.Zero, BattleAction.Parry));
        for (int i = 0; i < 30; i++) b.Tick(step, default);
        b.Tick(step, new(Vector2.Zero, BattleAction.Skill));
        b.Tick(step, new(Vector2.Zero, BattleAction.Parry));
        Check(b.Hero.Phase == BattlePhase.Skill, "unavailable parry must not interrupt");
    }

    private static void CheckInwardDodge(Pal5Battle b)
    {
        const float step = 1f / 60;
        foreach (int seed in new[] { 42, 11, 18 })
        {
            b.Reset(seed);
            for (int i = 0; i < 300 && b.Threat == null; i++) b.Tick(step, default);
            var enemy = b.Threat ?? throw new InvalidDataException("Missing summit telegraph");
            float reach = enemy.Radius + enemy.ActiveAttack!.Reach;
            for (int i = 0; i < 90 && enemy.Windup && enemy.Warning < .70f; i++) b.Tick(step, new(-Vector2.UnitY));
            Check(enemy.DefenseWindow && Vector2.Distance(b.Hero.Point, enemy.Point) > reach, "roll starts outside");
            b.Tick(step, new(Vector2.UnitY, BattleAction.Dodge));
            for (int i = 0; i < 60 && enemy.Windup; i++) b.Tick(step, default);
            Check(Vector2.Distance(b.Hero.Point, enemy.Point) < reach && b.Feedback == BattleEvent.Evaded &&
                b.Hero.Health == b.Hero.MaxHealth && b.CanPursue, $"inward dodge {enemy.Phase}");
        }
        b.Reset();
    }

    private static void CheckBlockedApproach(Pal5StoryController story)
    {
        // Reproduce two armored enemies wedged in a choke point in Kuangfeng.
        story.Restore(story.Data.StorySnapshots[4].Snapshot!);
        story.Context.PlayerSetMainPlayer(2);
        Check(story.Practice(144), "group pursuit");
        var b = story.Battle!;
        b.Reset(5);
        var axis = Vector2.Transform(-Vector2.UnitY, Matrix3x2.CreateRotation(10 * MathF.PI / 8));
        for (int i = 0; i < 270; i++)
            b.Tick(1f / 60, new(axis, i % 50 == 0 ? BattleAction.Dodge : BattleAction.None));
        var lead = b.Hero;
        int before = lead.Health;
        BattleFighter? warning = null;
        for (int i = 0; i < 300 && lead.Health == before; ++i)
        {
            b.Tick(1f / 60, new(Vector2.Zero, b.SkillCooldown <= 0 ? BattleAction.Skill : BattleAction.None));
            if (warning is { Windup: true }) Check(b.Threat == warning, "no handoff mid-telegraph");
            warning = b.Threat;
        }
        Check(!b.Escaped && lead.Health < before, "a blocked approach must not prevent the other enemy attacking");
        Check(story.LeaveBattle(), "leave group practice");
    }

    private static void CheckVictoryRecovery(Pal5StoryController story)
    {
        Check(story.Practice(2), "spin finisher");
        var b = story.Battle!;
        b.Reset(42);
        for (int i = 0; i < 1200 && !b.Over; i++)
        {
            var action = b.Threat is { DefenseWindow: true } e
                ? e.Phase == BattlePhase.Yellow ? BattleAction.Dodge : BattleAction.Parry
                : b.SkillCooldown <= 0 ? BattleAction.Skill : BattleAction.None;
            story.UpdateBattle(1f / 60, new(Vector2.Zero, action));
        }
        Check(b.Won && b.Hero.Phase == BattlePhase.Skill, "finish on impact");
        var position = b.Hero.Pose.Position;
        float time = b.Hero.Time, animation = b.Hero.Pose.AnimationTime;
        int revision = b.Revision;
        story.UpdateBattle(.2f, new(Vector2.UnitX, BattleAction.Dodge));
        Check(b.Hero.Time > time && b.Hero.Pose.AnimationTime > animation, "victory advances animation and effect clock");
        for (int i = 0; i < 5; i++) story.UpdateBattle(.1f, new(Vector2.UnitY, BattleAction.Attack));
        Check(b.Hero.Free && b.Hero.Pose.Position == position && b.Revision == revision &&
            b.Feedback == BattleEvent.Won && b.Remaining == 0, "recovery to idle without movement or another hit");
        for (int i = 0; i < 4; i++) story.UpdateBattle(.1f, default);
        Check(story.Battle == null && story.CanControl, "victory releases control");
    }

    private static void CheckLeash(Pal5StoryController story)
    {
        // Unlike the rescue, this encounter has no win or loss continuation.
        story.Context.FlagSet(5335, 1);
        Check(story.Director.StartScript(9035, [71]), "start field encounter");
        for (int i = 0; i < 1200 && !story.Director.Finished && story.Battle == null; i++)
        {
            story.Context.CloseDialog();
            story.Director.Update(1f / 30);
        }
        Check(story.Battle is { Team.Id: 144, CanEscape: true }, "field retreat allowed");
        var b = story.Battle!;
        b.Reset(5);
        for (int i = 0; i < 370 && !b.Over && b.DistanceFromStart < 400; i++)
            story.UpdateBattle(1f / 60, new(-Vector2.UnitY));
        Check(b.Enemies.Any(e => Vector2.Distance(e.Point, b.Hero.Point) < Pal5Battle.EscapeDistance) &&
            b.DistanceFromStart > Pal5Battle.ChaseRadius, "inside the former safe band");
        for (int i = 0; i < 120 && story.Battle != null; i++)
            story.UpdateBattle(1f / 60, new(Vector2.Zero, BattleAction.Skill));
        var exit = story.Context.Players[story.Context.MainPlayerId].Position;
        Check(b.Escaped && !b.Won && b.Enemies.All(e => e.Health == e.MaxHealth) &&
            story.CanControl && story.CanSave && new Vector2(exit.X, exit.Z) == b.Hero.Point,
            "cannot stay outside chase range and farm hits");
    }

    private static bool FightToEnd(Pal5StoryController story)
    {
        bool secondPhase = false;
        for (int i = 0; i < 4200 && story.Battle is { } b && !b.Defeated; i++)
        {
            secondPhase |= b.Target.Enraged;
            var act = b.Threat is { DefenseWindow: true } e
                ? e.Phase == BattlePhase.Yellow ? BattleAction.Dodge : BattleAction.Parry
                : b.SkillCooldown <= 0 ? BattleAction.Skill : BattleAction.Attack;
            story.UpdateBattle(1f / 30, new(Vector2.UnitY, act));
        }
        return secondPhase;
    }

    private static float Retreat(Pal5StoryController story)
    {
        var battle = story.Battle!;
        battle.Reset(5);
        float farthest = 0;
        for (int i = 0; i < 90 && story.Battle != null; i++)
        {
            story.UpdateBattle(.1f, new(-Vector2.UnitY, i % 7 == 0 ? BattleAction.Dodge : BattleAction.None));
            farthest = Math.Max(farthest, battle.DistanceFromStart);
        }
        return farthest;
    }
}
