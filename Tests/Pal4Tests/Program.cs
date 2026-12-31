using System.Numerics;
using System.Text;
using Pal4.Core.AngelScript;
using Pal4.Core.Formats;
using Pal4.Core.Game;

if (args is ["--check-aot-saves"])
{
    AppContext.SetSwitch("System.Text.Json.JsonSerializer.IsReflectionEnabledByDefault", false);
    if (System.Text.Json.JsonSerializer.IsReflectionEnabledByDefault || Pal4StoryPoints.All.Count == 0)
        throw new InvalidOperationException("PAL4 story menu needs a populated catalog without JSON reflection.");
    var folder = Directory.CreateTempSubdirectory();
    try
    {
        var store = new Pal4SlotStore(folder.FullName);
        var snapshot = Pal4StoryPoints.Candidates.First(point => point.Snapshot != null).Snapshot!;
        if (!store.Write(0, snapshot) || store.Read(0) is not { } saved ||
            saved.Position != snapshot.Position || saved.Scene != snapshot.Scene ||
            !saved.Globals.SequenceEqual(snapshot.Globals))
            throw new InvalidOperationException("PAL4 save round-trip failed without JSON reflection.");
        Console.WriteLine($"PASS {Pal4StoryPoints.All.Count} playable story points and PAL4 save round-trip without JSON reflection");
    }
    finally { folder.Delete(true); }
    return 0;
}

if (args is ["--material-audit"]) return Pal4MaterialAudit.Run();

// Synthetic instruction-stream checks for the PAL4 VM. These do not need
// game data; they cover the edge cases that the corpus smoke run cannot.
int checks = 0;
int failures = 0;

void Check(bool condition, string message)
{
    checks++;
    Console.WriteLine((condition ? "PASS " : "FAIL ") + message);
    if (!condition) failures++;
}

static byte[] Build(params (AsOpcode Op, byte[] Operands)[] instructions)
{
    List<byte> bytes = new();
    foreach ((AsOpcode op, byte[] operands) in instructions)
    {
        int length = AsInstructionInfo.GetLength((byte)op);
        if (length < 4 || length - 4 != operands.Length)
        {
            throw new InvalidOperationException(
                $"{op}: expected {length - 4} operand bytes, got {operands.Length}");
        }

        bytes.Add((byte)op);
        bytes.Add(0);
        bytes.Add(0);
        bytes.Add(0);
        bytes.AddRange(operands);
    }

    return bytes.ToArray();
}

static byte[] I32(int value) => BitConverter.GetBytes(value);

static byte[] U16(ushort value) => BitConverter.GetBytes(value);

static (AsVm Vm, AsModule Module) Run(params (AsOpcode Op, byte[] Operands)[] instructions)
{
    AsModule module = new();
    module.Functions.Add(new AsFunction { Name = "test", Inst = Build(instructions) });
    AsVm vm = new(new AsGlobalContext());
    vm.SetFunction(module, 0);
    vm.Execute(0f);
    return (vm, module);
}

// Bsrl is a logical shift; Bsra stays arithmetic.
(AsVm shiftVm, _) = Run(
    (AsOpcode.Set4, I32(unchecked((int)0xFFFFFFF8))),
    (AsOpcode.Set4, I32(1)),
    (AsOpcode.Bsrl, Array.Empty<byte>()),
    (AsOpcode.Movga4, I32(-1)),
    (AsOpcode.Ret, U16(0)));
Check(shiftVm.Context.Vars[0] == 0x7FFFFFFC, "Bsrl performs a logical right shift");

(AsVm arithmeticVm, _) = Run(
    (AsOpcode.Set4, I32(unchecked((int)0xFFFFFFF8))),
    (AsOpcode.Set4, I32(1)),
    (AsOpcode.Bsra, Array.Empty<byte>()),
    (AsOpcode.Movga4, I32(-1)),
    (AsOpcode.Ret, U16(0)));
Check(arithmeticVm.Context.Vars[0] == 0xFFFFFFFC, "Bsra keeps the sign bit");

(AsVm unsignedVm, _) = Run(
    (AsOpcode.Set4, I32(-1)),
    (AsOpcode.Ui2f, Array.Empty<byte>()),
    (AsOpcode.Movga4, I32(-1)),
    (AsOpcode.Ret, U16(0)));
Check(unsignedVm.Context.Vars[0] == 0x4F800000, "Ui2f converts the value as unsigned");

// int.MinValue / -1 must not throw OverflowException out of Execute.
(AsVm divideVm, _) = Run(
    (AsOpcode.Set4, I32(int.MinValue)),
    (AsOpcode.Set4, I32(-1)),
    (AsOpcode.Divi, Array.Empty<byte>()),
    (AsOpcode.Movga4, I32(-1)),
    (AsOpcode.Ret, U16(0)));
