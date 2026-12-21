#include "RuntimeMipProvider.h"
#include "RuntimeTextureDecode.h"
#include "RuntimeAssetStore.h"
#include "Engine/Texture2D.h"
#include "Streaming/TextureMipDataProvider.h"
#include "ContentStreaming.h"
#include "RHI.h"

namespace RuntimeTexture
{
	static TAtomic<uint32> Failures{0};
	uint32 FailedMipReads() { return Failures.Load(); }

	class FMipRequest final : public FTextureMipDataProvider
	{
		TSharedRef<const FMipSource> Source;
		bool bSuccess = false;
	public:
		FMipRequest(UTexture* Owner, TSharedRef<const FMipSource> InSource)
			: FTextureMipDataProvider(Owner, ETickState::Init, ETickThread::Async), Source(MoveTemp(InSource)) {}

		virtual void Init(const FTextureUpdateContext&, const FTextureUpdateSyncOptions&) override
		{
			AdvanceTo(ETickState::GetMips, ETickThread::Async);
		}

		virtual int32 GetMips(const FTextureUpdateContext&, int32 First, const FTextureMipInfoArray& Infos,
			const FTextureUpdateSyncOptions&) override
		{
			TRACE_CPUPROFILER_EVENT_SCOPE(RuntimeTexture_ReadMips);
			bSuccess = First >= 0 && First < CurrentFirstLODIdx && CurrentFirstLODIdx <= Source->FirstResident
				&& Infos.IsValidIndex(CurrentFirstLODIdx-1);
			TArray<TArrayView<uint8>, TInlineAllocator<MAX_TEXTURE_MIP_COUNT>> Destinations;
			TArray<TArray<uint8>, TInlineAllocator<MAX_TEXTURE_MIP_COUNT>> Staging;
			for (int32 I=First; bSuccess && I<CurrentFirstLODIdx; ++I)
			{
				const FTextureMipInfo& Mip = Infos[I];
				const uint32 W = FMath::Max(1u,Source->Width >> I), H = FMath::Max(1u,Source->Height >> I);
				const uint32 Rows = FMath::Max(1u,H/4);
				const int32 Size = Source->Offsets[I+1]-Source->Offsets[I];
				const uint32 RowBytes = Size / Rows;
				const uint32 Pitch = Mip.RowPitch ? Mip.RowPitch : RowBytes;
				bSuccess = Mip.DestData && Mip.Format == Source->Format && Mip.SizeX == W &&
					Mip.SizeY == H && Pitch >= RowBytes && (!Mip.DataSize || Mip.DataSize >= uint64(Rows-1)*Pitch+RowBytes);
				if (!bSuccess) break;
				auto& Packed = Staging.AddDefaulted_GetRef();
				if (Pitch == RowBytes)
					Destinations.Add(MakeArrayView(static_cast<uint8*>(Mip.DestData),Size));
				else
				{
					Packed.SetNumUninitialized(Size);
					Destinations.Add(MakeArrayView(Packed));
				}
			}
			if (bSuccess) bSuccess = Source->Read(Source->Offsets[First],Destinations);
			for (int32 J=0; bSuccess && J<Staging.Num(); ++J)
			{
				if (Staging[J].IsEmpty()) continue;
				const auto& Mip = Infos[First+J];
				const uint32 Rows = FMath::Max(1u,uint32(Mip.SizeY)/4);
				const uint32 RowBytes = Staging[J].Num()/Rows;
				for (uint32 Y=0; Y<Rows; ++Y)
					FMemory::Memcpy(static_cast<uint8*>(Mip.DestData) + uint64(Y)*Mip.RowPitch,
						Staging[J].GetData() + Y*RowBytes, RowBytes);
			}
			// Claim the mip even on failure. PollMips cancels the replacement
			// instead of sending this transient texture to DDC or cooked IO.
			if (!bSuccess) ++Failures;
			AdvanceTo(ETickState::PollMips, ETickThread::Async);
			return CurrentFirstLODIdx;
		}

		virtual bool PollMips(const FTextureUpdateSyncOptions&) override
		{
			AdvanceTo(ETickState::Done, ETickThread::None);
			return bSuccess;
		}
		virtual void CleanUp(const FTextureUpdateSyncOptions&) override {}
		virtual void Cancel(const FTextureUpdateSyncOptions&) override {}
		virtual ETickThread GetCancelThread() const override { return ETickThread::None; }
	};

