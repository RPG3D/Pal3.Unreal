#include "RuntimeMipProvider.h"

#if WITH_DEV_AUTOMATION_TESTS
#include "RuntimeTextureDecode.h"
#include "Engine/Texture2D.h"
#include "Engine/Engine.h"
#include "Misc/AutomationTest.h"
#include "Misc/FileHelper.h"
#include "Misc/ScopeExit.h"
#include "RHICommandList.h"
#include "RenderingThread.h"
#include "TextureResource.h"

IMPLEMENT_SIMPLE_AUTOMATION_TEST(FRuntimeShortDdsTest, "SharpDemo.RuntimeTexture.StreamShortFile",
	EAutomationTestFlags::EditorContext | EAutomationTestFlags::ClientContext | EAutomationTestFlags::EngineFilter)

bool FRuntimeShortDdsTest::RunTest(const FString&)
{
	if (!GDynamicRHI || !GRHISupportsTextureStreaming || !GPixelFormats[PF_DXT5].Supported) return true;
	const FString File = FPaths::CreateTempFilename(*FPaths::ProjectSavedDir(),TEXT("Short"),TEXT(".dds"));
	ON_SCOPE_EXIT { IFileManager::Get().Delete(*File); };
	TArray<uint8> Bytes;
	Bytes.SetNumZeroed(128);
	FMemory::Memcpy(Bytes.GetData(),"DDS ",4);
	FMemory::Memcpy(Bytes.GetData()+84,"DXT5",4);
	Bytes[4]=124; Bytes[76]=32; Bytes[80]=4; Bytes[28]=3;
	Bytes[13]=Bytes[17]=2;
	for (int32 Side=512; Side>=128; Side/=2)
		Bytes.AddZeroed(Side*Side);
	if (!FFileHelper::SaveArrayToFile(Bytes,*File)) return false;
	FRuntimeTextureOptions Options;
	Options.bAllowCompressed = Options.bStreamFromFile = true;
	FRuntimeTextureInfo Info;
	auto* Texture = URuntimeTextureLibrary::LoadDDS(File,Options,Info);
	if (!TestNotNull(TEXT("DDS file"),Texture)) return false;
	ON_SCOPE_EXIT { URuntimeTextureLibrary::ReleaseTexture(Texture); };
	auto Check = [&](int32 Levels)
	{
		Texture->WaitForPendingInitOrStreaming();
		const auto& State = Texture->GetStreamableResourceState();
		return TestTrue(TEXT("Three authored levels"),State.bSupportsStreaming && State.MaxNumLODs==3 &&
			State.NumNonStreamingLODs==1 && State.NumResidentLODs==Levels);
	};
	return Check(1) && Texture->StreamIn(3,false) && Check(3) &&
		Texture->StreamOut(2) && Check(2) && Texture->StreamOut(1) && Check(1);
}

IMPLEMENT_SIMPLE_AUTOMATION_TEST(FRuntimeMipTest, "SharpDemo.RuntimeTexture.StreamChain",
	EAutomationTestFlags::EditorContext | EAutomationTestFlags::ClientContext | EAutomationTestFlags::EngineFilter)

