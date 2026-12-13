// Pal3AssetHelper.cpp
#include "Pal3AssetHelper.h"
#include "RuntimeAssetStore.h"
#include "Engine/Engine.h"
#include "Engine/Texture2D.h"
#include "TextureResource.h"
#include "Engine/GameViewportClient.h"
#include "Engine/World.h"
#include "Engine/ExponentialHeightFog.h"
#include "Engine/DirectionalLight.h"
#include "Components/ExponentialHeightFogComponent.h"
#include "Components/DirectionalLightComponent.h"
#include "GameFramework/PlayerController.h"
#include "ImageCore.h"
#include "Misc/OutputDevice.h"
#include "UnrealClient.h" 
#include "Materials/Material.h"
#include "Materials/MaterialInstanceDynamic.h"
#include "Misc/EngineVersionComparison.h"
#include "UObject/Package.h"

static int32 GTextureBinds = 0;

void UPal3AssetHelper::TakeScreenshot(int32 Width, int32 Height)
{
	if (GEngine && GEngine->GameViewport)
	{
		FString Cmd = FString::Printf(TEXT("HighResShot %dx%d"), Width, Height);
		GEngine->GameViewport->Exec(nullptr, *Cmd, *GLog);
	}
}

void UPal3AssetHelper::TakeScreenshotUI(int32 Width, int32 Height)
{
	if (GEngine && GEngine->GameViewport)
	{
		// HighResShotUI is a no-op in this engine; the regular SHOT command
		// with SHOWUI captures the current viewport including Slate/UMG.
		GEngine->GameViewport->Exec(nullptr, TEXT("SHOT SHOWUI"), *GLog);
	}
}

FString UPal3AssetHelper::GetAssetStats()
{
	return RuntimeAssetStore::Stats(GTextureBinds);
}

UTexture2D* UPal3AssetHelper::CreateTextureFromRgba(int32 Width, int32 Height, const TArray<uint8>& Rgba)
{
	if (Width <= 0 || Height <= 0 || Rgba.Num() % 4 != 0 || int64(Width) * Height != Rgba.Num() / 4)
	{
		return nullptr;
	}

	return RuntimeAssetStore::RegisterTexture(UTexture2D::CreateTransient(Width, Height, PF_R8G8B8A8, NAME_None,
		TConstArrayView64<uint8>(Rgba.GetData(), Rgba.Num())));
}

UTexture2D* UPal3AssetHelper::CreateMippedTextureFromRgba(int32 Width, int32 Height, const TArray<uint8>& Rgba)
{
	if (Width <= 0 || Height <= 0 || Rgba.Num() % 4 != 0 || int64(Width) * Height != Rgba.Num() / 4)
	{
		return nullptr;
	}

	UTexture2D* Texture = UTexture2D::CreateTransient(Width, Height, PF_B8G8R8A8, NAME_None);
	if (!Texture)
	{
		return nullptr;
	}

	FImage Image(Width, Height, ERawImageFormat::BGRA8, EGammaSpace::sRGB);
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

		// ImageCore filters sRGB RGB channels in linear space and keeps alpha linear.
		FImage Next;
		FImageCore::ResizeImageAllocDest(Image, Next, FMath::Max(1, Image.SizeX / 2),
			FMath::Max(1, Image.SizeY / 2), ERawImageFormat::BGRA8, EGammaSpace::sRGB);
		Image = MoveTemp(Next);
	}
	return RuntimeAssetStore::RegisterTexture(Texture);
}

UMaterialInterface* UPal3AssetHelper::CreatePal3Material()
{
	return CreatePal3MaterialBlend(0);
}

void UPal3AssetHelper::ReleaseTransientAsset(UObject* Asset)
{
	RuntimeAssetStore::Release(Asset);
}

void UPal3AssetHelper::RequestTransientAssetCollection()
{
	RuntimeAssetStore::RequestCollection();
}

