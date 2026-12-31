// ---------------------------------------------------------------------------------------------
//  Copyright (c) 2021-2025, Jiaqi (0x7c13) Liu. All rights reserved.
//  See LICENSE file in the project root for license information.
// ---------------------------------------------------------------------------------------------

using System.Diagnostics;

namespace Pal3.Presentation;

// Simulation pauses during scene loads. Trigger and autosave deadlines use monotonic real time.
internal static class GameClock
{
    private static readonly Stopwatch RealTime = Stopwatch.StartNew();
    public static double RealSeconds => RealTime.Elapsed.TotalSeconds;
    public static double Seconds { get; private set; }
    public static float DeltaTime { get; private set; }

    public static void Reset()
    {
        RealTime.Restart();
        Seconds = 0;
        DeltaTime = 0;
    }

    public static void Tick(float deltaTime)
    {
        DeltaTime = deltaTime;
        Seconds += deltaTime;
    }
}