Check(divideVm.Context.Vars[0] == 0x80000000, "Divi handles int.MinValue / -1");

(AsVm moduloVm, _) = Run(
    (AsOpcode.Set4, I32(int.MinValue)),
    (AsOpcode.Set4, I32(-1)),
    (AsOpcode.Modi, Array.Empty<byte>()),
    (AsOpcode.Movga4, I32(-1)),
    (AsOpcode.Ret, U16(0)));
Check(moduloVm.Context.Vars[0] == 0, "Modi handles int.MinValue % -1");

// Str pushes the UTF-8 byte length, matching the OpenPAL3 reference.
AsModule stringModule = new();
stringModule.Strings.Add("青鸾峰");
stringModule.Functions.Add(new AsFunction
{
    Name = "str",
    Inst = Build((AsOpcode.Str, U16(0)), (AsOpcode.Movga4, I32(-1)), (AsOpcode.Ret, U16(0))),
});
AsVm stringVm = new(new AsGlobalContext()) { InstructionBudget = 1000 };
stringVm.SetFunction(stringModule, 0);
stringVm.Execute(0f);int expectedStringLength = Encoding.UTF8.GetByteCount("青鸾峰");
Check(stringVm.Context.Vars[0] == (uint)expectedStringLength,
    $"Str pushes the UTF-8 length of the decoded string (got {stringVm.Context.Vars[0]}, expected {expectedStringLength})");

// Corrupt bytecode operands fault the script instead of throwing through the host.
(AsVm strFaultVm, _) = Run((AsOpcode.Str, U16(0)), (AsOpcode.Ret, U16(0)));
Check(strFaultVm.FaultCount == 1 && !strFaultVm.IsRunning,
    "Str with an out-of-range index faults");

(AsVm callFaultVm, _) = Run((AsOpcode.Call, I32(5)), (AsOpcode.Ret, U16(0)));
Check(callFaultVm.FaultCount == 1 && !callFaultVm.IsRunning,
    "Call with an out-of-range function index faults");

(AsVm jumpFaultVm, _) = Run((AsOpcode.Jmp, I32(0x7FFFFFF0)), (AsOpcode.Ret, U16(0)));
Check(jumpFaultVm.FaultCount == 1 && !jumpFaultVm.IsRunning,
    "Jmp past the function faults");

// Switch tables take their selector from the stack, not from the next opcode.
for (int selector = 0; selector < 3; selector++)
{
    (AsVm switched, _) = Run(
        (AsOpcode.Set4, I32(selector)), (AsOpcode.Jmpp, Array.Empty<byte>()),
        (AsOpcode.Jmp, I32(16)), (AsOpcode.Jmp, I32(32)), (AsOpcode.Jmp, I32(48)),
        (AsOpcode.Set4, I32(100)), (AsOpcode.Movga4, I32(-1)), (AsOpcode.Jmp, I32(48)),
        (AsOpcode.Set4, I32(101)), (AsOpcode.Movga4, I32(-1)), (AsOpcode.Jmp, I32(24)),
        (AsOpcode.Set4, I32(102)), (AsOpcode.Movga4, I32(-1)), (AsOpcode.Jmp, I32(0)),
        (AsOpcode.Ret, U16(0)));
    Check(switched.FaultCount == 0 && switched.Context.Vars[0] == 100 + selector && switched.Sp == AsVm.StackSize,
        "JMPP consumes its selector and selects jump-table row " + selector);
}

// An unbounded backward jump is stopped by the instruction budget.
AsModule loopModule = new();
loopModule.Functions.Add(new AsFunction
{
    Name = "loop",
    Inst = Build((AsOpcode.Jmp, I32(-8)), (AsOpcode.Ret, U16(0))),
});
AsVm loopVm = new(new AsGlobalContext()) { InstructionBudget = 1000 };
loopVm.SetFunction(loopModule, 0);
loopVm.Execute(0f);
Check(loopVm.FaultCount == 1 && !loopVm.IsRunning, "Instruction budget stops an infinite loop");

// A fault followed by AbortScript must not poison the next script.
AsModule abortModule = new();
abortModule.Functions.Add(new AsFunction
{
    Name = "one",
    Inst = Build((AsOpcode.Set4, I32(7)), (AsOpcode.Movga4, I32(-2)), (AsOpcode.Ret, U16(0))),
});
AsVm abortVm = new(new AsGlobalContext());
abortVm.PopU32(); // operand stack is empty: faults
Check(abortVm.FaultCount == 1, "Reading past the operand stack faults");
abortVm.AbortScript("test");
abortVm.SetFunction(abortModule, 0);
abortVm.Execute(0f);
Check(abortVm.Context.Vars[1] == 7, "AbortScript clears the pending fault for the next script");

