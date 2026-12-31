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
				const uint32 Rows = Source->bExpand ? H : FMath::Max(1u,H/4);
				const int32 Size = Source->Offsets[I+1]-Source->Offsets[I];
				const uint32 RowBytes = Source->bExpand ? W*4 : Size / Rows;
				const auto Target = Source->bExpand ? PF_B8G8R8A8 : Source->Format;
				const uint32 Pitch = Mip.RowPitch ? Mip.RowPitch : RowBytes;
				bSuccess = Mip.DestData && Mip.Format == Target && Mip.SizeX == W &&
					Mip.SizeY == H && Pitch >= RowBytes && (!Mip.DataSize || Mip.DataSize >= uint64(Rows-1)*Pitch+RowBytes);
				if (!bSuccess) break;
				auto& Packed = Staging.AddDefaulted_GetRef();
				if (!Source->bExpand && Pitch == RowBytes)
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
				FImage Decoded;
				const uint8* Pixels = Staging[J].GetData();
				if (Source->bExpand)
				{
					bSuccess = ExpandStreamMip(Source->Format,Source->bEncodeLinear,
						Mip.SizeX,Mip.SizeY,Staging[J],Decoded);
					if (!bSuccess) break;
					Pixels = Decoded.RawData.GetData();
				}
				const uint32 Rows = Source->bExpand ? uint32(Mip.SizeY) : FMath::Max(1u,uint32(Mip.SizeY)/4);
				const uint32 RowBytes = Source->bExpand ? uint32(Mip.SizeX)*4 : Staging[J].Num()/Rows;
				const uint32 Pitch = Mip.RowPitch ? Mip.RowPitch : RowBytes;
				for (uint32 Y=0; Y<Rows; ++Y)
					FMemory::Memcpy(static_cast<uint8*>(Mip.DestData) + uint64(Y)*Pitch,
						Pixels + Y*RowBytes, RowBytes);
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
		if (Tail.FirstSourceMip<0 || Tail.SourceMipBias<Tail.FirstSourceMip || Tail.SourceMipBias>13) return nullptr;
		const int32 Bias = Tail.SourceMipBias - Tail.FirstSourceMip;
		if (!Read || !GRHISupportsTextureStreaming || (!Tail.Info.bBlockCompressed && !Tail.bExpand) ||
			!IStreamingManager::Get().IsRenderAssetStreamingEnabled(EStreamableRenderAssetType::Texture) ||
			(Tail.Format != PF_DXT1 && Tail.Format != PF_DXT3 && Tail.Format != PF_DXT5 && Tail.Format != PF_BC5) ||
			W < 4 || H < 4 || FMath::Max(W,H) > (FMath::Min(8192, int32(GetMax2DTextureDimension())) >> Bias) ||
			!FMath::IsPowerOfTwo(W) || !FMath::IsPowerOfTwo(H) ||
			Count != int32(FMath::FloorLog2(uint32(FMath::Max(W,H)))) + 1 ||
			Tail.Offsets.Num() != Count + 1 || Tail.Offsets[0] < 0 || Tail.Offsets.Last() > Tail.Blocks.Num()) return nullptr;
		// Source block size is independent of native BC support.
		const uint32 Block = Tail.Format==PF_DXT1 ? 8 : 16;
		for (int32 I=0; I<Count; ++I)
		{
			int32 Bytes = FMath::Max(1,W >> (I+2)) * FMath::Max(1,H >> (I+2)) * Block;
			if (Tail.Offsets[I+1] < Tail.Offsets[I] || Tail.Offsets[I+1]-Tail.Offsets[I] != Bytes) return nullptr;
		}
		// Keep at most 128 pixels on the longest side permanently available.
		// Only the tail has BulkData. UE controls all higher-resolution levels.
		const int32 FirstResident = Count + Bias - 8;
		// A supplied 128px mobile fallback can still stream its original 256px level.
		if (FirstResident<=0 || FirstResident<Bias) return nullptr;
		const uint32 Width = W << Bias, Height = H << Bias;
		if (Tail.bExpand && uint64(Width)*Height>16777216) return nullptr;
		int64 Start = 0;
		for (int32 I=Tail.FirstSourceMip; I>0; --I)
		{
			const int64 MW = int64(Width)<<I, MH = int64(Height)<<I;
			if (MW>16384 || MH>16384) return nullptr;
			Start += FMath::Max<int64>(1,MW/4)*FMath::Max<int64>(1,MH/4)*Block;
		}
		TArray<int32> Offsets{int32(Start)};
		for (int32 I=0; I<FirstResident; ++I)
			Offsets.Add(Offsets.Last() + FMath::Max(1u,Width >> (I+2))*FMath::Max(1u,Height >> (I+2))*Block);
		const FName Name = MakeUniqueObjectName(GetTransientPackage(),UTexture2D::StaticClass(),TEXT("RuntimeStream"));
		auto* Texture = NewObject<UTexture2D>(GetTransientPackage(), Name, RF_Transient);
		auto* Platform = new FTexturePlatformData();
		Texture->SetPlatformData(Platform);
		Platform->SizeX = Width;
		Platform->SizeY = Height;
		Platform->SetNumSlices(1);
		Platform->PixelFormat = Tail.bExpand ? PF_B8G8R8A8 : Tail.Format;
		for (int32 I=0; I<FirstResident; ++I)
			Platform->Mips.Add(new FTexture2DMipMap(FMath::Max(1u,Width>>I),FMath::Max(1u,Height>>I),1));
		for (int32 I=FirstResident-Bias; I<Count; ++I)
		{
			auto* Mip = new FTexture2DMipMap(FMath::Max(1,W>>I), FMath::Max(1,H>>I), 1);
			Platform->Mips.Add(Mip);
			int32 Bytes = Tail.Offsets[I+1]-Tail.Offsets[I];
			const uint8* Pixels = Tail.Blocks.GetData()+Tail.Offsets[I];
			FImage Decoded;
			if (Tail.bExpand)
			{
				if (!ExpandStreamMip(Tail.Format,Tail.bEncodeLinear,Mip->SizeX,Mip->SizeY,
					MakeArrayView(Pixels,Bytes),Decoded)) return nullptr;
				Pixels = Decoded.RawData.GetData();
				Bytes = int32(Decoded.RawData.Num());
			}
			Mip->BulkData.Lock(LOCK_READ_WRITE);
			FMemory::Memcpy(Mip->BulkData.Realloc(Bytes), Pixels, Bytes);
			Mip->BulkData.Unlock();
		}
		Texture->SRGB = Tail.bSRGB;
		if (Tail.bCharacterPriority)
			Texture->LODGroup = Tail.Format==PF_BC5 ? TEXTUREGROUP_CharacterNormalMap : TEXTUREGROUP_Character;
		auto* Provider = NewObject<URuntimeMipProvider>(Texture);
		Provider->Source = MakeShared<FMipSource>(FMipSource{MoveTemp(Read),Width,Height,FirstResident,MoveTemp(Offsets),Tail.Format,Tail.bExpand,Tail.bEncodeLinear});
		Texture->AddAssetUserData(Provider);
		return RuntimeAssetStore::RegisterTexture(Texture,true,Tail.FirstSourceMip);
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
