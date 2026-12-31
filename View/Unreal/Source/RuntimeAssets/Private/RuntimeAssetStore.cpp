#include "RuntimeAssetStore.h"
#include "Misc/EngineVersionComparison.h"
#include "RuntimeTextureLibrary.h"
#include "RuntimeMipProvider.h"
#include "HAL/IConsoleManager.h"
#include "CanvasTypes.h"
#include "Containers/Ticker.h"
#include "Engine/Engine.h"
#include "Engine/Texture2D.h"
#include "ContentStreaming.h"
#include "RenderCommandFence.h"
#include "UObject/StrongObjectPtr.h"

static int32 GTexturesCreated = 0;

#if !UE_BUILD_SHIPPING
// The simple Engine stat interface also works when Test has STATS=0.
// No per-frame traversal when the overlay is off. References are owned
// by the store below and removed from this index on logical release.
static TMap<UTexture2D*,int32> GTrackedTextures;
static bool GMipStatRegistered = false;

struct FRuntimeMipSnapshot
{
	int64 Resident = 0, Full = 0;
	int32 Counts[MAX_TEXTURE_MIP_COUNT] = {};
	int32 In = 0, Out = 0, Streamable = 0, Fixed = 0, Pending = 0;

	explicit FRuntimeMipSnapshot(bool bMeasure = false)
	{
		check(IsInGameThread());
		for (auto [Texture,Bias] : GTrackedTextures)
		{
			const auto& State = Texture->GetStreamableResourceState();
			if (State.bSupportsStreaming)
			{
				++Streamable;
				In += State.NumRequestedLODs > State.NumResidentLODs;
				Out += State.NumRequestedLODs < State.NumResidentLODs;
			}
			else ++Fixed;
			const int32 First = Bias + State.AssetLODBias + State.MaxNumLODs - State.NumResidentLODs;
			if (!State.NumResidentLODs || First<0 || First>=MAX_TEXTURE_MIP_COUNT) ++Pending;
			else
			{
				++Counts[First];
				if (bMeasure)
				{
#if UE_VERSION_OLDER_THAN(5, 9, 0)
					// UE 5.7 exports the enum API. Use its resident and LOD-biased memory estimates.
					Resident += Texture->CalcTextureMemorySizeEnum(TMC_ResidentMips);
					Full += Texture->CalcTextureMemorySizeEnum(TMC_AllMipsBiased);
#else
					Resident += Texture->CalcTextureMemorySize(State.NumResidentLODs);
					Full += Texture->CalcTextureMemorySize(State.MaxNumLODs);
#endif
				}
			}
		}
	}

	FString Levels() const
	{
		FString Line = TEXT("RuntimeMips");
		for (int32 I=0; I<MAX_TEXTURE_MIP_COUNT; ++I)
			if (I<=3 || Counts[I]) Line.Appendf(TEXT("  mip%d=%d"),I,Counts[I]);
		return Line;
	}

	FString Activity() const
	{
		return FString::Printf(TEXT("fixed=%d  streamable=%d  in=%d  out=%d  pending=%d  failures=%u"),
			Fixed,Streamable,In,Out,Pending,RuntimeTexture::FailedMipReads());
	}
};

static FAutoConsoleCommand GMipDump(TEXT("RuntimeAssets.Mips"), TEXT("Print runtime texture residency by source mip."),
	FConsoleCommandDelegate::CreateLambda([]
	{
		const FRuntimeMipSnapshot Snapshot(true);
		UE_LOG(LogTemp, Display, TEXT("%s  %s  residentMiB=%.1f fullMiB=%.1f"),*Snapshot.Levels(),*Snapshot.Activity(),Snapshot.Resident/1048576.,Snapshot.Full/1048576.);
	}));

static int32 DrawRuntimeMips(UWorld*, FViewport*, FCanvas* Canvas, int32 X, int32 Y, const FVector*, const FRotator*)
{
	const FRuntimeMipSnapshot Snapshot;
	Canvas->DrawShadowedString(X,Y,Snapshot.Levels(),GEngine->GetSmallFont(),FLinearColor::Yellow);
	Canvas->DrawShadowedString(X,Y+20,Snapshot.Activity(),GEngine->GetSmallFont(),FLinearColor::White);
	return Y+40;
}

static void RegisterMipStat()
{
	if (!GMipStatRegistered && GEngine)
	{
		GEngine->AddEngineStat(TEXT("STAT_RuntimeMips"),TEXT("STATCAT_Engine"),
			FText::FromString(TEXT("Runtime texture residency by source mip")),
			UEngine::FEngineStatRender::CreateStatic(DrawRuntimeMips));
		GMipStatRegistered = true;
	}
}
#endif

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
#if !UE_BUILD_SHIPPING
	if (auto* Texture = Cast<UTexture2D>(Asset)) GTrackedTextures.Remove(Texture);
#endif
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

