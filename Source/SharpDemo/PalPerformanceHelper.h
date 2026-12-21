// PalPerformanceHelper.h — engine statistics exposed to the cross-view profile HUD.
// CPU/GPU timings, draw counters and memory come from UE's own frame/RHI/Chaos systems.
#pragma once

#include "CoreMinimal.h"
#include "Kismet/BlueprintFunctionLibrary.h"
#include "PalPerformanceHelper.generated.h"

UCLASS()
class SHARPDEMO_API UPalPerformanceHelper : public UBlueprintFunctionLibrary
{
	GENERATED_BODY()

public:
	/**
	 * Per-frame engine timings and RHI draw counters (cheap; call every frame).
	 * GameThreadMs: game thread active CPU time last frame (GGameThreadTime).
	 * RenderThreadMs / RhiThreadMs: render/RHI thread active CPU time last frame.
	 * GpuFrameMs: GPU frame time from RHI timestamp (0 when unsupported).
	 * PhysicsMs: wall time between Chaos physics start/end tick delegates.
	 */
	UFUNCTION(BlueprintCallable, Category = "SharpDemo|Performance")
	static void GetFrameStats(
		float& GameThreadMs,
		float& RenderThreadMs,
		float& RhiThreadMs,
		float& GpuFrameMs,
		float& PhysicsMs,
		int32& DrawCalls,
		int32& Primitives);

	/**
	 * Process/platform memory (sample at the profile refresh cadence).
	 * UsedPhysicalBytes / PeakUsedPhysicalBytes: FPlatformMemory::GetStats().
	 * VramUsedBytes: RHI local GPU memory usage (RHIGetMemoryStats); texture
	 * memory sum when the RHI cache is unavailable in non-STATS builds.
	 */
	UFUNCTION(BlueprintCallable, Category = "SharpDemo|Performance")
	static void GetMemoryStats(
		int64& UsedPhysicalBytes,
		int64& PeakUsedPhysicalBytes,
		int64& VramUsedBytes);

	static void RegisterPhysicsHooks();
	static void UnregisterPhysicsHooks();
};
