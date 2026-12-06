using System.Text;
using Pal4.Core.Archive;
using Pal4.Core.Formats;
using Pal4.Core.Game;

internal static class Pal4EffectAudit
{
    public static void Run()
    {
        string? root = Environment.GetEnvironmentVariable("PAL4_DATA_PATH");
        if (string.IsNullOrEmpty(root)) return;
        if (Directory.Exists(Path.Combine(root, "gamedata"))) root = Path.Combine(root, "gamedata");

        using var archive = Pal4CpkArchive.Open(Path.Combine(root, "Effect.cpk"));
        var taskCounts = new Dictionary<string, int>();
        var objectCounts = new Dictionary<string, int>();
        var missingParents = new Dictionary<string, int>();
        var missingKeys = new Dictionary<string, int>();
        var valueCounts = new Dictionary<string, int>();
        var flaggedExamples = new Dictionary<string, List<string>>();
        int effects = 0;
        int objects = 0;
        int soundObjects = 0;
        int soundEffects = 0;
        int soundTasks = 0;
        int soundLoops = 0;
        int soundSpatial = 0;
        int soundOnly = 0;
        var missingSoundFiles = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (Pal4CpkEntry entry in archive.Entries)
        {
            if (!entry.IsFile || entry.IsDeleted ||
                !entry.FullPath.EndsWith(".eft", StringComparison.OrdinalIgnoreCase)) continue;
            Pal4EffectDefinition? definition;
            try { definition = Pal4EffectDefinition.Parse(Path.GetFileNameWithoutExtension(entry.FullPath), archive.ReadAllBytes(entry)); }
            catch (Exception) { continue; }
            if (definition == null) continue;
            effects++;
            byte[] bytes = archive.ReadAllBytes(entry);
            bool effectHasSound = false;
            foreach (Pal4EffectNode node in Walk(Pal4EffectNode.Read(bytes)))
            {
                if (Environment.GetEnvironmentVariable("PAL4_EFFECT_AUDIT_DETAIL") is { Length: > 0 } &&
                    node.Name == "RtkPrtStdAtomicObject" &&
                    node.Values.TryGetValue("Attr_Prt_Strip", out object? stripValue) &&
                    Convert.ToInt32(stripValue) != 0)
                {
                    Console.WriteLine($"STRIP {Path.GetFileNameWithoutExtension(entry.FullPath)} " +
                        $"tex={node.Text("Attr_Prt_Texture")} " +
                        $"max={node.Number("Attr_Prt_MaxPrt")} emit={node.Number("Attr_Prt_PrtEmit")} " +
                        $"life={node.Number("Attr_Prt_PrtLife")} vel={node.Number("Attr_Prt_InitVel")} " +
                        $"start={node.Number("Attr_Prt_StartSize_x")}x{node.Number("Attr_Prt_StartSize_y")} " +
                        $"end={node.Number("Attr_Prt_EndSize_x")}x{node.Number("Attr_Prt_EndSize_y")} " +
                        $"twice={node.Number("Attr_Prt_Strip_Twice", 1)} billboard={node.Number("Attr_Prt_Is_Billboard")} " +
                        $"point={node.Number("Attr_Prt_Is_Point")}");
                }
                if (node.Name == "Sound3DObject")
                {
                    soundObjects++;
                    effectHasSound = true;
                    if (node.Number("Attr_Sound3D_2D") != 0) soundSpatial++;
                    string file = node.Text("Attr_Sound3D_SoundFile");
                    if (file.Length > 0 && Pal4SoundLibrary.ResolveWavPath(root, file) == null)
                        missingSoundFiles.Add(file);
                }
                if (node.Name == "PlaySound3DTask")
                {
                    soundTasks++;
                    if (node.Number("Attr_Task_PlaySound3D_Loop") > 0) soundLoops++;
                }
                if (Environment.GetEnvironmentVariable("PAL4_EFFECT_AUDIT_DETAIL") is { Length: > 0 } &&
                    (node.Name == "PlaySound3DTask" || node.Name == "Sound3DObject"))
                {
                    Console.WriteLine($"SOUND {Path.GetFileNameWithoutExtension(entry.FullPath)} {node.Name} " +
                        string.Join(" ", node.Values.Select(pair => $"{pair.Key}={pair.Value}")));
                }
                string[] critical = node.Name switch
                {
                    "BillBordObject" => new[] { "Attr_Auto_AlphaBlend", "Attr_BillBord_Width", "Attr_BillBord_Height", "Attr_BillBord_AxisBillbord", "Attr_Render_Last" },
                    "StripObject" => new[] { "Attr_Auto_AlphaBlend", "Attr_Strip_Wdith", "Attr_Strip_Height", "Attr_Render_Last" },
                    "CylinderObject" => new[] { "Attr_Auto_AlphaBlend", "Attr_Cylinder_Top_Raidus", "Attr_Cylinder_Bottom_Raidus", "Attr_Cylinder_Height" },
                    "RtkPrtStdAtomicObject" => new[] { "Attr_Prt_AlphaBlend_off", "Attr_Prt_MaxPrt", "Attr_Prt_PrtEmit", "Attr_Prt_EmitGap", "Attr_Prt_StartSize_x", "Attr_Prt_EndSize_x", "Attr_PreRender_Time" },
                    _ => Array.Empty<string>(),
                };
                foreach (string key in critical)
                {
                    string label = node.Name + "." + key;
                    if (!node.Values.ContainsKey(key))
                        missingKeys[label] = missingKeys.GetValueOrDefault(label) + 1;
                }
                if (node.Name == "RtkPrtStdAtomicObject")
                {
                    void Flag(string key) { if (node.Values.TryGetValue(key, out object? v) && Convert.ToInt32(v) != 0) valueCounts[key] = valueCounts.GetValueOrDefault(key) + 1; }
                    Flag("Attr_Prt_Is_Point"); Flag("Attr_Prt_Is_Billboard"); Flag("Attr_Prt_Axis_XZ"); Flag("Attr_Prt_Axis_FacePoint"); Flag("Attr_Prt_Strip"); Flag("Attr_prt_Inherit_Frame");
                    if (node.Values.TryGetValue("Attr_PreRender_Time", out object? pre) && Convert.ToSingle(pre) > 0f) valueCounts["PreRender>0"] = valueCounts.GetValueOrDefault("PreRender>0") + 1;
                    bool off = node.Values.TryGetValue("Attr_Prt_AlphaBlend_off", out object? ab) && Convert.ToInt32(ab) != 0;
                    string tag = off ? "PrtOff=1" : "PrtOff=0";
                    if (!flaggedExamples.TryGetValue(tag, out List<string>? list)) flaggedExamples[tag] = list = new List<string>();
                    if (list.Count < 4 && !list.Contains(Path.GetFileNameWithoutExtension(entry.FullPath))) list.Add(Path.GetFileNameWithoutExtension(entry.FullPath));
                }
                if (node.Name == "CylinderObject" && node.Values.TryGetValue("Attr_Cylinder_Angel", out object? ang))
                {
                    int a = Convert.ToInt32(ang);
                    if (a != 360) valueCounts["CylinderAngel!=360"] = valueCounts.GetValueOrDefault("CylinderAngel!=360") + 1;
                }
                if (node.Name == "BillBordObject" && node.Values.TryGetValue("Attr_Center", out object? center) && Convert.ToInt32(center) == 0)
                    valueCounts["BillboardCenter=0"] = valueCounts.GetValueOrDefault("BillboardCenter=0") + 1;
            }

            if (effectHasSound) soundEffects++;
            if (effectHasSound && definition.Objects.Count == 0) soundOnly++;
            foreach (Pal4EffectObject obj in definition.Objects)
            {
                objects++;
                string kind = obj.Kind.ToString();
                objectCounts[kind] = objectCounts.GetValueOrDefault(kind) + 1;
                if (obj.Parents.Count == 0 && obj.ParentTransform != System.Numerics.Matrix4x4.Identity)
                    missingParents[definition.Name] = missingParents.GetValueOrDefault(definition.Name) + 1;
                foreach (Pal4EffectTask task in obj.Tasks)
                {
                    taskCounts[task.Kind] = taskCounts.GetValueOrDefault(task.Kind) + 1;
                }
            }
        }

        var output = new StringBuilder();
        output.AppendLine($"effects={effects} objects={objects} soundObjects={soundObjects} " +
            $"soundEffects={soundEffects} soundTasks={soundTasks} soundLoops={soundLoops} soundSpatial={soundSpatial} soundOnly={soundOnly}");
        output.AppendLine("OBJECTS: " + string.Join(", ",
            objectCounts.OrderByDescending(pair => pair.Value).Select(pair => $"{pair.Key}={pair.Value}")));
        output.AppendLine("TASKS: " + string.Join(", ",
            taskCounts.OrderByDescending(pair => pair.Value).Select(pair => $"{pair.Key}={pair.Value}")));
        foreach ((string tag, List<string> list) in flaggedExamples)
            output.AppendLine("EXAMPLE " + tag + ": " + string.Join(", ", list));
        output.AppendLine("VALUES: " + string.Join(", ", valueCounts.OrderByDescending(pair => pair.Value).Select(pair => $"{pair.Key}={pair.Value}")));
        output.AppendLine("MISSING: " + string.Join(", ",
            missingKeys.OrderByDescending(pair => pair.Value).Select(pair => $"{pair.Key}={pair.Value}")));
        output.AppendLine($"MISSING SOUND FILES ({missingSoundFiles.Count}): " +
            string.Join(", ", missingSoundFiles.Take(20)));
        Console.Write(output.ToString());
    }

    private static IEnumerable<Pal4EffectNode> Walk(IEnumerable<Pal4EffectNode> roots)
    {
        foreach (Pal4EffectNode node in roots)
        {
            yield return node;
            foreach (Pal4EffectNode child in Walk(node.Children)) yield return child;
        }
    }
}
