#include "RuntimeTextureLibrary.h"
#include "RuntimeTextureDecode.h"
#include "RuntimeMipProvider.h"
#include "RuntimeAssetStore.h"
#include "Async/Async.h"
#include "Engine/Texture2D.h"
#include "HAL/FileManager.h"
#include "HAL/IConsoleManager.h"
#include "Modules/ModuleManager.h"
#include "RHI.h"
#include "TextureResource.h"

void ShutdownRuntimeAssetStore();

namespace RuntimeTexture
{
	static TAutoConsoleVariable<int32> CVarAllowBC(TEXT("RuntimeTexture.AllowBC"), 1,
		TEXT("Allow DDS mip uploads when the active RHI supports the compressed format. Applies to future loads."));

	static TAutoConsoleVariable<int32> CVarStreamDDS(TEXT("RuntimeTexture.StreamDDS"), 1,
		TEXT("Allow opt-in DDS file streaming on subsequent uploads."));

	static FCapabilities Capabilities()
	{
		check(IsInGameThread());
		FCapabilities Result;
		Result.MaxDimension = FMath::Min(uint32(Result.MaxDimension), GetMax2DTextureDimension());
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
		if (Options.bStreamFromFile && Result.Info.bBlockCompressed && !Options.bTopMipOnly &&
			Options.Region == FVector4(0,0,0,0)) Result.StreamFile = Path;
		return Result;
	}

	static UTexture2D* Upload(const FPrepared& Prepared, FRuntimeTextureInfo& Info)
	{
		check(IsInGameThread());
		TRACE_CPUPROFILER_EVENT_SCOPE(RuntimeTexture_Upload);
		Info = {};
		if (Prepared.Format == PF_Unknown) return nullptr;
		int32 W = Prepared.Info.Width, H = Prepared.Info.Height;
		if (!Prepared.StreamFile.IsEmpty() && CVarStreamDDS.GetValueOnGameThread())
		{
			auto ReadRange = [Path=Prepared.StreamFile, Header=Prepared.Offsets[0], End=Prepared.Offsets.Last()]
				(int32 Offset, FMipTargets Targets)
			{
				TUniquePtr<FArchive> Reader(IFileManager::Get().CreateFileReader(*Path, FILEREAD_Silent));
				if (!Reader || Reader->TotalSize() < End || Offset < 0 || Offset > End-Header) return false;
				Reader->Seek(Header+Offset);
				for (auto Target : Targets)
				{
					if (Target.Num() > End-Reader->Tell()) return false;
					Reader->Serialize(Target.GetData(), Target.Num());
					if (Reader->IsError()) return false;
				}
				return true;
			};
			if (auto* Texture = CreateStreamable(Prepared, MoveTemp(ReadRange)))
			{
				Info = Prepared.Info;
				return Texture;
			}
		}
		UTexture2D* Texture = UTexture2D::CreateTransient(W, H, Prepared.Format);
		if (!Texture) return nullptr;
		FTexturePlatformData& Platform = *Texture->GetPlatformData();
		for (int32 Index = 0; Index < Prepared.Info.MipCount; ++Index)
		{
			if (Index) Platform.Mips.Add(new FTexture2DMipMap(W, H, 1));
			const uint8* Source;
			int64 Size;
			if (Prepared.Info.bBlockCompressed)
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
			W = FMath::Max(1, W/2);
			H = FMath::Max(1, H/2);
		}
		Info = Prepared.Info;
		return RuntimeAssetStore::RegisterTexture(Texture);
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