	UTexture2D* CreateStreamable(const FPrepared& Tail, FMipReader Read)
	{
		check(IsInGameThread());
		const int32 W = Tail.Info.Width, H = Tail.Info.Height, Count = Tail.Info.MipCount;
		const int32 Bias = Tail.SourceMipBias;
		if (Bias<0 || Bias>1 || !Read || !GRHISupportsTextureStreaming || !Tail.Info.bBlockCompressed ||
			!IStreamingManager::Get().IsRenderAssetStreamingEnabled(EStreamableRenderAssetType::Texture) ||
			(Tail.Format != PF_DXT1 && Tail.Format != PF_DXT3 && Tail.Format != PF_DXT5 && Tail.Format != PF_BC5) ||
			W < 4 || H < 4 || FMath::Max(W,H) > (FMath::Min(8192, int32(GetMax2DTextureDimension())) >> Bias) ||
			!FMath::IsPowerOfTwo(W) || !FMath::IsPowerOfTwo(H) ||
			Count < 1 || Count > int32(FMath::FloorLog2(uint32(FMath::Max(W,H)))) + 1 ||
			Tail.Offsets.Num() != Count + 1 || Tail.Offsets[0] < 0 || Tail.Offsets.Last() > Tail.Blocks.Num()) return nullptr;
		const uint32 Block = GPixelFormats[Tail.Format].BlockBytes;
		for (int32 I=0; I<Count; ++I)
		{
			int32 Bytes = FMath::Max(1,W >> (I+2)) * FMath::Max(1,H >> (I+2)) * Block;
			if (Tail.Offsets[I+1] < Tail.Offsets[I] || Tail.Offsets[I+1]-Tail.Offsets[I] != Bytes) return nullptr;
		}
		// A DDS may intentionally stop at 1/4 resolution. Keep the original
		// level numbering and always leave at least one authored mip resident.
		int32 FirstResident = 0;
		while (FirstResident+1 < Count+Bias &&
			((FMath::Max(W,H) << Bias) >> FirstResident) > 128 &&
			((FMath::Min(W,H) << Bias) >> (FirstResident+1)) >= 4)
			++FirstResident;
		if (FirstResident<=0 || FirstResident<Bias) return nullptr;
		const uint32 Width = W << Bias, Height = H << Bias;
		TArray<int32> Offsets{0};
		for (int32 I=0; I<FirstResident; ++I)
			Offsets.Add(Offsets.Last() + FMath::Max(1u,Width >> (I+2))*FMath::Max(1u,Height >> (I+2))*Block);
		const FName Name = MakeUniqueObjectName(GetTransientPackage(),UTexture2D::StaticClass(),TEXT("RuntimeStream"));
		auto* Texture = NewObject<UTexture2D>(GetTransientPackage(), Name, RF_Transient);
		auto* Platform = new FTexturePlatformData();
		Texture->SetPlatformData(Platform);
		Platform->SizeX = Width;
		Platform->SizeY = Height;
		Platform->SetNumSlices(1);
		Platform->PixelFormat = Tail.Format;
		for (int32 I=0; I<FirstResident; ++I)
			Platform->Mips.Add(new FTexture2DMipMap(FMath::Max(1u,Width>>I),FMath::Max(1u,Height>>I),1));
		for (int32 I=FirstResident-Bias; I<Count; ++I)
		{
			auto* Mip = new FTexture2DMipMap(FMath::Max(1,W>>I), FMath::Max(1,H>>I), 1);
			Platform->Mips.Add(Mip);
			int32 Bytes = Tail.Offsets[I+1]-Tail.Offsets[I];
			Mip->BulkData.Lock(LOCK_READ_WRITE);
			FMemory::Memcpy(Mip->BulkData.Realloc(Bytes), Tail.Blocks.GetData()+Tail.Offsets[I], Bytes);
			Mip->BulkData.Unlock();
		}
		Texture->SRGB = Tail.bSRGB;
		auto* Provider = NewObject<URuntimeMipProvider>(Texture);
		Provider->Source = MakeShared<FMipSource>(FMipSource{MoveTemp(Read),Width,Height,FirstResident,MoveTemp(Offsets),Tail.Format});
		Texture->AddAssetUserData(Provider);
		return RuntimeAssetStore::RegisterTexture(Texture, true);
	}
}

FTextureMipDataProvider* URuntimeMipProvider::AllocateMipDataProvider(UTexture* Asset)
{
	return new RuntimeTexture::FMipRequest(Asset, Source.ToSharedRef());
}

FStreamableRenderResourceState URuntimeMipProvider::GetResourcePostInitState(const UTexture* Owner, bool bAllowStreaming)
{
	const int32 N = CastChecked<UTexture2D>(Owner)->GetPlatformData()->Mips.Num();
	FStreamableRenderResourceState State;
	State.bSupportsStreaming = bAllowStreaming;
	State.AssetLODBias = bAllowStreaming ? 0 : Source->FirstResident;
	State.MaxNumLODs = State.NumNonOptionalLODs = N - State.AssetLODBias;
	State.NumResidentLODs = State.NumRequestedLODs = State.NumNonStreamingLODs = N-Source->FirstResident;
	return State;
}

bool URuntimeMipProvider::GetInitialMipData(int32 First, TArrayView<void*> Data, TArrayView<int64> Sizes, FStringView)
{
	auto& Mips = GetTypedOuter<UTexture2D>()->GetPlatformData()->Mips;
	if (First!=Source->FirstResident || Data.Num()!=Mips.Num()-First || (Sizes.Num() && Sizes.Num()!=Data.Num())) return false;
	for (int32 I=0; I<Data.Num(); ++I)
	{
		auto& Bulk = Mips[I+First].BulkData;
		if (Sizes.Num()) Sizes[I] = Bulk.GetBulkDataSize();
		Bulk.GetCopy(&Data[I], false);
	}
	return true;
}
