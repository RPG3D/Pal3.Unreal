#include "RuntimeTextureLibrary.h"
#include "RuntimeTextureDecode.h"
#include "RuntimeMipProvider.h"
#include "Compression/OodleDataCompression.h"
#include "RuntimeAssetStore.h"
#include "Async/Async.h"
#include "Engine/Texture2D.h"
#include "HAL/FileManager.h"
#include "HAL/IConsoleManager.h"
#include "Modules/ModuleManager.h"
#include "RHI.h"
#include "TextureResource.h"
#include "ImageCore.h"

void ShutdownRuntimeAssetStore();

namespace RuntimeTexture
{
	static TAutoConsoleVariable<int32> CVarAllowBC(TEXT("RuntimeTexture.AllowBC"), 1,
		TEXT("Allow DDS mip uploads when the active RHI supports the compressed format. Applies to future loads."));

	static FCapabilities Capabilities()
	{
		check(IsInGameThread());
		FCapabilities Result;
		Result.MaxDimension = FMath::Min(uint32(Result.MaxDimension), GetMax2DTextureDimension());
		Result.R16F = GPixelFormats[PF_R16F].Supported && EnumHasAllFlags(GPixelFormats[PF_R16F].Capabilities,
			EPixelFormatCapabilities::Texture2D | EPixelFormatCapabilities::TextureSample |
			EPixelFormatCapabilities::TextureFilterable | EPixelFormatCapabilities::TextureMipmaps);
		if (CVarAllowBC.GetValueOnGameThread() != 0)
		{
			auto Supports = [](EPixelFormat Format)
			{
				return GPixelFormats[Format].Supported && EnumHasAllFlags(GPixelFormats[Format].Capabilities,
					EPixelFormatCapabilities::Texture2D | EPixelFormatCapabilities::TextureSample |
					EPixelFormatCapabilities::TextureFilterable | EPixelFormatCapabilities::TextureMipmaps);
			};
			Result.BC1 = Supports(PF_DXT1);
			Result.BC2 = Supports(PF_DXT3);
			Result.BC3 = Supports(PF_DXT5);
			Result.BC5 = Supports(PF_BC5);
		}
		return Result;
	}

	static FPrepared Read(const FString& Path, bool bTga, const FRuntimeTextureOptions& Options, const FCapabilities& Caps)
	{
		TRACE_CPUPROFILER_EVENT_SCOPE(RuntimeTexture_Read);
		TUniquePtr<FArchive> File(IFileManager::Get().CreateFileReader(*Path, FILEREAD_Silent));
		if (!File || File->TotalSize() < 18 || File->TotalSize() > 128 * 1024 * 1024) return {};
		TArray<uint8> Bytes;
		Bytes.SetNumUninitialized(int32(File->TotalSize()));
		File->Serialize(Bytes.GetData(), Bytes.Num());
		if (File->IsError()) return {};
		File.Reset();
		FPrepared Result;
		TRACE_CPUPROFILER_EVENT_SCOPE(RuntimeTexture_Prepare);
		if (!Decode(MoveTemp(Bytes), bTga, Options, Caps, Result)) return {};
		return Result;
	}

	static UTexture2D* Upload(const FPrepared& Prepared, FRuntimeTextureInfo& Info)
	{
		check(IsInGameThread());
		TRACE_CPUPROFILER_EVENT_SCOPE(RuntimeTexture_Upload);
		Info = {};
		if (Prepared.Format == PF_Unknown) return nullptr;
		int32 W = Prepared.Info.Width, H = Prepared.Info.Height;
		UTexture2D* Texture = UTexture2D::CreateTransient(W, H, Prepared.Format);
		if (!Texture) return nullptr;
		FTexturePlatformData& Platform = *Texture->GetPlatformData();
		for (int32 Index = 0; Index < Prepared.Info.MipCount; ++Index)
		{
			if (Index) Platform.Mips.Add(new FTexture2DMipMap(W, H, 1));
			const uint8* Source;
			int64 Size;
			if (Prepared.Info.bBlockCompressed || Prepared.Format == PF_R16F)
			{
				Source = Prepared.Blocks.GetData() + Prepared.Offsets[Index];
				Size = Prepared.Offsets[Index+1] - Prepared.Offsets[Index];
			}
			else
			{
				Source = Prepared.Images[Index].RawData.GetData();
				Size = Prepared.Images[Index].RawData.Num();
			}
			auto& Bulk = Platform.Mips[Index].BulkData;
			Bulk.Lock(LOCK_READ_WRITE);
			FMemory::Memcpy(Bulk.Realloc(Size), Source, Size);
			Bulk.Unlock();
			// Unlock frees SingleUse data, so set the flag only after writing.
			// GetInitialMipData can then transfer ownership to the render resource.
			if (Prepared.bDiscardAfterUpload)
				Bulk.SetBulkDataFlags(BULKDATA_SingleUse);
			W = FMath::Max(1, W/2);
			H = FMath::Max(1, H/2);
		}
		Info = Prepared.Info;
		Texture->SRGB = Prepared.bSRGB;
		RuntimeAssetStore::RegisterTexture(Texture, false, Prepared.SourceMipBias);
		if (Prepared.bDiscardAfterUpload)
		{
			for (const FTexture2DMipMap& Mip : Platform.Mips)
				if (!Mip.BulkData.IsBulkDataLoaded())
					Info.DiscardedBytes += Mip.BulkData.GetBulkDataSize();
		}
		return Texture;
	}

