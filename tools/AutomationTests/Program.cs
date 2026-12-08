using System.Text.Json;
using GameHost.Contracts;
using Pal4.Core.Game;
using System.Numerics;

int checks=0;
void Check(bool value,string name){if(!value)throw new Exception(name);checks++;Console.WriteLine("PASS "+name);}
var files=new Dictionary<string,string>();int executions=0;bool failWrite=false,failDelete=false;
string Read(string path)=>files.TryGetValue(path,out string? value)?value:throw new FileNotFoundException(path);
void Write(string path,string json){if(failWrite&&path.EndsWith(".response.json")){failWrite=false;throw new IOException("injected");}files[path]=json;}
void Delete(string path){if(failDelete)throw new IOException("cannot claim");if(!files.Remove(path))throw new FileNotFoundException(path);}
FileCommandServer Create()=>new("test",_=>{},p=>files.Keys.Where(f=>Path.GetDirectoryName(f)==p).Select(Path.GetFileName).ToArray()!,Read,Delete,Write,new{simulatedClock=true});
object Execute(FileCommandRequest request)=>++executions;
using var server=Create();
string Request(bool expired=false)=>JsonSerializer.Serialize(new{command="increment",argument="",deadlineUtc=DateTimeOffset.UtcNow.AddSeconds(expired?-1:30)});
string PathFor(FileCommandServer owner,string id,string kind)=>Path.Combine("test",owner.SessionId,id+"."+kind+".json");
string Send(FileCommandServer owner,string payload){string id=Guid.NewGuid().ToString("N");files[PathFor(owner,id,"request")]=payload;return id;}
string first=Send(server,Request());server.Poll(Execute);
Check(executions==1&&JsonDocument.Parse(files[PathFor(server,first,"response")]).RootElement.GetProperty("result").GetInt32()==1&&!files.ContainsKey(PathFor(server,first,"request")),"PAL3 wire response is correlated by GUID file and the request is claimed");
server.Poll(Execute);Check(executions==1,"A claimed file never repeats gameplay");
string expired=Send(server,Request(expired:true));server.Poll(Execute);
Check(executions==1&&!JsonDocument.Parse(files[PathFor(server,expired,"response")]).RootElement.GetProperty("ok").GetBoolean(),"Expired requests never execute");
string broken=Send(server,"{}");server.Poll(Execute);
Check(executions==1&&!JsonDocument.Parse(files[PathFor(server,broken,"response")]).RootElement.GetProperty("ok").GetBoolean(),"Malformed payload returns a failed response without escaping Poll");
files[Path.Combine("test",server.SessionId,"bad.request.json")]="{}";
Send(server,Request());server.Poll(Execute);Check(executions==2,"An invalid filename cannot block a valid GUID request");
string unwritten=Send(server,Request());failWrite=true;server.Poll(Execute);server.Poll(Execute);
Check(executions==3&&!files.ContainsKey(PathFor(server,unwritten,"request"))&&!files.ContainsKey(PathFor(server,unwritten,"response")),"Response failure leaves an indeterminate result, never another execution");
string unclaimed=Send(server,Request());failDelete=true;server.Poll(Execute);
Check(executions==3&&files.ContainsKey(PathFor(server,unclaimed,"request")),"Failure to claim cannot execute gameplay");
failDelete=false;server.Poll(Execute);Check(executions==4,"A request executes once after a failed claim recovers");
using(var newer=Create())
{
    Send(server,Request());newer.Poll(Execute);Check(executions==4,"Each server polls only its own session directory");
    server.Dispose();Check(!files.ContainsKey(Path.Combine("test",newer.SessionId,"stopped.json")),"Stopping an old server cannot stop a newer session");
}

Check(Pal4StoryPoints.All.Count == 77 && Pal4StoryPoints.All.All(p =>
    p.Source.StartsWith("original-save:", StringComparison.Ordinal) && p.Snapshot == null && p.Id.StartsWith("save-", StringComparison.Ordinal)),
    "The menu lists only the 77 scanned ordinary saves, without manual/continuous checkpoints");

