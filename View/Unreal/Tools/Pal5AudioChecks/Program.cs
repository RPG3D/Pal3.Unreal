using ManagedPalUnreal;
using Pal5.Core.Game;
using UnrealSharp.PalUnreal;

var data = Pal5GameData.Load(args.Single());
using var player = new Pal5AudioPlayback(data);
var id = data.Config.MusicPaths.Keys.First(key => key > 0 && data.LoadMusic(key) is { Length: > 0 });
player.PlayMusic(id, 100, 200);
Expect(0);
player.Tick(0.1f);
Expect(0.5f);
player.FadeOut(100);
Expect(0.5f);
player.Tick(0.1f);
for (int i = 0; i < 40; i++) player.Tick(0.1f);
Expect(0);
player.FadeIn(100);
player.Tick(0.1f);
Expect(1);
player.PlayMusic(0);
if (UPal3AudioHelper.IsAudioPlaying(1)) throw new Exception("Stop left music playing");
Console.WriteLine("PASS PAL5 Unreal silent loop, partial fade, resume and stop");

static void Expect(float volume)
{
    if (!UPal3AudioHelper.IsAudioPlaying(1) || Math.Abs(UPal3AudioHelper.Volume - volume) > 0.0001f)
        throw new Exception($"Expected the original handle at gain {volume}");
}

// Exercise the real adapter without a UE editor. Reject playback that would
// allow the mixer to discard a silent stream, and reject a second start.
namespace UnrealSharp.PalUnreal
{
    static class UPal3AudioHelper
    {
        static int starts;
        static bool playing;
        public static float Volume { get; private set; }
        public static int PlayAudioAtFrame(IList<byte> data, int type, float volume, int loops, int frame)
        {
            if (++starts != 1 || loops != -1 || frame != 0 || data.Count == 0)
                throw new Exception("Expected one looping track starting at frame zero");
            playing = true;
            Volume = volume;
            return starts;
        }
        public static int PlayAudio(IList<byte> data, int type, float volume, int loops) =>
            throw new Exception("PAL5 music must keep its playback clock at zero gain");
        public static void SetAudioVolume(int id, float volume)
        {
            if (!IsAudioPlaying(id)) throw new Exception("Stale audio handle");
            Volume = volume;
        }
        public static bool IsAudioPlaying(int id) => id == 1 && playing;
        public static void StopAudio(int id) { if (id == 1) playing = false; }
        public static void TickAudio() { }
    }

    static class UProjectFileLibrary
    {
        public static bool ReadBytes(string path, out IList<byte> bytes) => throw new NotSupportedException();
    }
}

namespace UnrealSharp
{
    static class Profiler
    {
        public static IDisposable TraceScope(string name) => throw new NotSupportedException();
    }
}

namespace UnrealSharp.Log
{
    static class UnrealLogger
    {
        public static void Log(string category, string message) { }
        public static void LogWarning(string category, string message) => throw new Exception(message);
    }
}
