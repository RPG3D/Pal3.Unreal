#pragma once

#include "CoreMinimal.h"
#include "Engine/TextureAllMipDataProviderFactory.h"
#include "RuntimeMipProvider.generated.h"

namespace RuntimeTexture
{
	struct FPrepared;

	// The reader may run on a streaming worker. It must own its source
	// descriptor, not a UObject, managed delegate or borrowed byte array.
	// One contiguous source range, scattered into UE's per-level allocations.
	using FMipTargets = TConstArrayView<TArrayView<uint8>>;
	using FMipReader = TFunction<bool(int32, FMipTargets)>;
	struct FMipSource
	{
		FMipReader Read;
		uint32 Width, Height;
		int32 FirstResident;
		TArray<int32> Offsets;
		EPixelFormat Format;
		bool bExpand;
		bool bEncodeLinear;
	};

	// Read offsets are relative to the original first surface, excluding the DDS header.
	UTexture2D* CreateStreamable(const FPrepared& Tail, FMipReader Read);
	uint32 FailedMipReads();
}

UCLASS(Transient)
class URuntimeMipProvider final : public UTextureAllMipDataProviderFactory
{
	GENERATED_BODY()
public:
	TSharedPtr<const RuntimeTexture::FMipSource> Source;
	virtual bool WillProvideMipDataWithoutDisk() const override { return Source.IsValid(); }
	virtual FTextureMipDataProvider* AllocateMipDataProvider(UTexture* Asset) override;
	virtual FStreamableRenderResourceState GetResourcePostInitState(const UTexture* Owner, bool bAllowStreaming) override;
	virtual bool GetInitialMipData(int32 FirstMip, TArrayView<void*> Data, TArrayView<int64> Sizes, FStringView DebugContext) override;
};
