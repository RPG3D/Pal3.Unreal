namespace Pal4.Core.Formats;

using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Text;

/// <summary>The typed node tree used by .eft. Property names are length-prefixed,
/// not NUL-terminated: scanning ASCII names can swallow the first value byte.</summary>
internal sealed record Pal4EffectNode(string Name, Dictionary<string, object> Values,
    IReadOnlyList<Pal4EffectNode> Children)
{
    public string Text(string key, string fallback = "") =>
        Values.TryGetValue(key, out object? v) && v is string s ? s : fallback;
    public float Number(string key, float fallback = 0) =>
        Values.TryGetValue(key, out object? v) ? v is float f ? f : v is int i ? i : fallback : fallback;
    public Vector3 Vector(string prefix, float fallback = 0) => new(
        Number(prefix + "x", fallback), Number(prefix + "y", fallback), Number(prefix + "z", fallback));
    public Pal4EffectNode? Child(string name)
    {
        foreach (var child in Children) if (child.Name == name) return child;
        return null;
    }

    public static IReadOnlyList<Pal4EffectNode> Read(byte[] bytes)
    {
        using var stream = new MemoryStream(bytes, writable: false);
        using var reader = new BinaryReader(stream);
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        Encoding encoding = Encoding.GetEncoding(936);
        int nodes = 0;
        int Count(int minimumBytes)
        {
            uint count = reader.ReadUInt32();
            if (count > (stream.Length - stream.Position) / minimumBytes)
                throw new InvalidDataException("EFT count exceeds the remaining file.");
            return (int)count;
        }
        string ReadText()
        {
            int length = Count(1);
            return encoding.GetString(reader.ReadBytes(length)).TrimEnd('\0');
        }
        Pal4EffectNode ReadNode(int depth)
        {
            if (depth > 64 || ++nodes > 50000) throw new InvalidDataException("EFT tree is too large.");
            string name = ReadText();
            int count = Count(12);
            var values = new Dictionary<string, object>(StringComparer.Ordinal);
            for (int i = 0; i < count; i++)
            {
                uint type = reader.ReadUInt32();
                string key = ReadText();
                values[key] = type switch
                {
                    1 => reader.ReadInt32(),
                    2 => (object)reader.ReadSingle(),
                    3 => ReadText(),
                    _ => throw new InvalidDataException($"Unknown EFT property type {type}."),
                };
            }
            int children = Count(12);
            var list = new List<Pal4EffectNode>(children);
            for (int i = 0; i < children; i++) list.Add(ReadNode(depth + 1));
            return new Pal4EffectNode(name, values, list);
        }
        try
        {
            if (reader.ReadUInt32() != 1) throw new InvalidDataException("Unsupported EFT version.");
            int count = Count(12);
            var roots = new List<Pal4EffectNode>(count);
            for (int i = 0; i < count; i++) roots.Add(ReadNode(0));
            if (stream.Position != stream.Length) throw new InvalidDataException("Trailing EFT data.");
            return roots;
        }
        catch (EndOfStreamException error) { throw new InvalidDataException("Truncated EFT tree.", error); }
    }
}

public readonly record struct Pal4EffectPose(Vector3 Position, Vector3 Rotation,
    Vector3 Scale, Vector4 Color, bool Visible);

internal sealed record Pal4EffectTask(string Kind, float Start, float Duration,
    Vector3 Value, Vector4 Color, bool Relative, Vector4? StartColor = null);

