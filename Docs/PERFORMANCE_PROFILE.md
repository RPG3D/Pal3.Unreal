# Cross-view performance profile HUD

Shared implementation:

- `ModelController/Pal.UI/PerformanceProfile.cs` — modes (`Off` / `Basic` / `Detail` / `Full`), 150-frame history, 250 ms wall-clock windows, formatting, story timings, `PerformanceProfileHost`.
- `ModelController/Pal.UI/PerformanceHudLayout.cs` — shared JSON layout and RGBA frame-time graph for Godot, Unity and Unreal. [PerformancePresenter](../View/Shared/Pal.UI.Frontend/PerformancePresenter.cs) updates the visible rows from the host metrics.
- Trigger: `F3`, three-finger tap, or the pause/menu stats entry (three fingers avoid Unreal's four-finger console popup).
- Environment override: `DOTNETPAL_PROFILE=1|detail|full` (Godot also accepts legacy `PAL5_GODOT_STATS`).

`Process max` and `Physics max` are the maximum values observed during the current 250 ms sample window in all three views.

## Data sources

| Row | Godot | Unity (`ProfilerRecorder` unless noted) | Unreal (`UPalPerformanceHelper`, native C++) |
| --- | --- | --- | --- |
| Process max | max of `Performance.TimeProcess` over window | max of Render / `CPU Main Thread Frame Time` | max of `GGameThreadTime` over window |
| Physics max | max of `Performance.TimePhysicsProcess` over window | max of PlayerLoop / `FixedUpdate.PhysicsFixedUpdate` | max of wall time between Chaos `OnPhysScenePreTick` and `OnPhysScenePostTick` |
| Render CPU | `RenderingServer.ViewportGetMeasuredRenderTimeCpu(viewport) + GetFrameSetupTimeCpu()` | Render / `CPU Render Thread Frame Time` | `GRenderThreadTime` |
| Viewport GPU | `RenderingServer.ViewportGetMeasuredRenderTimeGpu(viewport)` | Render / `GPU Frame Time` (requires `enableFrameTimingStats: 1`) | `RHIGetGPUFrameCycles(0)` |
| Draw calls | `Performance.RenderTotalDrawCallsInFrame` | Render / `Draw Calls Count` | `GNumDrawCallsRHI[0]` |
| Primitives | `Performance.RenderTotalPrimitivesInFrame` | Render / `Triangles Count` | `GNumPrimitivesDrawnRHI[0]` |
| VRAM | `Performance.RenderVideoMemUsed` | `Texture.currentTextureMemory` + Render / `Render Textures Bytes` | `RHIGetMemoryStats().UsedLocal`; fallback to `RHIGetTextureMemoryStats` sum |
| RAM / peak | `WorkingSet64` / `PeakWorkingSet64`; `/proc/self/status` `VmRSS` / `VmHWM` on Linux/Android | same OS process counters; `App Resident Memory` fallback | `FPlatformMemory::GetStats()` `UsedPhysical` / `PeakUsedPhysical` |
| C# heap | `GC.GetTotalMemory(false)` | `GC.GetTotalMemory(false)`; `GC Used Memory` fallback | `GC.GetTotalMemory(false)` |
| Viewport | `GetViewportRect().Size` | `Screen.width` × `Screen.height` | `UWidgetLayoutLibrary.ViewportSize` |

## API accuracy notes

- **Unity VRAM**: Unity Release Players expose no per-process VRAM API. `Profiler.GetAllocatedMemoryForGraphicsDriver()` returns 0 outside development builds, and Render / `Video Memory Bytes` reports total GPU capacity on this machine (16337 MiB), not usage, so neither is used. The VRAM row intentionally reports engine-tracked GPU texture + render-target memory instead. On Android, GPU memory is part of the unified process RAM and is also reflected in `/proc/self/status` `VmRSS`.
- **Unity frame timing**: `ProjectSettings.asset` sets `enableFrameTimingStats: 1`; without it GPU/CPU frame timing counters are unavailable.
- **Unreal Physics**: timing is wall-clock around the Chaos scene pre/post tick delegates registered from `FPalUnrealModule`; no physics subsystem tick is synthesized.
- **Unreal memory**: `FPlatformMemory::GetStats()` reports the whole process, so in PIE it includes the editor process. VRAM falls back to texture memory when the RHI cache is empty in non-STATS builds.
- **Godot**: viewport render-time measurement is enabled while the HUD is visible (`RenderingServer.ViewportSetMeasureRenderTime`).
