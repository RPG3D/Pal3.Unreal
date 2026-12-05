using System.Numerics;
using Pal4.Core.Archive;
using Pal4.Core.Formats;

internal static class Pal4GpuBillboardChecks
{
    public static void Run(Action<bool,string> check)
    {
        check(Pal4GpuBillboardTrack.TryCreate(new Pal4EffectObject {Kind=Pal4EffectObjectKind.Particle})==null,
            "The first material path does not silently replace particle simulation");
        string? root=Environment.GetEnvironmentVariable("PAL4_DATA_PATH");
        if(string.IsNullOrEmpty(root)) return;
        if(Directory.Exists(Path.Combine(root,"gamedata"))) root=Path.Combine(root,"gamedata");
        using var archive=Pal4CpkArchive.Open(Path.Combine(root,"Effect.cpk"));
        foreach(string name in new[]{"H_068","H_069"})
        {
            var definition=Pal4EffectDefinition.Parse(name,archive.ReadAllBytes(archive.FindByPath($"script/{name}.eft")!))!;
            int count=0;
            bool equal=true;
            foreach(var obj in definition.Objects)
            {
                if(Pal4GpuBillboardTrack.TryCreate(obj) is not {} track) continue;
                count++;
                // Interpret the exported numeric rows independently, and compare
                // against the original EFT evaluator over overlapping fade tracks,
                // scale pulses and several loop boundaries.
                for(int i=0;i<=1024;i++)
                {
                    float age=i*.00731f;
                    float t=track.CycleSeconds>0?age%track.CycleSeconds:age;
                    Vector3 scale=track.BaseScale;
                    Vector4 color=track.BaseColor;
                    foreach(var task in track.Tasks)
                    {
                        if(t<task.Meta.Y) continue;
                        float f=task.Meta.Z>0?Math.Clamp((t-task.Meta.Y)/task.Meta.Z,0,1):1;
                        if(task.Meta.X==3)
                        {
                            Vector3 v=new(task.Value.X,task.Value.Y,task.Value.Z);
                            scale=Vector3.Lerp(scale,task.Meta.W>.5f?scale+v:v,f);
                        }
                        else if(task.Meta.X==4)
                            color=Vector4.Lerp(task.Meta.W>.5f?task.StartColor:color,task.EndColor,f);
                    }
                    var expected=obj.Sample(age,true);
                    equal &= Vector3.Distance(scale,expected.Scale)<.000001f && Vector4.Distance(color,expected.Color)<.000001f;
                }
            }
            check(count==3 && equal,$"{name} fixed billboard rows match original scale/color tracks across loop boundaries");
        }
        var portal=Pal4EffectDefinition.Parse("H_M04_B",archive.ReadAllBytes(archive.FindByPath("script/H_M04_B.eft")!))!;
        check(portal.Objects.Where(o=>o.Kind==Pal4EffectObjectKind.Strip).All(o=>Pal4GpuBillboardTrack.TryCreate(o)==null),
            "Portal strip rotation keeps its existing validated path in this first batch");
    }
}
