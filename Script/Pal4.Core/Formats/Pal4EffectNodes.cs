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
    Vector3 Scale, Vector4 Color, bool Visible, float EmissionLimit = 1f);

public readonly record struct Pal4EffectFrame(Pal4EffectPose Pose, Matrix4x4 ParentTransform, float LocalTime);
public readonly record struct Pal4EffectTrail(float Start, float Duration, float Fps, float Life, int Capacity);

internal sealed record Pal4EffectTask(string Kind, float Start, float Duration,
    Vector3 Value, Vector4 Color, bool Relative, Vector4? StartColor = null)
{
    public Vector3? StartValue { get; init; }
    public bool AlphaOnly { get; init; }
    public bool Rollback { get; init; }
    public bool PlayLoop { get; init; }
    public Vector3 Pivot { get; init; }
    public Vector3 CenterVelocity { get; init; }
    public bool DecressEnabled { get; init; }
    public bool DecressIncrease { get; init; }
    /// <summary>PlaySound3DTask: <c>Loop&gt;0</c> repeats, <c>&lt;=0</c> plays once.</summary>
    public bool SoundLoop { get; init; }
    public float DecressTime { get; init; } = 1f;
    public float ShadowFps { get; init; } = 24;
    public float ShadowLife { get; init; } = 10;
    public int ShadowCount { get; init; } = 40;
}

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
                    "PositionTask" => "Attr_Task_Position_", "RevoluteTask" => "Attr_Task_Revolute_Angle_", _ => "",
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
                    prefix.Length > 0 && node.Number(prefix + "Result") == 0, startColor)
                {
                    AlphaOnly = node.Number("Attr_Task_ChangeColor_Alpha") != 0 && node.Number("Attr_Task_ChangeColor_Total") == 0,
                    Rollback = node.Number(node.Name switch {
                        "ScaleTask" => "Attr_Task_Scale_Rollback", "PositionTask" => "Attr_Task_Position_Rollback",
                        "RotateTask" => "Attr_Task_Rotate_Rollback", _ => "Attr_Task_ChangeColor_Rollback" }) != 0,
                    PlayLoop = node.Number("Attr_Task_PlayEffect_Loop") != 0,
                    DecressEnabled = node.Number("Attr_Task_Decress_Decress") > 0,
                    DecressIncrease = node.Number("Attr_Task_Decress_Incress") > 0,
                    DecressTime = MathF.Max(.01f, node.Number("Attr_Task_Decress_Time", 1f)),
                    SoundLoop = node.Number("Attr_Task_PlaySound3D_Loop") > 0,
                    Pivot = node.Vector("Attr_Task_Revolute_OriginPos_"),
                    CenterVelocity = node.Vector("Attr_Task_Revolute_Center_Vel_"),
                    ShadowFps = Math.Clamp(node.Number("Attr_Task_RumpShadow_Fps", 24), 1, 120),
                    ShadowLife = Math.Max(.01f, node.Number("Attr_Task_RumpShadow_Life", 10)),
                    ShadowCount = Math.Clamp((int)node.Number("Attr_Task_RumpShadow_MaxCount", 40), 1, 128),
                });
                previousEnd = start + Math.Max(0, duration);
            }
            result[i] = tasks;
        }
        return result;
    }

    // Capture each task's starting state at its authored start time. Using the
    // preceding task's value at the *current* time doubles overlapping fades
    // (H_065's second fade starts halfway through the first).
    public static IReadOnlyList<Pal4EffectTask> Bind(Pal4EffectObject obj, IReadOnlyList<Pal4EffectTask> source)
    {
        var bound = new List<Pal4EffectTask>(source.Count);
        foreach (var task in source)
        {
            var start = Evaluate(obj, task.Start, bound);
            Vector3 value = task.Kind switch { "ScaleTask" => start.Scale, "RotateTask" => start.Rotation, _ => start.Position };
            Vector4 color = task.StartColor ?? start.Color;
            bound.Add(task with {
                StartValue = value, StartColor = color,
                Color = task.AlphaOnly ? new Vector4(color.X, color.Y, color.Z, task.Color.W) : task.Color
            });
        }
        return bound;
    }

    public static float LocalTime(Pal4EffectObject obj, float time, bool loop)
    {
        float cycle = obj.CycleSeconds > 0 ? obj.CycleSeconds : obj.HasHideTasks ? obj.TaskEnd : 0;
        if (loop && cycle > 0) time %= cycle;
        return time;
    }

    public static Pal4EffectPose Sample(Pal4EffectObject obj, float time, bool loop) =>
        Evaluate(obj, LocalTime(obj, time, loop), obj.Tasks);

    private static Pal4EffectPose Evaluate(Pal4EffectObject obj, float time, IReadOnlyList<Pal4EffectTask> tasks)
    {
        Vector3 position = obj.Offset, rotation = obj.Rotation, scale = obj.ObjectScale;
        Vector4 color = obj.Tint;
        float emissionLimit = 1f;
        bool visible = !obj.HasShowTasks && !obj.HasPlayTasks;
        // IReadOnlyList enumeration boxes List<T>'s enumerator on this hot path.
        for (int i = 0; i < tasks.Count; i++)
        {
            var task = tasks[i];
            if (time < task.Start) continue;
            float elapsed = time - task.Start;
            float fraction = task.Duration > 0 ? Math.Clamp(elapsed / task.Duration, 0, 1) : 1;
            if (task.Rollback && task.Duration > 0)
                fraction = 1 - Math.Abs((elapsed / task.Duration) % 2 - 1);
            switch (task.Kind)
            {
                case "ShowobjTask": visible = true; break;
                case "PlayEffectTask": visible = true; break;
                case "HideobjTask": visible = false; break;
                case "StopEffectTask": visible = false; break;
                case "ScaleTask":
                    var startScale = task.StartValue ?? scale;
                    scale = Vector3.Lerp(startScale, task.Relative ? startScale + task.Value : task.Value, fraction); break;
                case "PositionTask":
                    var startPosition = task.StartValue ?? position;
                    position = Vector3.Lerp(startPosition, task.Relative ? startPosition + task.Value : task.Value, fraction); break;
                case "RotateTask":
                    var startRotation = task.StartValue ?? rotation;
                    rotation = task.Duration < 0 ? startRotation + task.Value * elapsed
                        : Vector3.Lerp(startRotation, task.Relative ? startRotation + task.Value : task.Value, fraction); break;
                case "RevoluteTask":
                    float activeElapsed = task.Duration < 0 ? elapsed : Math.Min(elapsed, task.Duration);
                    Vector3 angles = task.Value * activeElapsed * (MathF.PI / 180f);
                    position = Vector3.Transform((task.StartValue ?? position) - task.Pivot,
                        Matrix4x4.CreateFromYawPitchRoll(angles.Y, angles.X, angles.Z)) + task.Pivot + task.CenterVelocity * activeElapsed;
                    break;
                case "ChangeColorTask": color = Vector4.Lerp(task.StartColor ?? color, task.Color, fraction); break;
                case "DecressTask":
                    if (task.DecressEnabled)
                    {
                        // Native sets an emission ceiling that decays from
                        // capacity to zero over Decress_Time (Incress reverses).
                        float decay = Math.Clamp(elapsed / task.DecressTime, 0f, 1f);
                        emissionLimit = task.DecressIncrease ? decay : 1f - decay;
                    }
                    break;
            }
        }
        return new Pal4EffectPose(position, rotation, scale, color, visible, emissionLimit);
    }
}