	struct FJob
	{
		TAtomic<bool> Done{false};
		TAtomic<bool> Cancelled{false};
		FPrepared Result;
	};
	static TMap<int32, TSharedPtr<FJob, ESPMode::ThreadSafe>> Jobs;
	static TArray<TFuture<void>> Workers;
	static int32 NextHandle = 0;

	class FModule final : public IModuleInterface
	{
	public:
		virtual void ShutdownModule() override
		{
			for (auto& Pair : Jobs) Pair.Value->Cancelled.Store(true);
			for (auto& Worker : Workers) Worker.Wait();
			Workers.Empty();
			Jobs.Empty();
			ShutdownRuntimeAssetStore();
		}
	};
}

IMPLEMENT_MODULE(RuntimeTexture::FModule, RuntimeAssets)

bool URuntimeTextureLibrary::UpdateRgbaFrame(UTexture2D* Texture, int64 Pixels, int32 ByteCount)
{
	if (!IsInGameThread() || !Texture || !Pixels || !Texture->GetResource() ||
		Texture->GetPixelFormat() != PF_R8G8B8A8 || Texture->GetNumMips() != 1 || ByteCount <= 0 ||
		int64(Texture->GetSizeX()) * Texture->GetSizeY() * 4 != ByteCount)
	{
		return false;
	}

	// Managed memory can move immediately after this call. The upload owns
	// one private copy until the render thread has consumed it.
	auto* Region = new FUpdateTextureRegion2D(0, 0, 0, 0, Texture->GetSizeX(), Texture->GetSizeY());
	uint8* Frame = static_cast<uint8*>(FMemory::Malloc(ByteCount));
	FMemory::Memcpy(Frame, reinterpret_cast<const void*>(Pixels), ByteCount);
	Texture->UpdateTextureRegions(0, 1, Region, Texture->GetSizeX() * 4, 4, Frame,
		[](uint8* Data, const FUpdateTextureRegion2D* Area)
		{
			FMemory::Free(Data);
			delete Area;
		});
	return true;
}

UTexture2D* URuntimeTextureLibrary::CreateRgbaTexture(int32 Width, int32 Height, const TArray<uint8>& Rgba,
	bool bGenerateMips, bool bLinear)
{
	if (Width <= 0 || Height <= 0 || Rgba.Num() % 4 != 0 || int64(Width) * Height != Rgba.Num() / 4)
	{
		return nullptr;
	}

	if (!bGenerateMips)
	{
		UTexture2D* Texture = UTexture2D::CreateTransient(Width, Height, PF_R8G8B8A8, NAME_None,
			TConstArrayView64<uint8>(Rgba.GetData(), Rgba.Num()));
		if (!Texture) return nullptr;
		Texture->SRGB = !bLinear;
		return RuntimeAssetStore::RegisterTexture(Texture);
	}

	UTexture2D* Texture = UTexture2D::CreateTransient(Width, Height, PF_B8G8R8A8, NAME_None);
	if (!Texture)
	{
		return nullptr;
	}

	Texture->SRGB = !bLinear;
	const EGammaSpace Gamma = bLinear ? EGammaSpace::Linear : EGammaSpace::sRGB;
	FImage Image(Width, Height, ERawImageFormat::BGRA8, Gamma);
	auto Colors = Image.AsBGRA8();
	for (int64 Index = 0; Index < Colors.Num(); ++Index)
	{
		const uint8* Pixel = Rgba.GetData() + Index * 4;
		Colors[Index] = FColor(Pixel[0], Pixel[1], Pixel[2], Pixel[3]);
	}

	FTexturePlatformData& PlatformData = *Texture->GetPlatformData();
	for (int32 Index = 0;; ++Index)
	{
		if (Index > 0)
		{
			PlatformData.Mips.Add(new FTexture2DMipMap(Image.SizeX, Image.SizeY, 1));
		}
		FTexture2DMipMap& Mip = PlatformData.Mips[Index];
		Mip.BulkData.Lock(LOCK_READ_WRITE);
		FMemory::Memcpy(Mip.BulkData.Realloc(Image.RawData.Num()), Image.RawData.GetData(), Image.RawData.Num());
		Mip.BulkData.Unlock();
		if (Image.SizeX == 1 && Image.SizeY == 1)
		{
			break;
		}

		// Filter color in linear space. Data textures and alpha stay linear.
		FImage Next;
		FImageCore::ResizeImageAllocDest(Image, Next, FMath::Max(1, Image.SizeX / 2),
			FMath::Max(1, Image.SizeY / 2), ERawImageFormat::BGRA8, Gamma);
		Image = MoveTemp(Next);
	}
	return RuntimeAssetStore::RegisterTexture(Texture);
}

