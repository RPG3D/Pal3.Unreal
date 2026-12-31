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

IMPLEMENT_SIMPLE_AUTOMATION_TEST(FRuntimeMipTest, "PalUnreal.RuntimeTexture.StreamChain",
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
		DDS[4]=124; DDS[76]=32; DDS[80]=4; DDS[28]=11;
		DDS[13]=DDS[17]=4;
		for (int32 Side=1024; Side; Side>>=1)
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
	// Supply only the resident tail from a normal stream. Keep external
	// fixtures on the original one-level bootstrap test.
	const int32 Dropped=Fixture ? N-8 : 1;
	Image.SourceMipBias=Dropped;
	Image.Offsets.RemoveAt(0,Dropped);
	Image.Info.Width>>=Dropped;
	Image.Info.Height>>=Dropped;
	Image.Info.MipCount-=Dropped;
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

// Simulate a device without BC support. The original texture is 1024x256,
// while the caller supplies the DDS starting at level 2 (256x64).
IMPLEMENT_SIMPLE_AUTOMATION_TEST(FRuntimeMipExpandedTest, "PalUnreal.RuntimeTexture.CappedStream",
	EAutomationTestFlags::EditorContext | EAutomationTestFlags::ClientContext | EAutomationTestFlags::EngineFilter)

bool FRuntimeMipExpandedTest::RunTest(const FString&)
{
	using namespace RuntimeTexture;
	for (const char* Code : {"DXT1","DXT3","DXT5","ATI2"})
	{
		const int32 Block = Code[3]=='1' ? 8 : 16;
		const int32 Prefix = (256*64+128*32)*Block;
		TArray<uint8> DDS;
		DDS.SetNumZeroed(128);
		FMemory::Memcpy(DDS.GetData(),"DDS ",4);
		FMemory::Memcpy(DDS.GetData()+84,Code,4);
		DDS[4]=124; DDS[76]=32; DDS[80]=4; DDS[28]=9; DDS[12]=64; DDS[17]=1;
		for (int32 I=0; I<9; ++I)
		{
			const int32 Blocks = FMath::Max(1,64>>I)*FMath::Max(1,16>>I);
			const int32 Offset = DDS.AddUninitialized(Blocks*Block);
			for (int32 J=0; J<Blocks*Block; ++J) DDS[Offset+J]=uint8(J*19+I*7);
		}
		FRuntimeTextureOptions Opt;
		Opt.bAllowCompressed=true;
		Opt.bCharacterPriority=true;
		Opt.FirstSourceMip=Opt.SourceMipBias=2;
		FPrepared Tail;
		auto Truncated=DDS;
		Truncated.Pop();
		if (!TestFalse(TEXT("Short source rejected"),PrepareStream(Truncated,Opt,{},Tail))) return false;
		FPrepared Reference;
		if (!TestTrue(TEXT("CPU reference"),Decode(TArray<uint8>(DDS),false,Opt,{},Reference))) return false;
		if (!TestTrue(TEXT("Expanded mip chain"),PrepareStream(DDS,Opt,{},Tail) && Tail.bExpand &&
			Tail.Info.MipCount==9 && !Tail.Info.bBlockCompressed && Tail.bSRGB==(Tail.Format!=PF_BC5))) return false;
		FImage Top;
		const int32 Size = Tail.Offsets[1]-Tail.Offsets[0];
		if (!TestTrue(TEXT("Top mip decoded"),ExpandStreamMip(Tail.Format,false,256,64,
			MakeArrayView(Tail.Blocks.GetData()+128,Size),Top) && Top.RawData==Reference.Images[0].RawData)) return false;
		if (!GDynamicRHI || !GRHISupportsTextureStreaming) continue;
		auto Read = [Prefix,Size](int32 Offset, FMipTargets Targets)
		{
			if (Offset!=Prefix || Targets.Num()!=1 || Targets[0].Num()!=Size) return false;
			for (int32 J=0;J<Size;++J) Targets[0][J]=uint8(J*19);
			return true;
		};
		UTexture2D* Texture=CreateStreamable(Tail,Read);
		if (!TestNotNull(TEXT("Capped provider"),Texture)) return false;
		ON_SCOPE_EXIT { URuntimeTextureLibrary::ReleaseTexture(Texture); };
		Texture->WaitForPendingInitOrStreaming();
		if (!TestTrue(TEXT("Tail and priority"),Texture->GetNumResidentMips()==8 &&
			Texture->GetSizeX()==256 && Texture->GetSizeY()==64 &&
			Texture->GetPixelFormat()==PF_B8G8R8A8 &&
			Texture->LODGroup==(Tail.Format==PF_BC5 ? TEXTUREGROUP_CharacterNormalMap : TEXTUREGROUP_Character)))
			return false;
		if (!TestTrue(TEXT("Request allowed level"),Texture->StreamIn(9,false))) return false;
		Texture->WaitForPendingInitOrStreaming();
		FlushRenderingCommands();
		if (!TestEqual(TEXT("Highest allowed level"),Texture->GetNumResidentMips(),9)) return false;
		if (GDynamicRHI->GetInterfaceType()==ERHIInterfaceType::D3D12)
		{
			bool bMatch=false;
			FTextureResource* Resource=Texture->GetResource();
			ENQUEUE_RENDER_COMMAND(CheckExpandedMip)([Resource,&bMatch,&Top](FRHICommandListImmediate& Cmd)
			{
				FRHITexture* RHI=Resource->GetTexture2DRHI();
				uint32 Pitch=0;
				const uint8* Data=static_cast<uint8*>(Cmd.LockTexture2D(RHI,0,RLM_ReadOnly,Pitch,false));
				bMatch=Data && Pitch>=1024 && RHI->GetNumMips()==9;
				for (int32 Y=0;bMatch && Y<64;++Y)
					bMatch=FMemory::Memcmp(Data+Pitch*Y,Top.RawData.GetData()+Y*1024,1024)==0;
				Cmd.UnlockTexture2D(RHI,0,false);
			});
			FlushRenderingCommands();
			if (!TestTrue(TEXT("Expanded GPU pixels"),bMatch)) return false;
		}
		if (!TestTrue(TEXT("Release top mip"),Texture->StreamOut(8))) return false;
		Texture->WaitForPendingInitOrStreaming();
		if (!TestEqual(TEXT("Return to tail"),Texture->GetNumResidentMips(),8)) return false;
	}
	return true;
}
#endif