// ---- DDS format coverage --------------------------------------------------

byte[] Dds(ushort width, ushort height, uint pixelFlags, string fourCc, uint bitsPerPixel,
    uint redMask, uint greenMask, uint blueMask, uint alphaMask, uint pitch, params byte[] payload)
{
    byte[] data = new byte[128 + payload.Length];
    Encoding.ASCII.GetBytes("DDS ").CopyTo(data, 0);
    BitConverter.GetBytes(124u).CopyTo(data, 4);
    BitConverter.GetBytes(0x00081007u).CopyTo(data, 8);
    BitConverter.GetBytes((uint)height).CopyTo(data, 12);
    BitConverter.GetBytes((uint)width).CopyTo(data, 16);
    BitConverter.GetBytes(pitch).CopyTo(data, 20);
    BitConverter.GetBytes(32u).CopyTo(data, 76);
    BitConverter.GetBytes(pixelFlags).CopyTo(data, 80);
    if (fourCc.Length == 4) Encoding.ASCII.GetBytes(fourCc).CopyTo(data, 84);
    BitConverter.GetBytes(bitsPerPixel).CopyTo(data, 88);
    BitConverter.GetBytes(redMask).CopyTo(data, 92);
    BitConverter.GetBytes(greenMask).CopyTo(data, 96);
    BitConverter.GetBytes(blueMask).CopyTo(data, 100);
    BitConverter.GetBytes(alphaMask).CopyTo(data, 104);
    payload.CopyTo(data, 128);
    return data;
}

// DXT1 four-color: c0 red, c1 blue, every index 0.
DdsImage dxt1 = DdsReader.Read(Dds(4, 4, 0x4, "DXT1", 0, 0, 0, 0, 0, 0,
    0x00, 0xF8, 0x1F, 0x00, 0x00, 0x00, 0x00, 0x00));
Check(dxt1.Pixels[0] == 255 && dxt1.Pixels[1] == 0 && dxt1.Pixels[2] == 0 && dxt1.Pixels[3] == 255,
    "DXT1 four-color block decodes");

// DXT1 three-color: c0 blue < c1 red, every index 3 -> transparent.
DdsImage dxt1Transparent = DdsReader.Read(Dds(4, 4, 0x4, "DXT1", 0, 0, 0, 0, 0, 0,
    0x1F, 0x00, 0x00, 0xF8, 0xFF, 0xFF, 0xFF, 0xFF));
Check(dxt1Transparent.Pixels[3] == 0 && dxt1Transparent.UsesAlphaCutout,
    "DXT1 three-color index 3 is transparent");
Check(!dxt1Transparent.UsesAlphaBlend, "Binary alpha stays on the cutout path");

// DXT3: first two pixels opaque, the rest fully transparent; green palette.
DdsImage dxt3 = DdsReader.Read(Dds(4, 4, 0x4, "DXT3", 0, 0, 0, 0, 0, 0,
    0xFF, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
    0xE0, 0x07, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00));
Check(dxt3.Pixels[0] == 0 && dxt3.Pixels[1] == 255 && dxt3.Pixels[3] == 255,
    "DXT3 color block decodes");
Check(dxt3.Pixels[11] == 0 && dxt3.UsesAlphaCutout, "DXT3 alpha nibbles decode");

// DXT5: explicit alpha block with alpha index 0 (255) and a red palette.
DdsImage dxt5 = DdsReader.Read(Dds(4, 4, 0x4, "DXT5", 0, 0, 0, 0, 0, 0,
    0xFF, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
    0x00, 0xF8, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00));
Check(dxt5.Pixels[0] == 255 && dxt5.Pixels[1] == 0 && dxt5.Pixels[3] == 255,
    "DXT5 block decodes");
Check(!dxt5.UsesAlphaBlend, "Opaque DXT5 stays opaque");

DdsImage gradedIce = DdsReader.Read(Dds(4, 4, 0x4, "DXT5", 0, 0, 0, 0, 0, 0,
    0xC0, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
    0x00, 0xF8, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00));
Check(gradedIce.Pixels[3] == 192 && !gradedIce.UsesAlphaCutout && gradedIce.UsesAlphaBlend,
    "Partial ice opacity above the cutout threshold is blended");

