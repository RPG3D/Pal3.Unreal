#include "RuntimeTextureDecode.h"

#if WITH_DEV_AUTOMATION_TESTS
#include "Misc/AutomationTest.h"
#include "Misc/FileHelper.h"
#include "Misc/Paths.h"
#include "Engine/Texture2D.h"
#include "HAL/FileManager.h"

IMPLEMENT_SIMPLE_AUTOMATION_TEST(FRuntimeTextureDecodeTest, "SharpDemo.RuntimeTexture.Decode",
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