/// <summary>Per-object show/hide, scale, position, rotate and colour tracks.
/// Wait mode 1 follows the previous task; mode 2 uses an effect-local time.</summary>
internal static class Pal4EffectAnimation
{
    public static Dictionary<int, IReadOnlyList<Pal4EffectTask>> Read(Pal4EffectNode effect)
    {
        // TaskId indexes ObjectList, not a unique label. Multiple entries may
        // instantiate the same definition with independent opposing tracks.
        var result = new Dictionary<int, IReadOnlyList<Pal4EffectTask>>();
        var objects = effect.Child("ObjectList");
        var ids = effect.Child("TaskList");
        var parameters = effect.Child("TaskParamList");
        if (objects == null || ids == null || parameters == null) return result;
        for (int i = 0; i < objects.Children.Count; i++)
        {
            var tasks = new List<Pal4EffectTask>();
            float previousEnd = 0;
            for (int t = 0; t < Math.Min(ids.Children.Count, parameters.Children.Count); t++)
            {
                if ((int)ids.Children[t].Number("TaskId", -1) != i) continue;
                var node = parameters.Children[t];
                float duration = node.Number("Attr_Task_Expect_Time");
                float start = (node.Number("Attr_Task_Wait_Mode") == 1 ? previousEnd : 0) +
                    Math.Max(0, node.Number("Attr_Task_Wait_Time"));
                string prefix = node.Name switch
                {
                    "ScaleTask" => "Attr_Task_Scale_", "RotateTask" => "Attr_Task_Rotate_",
                    "PositionTask" => "Attr_Task_Position_", _ => "",
                };
                Vector3 value = node.Vector(prefix);
                var color = new Vector4(node.Number("Attr_Task_ChangeColor_End_Red", 255),
                    node.Number("Attr_Task_ChangeColor_End_Green", 255),
                    node.Number("Attr_Task_ChangeColor_End_Blue", 255),
                    node.Number("Attr_Task_ChangeColor_End_Alpha", 255)) / 255f;
                Vector4? startColor = node.Values.ContainsKey("Attr_Task_ChangeColor_Start_Red")
                    ? new Vector4(node.Number("Attr_Task_ChangeColor_Start_Red", 255),
                        node.Number("Attr_Task_ChangeColor_Start_Green", 255),
                        node.Number("Attr_Task_ChangeColor_Start_Blue", 255),
                        node.Number("Attr_Task_ChangeColor_Start_Alpha", 255)) / 255f : null;
                tasks.Add(new Pal4EffectTask(node.Name, start, duration, value, color,
                    // Result=0 is an increment. Authored +0.5/-0.5 scale
                    // pulses must return to the base size, not cross zero.
                    prefix.Length > 0 && node.Number(prefix + "Result") == 0, startColor));
                previousEnd = start + Math.Max(0, duration);
            }
            result[i] = tasks;
        }
        return result;
    }

    public static Pal4EffectPose Sample(Pal4EffectObject obj, float time, bool loop)
    {
        float cycle = obj.CycleSeconds > 0 ? obj.CycleSeconds : obj.HasHideTasks ? obj.TaskEnd : 0;
        if (loop && cycle > 0) time %= cycle;
        Vector3 position = obj.Offset, rotation = obj.Rotation, scale = obj.ObjectScale;
        Vector4 color = obj.Tint;
        bool visible = !obj.HasShowTasks;
        // IReadOnlyList enumeration boxes List<T>'s enumerator on this hot path.
        for (int i = 0; i < obj.Tasks.Count; i++)
        {
            var task = obj.Tasks[i];
            if (time < task.Start) continue;
            float elapsed = time - task.Start;
            float fraction = task.Duration > 0 ? Math.Clamp(elapsed / task.Duration, 0, 1) : 1;
            switch (task.Kind)
            {
                case "ShowobjTask": visible = true; break;
                case "HideobjTask": visible = false; break;
                case "ScaleTask": scale = Vector3.Lerp(scale, task.Relative ? scale + task.Value : task.Value, fraction); break;
                case "PositionTask": position = Vector3.Lerp(position, task.Relative ? position + task.Value : task.Value, fraction); break;
                case "RotateTask": rotation = task.Duration < 0 ? rotation + task.Value * elapsed
                    : Vector3.Lerp(rotation, task.Relative ? rotation + task.Value : task.Value, fraction); break;
                case "ChangeColorTask": color = Vector4.Lerp(task.StartColor ?? color, task.Color, fraction); break;
            }
        }
        return new Pal4EffectPose(position, rotation, scale, color, visible);
    }
}
