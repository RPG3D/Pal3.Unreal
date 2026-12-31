#include "PalPerformanceHelper.h"

#include "DynamicRHI.h"
#include "HAL/PlatformMemory.h"
#include "HAL/PlatformTime.h"
#include "Misc/EngineVersionComparison.h"
#include "Physics/Experimental/PhysScene_Chaos.h"
#include "PhysicsPublic.h"
#include "RHIStats.h"
#include "RenderTimer.h"

namespace
{
	// Physics timing: FPhysScene_Chaos::OnPhysScenePreTick fires in StartFrame
	// before the solver is kicked off; FChaosScene::OnPhysScenePostTick fires
	// in EndFrame after results are synced. The elapsed wall time between them
	// covers the frame's physics tick (including solver completion wait).
	TMap<FPhysScene_Chaos*, double> GPhysicsStartSeconds;
	TMap<FPhysScene_Chaos*, FDelegateHandle> GPhysicsPreHandles;
	TMap<FPhysScene_Chaos*, FDelegateHandle> GPhysicsPostHandles;
	FDelegateHandle GPhysSceneInitHandle;
	FDelegateHandle GPhysSceneTermHandle;
	double GLastPhysicsMs = 0.0;

	void OnPhysicsPreTick(FPhysScene_Chaos* Scene, float /*DeltaSeconds*/)
	{
		if (Scene)
		{
			GPhysicsStartSeconds.Add(Scene, FPlatformTime::Seconds());
		}
	}

	void OnPhysicsPostTick(FChaosScene* Scene)
	{
		FPhysScene_Chaos* ChaosScene = static_cast<FPhysScene_Chaos*>(Scene);
		if (!ChaosScene) return;
		if (double* Start = GPhysicsStartSeconds.Find(ChaosScene))
		{
			GLastPhysicsMs = FMath::Max(0.0, (FPlatformTime::Seconds() - *Start) * 1000.0);
			GPhysicsStartSeconds.Remove(ChaosScene);
		}
	}

	void AttachPhysicsScene(FPhysScene* Scene)
	{
		FPhysScene_Chaos* ChaosScene = static_cast<FPhysScene_Chaos*>(Scene);
		if (!ChaosScene || GPhysicsPreHandles.Contains(ChaosScene)) return;
		GPhysicsPreHandles.Add(ChaosScene,
			ChaosScene->OnPhysScenePreTick.AddStatic(&OnPhysicsPreTick));
		GPhysicsPostHandles.Add(ChaosScene,
			ChaosScene->OnPhysScenePostTick.AddStatic(&OnPhysicsPostTick));
	}

	void DetachPhysicsScene(FPhysScene* Scene)
	{
		FPhysScene_Chaos* ChaosScene = static_cast<FPhysScene_Chaos*>(Scene);
		if (!ChaosScene) return;
		if (FDelegateHandle* Handle = GPhysicsPreHandles.Find(ChaosScene))
		{
			ChaosScene->OnPhysScenePreTick.Remove(*Handle);
			GPhysicsPreHandles.Remove(ChaosScene);
		}
		if (FDelegateHandle* Handle = GPhysicsPostHandles.Find(ChaosScene))
		{
			ChaosScene->OnPhysScenePostTick.Remove(*Handle);
			GPhysicsPostHandles.Remove(ChaosScene);
		}
		GPhysicsStartSeconds.Remove(ChaosScene);
	}
}

void UPalPerformanceHelper::RegisterPhysicsHooks()
{
	if (!GPhysSceneInitHandle.IsValid())
	{
		GPhysSceneInitHandle = FPhysicsDelegates::OnPhysSceneInit.AddStatic(&AttachPhysicsScene);
	}
	if (!GPhysSceneTermHandle.IsValid())
	{
		GPhysSceneTermHandle = FPhysicsDelegates::OnPhysSceneTerm.AddStatic(&DetachPhysicsScene);
	}
}

void UPalPerformanceHelper::UnregisterPhysicsHooks()
{
	if (GPhysSceneInitHandle.IsValid())
	{
		FPhysicsDelegates::OnPhysSceneInit.Remove(GPhysSceneInitHandle);
		GPhysSceneInitHandle.Reset();
	}
	if (GPhysSceneTermHandle.IsValid())
	{
		FPhysicsDelegates::OnPhysSceneTerm.Remove(GPhysSceneTermHandle);
		GPhysSceneTermHandle.Reset();
	}
	for (auto& Pair : GPhysicsPreHandles)
	{
		if (Pair.Key) Pair.Key->OnPhysScenePreTick.Remove(Pair.Value);
	}
	for (auto& Pair : GPhysicsPostHandles)
	{
		if (Pair.Key) Pair.Key->OnPhysScenePostTick.Remove(Pair.Value);
	}
	GPhysicsPreHandles.Empty();
	GPhysicsPostHandles.Empty();
	GPhysicsStartSeconds.Empty();
}

void UPalPerformanceHelper::GetFrameStats(
	float& GameThreadMs,
	float& RenderThreadMs,
	float& RhiThreadMs,
	float& GpuFrameMs,
	float& PhysicsMs,
	int32& DrawCalls,
	int32& Primitives)
{
	GameThreadMs = FPlatformTime::ToMilliseconds(GGameThreadTime);
	RenderThreadMs = FPlatformTime::ToMilliseconds(GRenderThreadTime);
	RhiThreadMs = FPlatformTime::ToMilliseconds(GRHIThreadTime);
	GpuFrameMs = FPlatformTime::ToMilliseconds(RHIGetGPUFrameCycles(0));
	PhysicsMs = static_cast<float>(GLastPhysicsMs);
	DrawCalls = GNumDrawCallsRHI[0];
	Primitives = GNumPrimitivesDrawnRHI[0];
}

void UPalPerformanceHelper::GetMemoryStats(
	int64& UsedPhysicalBytes,
	int64& PeakUsedPhysicalBytes,
	int64& VramUsedBytes)
{
	const FPlatformMemoryStats Memory = FPlatformMemory::GetStats();
	UsedPhysicalBytes = static_cast<int64>(Memory.UsedPhysical);
	PeakUsedPhysicalBytes = static_cast<int64>(Memory.PeakUsedPhysical);

	VramUsedBytes = 0;
#if !UE_VERSION_OLDER_THAN(5, 9, 0)
	FRHIMemoryStats RhiMemory{};
	RHIGetMemoryStats(RhiMemory);
	VramUsedBytes = static_cast<int64>(RhiMemory.UsedLocal);
#endif
	if (VramUsedBytes <= 0)
	{
		// Shipping/STATS-disabled builds can leave the RHI memory cache empty.
		// Fall back to engine-tracked GPU texture memory rather than reporting 0.
		FTextureMemoryStats TextureMemory{};
		RHIGetTextureMemoryStats(TextureMemory);
		VramUsedBytes = static_cast<int64>(TextureMemory.StreamingMemorySize + TextureMemory.NonStreamingMemorySize);
	}
}
