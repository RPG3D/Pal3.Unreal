#include "RuntimeAssetStore.h"
#include "Containers/Ticker.h"
#include "Engine/Engine.h"
#include "Engine/Texture2D.h"
#include "RenderCommandFence.h"
#include "UObject/StrongObjectPtr.h"

static int32 GTexturesCreated = 0;

// Hold transient objects while managed code owns them. Retire released
// references in batches after the render thread has processed prior commands.
static TMap<UObject*, TStrongObjectPtr<UObject>> GRetainedAssets;
static TArray<TStrongObjectPtr<UObject>> GPendingRelease;
static TArray<TStrongObjectPtr<UObject>> GFencedRelease;
static FRenderCommandFence GReleaseFence;
static FTSTicker::FDelegateHandle GReleaseTicker;
static bool GCollectionRequested = false;
static bool GCollectAfterFence = false;

static bool TickAssetRelease(float)
{
	if (!GFencedRelease.IsEmpty() && !GReleaseFence.IsFenceComplete())
	{
		return true;
	}
	GFencedRelease.Reset();
	if (GCollectAfterFence && GEngine)
	{
		GEngine->ForceGarbageCollection(false);
	}
	GCollectAfterFence = false;

	if (GPendingRelease.IsEmpty())
	{
		if (GCollectionRequested && GEngine)
		{
			GEngine->ForceGarbageCollection(false);
		}
		GCollectionRequested = false;
		GReleaseTicker.Reset();
		return false;
	}
	Swap(GFencedRelease, GPendingRelease);
	GCollectAfterFence = GCollectionRequested;
	GCollectionRequested = false;
	GReleaseFence.BeginFence();
	return true;
}

static void ScheduleAssetReleaseTick()
{
	if (!GReleaseTicker.IsValid())
	{
		GReleaseTicker = FTSTicker::GetCoreTicker().AddTicker(FTickerDelegate::CreateStatic(&TickAssetRelease));
	}
}

void RuntimeAssetStore::Release(UObject* Asset)
{
	TStrongObjectPtr<UObject> Reference;
	if (!GRetainedAssets.RemoveAndCopyValue(Asset, Reference))
	{
		return;
	}
	GPendingRelease.Add(MoveTemp(Reference));
	ScheduleAssetReleaseTick();
}

void RuntimeAssetStore::RequestCollection()
{
	GCollectionRequested = true;
	ScheduleAssetReleaseTick();
}


void RuntimeAssetStore::Retain(UObject* Asset)
{
	check(IsInGameThread());
	if (Asset) GRetainedAssets.Emplace(Asset, TStrongObjectPtr<UObject>(Asset));
}

UTexture2D* RuntimeAssetStore::RegisterTexture(UTexture2D* Texture)
{
	check(IsInGameThread());
	if (!Texture) return nullptr;
	Texture->SRGB = true;
	Texture->NeverStream = true;
	Texture->UpdateResource();
	Retain(Texture);
	++GTexturesCreated;
	return Texture;
}

FString RuntimeAssetStore::Stats(int32 Binds)
{
	return FString::Printf(TEXT("texCreated=%d binds=%d retained=%d pendingRelease=%d"),
		GTexturesCreated, Binds, GRetainedAssets.Num(), GPendingRelease.Num() + GFencedRelease.Num());
}

void ShutdownRuntimeAssetStore()
{
	FTSTicker::RemoveTicker(GReleaseTicker);
	GReleaseTicker.Reset();
	GFencedRelease.Reset();
	GPendingRelease.Reset();
	GRetainedAssets.Reset();
}
