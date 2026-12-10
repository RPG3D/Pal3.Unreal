namespace Pal4.Core.Game;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Text.Json;

/// <summary>Server-side domain commands. The host invokes commands and TickMovement
/// on its game thread. No transport, filesystem, rendering or scenario script.</summary>
public sealed class Pal4AutomationController(Pal4GameSession game)
{
    private readonly Queue<Vector2> _goals=new();
    private string? _operationId, _error;
    private string _operationStatus="none", _expectedFunction="";
    private int _frames, _budget;
    private float _speed;
    public bool IsMoving => _operationStatus=="running";

    public object Execute(string command, JsonElement args)
    {
        if(command=="status") return Snapshot();
        if(command=="inspect") return new
        {
            state=Snapshot(),
            objects=game.Population.Objects.Select(o=>new {name=o.Name,kind=o.Kind.ToString(),function=o.ExamineFunction,
                position=Position(game.TryGetFloatingPlatformPose(o.Name,out var pose)?pose.Position:o.Position),
                visible=game.IsObjectVisible(o.Name),o.InitiallyResearchable,o.InteractionDistance,o.PickupPropertyId,o.PickupEquipmentId}),
            npcs=game.Population.Npcs.Select(n=>
            {
                bool found=game.TryGetNpcPose(n.Name,out var pose);
                return new {name=n.Name,function=n.TalkFunction,position=found?Position(pose.Position):null,visible=found&&pose.Visible};
            }),
            triggers=game.Scene==null||game.Block==null?null:(game.SceneData?.GetTriggers(game.Scene,game.DataBlock??game.Block)??game.SceneData?.GetTriggers(game.Scene,game.Block))?.Where(e=>e.Function.Function.Length>0).Select(e=>
                new {name=e.Name,function=e.Function.Function,position=e.Vertices.Count==0?null:new[]{e.Vertices.Average(v=>v.Center.X),e.Vertices.Average(v=>v.Center.Y),e.Vertices.Average(v=>v.Center.Z)},vertices=e.Vertices.Select(v=>new[]{v.Center.X,v.Center.Y,v.Center.Z})}),
        };
        if(command=="script-events")return game.DebugProgressFunctions(args.TryGetProperty("progress",out var value)?value.GetUInt32():game.GetSharedGlobal(0));
        if(command=="cancel") { if(IsMoving) Finish("cancelled","Cancelled by client");return Snapshot(); }
        if(command=="checkpoints") return args.TryGetProperty("includeUnavailable",out var all)&&all.GetBoolean()?Pal4StoryPoints.Candidates:Pal4StoryPoints.All;
        if(command=="snapshot")
        {
            Require(game.CanWalk&&!game.IsDialogVisible&&!IsMoving,"A checkpoint snapshot requires player control");
            return game.CaptureSaveSnapshot();
        }
        if(command=="describe")
        {
            uint progress=args.GetProperty("progress").GetUInt32();
            var story=Pal4StoryProgress.Resolve(progress);
            return new{chapter=story.Chapter,title=story.Title,area=Pal4AreaNames.Resolve(Text(args,"scene"),Text(args,"block"),progress)};
        }
        if(command=="locate")
        {
            string scene=args.GetProperty("scene").GetString()!;
            return game.SceneData?.FindFloorCandidates(scene,ReadPosition(args.GetProperty("position")))
                ?? throw new InvalidOperationException("No scene data");
        }
        Require(!IsMoving,"Movement operation is still running");
        switch(command)
        {
            case "walk": case "walk-trigger":
                Require(game.CanWalk,"Player is not controllable");
                var goals=args.TryGetProperty("points",out var points)?points.EnumerateArray().Select(p=>
                {float[] v=p.EnumerateArray().Select(n=>n.GetSingle()).ToArray();Require(v.Length==2&&v.All(float.IsFinite),"Invalid waypoint");return new Vector2(v[0],v[1]);}).ToList():new List<Vector2>();
                _expectedFunction=Text(args,"expectFunction");
                if(command=="walk-trigger")
                {
                    string name=args.GetProperty("trigger").GetString()!;
                    var ev=game.SceneData?.FindTrigger(game.Scene!,game.DataBlock??game.Block!,name)
                        ??game.SceneData?.FindTrigger(game.Scene!,game.Block!,name);
                    Require(ev!=null&&ev.Vertices.Count>0&&ev.Function.Function.Length>0,"Missing/empty trigger: "+name);
                    // Vertical event faces can lean: their overall centroid is
                    // not on the face at character height. Slice corresponding
                    // lower/upper edges at the actual foot-probe height.
                    int half=ev!.Vertices.Count/2;
                    var lower=ev.Vertices.Take(half).Select(v=>new Vector3(v.Center.X,v.Center.Y,v.Center.Z)).ToArray();
                    Vector3 center=new(lower.Average(v=>v.X),lower.Average(v=>v.Y),lower.Average(v=>v.Z));
                    float height=(game.DebugSampleFloor(center,200,out float floor)?floor:center.Y)+Pal4GameSession.TriggerProbeHeight;
                    var target=Vector2.Zero;
                    for(int i=0;i<half;i++)
                    {
                        var edge=ev.Vertices[i+half].Center;
                        Vector3 top=new(edge.X,edge.Y,edge.Z);
                        float dy=top.Y-lower[i].Y;
                        float amount=Math.Abs(dy)<.001f?0:Math.Clamp((height-lower[i].Y)/dy,0,1);
                        Vector3 p=Vector3.Lerp(lower[i],top,amount);target+=new Vector2(p.X,p.Z)/half;
                    }
                    Vector2 previous=goals.Count>0?goals[^1]:new(game.PlayerPosition.X,game.PlayerPosition.Z);
                    Vector2 direction=target-previous;
                    if(direction.LengthSquared()>0) target+=Vector2.Normalize(direction)*20;
                    goals.Add(target);_expectedFunction=ev.Function.Function;
                }
                Require(goals.Count is >0 and <=4096,"Walk needs 1..4096 waypoints");
                _speed=args.TryGetProperty("speed",out var speed)?speed.GetSingle():150;
                _budget=args.TryGetProperty("maxFrames",out var budget)?budget.GetInt32():12000;
                Require(float.IsFinite(_speed)&&_speed>0&&_speed<=600&&_budget>0&&_budget<=600000,"Invalid movement budget/speed");
                _goals.Clear();foreach(var p in goals)_goals.Enqueue(p);
                _operationId=Guid.NewGuid().ToString("N");_operationStatus="running";_frames=0;_error=null;
                break;
            case "teleport":
                Require(game.CanWalk,"Teleport requires player control");
                Require(Text(args,"reason").Length>0,"Teleport requires an explicit reason");
                var destination=ReadPosition(args.GetProperty("position"));
                float? facing=args.TryGetProperty("angle",out var angle)?angle.GetSingle():null;
                Require(!facing.HasValue||float.IsFinite(facing.Value),"Invalid angle");
                if(!args.TryGetProperty("snapToFloor",out var snap)||snap.GetBoolean())
                {Require(game.DebugSampleFloor(destination,200,out float floor),"No walkable floor below destination");destination.Y=floor;}
                game.DebugSetPlayerPosition(destination);
                if(facing is float a)game.DebugSetPlayerAngle(a);
                break;
            case "interact":
                string? interactionTarget=game.GetInteractionTarget()?.Name??game.GetNpcInteractionTarget()?.Name;
                Require(!args.TryGetProperty("target",out var expected)||interactionTarget==expected.GetString(),"Unexpected/missing interaction target: "+interactionTarget);
                Require(game.TryInteract(),"Interaction refused");break;
            case "earth-pearl":
                Require(game.TryUseEarthPearl(),"Earth pearl unavailable in this state/scene");break;
            case "touch":
                Require(game.TryTouchObject(Text(args,"target")),"No touchable object in contact range");break;
            case "machine-script":
                Require(Text(args,"reason").Length>0,"Machine fast-forward requires a reason");
                Require(game.TryRunMachineScript(Text(args,"target"),args.GetProperty("scriptIndex").GetInt32()),"Configured machine script unavailable");break;
            case "travel":
                Require(Text(args,"reason").Length>0,"World-map shortcut requires a reason");
                string destinationName = Text(args,"destination");
                bool travelling = game.WorldMapOpen
                    ? game.SelectWorldMapDestination(destinationName)
                    : game.TryTravelByWorldMap(destinationName);
                Require(travelling,"Authored world-map destination unavailable");break;
            case "fire":
                Require(Text(args,"reason").Length>0,"Explicit trigger activation requires a reason");
                Require(game.CanWalk&&game.FireTrigger(args.GetProperty("trigger").GetString()!),"Trigger refused");break;
            case "choose":
                Require(game.Prompts.Current is{} prompt&&prompt.Id==args.GetProperty("id").GetInt64()&&game.Prompts.Choose(prompt.Id,args.GetProperty("index").GetInt32()),"Invalid/stale choice");break;
            case "advance":
                Require(game.IsDialogVisible||game.IsPoetryVisible,"No dialog/poem to advance");game.AdvanceDialog();break;
            case "jump":
                Require(game.TryJump(args.TryGetProperty("charge",out var charge)?charge.GetSingle():1),"No valid jump");break;
            case "item-count":return new{count=game.GetItemCount(args.GetProperty("id").GetInt32())};
            case "auto":game.AutoDialogueEnabled=args.GetProperty("enabled").GetBoolean();break;
            default:throw new ArgumentException("Unknown automation command: "+command);
        }
        return Snapshot();
    }