UTexture2D* URuntimeTextureLibrary::LoadDDS(const FString& Path, FRuntimeTextureOptions Options, FRuntimeTextureInfo& Info)
{
	return RuntimeTexture::Upload(RuntimeTexture::Read(Path, false, Options, RuntimeTexture::Capabilities()), Info);
}

UTexture2D* URuntimeTextureLibrary::LoadDDSFromBytes(TArray<uint8> Bytes, FRuntimeTextureOptions Options, FRuntimeTextureInfo& Info)
{
	check(IsInGameThread());
	TRACE_CPUPROFILER_EVENT_SCOPE(RuntimeTexture_LoadDDSFromBytes);
	Info = {};
	RuntimeTexture::FPrepared Prepared;
	if (Bytes.Num() > 128 * 1024 * 1024 ||
		!RuntimeTexture::Decode(MoveTemp(Bytes), false, Options, RuntimeTexture::Capabilities(), Prepared))
		return nullptr;
	return RuntimeTexture::Upload(Prepared, Info);
}

UTexture2D* URuntimeTextureLibrary::LoadStreamableDDS(TArray<uint8> Bytes, FRuntimeTextureOptions Options,
	const FString& Path, int64 BaseOffset, const TArray<FIntVector>& Chunks, int32 Skip, FRuntimeTextureInfo& Info)
{
	check(IsInGameThread());
	Info = {};
	RuntimeTexture::FPrepared Tail;
	if (Bytes.Num()>128*1024*1024) return nullptr;
	const auto Caps = RuntimeTexture::Capabilities();
	if (BaseOffset>=0 && Chunks.Num()>0 && Chunks.Num()<=1024 && Skip>=0 && Skip<Chunks[0].Z &&
		RuntimeTexture::PrepareStream(Bytes,Options,Caps,Tail))
	{
		auto Read = [Path,BaseOffset,Chunks,Skip](int32 Offset, RuntimeTexture::FMipTargets Destinations)
		{
			TUniquePtr<FArchive> File(IFileManager::Get().CreateFileReader(*Path,FILEREAD_Silent));
			if (!File || BaseOffset>=File->TotalSize()) return false;
			TArray<uint8> Packed, Raw;
			int32 Level=0, Written=0;
			if (Destinations.IsEmpty()) return false;
			int64 Start=int64(Skip)+Offset;
			for (const auto& Chunk : Chunks)
			{
				if (Chunk.X<0 || Chunk.Y<=0 || Chunk.Z<=0 || FMath::Max(Chunk.Y,Chunk.Z)>8*1024*1024 ||
					int64(Chunk.X)+Chunk.Y>File->TotalSize()-BaseOffset) return false;
				if (Start>=Chunk.Z) { Start-=Chunk.Z; continue; }
				Packed.SetNumUninitialized(Chunk.Y,EAllowShrinking::No);
				Raw.SetNumUninitialized(Chunk.Z,EAllowShrinking::No);
				File->Seek(BaseOffset+Chunk.X);
				File->Serialize(Packed.GetData(),Chunk.Y);
				if (File->IsError() || !FOodleDataCompression::Decompress(Raw.GetData(),Chunk.Z,Packed.GetData(),Chunk.Y))
					return false;
				// Consecutive levels often share a compressed chunk. Decode it once.
				while (Start<Chunk.Z)
				{
					const auto Dest=Destinations[Level];
					const int32 Count=FMath::Min(Chunk.Z-int32(Start),Dest.Num()-Written);
					FMemory::Memcpy(Dest.GetData()+Written,Raw.GetData()+Start,Count);
					Written+=Count;
					Start+=Count;
					if (Written==Dest.Num())
					{
						if (++Level==Destinations.Num()) return true;
						Written=0;
					}
				}
				Start=0;
			}
			return false;
		};
		if (auto* Texture=RuntimeTexture::CreateStreamable(Tail,MoveTemp(Read)))
		{
			Info = Tail.Info;
			const int32 Recoverable = Tail.SourceMipBias - Tail.FirstSourceMip;
			Info.Width <<= Recoverable;
			Info.Height <<= Recoverable;
			Info.MipCount += Recoverable;
			return Texture;
		}
		Bytes = MoveTemp(Tail.Blocks);
	}
	// Do not silently pin a reduced texture when streaming is unavailable.
	if (Options.bStreamTailOnly) return nullptr;
	// Unsupported source, too small for streaming or engine streaming disabled.
	if (!RuntimeTexture::Decode(MoveTemp(Bytes),false,Options,Caps,Tail)) return nullptr;
	return RuntimeTexture::Upload(Tail,Info);
}

