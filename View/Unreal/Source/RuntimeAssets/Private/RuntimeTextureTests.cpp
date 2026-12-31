#include "RuntimeTextureDecode.h"

#if WITH_DEV_AUTOMATION_TESTS
#include "Misc/AutomationTest.h"
#include "Misc/FileHelper.h"
#include "Misc/Paths.h"
#include "Engine/Texture2D.h"
#include "HAL/FileManager.h"

IMPLEMENT_SIMPLE_AUTOMATION_TEST(FRuntimeTextureR16Test, "PalUnreal.RuntimeTexture.R16F",
	EAutomationTestFlags::EditorContext | EAutomationTestFlags::ClientContext | EAutomationTestFlags::EngineFilter)

bool FRuntimeTextureR16Test::RunTest(const FString&)
{
	using namespace RuntimeTexture;
	TArray<uint8> File;
	File.SetNumZeroed(148+10);
	FMemory::Memcpy(File.GetData(),"DDS ",4);
	File[4]=124; File[12]=2; File[16]=2; File[28]=2; File[76]=32; File[80]=4;
	FMemory::Memcpy(File.GetData()+84,"DX10",4);
	File[128]=54; File[132]=3; File[140]=1;
	FCapabilities Caps;
	FPrepared Out;
	TestFalse(TEXT("Unsupported platform"),Decode(TArray<uint8>(File),false,{},Caps,Out));
	Caps.R16F=true;
	TestTrue(TEXT("Linear half mips"),Decode(TArray<uint8>(File),false,{},Caps,Out) &&
		Out.Format==PF_R16F && !Out.bSRGB && Out.Info.MipCount==2 && Out.Offsets[1]==156);
	File.Pop();
	TestFalse(TEXT("Short mip"),Decode(MoveTemp(File),false,{},Caps,Out));
	return true;
}

IMPLEMENT_SIMPLE_AUTOMATION_TEST(FRuntimeTextureRgbaTest, "PalUnreal.RuntimeTexture.RGBA",
	EAutomationTestFlags::EditorContext | EAutomationTestFlags::ClientContext | EAutomationTestFlags::EngineFilter)

bool FRuntimeTextureRgbaTest::RunTest(const FString&)
{
	const TArray<uint8> Bytes{ 1,2,3,4, 5,6,7,8, 9,10,11,12, 13,14,15,16 };
	TestNull(TEXT("Incomplete image"), URuntimeTextureLibrary::CreateRgbaTexture(2, 3, Bytes, false, false));
	for (bool bMips : {false, true})
	{
		for (bool bLinear : {false, true})
		{
			UTexture2D* Texture = URuntimeTextureLibrary::CreateRgbaTexture(2, 2, Bytes, bMips, bLinear);
			if (!TestNotNull(TEXT("RGBA texture"), Texture)) return false;
			TestTrue(TEXT("Color space"), Texture->SRGB == !bLinear);
			FTexturePlatformData* Data = Texture->GetPlatformData();
			TestEqual(TEXT("Mip count"), Data->Mips.Num(), bMips ? 2 : 1);
			TestTrue(TEXT("Native byte order"), Data->PixelFormat == (bMips ? PF_B8G8R8A8 : PF_R8G8B8A8));
			URuntimeTextureLibrary::ReleaseTexture(Texture);
		}
	}
	return true;
}

IMPLEMENT_SIMPLE_AUTOMATION_TEST(FRuntimeTextureBC5Test, "PalUnreal.RuntimeTexture.BC5",
	EAutomationTestFlags::EditorContext | EAutomationTestFlags::ClientContext | EAutomationTestFlags::EngineFilter)