// BC3 uses alpha endpoint 0 for graded coverage and endpoint 1 for a clear texel.
DdsImage cutoutAtlas = DdsReader.Read(Dds(4, 4, 0x4, "DXT5", 0, 0, 0, 0, 0, 0,
    0xC0, 0x00, 0x01, 0x00, 0x00, 0x00, 0x00, 0x00,
    0x00, 0xF8, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00));
Check(cutoutAtlas.UsesAlphaCutout && !cutoutAtlas.UsesAlphaBlend,
    "A graded atlas with a clear silhouette stays on the cutout path");

byte[] lightmapConfig = Convert.FromHexString("0000803F0000803F0000803F00000000");
Check(BspLightmapSettings.Read(lightmapConfig) == new BspLightmapSettings(Vector3.One, 0),
    "An explicit zero lightmap brightness leaves the authored lightmap unscaled");

// Uncompressed 24-bit RGB, 8-byte pitch for a 2x1 image.
DdsImage rgb = DdsReader.Read(Dds(2, 1, 0x40, "", 24, 0xFF0000, 0xFF00, 0xFF, 0, 8,
    0x00, 0x00, 0xFF, 0xFF, 0x00, 0x00, 0x00, 0x00));
Check(rgb.Pixels[0] == 255 && rgb.Pixels[2] == 0 && rgb.Pixels[3] == 255 &&
      rgb.Pixels[4] == 0 && rgb.Pixels[6] == 255,
    "Uncompressed 24-bit RGB decodes");

bool rejected = false;
try
{
    DdsReader.Read(Dds(4, 4, 0x4, "DX10", 0, 0, 0, 0, 0, 0, new byte[16]));
}
catch (InvalidDataException)
{
    rejected = true;
}

Check(rejected, "Unsupported DDS fourCC is rejected");

// EVF trigger volumes are prisms: the first half of the vertices is the
// bottom ring, the second half the top ring. PAL4 ships triangular (6),
// pentagonal (10) and octagonal (16) prisms besides the common 4/8 cases;
// e.g. the Taiping village exit ev_Q02_Q02_14 has 6 and loads M03/1.
static EvfEvent Prism(int sides)
{
    var ev = new EvfEvent
    {
        Name = $"prism{sides}",
        Function = new EvfFunctionInfo { Function = "func1024" },
    };
    for (int ring = 0; ring < 2; ring++)
    {
        for (int i = 0; i < sides; i++)
        {
            double angle = 2 * Math.PI * i / sides;
            ev.Vertices.Add(new EvfTriggerVertex
            {
                Center = new Vec3f((float)(100 * Math.Cos(angle)), ring * 50,
                    (float)(100 * Math.Sin(angle))),
            });
        }
    }

    return ev;
}

foreach (int sides in new[] { 2, 3, 4, 5, 8 })
{
    EvfEvent prism = Prism(sides);
    EvfEvent? hit = Pal4BlockCollision.FindCrossedTrigger([prism],
        new Vector3(0, 25, -1000), new Vector3(0, 25, 1000));
    Check(hit == prism, $"{sides * 2}-corner EVF prism is hit by a crossing segment");
}

Check(Pal4BlockCollision.FindCrossedTrigger([Prism(4)],
    new Vector3(1000, 25, -1000), new Vector3(1000, 25, 1000)) == null,
    "EVF prism ignores a segment outside the volume");

EvfEvent helperVolume = Prism(4);
helperVolume.Function.Function = "";
Check(Pal4BlockCollision.FindCrossedTrigger([helperVolume],
    new Vector3(0, 25, -1000), new Vector3(0, 25, 1000)) == null,
    "EVF helper volume without a script function is not a trigger");

Pal4RegressionChecks.Run(Check);
Pal4DecisionChecks.Run(Check);
Pal4GateDirectionChecks.Run(Check);
Pal4GpuBillboardChecks.Run(Check);
Pal4SavePointEffectChecks.Run(Check);
Pal4PartyAndPropChecks.Run(Check);
Pal4PlatformChecks.Run(Check);
if (Environment.GetEnvironmentVariable("PAL4_EFFECT_AUDIT") is { Length: > 0 }) Pal4EffectAudit.Run();
Pal4EffectChecks.Run(Check);
Pal4SoundChecks.Run(Check);
Pal4AudioChecks.Run(Check);
Pal4WeaponChecks.Run(Check);
Pal4SkinChecks.Run(Check);
Pal4WaterChecks.Run(Check);
PalRenderChecks.Run(Check);
Pal4InstanceChecks.Run(Check);
Pal4MainlineChecks.Run(Check);

Console.WriteLine(failures == 0
    ? $"all {checks} PAL4 checks passed"
    : $"{failures} of {checks} PAL4 checks FAILED");
return failures == 0 ? 0 : 1;
