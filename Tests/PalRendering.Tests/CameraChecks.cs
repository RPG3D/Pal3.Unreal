using System.Numerics;
using Pal.Rendering;
using Pal3.Core;
using Pal3.Core.Command;
using Pal3.Core.Command.SceCommands;
using Pal3.Core.Contract.Enums;
using Pal3.Core.DataReader.Gdb;
using Pal3.Core.DataReader.Sce;
using Pal3.Core.DataReader.Scn;
using Pal3.Game.Command.Extensions;
using Pal3.Game.Script;
using Pal3.Rendering;
using Pal3.Runtime;
using Pal4.Rendering;
using Pal5.Core.Game;
using Pal5.Rendering;

internal static class CameraChecks
{
    private sealed class Host : IPal3ScriptHost
    {
        public bool IsSceneLoading => false;
        public void OnUnhandledCommand(ICommand command) { }
        public bool TryWaitForSceneLoad(Action ready, Action<Exception> failed) => false;
        public void ReportScriptError(string message) => throw new InvalidOperationException(message);
    }

    private static bool Near(float a, float b) => MathF.Abs(a - b) < .001f;

    public static void Run(Action<bool, string> check)
    {
        foreach (float aspect in new[] { .5625f, 1, 4f / 3, CameraFrame.Wide, 21f / 9 })
        {
            foreach (var target in new[] { Vector3.Zero, Vector3.UnitY, -Vector3.UnitY, new Vector3(2, -3, 4) })
            {
                var f = new CameraFrame(Vector3.Zero, target, CameraFrame.ToVertical(70, aspect), 24);
                check(Near(f.HorizontalFov(aspect), 70) && Near(f.Forward.Length(), 1) &&
                    Vector3.Distance(Vector3.Cross(f.Right, f.Forward), f.Up) < .0001f, "camera basis and aspect");
                check(f.TryProject(f.Forward, aspect, out var p) && Near(p.X, .5f) && Near(p.Y, .5f) &&
                    f.TryProject(f.Forward + f.Up + f.Right, aspect, out p) && p.X > .5f && p.Y < .5f &&
                    !f.TryProject(-f.Forward, aspect, out _), "canonical viewport axes and clipping");
            }
            float h = new CameraFrame(default, Vector3.UnitZ, Pal5CameraRig.BattleVerticalFov(aspect)).HorizontalFov(aspect);
            check(h >= 71.999f && h <= 98.001f, "PAL5 battle horizontal field bounds");
        }
        check(CameraFrame.Aspect(0, 0) == CameraFrame.Wide, "uninitialized viewport fallback");

        var session = new Pal3Session(Pal3Profile.Original);
        var empty = new SceFile([], [], 936);
        using var story = session.StartStory(new Host(), empty, empty, new Dictionary<int, GameItemInfo>());
        CameraFrame frame = default;
        bool lens = false;
        using var rig = new Pal3CameraRig(session, story, _ => null, _ => null,
            (f, lensOnly) => (frame, lens) = (f, lensOnly));
        var scene = new ScenePreLoadingNotification(new ScnSceneInfo { SceneType = SceneType.OutDoor });
        rig.Execute(scene);
        check(rig.CanRotateByUser && Near(frame.HorizontalFov(4f / 3), 26) && Near(frame.Eye.Length(), 46),
            "PAL3 outdoor preset");
        foreach (var profile in new[] { Pal3Profile.Original, Pal3Profile.SideStory })
        {
            var room = new Pal3TitleScene(profile);
            void Dispatch(ICommand c)
            {
                if (c is CameraSetFieldOfViewCommand or CameraFollowPlayerCommand or CameraSetTransformCommand)
                    story.Execute(c);
            }
            room.Begin(Dispatch);
            rig.Execute(new ScenePreLoadingNotification(new ScnSceneInfo { SceneType = SceneType.InDoor }));
            room.RoomReady(Dispatch);
            check(frame.VerticalFov == (profile.IsPal3A ? 16 : 14), "PAL3 title lens applied after room preload");
        }
        story.Execute(new CameraSetFieldOfViewCommand(32));
        check(lens && frame.VerticalFov == 32, "PAL3 FOV dispatch");
        story.Execute(new CameraFollowPlayerCommand(0));
        story.Execute(new CameraSetTransformCommand(0, 0, 100, 20, 40, 60));
        var start = frame;
        story.Execute(new CameraRotateCommand(90, 0, .5f, 0, 0));
        rig.Update(.5f);
        rig.Update(.5f);
        check(!lens && frame.Eye == start.Eye && Near(Vector3.Dot(frame.Forward, start.Forward), 0),
            "PAL3 fixed-eye turn independent of focus");
        var end = frame;
        story.Execute(new CameraFollowPlayerCommand(1));
        rig.Update(.1f);
        check(Near(Vector3.Dot(frame.Forward, end.Forward), 1), "PAL3 turn survives follow resume");
        rig.Execute(new CameraSetInitialStateOnNextSceneLoadCommand(0, 0, 27, 0));
        rig.Execute(scene);
        rig.Update(.1f);
        rig.AddOrbitYawDegrees(90);
        check(Near(MathF.Abs(frame.Roll), 27), "PAL3 saved roll survives follow and orbit");
        rig.Dispose();
        story.Execute(new CameraSetFieldOfViewCommand(17));
        check(frame.VerticalFov != 17, "PAL3 command receiver detached");

        var four = new Pal4CameraRig();
        var wide = four.Desired(default, 0, false, true);
        check(wide.Eye == new Vector3(0, 205, -350) && wide.Target.Y == 54 &&
            four.Desired(default, 0, false, false).Eye.Z == -190 &&
            four.Desired(default, 0, true, true).Eye.Z == -110, "PAL4 presets");
        four.Orbit(0, 1, 30, .5f);
        check(Near(four.Movement(0, 0, 1).X, 1) && Near(four.Movement(0, 1, 1).Length(), 1),
            "PAL4 movement follows orbit");
        for (int i = 0; i < 20; i++) four.StepZoom(true);
        check(four.Zoom == .55f, "PAL4 lower zoom bound");
        for (int i = 0; i < 20; i++) four.StepZoom(false);
        check(four.Zoom == 1.8f, "PAL4 upper zoom bound");
        four.Follow(wide, wide.Eye, false, 0);
        four.Follow(wide, wide.Target, false, .1f);
        float retracted = four.Distance;
        four.Follow(wide, wide.Eye, false, .1f);
        check(retracted < 381 && Near(four.Distance, retracted), "PAL4 collision release hold");
        four.Reset();
        check(!four.HasOrbit && four.Zoom == 1 && four.Distance < 0 &&
            Near(Pal4CameraRig.VerticalFov(.5f), 45) && Near(Pal4CameraRig.VerticalFov(4f / 3),
                CameraFrame.ToVertical(45, 4f / 3)), "PAL4 reset and aspect");

        var arm = new Pal5FollowCamera();
        var trunk = new Pal5StaticSection
        {
            Positions = [Vector3.Zero, Vector3.UnitX, Vector3.UnitY],
            Triangles = [0, 1, 2, 0, 1, 99, 1]
        };
        arm.AddPlant(1, [trunk], Matrix4x4.Identity);
        arm.AddPlant(1, [trunk], Matrix4x4.CreateTranslation(5, 0, 0));
        arm.AddPlant(1, [trunk], Matrix4x4.CreateScale(0));
        arm.AddCanopy(Vector3.UnitY, 2);
        arm.AddCanopy(Vector3.UnitX, float.NaN);
        arm.BuildIndex();
        check(arm.PlantCount == 2 && arm.CanopyCount == 1, "PAL5 plant placements and canopy validation");
        arm.Clear();
        arm.AddPlant(1, [], Matrix4x4.Identity);
        check(arm.PlantCount == 0 && arm.CanopyCount == 0, "PAL5 map change drops the plant cache");

        var title = Pal5TitleCamera.Parse("""{"eye":[1,2,3],"forward":[0,0,1],"right":[0,-1,0],"fovX":67}""");
        check(Near(title.Frame.Roll, 90) && Near(title.Frame.HorizontalFov(CameraFrame.Wide), 67) &&
            title.Near == 1 && Pal5CameraRig.Shake(0, 3) == new Vector3(0, 3, 0), "PAL5 authored roll, lens and shake");
        check(Pal5TitleCamera.TryOverride("1,2,3,4,5,6", out _, out _) &&
            !Pal5TitleCamera.TryOverride("1,2,3,1,2,3", out _, out _) &&
            !Pal5TitleCamera.TryOverride("NaN,0,0,1,2,3", out _, out _), "PAL5 title override validation");
    }
}