bool FRuntimeTextureBC5Test::RunTest(const FString&)
{
	using namespace RuntimeTexture;
	// Each of the three mips (4x4, 2x2 and 1x1) occupies a full 16-byte block.
	auto Fixture = [](const char* FourCC)
	{
		const bool bDX10 = !FMemory::Memcmp(FourCC, "DX10", 4);
		const int32 Start = bDX10 ? 148 : 128;
		TArray<uint8> File;
		File.SetNumZeroed(Start + 48);
		FMemory::Memcpy(File.GetData(), "DDS ", 4);
		File[4] = 124; File[12] = 4; File[16] = 4; File[28] = 3;
		File[76] = 32; File[80] = 4;
		FMemory::Memcpy(File.GetData()+84, FourCC, 4);
		if (bDX10) { File[128] = 83; File[132] = 3; File[140] = 1; }
		// R uses selectors 0,1,2 with descending endpoints. G uses 6,7,2
		// with ascending endpoints, exercising both BC4 interpolation modes.
		uint8* P = File.GetData()+Start;
		P[0] = 255; P[1] = 3; P[2] = 0x88;
		P[8] = 12; P[9] = 112; P[10] = 0xbe;
		P[16] = 94; P[24] = 127; P[32] = 101; P[40] = 202;
		return File;
	};
	FCapabilities Caps;
	Caps.BC5 = true;
	FRuntimeTextureOptions Opt;
	Opt.bAllowCompressed = true;
	Opt.bEncodeLinear = true;
	FPrepared Prepared;
	for (const char* Code : {"ATI2", "BC5U", "DX10"})
	{
		auto Source = Fixture(Code);
		const int32 Start = Source.Num()-48;
		if (!TestTrue(TEXT("BC5 upload"), Decode(TArray<uint8>(Source), false, Opt, Caps, Prepared))) return false;
		TestTrue(TEXT("unmodified linear blocks"), Prepared.Format == PF_BC5 && !Prepared.bSRGB &&
			Prepared.Info.bBlockCompressed && Prepared.Images.IsEmpty() && Prepared.Blocks == Source &&
			Prepared.Offsets == TArray<int32>({Start,Start+16,Start+32,Start+48}));
		TestTrue(TEXT("implicit opaque alpha"), !Prepared.Info.bHasAlpha && Prepared.Info.VisibleWidth == 4 &&
			!Prepared.Info.bTransparentCorner && !Prepared.Info.bUsesAlphaCutout);
		if (!TestTrue(TEXT("BC5 fallback"), Decode(MoveTemp(Source), false, Opt, {}, Prepared) &&
			Prepared.Images.Num() == 3 && !Prepared.Info.bBlockCompressed && !Prepared.bSRGB)) return false;
		auto Pixels = Prepared.Images[0].AsBGRA8();
		TestEqual(TEXT("first RG"), Pixels[0], FColor(255,0,0));
		TestEqual(TEXT("second RG"), Pixels[1], FColor(3,255,0));
		TestEqual(TEXT("interpolated RG"), Pixels[2], FColor(219,32,0));
		TestEqual(TEXT("last authored mip"), Prepared.Images.Last().AsBGRA8()[0], FColor(101,202,0));
	}
	for (auto Index : {128,132,136,140})
	{
		auto File = Fixture("DX10");
		File[Index] = Index == 128 ? 84 : 4;
		TestFalse(TEXT("reject SNORM, 3D, cube and array"), Decode(MoveTemp(File), false, Opt, Caps, Prepared));
	}
	TestFalse(TEXT("signed BC5"), Decode(Fixture("BC5S"), false, Opt, Caps, Prepared));
	auto File = Fixture("DX10");
	File.SetNum(163);
	TestFalse(TEXT("truncated BC5"), Decode(MoveTemp(File), false, Opt, Caps, Prepared));
	File = Fixture("ATI2");
	File.Pop();
	TestTrue(TEXT("incomplete tail regenerates linear mips"), Decode(MoveTemp(File), false, Opt, Caps, Prepared) &&
		Prepared.Images.Num() == 3 && Prepared.Offsets.IsEmpty() && Prepared.Images.Last().GammaSpace == EGammaSpace::Linear);
	Opt.Region = FVector4(1,0,2,1);
	TestTrue(TEXT("crop decoded RG"), Decode(Fixture("ATI2"), false, Opt, Caps, Prepared) &&
		Prepared.Info.Width == 2 && Prepared.Images.Num() == 2 && Prepared.Images[0].AsBGRA8()[0] == FColor(3,255,0));
	Opt.Region = FVector4(0,0,0,0);
	Opt.bTopMipOnly = true;
	TestTrue(TEXT("single level fast path"), Decode(Fixture("ATI2"), false, Opt, Caps, Prepared) &&
		Prepared.Info.MipCount == 1 && Prepared.Offsets.Num() == 2 && Prepared.Offsets.Last() == 144);
	Opt.bTopMipOnly = false;
	Opt.bBlackMask = true;
	TestTrue(TEXT("black mask forces decode"), Decode(Fixture("BC5U"), false, Opt, Caps, Prepared) &&
		!Prepared.Images.IsEmpty() && Prepared.Images[0].AsBGRA8()[0] == FColor::Black);
	// A five-wide image has a second partial block. Its rightmost pixel
	// must come from that block, not from the next row of the first one.
	File = Fixture("ATI2");
	File[16] = 5;
	File[28] = 1;
	File.SetNum(160);
	Opt.bBlackMask = false;
	TestTrue(TEXT("non-aligned top level"), Decode(MoveTemp(File), false, Opt, Caps, Prepared) &&
		!Prepared.Info.bBlockCompressed && Prepared.Images.Num() == 3 &&
		Prepared.Images[0].AsBGRA8()[4] == FColor(94,127,0));
	Opt = {};
	for (bool bAllow : {false,true})
	{
		Opt.bAllowCompressed = bAllow;
		FRuntimeTextureInfo Info;
		UTexture2D* Texture = URuntimeTextureLibrary::LoadDDSFromBytes(Fixture("DX10"), Opt, Info);
		TestTrue(TEXT("linear runtime texture"), Texture && !Texture->SRGB && Info.MipCount == 3 &&
			(bAllow || !Info.bBlockCompressed) && Texture->GetPlatformData()->PixelFormat ==
				(Info.bBlockCompressed ? PF_BC5 : PF_B8G8R8A8));
		AddInfo(FString::Printf(TEXT("BC5 allowed=%d compressed=%d"), bAllow, Info.bBlockCompressed));
		TestEqual(TEXT("Default keeps CPU mips"), Info.DiscardedBytes, int64(0));
		URuntimeTextureLibrary::ReleaseTexture(Texture);
		FRuntimeTextureOptions Once = Opt;
		Once.bDiscardAfterUpload = true;
		Texture = URuntimeTextureLibrary::LoadDDSFromBytes(Fixture("DX10"), Once, Info);
		if (TestNotNull(TEXT("One-shot texture"), Texture))
		{
			int64 Bytes = 0;
			for (const FTexture2DMipMap& Mip : Texture->GetPlatformData()->Mips)
			{
				TestFalse(TEXT("CPU mip transferred"), Mip.BulkData.IsBulkDataLoaded());
				Bytes += Mip.BulkData.GetBulkDataSize();
			}
			TestTrue(TEXT("Released all mip bytes"), Bytes > 0 && Info.DiscardedBytes == Bytes);
			URuntimeTextureLibrary::ReleaseTexture(Texture);
		}
	}

	const FString Path = FPaths::CreateTempFilename(*FPaths::ProjectSavedDir(), TEXT("BC5"), TEXT(".dds"));
	if (!TestTrue(TEXT("BC5 fixture"), FFileHelper::SaveArrayToFile(Fixture("BC5U"), *Path))) return false;
	FRuntimeTextureInfo SyncInfo, AsyncInfo;
	Opt.bAllowCompressed = true;
	UTexture2D* Sync = URuntimeTextureLibrary::LoadDDS(Path, Opt, SyncInfo);
	const int32 Handle = URuntimeTextureLibrary::BeginLoadDDS(Path, Opt);
	bool bReady = false;
	UTexture2D* AsyncTexture = nullptr;
	const double Until = FPlatformTime::Seconds() + 5;
	while (Handle && !bReady && FPlatformTime::Seconds() < Until)
	{
		AsyncTexture = URuntimeTextureLibrary::FinishLoadDDS(Handle, bReady, AsyncInfo);
		if (!bReady) FPlatformProcess::Sleep(0.001f);
	}
	TestTrue(TEXT("BC5 file entry points agree"), Sync && AsyncTexture && bReady &&
		!Sync->SRGB && !AsyncTexture->SRGB && SyncInfo.MipCount == 3 && AsyncInfo.MipCount == 3 &&
		SyncInfo.bBlockCompressed == AsyncInfo.bBlockCompressed);
	if (!bReady) URuntimeTextureLibrary::CancelLoadDDS(Handle);
	URuntimeTextureLibrary::ReleaseTexture(Sync);
	URuntimeTextureLibrary::ReleaseTexture(AsyncTexture);
	IFileManager::Get().Delete(*Path);
	return true;
}

