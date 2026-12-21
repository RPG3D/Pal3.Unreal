#pragma once

#include "RuntimeTextureLibrary.h"
#include "ImageCore.h"
#include "PixelFormat.h"

namespace RuntimeTexture
{
	struct FCapabilities
	{
		int32 MaxDimension = 8192;
		bool BC1 = false, BC2 = false, BC3 = false;
	};

	// Plain owned storage only. No UObject or RHI access on worker threads.
	struct FPrepared
	{
		FRuntimeTextureInfo Info;
		EPixelFormat Format = PF_Unknown;
		TArray<FImage> Images;
		TArray<uint8> Blocks;
		TArray<int32> Offsets;
		bool bSRGB = true;
		int32 SourceMipBias = 0;
		FString StreamFile;
	};

	bool Decode(TArray<uint8>&& File, bool bTga, const FRuntimeTextureOptions& Options,
		const FCapabilities& Caps, FPrepared& Out);
	void BuildMips(FImage&& Image, FPrepared& Out, bool bTopOnly = false);
	void GetAtlasBounds(const FPrepared& Image, TConstArrayView<FVector4> Regions,
		uint8 MinAlpha, int32 Padding, TArray<FVector4>& Bounds);
}