UTexture2D* URuntimeTextureLibrary::LoadDDSAtlas(const FString& Path, const TArray<FVector4>& Regions,
	uint8 MinAlpha, int32 Padding, TArray<FVector4>& Bounds, FRuntimeTextureInfo& Info)
{
	FRuntimeTextureOptions Options;
	Options.bAllowCompressed = true;
	auto Image = RuntimeTexture::Read(Path, false, Options, RuntimeTexture::Capabilities());
	RuntimeTexture::GetAtlasBounds(Image, Regions, MinAlpha, Padding, Bounds);
	return RuntimeTexture::Upload(Image, Info);
}

UTexture2D* URuntimeTextureLibrary::LoadTGA(const FString& Path, FRuntimeTextureOptions Options, FRuntimeTextureInfo& Info)
{
	return RuntimeTexture::Upload(RuntimeTexture::Read(Path, true, Options, RuntimeTexture::Capabilities()), Info);
}

int32 URuntimeTextureLibrary::BeginLoadDDS(const FString& Path, FRuntimeTextureOptions Options)
{
	using namespace RuntimeTexture;
	check(IsInGameThread());
	Workers.RemoveAllSwap([](const TFuture<void>& Future) { return Future.IsReady(); });
	if (Jobs.Num() >= 8 || Workers.Num() >= 8) return 0;
	do { NextHandle = NextHandle == MAX_int32 ? 1 : NextHandle + 1; } while (Jobs.Contains(NextHandle));
	auto Job = MakeShared<FJob, ESPMode::ThreadSafe>();
	Jobs.Add(NextHandle, Job);
	Workers.Add(Async(EAsyncExecution::ThreadPool, [Job, Path, Options, Caps = Capabilities()]()
	{
		if (!Job->Cancelled.Load()) Job->Result = Read(Path, false, Options, Caps);
		Job->Done.Store(true);
	}));
	return NextHandle;
}

UTexture2D* URuntimeTextureLibrary::FinishLoadDDS(int32 Handle, bool& bReady, FRuntimeTextureInfo& Info)
{
	using namespace RuntimeTexture;
	check(IsInGameThread());
	Info = {};
	auto Job = Jobs.FindRef(Handle);
	bReady = !Job || Job->Done.Load();
	if (!Job || !bReady) return nullptr;
	Jobs.Remove(Handle);
	return Upload(Job->Result, Info);
}

void URuntimeTextureLibrary::CancelLoadDDS(int32 Handle)
{
	check(IsInGameThread());
	if (auto Job = RuntimeTexture::Jobs.FindRef(Handle))
	{
		Job->Cancelled.Store(true);
		RuntimeTexture::Jobs.Remove(Handle);
	}
}

void URuntimeTextureLibrary::ReleaseTexture(UTexture2D* Texture)
{
	RuntimeAssetStore::Release(Texture);
}

void URuntimeTextureLibrary::RequestAssetCollection()
{
	RuntimeAssetStore::RequestCollection();
}