    public bool TickMovement(float delta)
    {
        if(!IsMoving)return false;
        if(game.FaultCount>0||game.AbortCount>0){Finish("failed","VM fault/abort");return false;}
        if(!game.CanWalk){Finish("failed","Player control was interrupted");return false;}
        while(_goals.Count>0)
        {
            Vector2 offset=_goals.Peek()-new Vector2(game.PlayerPosition.X,game.PlayerPosition.Z);
            float distance=offset.Length();
            if(distance<.1f){_goals.Dequeue();continue;}
            if(++_frames>_budget){Finish("failed","Walk frame budget exceeded");return false;}
            if(!game.TryWalkPlayer(offset*(Math.Min(_speed*delta,distance)/distance),out string? eventFunction))
            {Finish("failed","Walk blocked");return false;}
            if(eventFunction!=null||game.Vm.IsRunning)
            {
                string actual=eventFunction??game.Vm.CurrentFunctionName;
                bool expected=_expectedFunction.Length>0&&actual==_expectedFunction;
                Finish(expected?"completed":"failed",expected?null:"Unexpected event: "+actual);
            }
            return true;
        }
        Finish(_expectedFunction.Length==0?"completed":"failed",_expectedFunction.Length==0?null:"Expected event not entered");
        return false;
    }

    private void Finish(string status,string? error){_operationStatus=status;_error=error;_goals.Clear();}