UMaterialInterface* UPal3AssetHelper::CreatePal3MaterialBlend(int32 BlendMode)
{
	const TCHAR* Path = TEXT("/Game/PAL3/M_Pal3Tex.M_Pal3Tex");
	if (BlendMode == 1)
	{
		Path = TEXT("/Game/PAL3/M_Pal3Tex_Add.M_Pal3Tex_Add");
	}
	else if (BlendMode == 2)
	{
		Path = TEXT("/Game/PAL3/M_Pal3Tex_Alpha.M_Pal3Tex_Alpha");
	}
	else if (BlendMode == 3)
	{
		// Alpha cutout: the game sets _Cutout=0.3 for materials whose texture alpha
		// masks the shape (Mv3 hair/clothes); without it the transparent texels show
		// up as the black/white patches on the characters.
		Path = TEXT("/Game/PAL3/M_Pal3Tex_Masked.M_Pal3Tex_Masked");
	}

	UMaterialInterface* Parent = LoadObject<UMaterial>(nullptr, Path);
	if (Parent == nullptr)
	{
		UE_LOG(LogTemp, Warning, TEXT("[Pal3Mat] parent missing (%d): %s"), BlendMode, Path);
		return nullptr;
	}
	UMaterialInstanceDynamic* Mid = UMaterialInstanceDynamic::Create(Parent, GetTransientPackage());
	if (Mid)
	{
		RuntimeAssetStore::Retain(Mid);
	}
	return Mid;
}

void UPal3AssetHelper::BindTexture(UMaterialInterface* Material, FName ParameterName, UTexture2D* Texture)
{
	UMaterialInstanceDynamic* Mid = Cast<UMaterialInstanceDynamic>(Material);
	if (Mid && Texture)
	{
		++GTextureBinds;
		Mid->SetTextureParameterValue(ParameterName, Texture);
		if (GTextureBinds <= 6)
		{
			UE_LOG(LogTemp, Display, TEXT("[Pal3Mat] bind %s mid=%s tex=%s %dx%d format=%d"),
				*ParameterName.ToString(), *Mid->GetName(), *Texture->GetName(), Texture->GetSizeX(), Texture->GetSizeY(),
				(int32)Texture->GetPixelFormat());
		}
	}
}

void UPal3AssetHelper::SetScalarParameter(UMaterialInterface* Material, FName ParameterName, float Value)
{
	if (UMaterialInstanceDynamic* Mid = Cast<UMaterialInstanceDynamic>(Material))
	{
		Mid->SetScalarParameterValue(ParameterName, Value);
	}
}

void UPal3AssetHelper::SetVectorParameter(UMaterialInterface* Material, FName ParameterName, FLinearColor Value)
{
	if (UMaterialInstanceDynamic* Mid = Cast<UMaterialInstanceDynamic>(Material))
	{
		Mid->SetVectorParameterValue(ParameterName, Value);
	}
}


void UPal3AssetHelper::ConfigureVolumetricFog(AExponentialHeightFog* Fog, bool bEnabled,
	float Distance, float ExtinctionScale, float ScatteringDistribution,
	float AlbedoR, float AlbedoG, float AlbedoB)
{
	if (!Fog) return;
	UExponentialHeightFogComponent* Component = Fog->GetComponent();
	if (!Component) return;
	Component->bEnableVolumetricFog = bEnabled;
	if (!bEnabled) return;
	Component->VolumetricFogDistance = Distance;
	Component->VolumetricFogExtinctionScale = ExtinctionScale;
	Component->VolumetricFogScatteringDistribution = ScatteringDistribution;
	Component->VolumetricFogAlbedo = FColor(
		(uint8)FMath::Clamp(AlbedoR * 255.0f, 0.0f, 255.0f),
		(uint8)FMath::Clamp(AlbedoG * 255.0f, 0.0f, 255.0f),
		(uint8)FMath::Clamp(AlbedoB * 255.0f, 0.0f, 255.0f), 255);
}

void UPal3AssetHelper::ConfigureVolumetricLight(ADirectionalLight* Light, float ScatteringIntensity)
{
	if (!Light) return;
	if (UDirectionalLightComponent* Component = Cast<UDirectionalLightComponent>(Light->GetLightComponent()))
	{
		Component->VolumetricScatteringIntensity = ScatteringIntensity;
		Component->bCastVolumetricShadow = true;
	}
}