FVector3f URuntimeTextureMixer::FSource::Sample(float U, float V) const
{
	float X = (U - FMath::FloorToFloat(U)) * Width - 0.5f;
	float Y = (V - FMath::FloorToFloat(V)) * Height - 0.5f;
	int32 X0 = FMath::FloorToInt(X), Y0 = FMath::FloorToInt(Y);
	auto Texel = [&](int32 I, int32 J)
	{
		const FColor C = Colors[((J+Height)%Height)*Width + (I+Width)%Width];
		return FVector3f(C.R, C.G, C.B);
	};
	return FMath::Lerp(FMath::Lerp(Texel(X0,Y0), Texel(X0+1,Y0), X-X0),
		FMath::Lerp(Texel(X0,Y0+1), Texel(X0+1,Y0+1), X-X0), Y-Y0);
}

URuntimeTextureMixer* URuntimeTextureMixer::CreateMixer(int32 Size)
{
	if (Size <= 0 || Size > 1024) return nullptr;
	auto* Mixer = NewObject<URuntimeTextureMixer>();
	Mixer->Edge = Size;
	Mixer->Accum.SetNumZeroed(Size*Size);
	RuntimeAssetStore::Retain(Mixer);
	return Mixer;
}

void URuntimeTextureMixer::AddLayer(const FString& Path, const TArray<uint8>& Weights, int32 MaskSize,
	float Repeat, bool bSwapAxes, bool bOverlay)
{
	if (!Edge || Path.IsEmpty() || !FMath::IsFinite(Repeat) || MaskSize < 0 ||
		int64(MaskSize)*MaskSize != Weights.Num()) return;
	if (CacheSize >= 64 * 1024 * 1024 && !Sources.Contains(Path))
	{
		Sources.Reset();
		CacheSize = 0;
	}
	FSource& Source = Sources.FindOrAdd(Path);
	if (!Source.Width)
	{
		auto Raw = RuntimeTexture::Read(Path, false, {}, RuntimeTexture::Capabilities());
		if (Raw.Images.IsEmpty()) return;
		Source.Width = Raw.Info.Width;
		Source.Height = Raw.Info.Height;
		auto Pixels = Raw.Images[0].AsBGRA8();
		Source.Colors.Append(Pixels.GetData(), int32(Pixels.Num()));
		CacheSize += Source.Colors.GetAllocatedSize();
	}
	const bool First = Fallback.IsEmpty();
	if (First) Fallback.SetNumUninitialized(Edge * Edge);
	for (int32 Y = 0; Y < Edge; ++Y)
	for (int32 X = 0; X < Edge; ++X)
	{
		const int32 Index = Y*Edge+X;
		const float Weight = MaskSize ? Weights[(Y*MaskSize/Edge)*MaskSize + X*MaskSize/Edge]/255.f : 0;
		if (!First && Weight == 0) continue;
		const FVector3f RGB = Source.Sample((bSwapAxes ? Y : X)*Repeat/Edge, (bSwapAxes ? X : Y)*Repeat/Edge);
		if (First) Fallback[Index] = FColor(uint8(RGB.X),uint8(RGB.Y),uint8(RGB.Z));
		FVector4f& Sum = Accum[Index];
		if (bOverlay)
		{
			const FColor Base = Fallback[Index];
			const FVector3f Prev = Sum.W > 0 ? FVector3f(Sum.X,Sum.Y,Sum.Z)/Sum.W : FVector3f(Base.R,Base.G,Base.B);
			Sum = FVector4f(FMath::Lerp(Prev,RGB,Weight),1);
		}
		else Sum += FVector4f(RGB*Weight,Weight);
	}
}

UTexture2D* URuntimeTextureMixer::FinishTile()
{
	if (!Edge) return nullptr;
	FImage Image(Edge,Edge,ERawImageFormat::BGRA8,EGammaSpace::sRGB);
	auto Pixels = Image.AsBGRA8();
	for (int32 I = 0; I < Accum.Num(); ++I)
	{
		FVector4f& Sum = Accum[I];
		auto Byte = [&](float C) { return uint8(FMath::Clamp(C/Sum.W, 0.f, 255.f)); };
		Pixels[I] = Sum.W > 0 ? FColor(Byte(Sum.X),Byte(Sum.Y),Byte(Sum.Z)) :
			Fallback.IsEmpty() ? FColor(128,128,128,128) : Fallback[I];
		Sum = FVector4f(0,0,0,0);
	}
	Fallback.Reset();
	RuntimeTexture::FPrepared Prepared;
	RuntimeTexture::BuildMips(MoveTemp(Image),Prepared);
	FRuntimeTextureInfo Info;
	return RuntimeTexture::Upload(Prepared,Info);
}

void URuntimeTextureMixer::ReleaseMixer()
{
	Edge = 0;
	Accum.Empty();
	Fallback.Empty();
	Sources.Empty();
	RuntimeAssetStore::Release(this);
}
