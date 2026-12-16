using Pal3.Core;
using Pal3.Core.Command.SceCommands;
using Pal3.Core.Contract.Constants;
using Pal3.Core.Contract.Enums;
using Pal3.Core.DataReader.Cpk;
using Pal3.Core.DataReader.Gdb;
using Pal3.Core.DataReader.Sce;
using Pal3.Core.DataReader.Scn;
using Pal3.Core.DataReader.Txt;
using Pal3.Core.FileSystem;
using Pal3.Game.Command.Extensions;
using Pal3.Runtime;

static class SwitchTest
{
    public static void Run(string root)
    {
        var crc = new Crc32Hash();
        crc.Init();
        var files = new CpkFileSystem(root, crc, 936);
        files.Mount(FileConstants.ScnCpkFileRelativePath, 936);
        files.Mount(FileConstants.BaseDataCpkFileRelativePath, 936);
        var session = new Pal3Session(Pal3Profile.SideStory);
        var empty = new SceFile([], [], 936);
        var tasks = session.Readers.Get<TaskDefinitionFile>().Read(
            files.ReadAllBytes(FileConstants.DataScriptFolderVirtualPath + "task.txt"), 936);
        var host = new Host();
        using var story = session.StartStory(host, empty, empty, new Dictionary<int, GameItemInfo>(), tasks);
        int count = 0;
        foreach (var name in new[] { "3", "4" })
        {
            string path = session.Profile.Files.GetScnFileVirtualPath("m13", name);
            var scene = session.Readers.Get<ScnFile>().Read(files.ReadAllBytes(path), 936);
            var info = scene.SceneInfo;
            story.Execute(new ScenePreLoadingNotification(info));
            foreach (var obj in scene.ObjectInfos.Where(o => o.Type == SceneObjectType.ThreePhaseSwitch))
            {
                var phase = story.GetSwitchPhase(info, obj);
                var first = phase;
                for (int i = 0; i < 4; ++i)
                {
                    var next = story.AdvanceSwitch(obj, phase);
                    if (next.Previous != phase.Current || Math.Abs(next.Current - next.Previous) != 1 ||
                        next.BridgeDirection != -next.RotationSteps(false) ||
                        host.Messages.Last() is not ThreePhaseSwitchStateChangedNotification notice ||
                        notice.ObjectId != obj.Id || notice.CurrentState != next.Current)
                        throw new Exception($"Incorrect phase for {path}/{obj.Id}");
                    story.Execute(new SceneSaveGlobalThreePhaseSwitchStateCommand(info.CityName, info.SceneName,
                        obj.Id, next.Previous, next.Current));
                    var commands = string.Join('\n', story.SaveWorldCommands().Select(session.Commands.Format));
                    story.Execute(new ResetGameStateCommand());
                    foreach (var command in session.Commands.Parse(commands)) story.Execute(command);
                    if (story.GetSwitchPhase(info, obj) != next) throw new Exception("Switch replay failed");
                    phase = next;
                }
                if (phase.Current != first.Current) throw new Exception("Incomplete switch cycle");
                count++;
            }
        }
        if (count == 0) throw new Exception("No switches tested");
        Console.WriteLine($"PASS PAL3A original SCN, {count} switches, four transitions and save replay each");
    }
}