bool FRuntimeMipTest::RunTest(const FString&)
{
	using namespace RuntimeTexture;
	if (!GDynamicRHI || !GRHISupportsTextureStreaming || !GPixelFormats[PF_DXT5].Supported)
	{
		AddWarning(TEXT("Streaming BC3 unavailable"));
		return true;
	}
	FString Path;
	TArray<uint8> DDS;
	const bool Fixture = !FParse::Value(FCommandLine::Get(),TEXT("RuntimeMipDDS="),Path);
	if (Fixture)
	{
		Path = FPaths::CreateTempFilename(*FPaths::ProjectSavedDir(),TEXT("Stream"),TEXT(".dds"));
		DDS.SetNumZeroed(128);
		FMemory::Memcpy(DDS.GetData(),"DDS ",4);
		FMemory::Memcpy(DDS.GetData()+84,"DXT5",4);
		DDS[4]=124; DDS[76]=32; DDS[80]=4; DDS[28]=9;
		DDS[13]=DDS[17]=1;
		for (int32 Side=256; Side; Side>>=1)
		{
			int32 Size=FMath::Max(16,Side*Side);
			const int32 Offset=DDS.AddUninitialized(Size);
			for (int32 I=0; I<Size; I++) DDS[Offset+I]=uint8(I*31+Side/4);
		}
		if (!FFileHelper::SaveArrayToFile(DDS,*Path)) return false;
	}
	else if (!FFileHelper::LoadFileToArray(DDS,*Path)) return false;
	ON_SCOPE_EXIT { if (Fixture) IFileManager::Get().Delete(*Path); };
	FCapabilities Caps;
	Caps.BC3 = true;
	FRuntimeTextureOptions Opt;
	Opt.bAllowCompressed = true;
	FPrepared Image;
	if (!TestTrue(TEXT("Full BC3 DDS"),Decode(MoveTemp(DDS),false,Opt,Caps,Image) &&
		Image.Format==PF_DXT5 && Image.Offsets.Num()>=10)) return false;
	const int32 N=Image.Info.MipCount, Offset=Image.Offsets[0];
	TArray<uint32> Checksums;
	for (int32 I=0; I<N; ++I)
		Checksums.Add(FCrc::MemCrc32(Image.Blocks.GetData()+Image.Offsets[I],Image.Offsets[I+1]-Image.Offsets[I]));
	Image.SourceMipBias=1;
	Image.Offsets.RemoveAt(0);
	Image.Info.Width/=2; Image.Info.Height/=2; --Image.Info.MipCount;
	auto Fail=MakeShared<TAtomic<bool>>(false);
	auto Read=[Path,Offset,Fail](int32 Start, FMipTargets Targets)
	{
		if (Fail->Load()) return false;
		TUniquePtr<FArchive> File(IFileManager::Get().CreateFileReader(*Path,FILEREAD_Silent));
		if (!File || File->TotalSize()<Offset+Start) return false;
		File->Seek(Offset+Start);
		for (const auto Out : Targets)
		{
			if (Out.Num()>File->TotalSize()-File->Tell()) return false;
			File->Serialize(Out.GetData(),Out.Num());
		}
		return !File->IsError();
	};
	UTexture2D* Texture=CreateStreamable(Image,Read);
	if (!TestNotNull(TEXT("Streamable texture"),Texture)) return false;
	ON_SCOPE_EXIT { URuntimeTextureLibrary::ReleaseTexture(Texture); };
	Image = {};
	auto CheckResident=[&](int32 Expected)
	{
		Texture->WaitForPendingInitOrStreaming();
		FlushRenderingCommands();
		const auto& State=Texture->GetStreamableResourceState();
		AddInfo(FString::Printf(TEXT("Resident %d requested %d total %d fixed %d streamable %d"),
			State.NumResidentLODs,State.NumRequestedLODs,State.MaxNumLODs,State.NumNonStreamingLODs,State.bSupportsStreaming));
		GEngine->Exec(nullptr,TEXT("RuntimeAssets.Mips"));
		if (!TestTrue(TEXT("Residency"),State.bSupportsStreaming && State.NumResidentLODs==Expected &&
			State.NumRequestedLODs==Expected && State.NumNonStreamingLODs==8)) return false;
		if (GDynamicRHI->GetInterfaceType()!=ERHIInterfaceType::D3D12) return true;
		uint32 CRC=0;
		int32 Levels=0;
		FTextureResource* Resource=Texture->GetResource();
		ENQUEUE_RENDER_COMMAND(RuntimeMipCheck)([Resource,&CRC,&Levels](FRHICommandListImmediate& Cmd)
		{
			FRHITexture* RHI=Resource->GetTexture2DRHI();
			Levels=RHI->GetNumMips();
			uint32 Pitch=0;
			auto* Data=static_cast<uint8*>(Cmd.LockTexture2D(RHI,0,RLM_ReadOnly,Pitch,false));
			const auto Size=RHI->GetSizeXYZ();
			if (Data && Pitch>=uint32(Size.X)*4)
				for (int32 Y=0;Y<Size.Y/4;Y++) CRC=FCrc::MemCrc32(Data+Y*Pitch,Size.X*4,CRC);
			Cmd.UnlockTexture2D(RHI,0,false);
		});
		FlushRenderingCommands();
		AddInfo(FString::Printf(TEXT("GPU levels=%d first mip CRC=%08x"),Levels,CRC));
		return TestEqual(TEXT("GPU mip count"),Levels,Expected) && TestEqual(TEXT("GPU data"),CRC,Checksums[N-Expected]);
	};
	if (!CheckResident(8)) return false;
	if (N>9 && (!Texture->StreamIn(N-1,false) || !CheckResident(N-1))) return false;
	for (int32 Pass=0;Pass<3;Pass++)
	{
		Fail->Store(Pass==1);
		if (!TestTrue(TEXT("StreamIn"),Texture->StreamIn(N,false)) || !CheckResident(Pass==1?8:N)) return false;
		if (Pass==2 && N>10 && (!Texture->StreamOut(N-2) || !CheckResident(N-2))) return false;
		if (Pass!=1 && (!TestTrue(TEXT("StreamOut"),Texture->StreamOut(8)) || !CheckResident(8))) return false;
	}
	return true;
}
#endif
