namespace Pal4.Core.Game;

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using Pal4.Core.AngelScript;

public sealed partial class Pal4GameSession
{
    /// <summary>Read-only progress comparisons and their authored entry points.
    /// This is an inspection hint, not permission to bypass script conditions.</summary>
    public object DebugProgressFunctions(uint progress)
    {
        var module=Scene==null?null:_library.GetModule(Scene);
        if(module==null)return Array.Empty<object>();
        var result=new List<object>();
        foreach(var function in module.Functions)
        {
            var code=function.Instructions;bool match=false;
            for(int i=0;i<code.Count;i++)
            {
                if((AsOpcode)code[i].Opcode!=AsOpcode.Rdga4||code[i].Operands.Length!=4||BinaryPrimitives.ReadInt32LittleEndian(code[i].Operands)!=-1)continue;
                for(int n=i+1;n<Math.Min(i+5,code.Count);n++)
                    if((AsOpcode)code[n].Opcode==AsOpcode.Cmpii&&code[n].Operands.Length==4&&BinaryPrimitives.ReadUInt32LittleEndian(code[n].Operands)==progress)match=true;
            }
            if(!match)continue;
            result.Add(new{name=function.Name,
                objects=Population.Objects.Where(o=>o.ExamineFunction==function.Name).Select(o=>o.Name).ToArray(),
                npcs=Population.Npcs.Where(n=>n.TalkFunction==function.Name).Select(n=>n.Name).ToArray(),
                triggers=SceneData?.GetTriggers(Scene!,DataBlock??Block!)?.Where(e=>e.Function.Function==function.Name).Select(e=>e.Name).ToArray(),
                calls=code.Where(i=>(AsOpcode)i.Opcode==AsOpcode.Call&&i.Operands.Length==4).Select(i=>BinaryPrimitives.ReadInt32LittleEndian(i.Operands))
                    .Where(i=>i>=0&&i<module.Functions.Count).Select(i=>module.Functions[i].Name).Distinct().ToArray()});
        }
        return result;
    }
}
