using Pal3.Core.Command.SceCommands;
using Pal3.Core.Contract.Constants;
using Pal3.Core.Contract.Enums;
using Pal3.Core.DataReader.Scn;
using Pal3.Game.Command.Extensions;

namespace Pal3.Runtime;

public enum DoorAction { Script, AnimateThenScript, Unlock, AlreadyOpen }

public sealed partial class Pal3StoryController
{
    public DoorAction DoorBehavior(ScnObjectInfo door)
    {
        if (_session.Profile.IsPal3A && door.Parameters[1] == 1 && door.Parameters[2] == 1)
            return door.SwitchState == 1 ? DoorAction.AlreadyOpen : DoorAction.Unlock;
        return door.Parameters[0] == 0 ? DoorAction.AnimateThenScript : DoorAction.Script;
    }

    // Doors are reusable transitions; only auto triggers spend a use on entry.
    public bool TryEnterTrigger(ScnSceneInfo scene, ref ScnObjectInfo obj) => obj.Type switch
    {
        SceneObjectType.AutoTrigger => TryConsumeUse(scene, ref obj),
        SceneObjectType.Door => DoorBehavior(obj) is DoorAction.Script or DoorAction.AnimateThenScript,
        _ => false
    };

    public void ToggleSwitch(ScnSceneInfo scene, ref ScnObjectInfo obj)
    {
        obj.SwitchState = (byte)(obj.SwitchState == 0 ? 1 : 0);
        Execute(new SceneSaveGlobalObjectSwitchStateCommand(scene.CityName, scene.SceneName, obj.Id, obj.SwitchState));
    }

    public void RunObjectScript(ScnObjectInfo obj)
    {
        if (obj.ScriptId != ScriptConstants.InvalidScriptId) Execute(new ScriptExecuteCommand((int)obj.ScriptId));
    }

    public void BeginInspection(ScnObjectInfo obj)
    {
        Execute(new ActorStopActionAndStandCommand(ActorConstants.PlayerActorVirtualID));
        Execute(new PlayerActorLookAtSceneObjectCommand(obj.Id));
        Execute(new ActorPerformActionCommand(ActorConstants.PlayerActorVirtualID,
            _session.Profile.Actors.ActionToNameMap[ActorActionType.Check], 1));
    }

    // Called at the animation handoff; keep command ordering identical for script listeners.
    public void GrantObjectContents(ScnObjectInfo obj)
    {
        var p = obj.Parameters;
        if (obj.Type == SceneObjectType.Collectable)
        {
            if (p[0] != 0) Execute(new InventoryAddItemCommand(p[0], 1));
            else if (p[1] is not (0 or 1)) Execute(new InventoryAddMoneyCommand(p[1]));
            else if (p[2] != 0) Execute(new InventoryAddMoneyCommand(p[2]));
            return;
        }
        int count = obj.Type switch
        {
            SceneObjectType.Chest => 4,
            SceneObjectType.RareChest => 6,
            _ => throw new ArgumentException("Object has no chest contents", nameof(obj))
        };
        for (int i = 0; i < count; i++)
            if (p[i] != 0) Execute(new InventoryAddItemCommand(p[i], 1));
        if (obj.Type == SceneObjectType.Chest && _session.Profile.IsPal3A && p[5] != 0)
            Execute(new InventoryAddMoneyCommand(p[5]));
    }
}