UTexture2D* RuntimeAssetStore::RegisterTexture(UTexture2D* Texture, bool bStreamable, int32 SourceMipBias)
{
	check(IsInGameThread());
	if (!Texture) return nullptr;
	// Preserve the uploader's color space. Plain transient textures default to sRGB.
	Texture->NeverStream = !bStreamable;
	Texture->UpdateResource();
	Retain(Texture);
#if !UE_BUILD_SHIPPING
	RegisterMipStat();
	GTrackedTextures.Add(Texture,FMath::Clamp(SourceMipBias,0,int32(MAX_TEXTURE_MIP_COUNT-1)));
#endif
	++GTexturesCreated;
	return Texture;
}

int32 URuntimeTextureLibrary::GetRuntimeMipActivity(int32& Pending, int32& ResidentLevels)
{
	check(IsInGameThread());
	int32 Count = 0;
	Pending = ResidentLevels = 0;
	for (const auto& Entry : GRetainedAssets)
	{
		const UTexture2D* Texture = Cast<UTexture2D>(Entry.Key);
		if (!Texture) continue;
		const auto& State = Texture->GetStreamableResourceState();
		if (!State.bSupportsStreaming) continue;
		++Count;
		ResidentLevels += State.NumResidentLODs;
		// The budget pass can already have chosen a finer mip before IO begins.
		if (Texture->bHasStreamingUpdatePending || State.NumResidentLODs != State.NumRequestedLODs ||
			Texture->HasPendingInitOrStreaming())
			++Pending;
	}
	return Count;
}

FString URuntimeTextureLibrary::GetRuntimeMipBudget()
{
	check(IsInGameThread());
	int64 Used = 0, Wanted = 0, Tail = 0, Full = 0, Characters = 0, Fixed = 0;
	int32 Count = 0, Priority = 0, Expanded = 0;
	for (const auto& Entry : GRetainedAssets)
	{
		const UTexture2D* T = Cast<UTexture2D>(Entry.Key);
		if (!T) continue;
		const auto& S = T->GetStreamableResourceState();
#if UE_VERSION_OLDER_THAN(5, 9, 0)
		auto Bytes = [T](int32 N) -> int64
		{
			const int32 Count = T->GetNumMips();
			int64 Size = 0;
			for (int32 Mip = FMath::Max(0, Count - N); Mip < Count; ++Mip)
				Size += GPixelFormats[T->GetPixelFormat()].Get2DImageSizeInBytes(
					FMath::Max(1, T->GetSizeX() >> Mip), FMath::Max(1, T->GetSizeY() >> Mip));
			return Size;
		};
#else
		auto Bytes = [T](int32 N) -> int64 { return N>0 ? FMath::Max(0,T->CalcTextureMemorySize(N)) : 0; };
#endif
		if (!S.bSupportsStreaming)
		{
			Fixed += Bytes(S.NumResidentLODs);
			continue;
		}
		++Count;
		const int64 Current = Bytes(S.NumResidentLODs);
		Used += Current;
		Wanted += Bytes(S.NumRequestedLODs);
		Tail += Bytes(S.NumNonStreamingLODs);
		Full += Bytes(S.MaxNumLODs);
		if (T->GetPixelFormat()==PF_B8G8R8A8) ++Expanded;
		if (T->LODGroup==TEXTUREGROUP_Character || T->LODGroup==TEXTUREGROUP_CharacterNormalMap)
		{
			Characters += Current;
			++Priority;
		}
	}
	int64 Pool = 0, Need = 0, Over = 0;
	if (IStreamingManager::Get().IsRenderAssetStreamingEnabled(EStreamableRenderAssetType::Texture))
	{
		auto& Manager = IStreamingManager::Get().GetTextureStreamingManager();
		Pool = Manager.GetPoolSize();
		Need = Manager.GetRequiredPoolSize();
		Over = Manager.GetMemoryOverBudget();
	}
	constexpr double MiB = 1024.*1024.;
	return FString::Printf(TEXT("streamable=%d priority=%d expanded=%d residentMiB=%.2f requestedMiB=%.2f tailMiB=%.2f fullMiB=%.2f priorityMiB=%.2f fixedMiB=%.2f enginePoolMiB=%.2f engineNeedMiB=%.2f engineOverMiB=%.2f"),
		Count, Priority, Expanded, Used/MiB, Wanted/MiB, Tail/MiB, Full/MiB, Characters/MiB, Fixed/MiB, Pool/MiB, Need/MiB, Over/MiB);
}

FString RuntimeAssetStore::Stats(int32 Binds)
{
	return FString::Printf(TEXT("texCreated=%d binds=%d retained=%d pendingRelease=%d"),
		GTexturesCreated, Binds, GRetainedAssets.Num(), GPendingRelease.Num() + GFencedRelease.Num());
}

void ShutdownRuntimeAssetStore()
{
#if !UE_BUILD_SHIPPING
	if (GMipStatRegistered && GEngine && GEngine->IsEngineStat(TEXT("RuntimeMips")))
		GEngine->RemoveEngineStat(TEXT("STAT_RuntimeMips"));
	GMipStatRegistered=false;
	GTrackedTextures.Reset();
#endif
	FTSTicker::RemoveTicker(GReleaseTicker);
	GReleaseTicker.Reset();
	GFencedRelease.Reset();
	GPendingRelease.Reset();
	GRetainedAssets.Reset();
}