string? data=Environment.GetEnvironmentVariable("PAL4_DATA_PATH");
if(!string.IsNullOrEmpty(data)&&File.Exists(Path.Combine(data,"script.cpk")))
{
    using var library=new Pal4ScriptLibrary(Path.Combine(data,"script.cpk"));
    using var scenes=new Pal4SceneData(Path.Combine(data,"scenedata.cpk"));
    var game=new Pal4GameSession(library){SceneData=scenes};
    var point=new Pal4StoryPoint("synthetic","post-init spawn","M01","1",10300,X:-452,Y:40,Z:2484,RestorePositionAfterInit:true);
    Check(game.StartAtStoryPoint(point),"Checkpoint starts");game.RunUntilIdle(20000);
    Check(game.CanWalk&&Vector3.Distance(game.PlayerPosition,new(-452,40,2484))<.001f,"Post-init placement survives scripted positioning");
    var saved=game.CaptureSaveSnapshot();
    var seeded=new Pal4GameSession(library){SceneData=scenes};
    var restore=new Pal4StoryPoint("snapshot","full state",saved.Scene,saved.Block,saved.Globals[0],Snapshot:saved);
    Check(seeded.StartAtStoryPoint(restore),"A recorded state starts without editing its progress");seeded.RunUntilIdle(20000);
    Check(Vector3.Distance(seeded.PlayerPosition,saved.Position)<.001f&&seeded.GetSharedGlobal(0)==saved.Globals[0],"Recorded checkpoint state is restored after init");
    uint progress=seeded.GetSharedGlobal(0);string? scene=seeded.Scene;
    Check(!seeded.StartAtStoryPoint(restore with{Snapshot=saved with{Position=new(float.NaN,0,0)}})&&seeded.Scene==scene&&seeded.GetSharedGlobal(0)==progress,"Invalid snapshot rejected before mutating the live session");
    Check(!seeded.StartAtStoryPoint(point with{Y=null})&&seeded.Scene==scene,"Incomplete placement rejected before changing scene");
    Check(Pal4StoryPoints.All.Select(p=>p.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count()==Pal4StoryPoints.All.Count,"Catalog IDs are unique");
    foreach(var fixture in new[]{("M02","3",20200u,new Vector3(-390,-638,-1320),"ev_M02_3_1","func1004"),
        ("Q03","Q03X",21901u,new Vector3(-5,0,430),"ev_Q03_Q03X_3","func1047")})
    {
        var walk=new Pal4GameSession(library){SceneData=scenes};
        Check(walk.StartAtStoryPoint(new("probe","event probe",fixture.Item1,fixture.Item2,fixture.Item3)),"Trigger fixture starts: "+fixture.Item5);
        walk.RunUntilIdle(20000);var control=new Pal4AutomationController(walk);
        control.Execute("teleport",JsonSerializer.SerializeToElement(new{position=new[]{fixture.Item4.X,fixture.Item4.Y,fixture.Item4.Z},reason="test setup"}));
        control.Execute("walk-trigger",JsonSerializer.SerializeToElement(new{trigger=fixture.Item5}));
        for(int i=0;i<500&&control.IsMoving;i++){control.TickMovement(1f/60);if(control.IsMoving)walk.Tick(1f/60);}
        var eventState=JsonSerializer.SerializeToElement(control.Snapshot());
        Check(eventState.GetProperty("operation").GetProperty("status").GetString()=="completed" &&
            eventState.GetProperty("eventRunning").GetBoolean() && eventState.GetProperty("function").GetString()==fixture.Item6,
            $"Authored event {fixture.Item6} accepted on the event lane: {fixture.Item5}");
    }

    var interrupted=new Pal4GameSession(library){SceneData=scenes};
    interrupted.StartAtStoryPoint(new("walk","walk","M02","3",20200));interrupted.RunUntilIdle(20000);
    var movement=new Pal4AutomationController(interrupted);
    movement.Execute("teleport",JsonSerializer.SerializeToElement(new{position=new[]{-390,-638,-1320},reason="test setup"}));
    movement.Execute("walk",JsonSerializer.SerializeToElement(new{points=new[]{new[]{-390,-1600}}}));
    for(int i=0;i<300&&movement.IsMoving;i++){movement.TickMovement(1f/60);if(movement.IsMoving)interrupted.Tick(1f/60);}
    var operation=JsonSerializer.SerializeToElement(movement.Snapshot()).GetProperty("operation");
    Check(operation.GetProperty("status").GetString()=="failed"&&operation.GetProperty("error").GetString()!.Contains("Unexpected event")&&interrupted.PlayerPosition.Z>-1500,
        "An undeclared event cannot make unfinished walking pass");

    var mapGame = new Pal4GameSession(library) { SceneData = scenes };
    Check(mapGame.StartAtStoryPoint(new("map", "world map event", "M03", "1", 120100)), "World map fixture starts");
    mapGame.RunUntilIdle(20000);
    Check(mapGame.FireTrigger("ev_M03_1_7"), "Authored exit opens its travel decision");
    for (int i = 0; i < 600 && mapGame.Prompts.Current == null; i++) mapGame.Tick(1f / 60);
    Check(mapGame.Prompts.Current is { } mapPrompt && mapGame.Prompts.Choose(mapPrompt.Id, 1),
        "The original decision selects sword flight");
    for (int i = 0; i < 600 && !mapGame.WorldMapOpen; i++) mapGame.Tick(1f / 60);
    Check(mapGame.WorldMapOpen && mapGame.IsEventScriptRunning, "World map waits on the event lane");
    new Pal4AutomationController(mapGame).Execute("travel",
        JsonSerializer.SerializeToElement(new { destination = "Q06", reason = "test map destination" }));
    for (int i = 0; i < 20000 && (mapGame.Scene != "Q06" || !mapGame.CanWalk); i++) mapGame.Tick(1f / 60);
    Check(mapGame.Scene == "Q06" && mapGame.CanWalk && mapGame.FaultCount == 0 && mapGame.AbortCount == 0,
        "Selecting an unlocked destination resumes the event before travelling");

    var posed=new Pal4GameSession(library){SceneData=scenes};
    posed.StartAtStoryPoint(Pal4StoryPoints.Find("flow-house-before-weapons")!);posed.RunUntilIdle(20000);
    var inspection=JsonSerializer.SerializeToElement(new Pal4AutomationController(posed).Execute("inspect",JsonSerializer.SerializeToElement(new{})));
    var npc=inspection.GetProperty("npcs").EnumerateArray().Single(n=>n.GetProperty("name").GetString()=="MN001");
    posed.TryGetNpcPose("MN001",out var pose);
    Check(npc.GetProperty("position").EnumerateArray().Select(v=>v.GetSingle()).SequenceEqual(new[]{pose.Position.X,pose.Position.Y,pose.Position.Z}),
        "NPC inspection reports the restored live position, not its spawn position");
}
Console.WriteLine($"all {checks} automation checks passed");
