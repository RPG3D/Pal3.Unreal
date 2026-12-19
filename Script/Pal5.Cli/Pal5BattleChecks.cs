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

    public static int Run(Pal5GameData data)
    {
        static void Check(bool ok, string detail)
        {
            if (!ok) throw new InvalidDataException("Battle: " + detail);
        }
        using var story = new Pal5StoryController(data, new NoWrites()) { InteractiveBattles = true };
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
            foreach (int fps in new[] { 30, 60, 90 })
                foreach (var defence in new[] { BattleAction.Parry, BattleAction.Dodge })
                {
                    b.Reset(seed: 42);
                    var rolls = new Random(42);
                    int hits = 0, yellows = 0, reds = 0;
                    bool queued = false;
                    for (int i = 0; i < fps * 50 && hits < 12; i++)
                    {
                        var threat = b.Threat;
                        var phase = threat?.Phase;
                        bool fire = !queued && threat != null && threat.Impact - threat.Time <= .14f;
                        if (fire) queued = true;
                        int before = b.Hero.Health;
                        b.Tick(1f / fps, new(Vector2.Zero, fire ? defence : BattleAction.None));
                        if (threat != null && b.Threat == null)
                        {
                            int roll = rolls.Next(100);
                            var expectedPhase = roll < 15 ? BattlePhase.Yellow : roll < 50 ? BattlePhase.Red : BattlePhase.White;
                            Check(phase == expectedPhase, $"{fps} Hz roll {roll} at hit {hits + 1}: {phase}");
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
                    Check(hits == 12 && yellows > 0 && reds > 0 && yellows + reds < hits,
                        $"telegraphs at {fps} Hz: {hits} attacks, {yellows} yellow, {reds} red");
                }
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
            story.Restore(data.StorySnapshots[4].Snapshot!);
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
            foreach (var (point, script, team, next, gateFps) in new[] {
                (0, 7002u, 501, 7003u, 0), (2, 7007u, 502, 7008u, 0),
                (2, 7007u, 502, 7008u, 60), (2, 7007u, 502, 7008u, 10) })
            {
                story.Restore(data.StorySnapshots[point].Snapshot!);
                var director = story.Director;
                story.Context.MovieRequested += _ => story.Context.EndMovie();
                if (gateFps > 0)
                {
                    story.Context.PlayerSetPos(2763, 2569);
                    Check(story.Move(Vector2.Zero, 1f / 30) == script, "summit map event");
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
                for (int i = 0; i < 600 && !b.Over; i++) story.UpdateBattle(.1f, default);
                Check(b.Hero.Dead && director.AwaitingBattle && !director.ExecutedScripts.Contains(next), $"defeat {team}");
                if (team == 502) Check(!story.LeaveBattle(), "no implicit victory on defeat");
                b.Reset(seed: team);
                Check(b.Hero.Pose.Position == heroStart && b.Target.Pose.Position == enemyStart &&
                    party.Position == partyStart, "retry preserves the arena and Lua party");
                for (int i = 0; i < 2400 && story.Battle != null; i++)
                {
                    var act = b.Threat is { } e && e.Impact - e.Time < .16f
                        ? e.Phase == BattlePhase.Yellow ? BattleAction.Dodge : BattleAction.Parry
                        : b.SkillCooldown <= 0 ? BattleAction.Skill : BattleAction.Attack;
                    story.UpdateBattle(1f / 30, new(Vector2.UnitY, act));
                }
                Check(b.Won && story.Battle == null && !director.AwaitingBattle && director.ExecutedScripts.Contains(next),
                    $"win {team} hp={b.Hero.Health}, left={b.Remaining}, hero={b.Hero.Pose.Position}, target={b.Target.Pose.Position}");
                director.RunToCompletion();
                Check(story.CanControl && story.Context.StoryProgress == (team == 501 ? 6 : 9), $"control after {team}");
            }
        }
        Console.WriteLine("Combat OK " + data.Profile.GameId);
        return 0;
    }
}