IMPLEMENT_SIMPLE_AUTOMATION_TEST(FRuntimeTextureDecodeTest, "PalUnreal.RuntimeTexture.Decode",
	EAutomationTestFlags::EditorContext | EAutomationTestFlags::ClientContext | EAutomationTestFlags::EngineFilter)

bool FRuntimeTextureDecodeTest::RunTest(const FString&)
{
	using namespace RuntimeTexture;
	auto Block = [](int32 Variant)
	{
		TArray<uint8> File;
		File.SetNumZeroed(128 + (Variant == 1 ? 16 : 32));
		FMemory::Memcpy(File.GetData(), "DDS ", 4);
		File[4] = 124; File[12] = 4; File[16] = 4; File[28] = 2;
		File[76] = 32; File[80] = 4;
		FMemory::Memcpy(File.GetData()+84, "DXT1", 4);
		File[87] = '0' + Variant;
		File[Variant == 1 ? 129 : 137] = 0xf8; // RGB565 red
		return File;
	};
	FCapabilities Supported{8192, true, true, true};
	FRuntimeTextureOptions Opt;
	FPrepared Result;
	Opt.bAllowCompressed = true;
	if (!TestTrue(TEXT("BC1 direct"), Decode(Block(1), false, Opt, Supported, Result))) return false;
	TestTrue(TEXT("preserves supplied mip chain"), Result.Info.bBlockCompressed &&
		Result.Offsets.Num() == 3 && Result.Offsets[2] == 144 && Result.Images.IsEmpty());
	if (!TestTrue(TEXT("unsupported GPU fallback"), Decode(Block(1), false, Opt, {}, Result))) return false;
	TestTrue(TEXT("four to one mips"), Result.Images.Num() == 3 && !Result.Info.bBlockCompressed);
	TestEqual(TEXT("red"), Result.Images[0].AsBGRA8()[0], FColor::Red);
	auto Punch = Block(1);
	Punch[129] = 0;
	Punch[135] = 0xc0;
	if (!TestTrue(TEXT("BC1 transparent selector"), Decode(MoveTemp(Punch), false, Opt, Supported, Result))) return false;
	TestTrue(TEXT("preserve punch-through on RGB-only mappings"), Result.Info.bTransparentCorner &&
		Result.Info.bUsesAlphaCutout && !Result.Info.bBlockCompressed);
	auto Columns = Block(1);
	Columns[129] = 0;
	FMemory::Memset(Columns.GetData()+132,0xc3,4); // clear both outer columns
	if (!TestTrue(TEXT("BC1 column coverage"), Decode(TArray<uint8>(Columns),false,Opt,Supported,Result))) return false;
	TestEqual(TEXT("two visible columns"), Result.Info.VisibleWidth, 2);
	TestTrue(TEXT("transparent corner"), Result.Info.bTransparentCorner);
	Columns[129] = 0xf8; // index 3 now selects an opaque colour
	if (!TestTrue(TEXT("BC1 four colours"), Decode(MoveTemp(Columns),false,Opt,Supported,Result))) return false;
	TestTrue(TEXT("opaque columns"), !Result.Info.bHasAlpha && !Result.Info.bTransparentCorner &&
		Result.Info.VisibleWidth==4 && Result.Info.bBlockCompressed);
	auto Bc2 = Block(3);
	FMemory::Memset(Bc2.GetData()+128, 0x99, 8);
	if (!TestTrue(TEXT("DXT3"), Decode(MoveTemp(Bc2), false, Opt, Supported, Result))) return false;
	TestTrue(TEXT("partial alpha"), Result.Info.bUsesAlphaBlend && !Result.Info.bUsesAlphaCutout && Result.Format == PF_DXT3);
	auto Bc3 = Block(5);
	Bc3[128] = 255; Bc3[129] = 0; Bc3[130] = 1;
	Opt.bBlackMask = true;
	Opt.bNormalizedRegion = true;
	Opt.Region = FVector4(0,0,0.5,0.5);
	if (!TestTrue(TEXT("mask crop"), Decode(MoveTemp(Bc3), false, Opt, Supported, Result))) return false;
	TestTrue(TEXT("cropped"), Result.Info.Width == 2 && Result.Info.Height == 2 && Result.Info.VisibleWidth == 2);
	TestEqual(TEXT("clear mask"), Result.Images[0].AsBGRA8()[0], FColor::Transparent);
	TestEqual(TEXT("opaque mask"), Result.Images[0].AsBGRA8()[1], FColor::Black);
	Opt.Region = FVector4(0.5,0,1,1);
	TestFalse(TEXT("outside"), Decode(Block(1), false, Opt, Supported, Result));
	auto Bad = Block(5);
	Bad.SetNum(143);
	TestFalse(TEXT("truncated first mip"), Decode(MoveTemp(Bad), false, {}, Supported, Result));
	auto Short = Block(5);
	Short.SetNum(144);
	Opt = {};
	Opt.bAllowCompressed = true;
	TestTrue(TEXT("incomplete chain regenerates"), Decode(MoveTemp(Short), false, Opt, Supported, Result) &&
		Result.Info.MipCount == 3 && !Result.Info.bBlockCompressed);
	FRuntimeTextureOptions TopOnly;
	TopOnly.bTopMipOnly = true;
	TopOnly.bAllowCompressed = true;
	auto Single = Block(5);
	Single[28] = 1;
	Single.SetNum(144);
	TestTrue(TEXT("single level BC direct from memory"), Decode(TArray<uint8>(Single), false, TopOnly, Supported, Result) &&
		Result.Info.bBlockCompressed && Result.Info.MipCount == 1 && Result.Offsets.Num() == 2);
	TestTrue(TEXT("ignore lower levels on request"), Decode(Block(3), false, TopOnly, Supported, Result) &&
		Result.Info.bBlockCompressed && Result.Info.MipCount == 1 && Result.Offsets.Last() == 144);
	TestTrue(TEXT("single level RGBA fallback"), Decode(Block(1), false, TopOnly, {}, Result) &&
		!Result.Info.bBlockCompressed && Result.Info.MipCount == 1 && Result.Images.Num() == 1);
	FRuntimeTextureInfo MemoryInfo;
	UTexture2D* MemoryTexture = URuntimeTextureLibrary::LoadDDSFromBytes(MoveTemp(Single), TopOnly, MemoryInfo);
	TestTrue(TEXT("memory upload"), MemoryTexture && MemoryInfo.Width == 4 && MemoryInfo.MipCount == 1);
	URuntimeTextureLibrary::ReleaseTexture(MemoryTexture);
	TestTrue(TEXT("invalid memory clears metadata"), !URuntimeTextureLibrary::LoadDDSFromBytes({}, TopOnly, MemoryInfo)
		&& MemoryInfo.Width == 0 && MemoryInfo.MipCount == 0);

	TArray<uint8> Tga;
	Tga.SetNumZeroed(22);
	Tga[2] = 10; Tga[12] = 2; Tga[14] = 2; Tga[16] = 24;
	Tga[18] = 0x83; Tga[20] = 255;
	TestTrue(TEXT("RLE TGA"), Decode(MoveTemp(Tga), true, {}, Supported, Result) &&
		Result.Images[0].AsBGRA8()[3] == FColor::Green);

	const FString Path = FPaths::CreateTempFilename(*FPaths::ProjectSavedDir(), TEXT("TextureTest"), TEXT(".dds"));
	if (!TestTrue(TEXT("fixture"), FFileHelper::SaveArrayToFile(Block(1), *Path))) return false;
	FRuntimeTextureInfo Info;
	UTexture2D* Texture = URuntimeTextureLibrary::LoadDDS(Path, {}, Info);
	TestTrue(TEXT("texture upload"), Texture && Info.MipCount == 3);
	URuntimeTextureLibrary::ReleaseTexture(Texture);
	int32 Handle = URuntimeTextureLibrary::BeginLoadDDS(Path, Opt);
	TestTrue(TEXT("async accepted"), Handle != 0);
	bool Ready = false;
	const double Until = FPlatformTime::Seconds() + 5;
	while (!Ready && FPlatformTime::Seconds() < Until)
	{
		Texture = URuntimeTextureLibrary::FinishLoadDDS(Handle, Ready, Info);
		if (!Ready) FPlatformProcess::Sleep(0.001f);
	}
	TestTrue(TEXT("async texture"), Ready && Texture && Info.Width == 4);
	URuntimeTextureLibrary::ReleaseTexture(Texture);
	URuntimeTextureLibrary::CancelLoadDDS(Handle);
	Handle = URuntimeTextureLibrary::BeginLoadDDS(Path, {});
	URuntimeTextureLibrary::CancelLoadDDS(Handle);
	TestTrue(TEXT("cancel never uploads"), !URuntimeTextureLibrary::FinishLoadDDS(Handle, Ready, Info) && Ready);
	auto* Mixer = URuntimeTextureMixer::CreateMixer(8);
	if (TestNotNull(TEXT("tile mixer"), Mixer))
	{
		Mixer->AddLayer(Path, {255}, 1, 1, false, false);
		Texture = Mixer->FinishTile();
		TestNotNull(TEXT("mixed texture"), Texture);
		URuntimeTextureLibrary::ReleaseTexture(Texture);
		Mixer->ReleaseMixer();
	}
	IFileManager::Get().Delete(*Path);
	return true;
}
#endif