    public object Snapshot(bool worldLoading=false) => new
    {
        scene=game.Scene,block=game.Block,dataBlock=game.DataBlock,progress=game.GetSharedGlobal(0),night=game.IsNight,
        canWalk=game.CanWalk,position=Position(game.PlayerPosition),angle=game.PlayerAngle,tick=game.Ticks,
        function=game.ActiveScriptFunction,running=game.Vm.IsRunning||game.IsEventScriptRunning,eventRunning=game.IsEventScriptRunning,parallelRunning=game.IsParallelScriptRunning,dialogs=game.DialogCount,
        dialog=game.IsDialogVisible?game.LastDialogText:null,movie=game.PendingMovie,poetry=game.IsPoetryVisible,
        prompt=game.Prompts.Current==null?null:new{id=game.Prompts.Current.Id,kind=game.Prompts.Current.Kind.ToString(),text=game.Prompts.Current.Text,choices=game.Prompts.Current.Choices},
        interaction=game.GetInteractionTarget()?.Name??game.GetNpcInteractionTarget()?.Name,faults=game.FaultCount,aborts=game.AbortCount,stubCalls=game.StubbedHostCalls,
        worldLoading,worldMapOpen=game.WorldMapOpen,operation=new{id=_operationId,status=_operationStatus,error=_error,frames=_frames},
    };
    public static Vector3 ReadPosition(JsonElement value)
    {float[] v=value.EnumerateArray().Select(n=>n.GetSingle()).ToArray();Require(v.Length==3&&v.All(float.IsFinite),"Invalid position");return new(v[0],v[1],v[2]);}
    private static float[] Position(Vector3 v)=>[v.X,v.Y,v.Z];
    private static string Text(JsonElement args,string name)=>args.TryGetProperty(name,out var v)?v.GetString()??"":"";
    private static void Require(bool ok,string message){if(!ok)throw new InvalidOperationException(message);}
}
