#pragma once

#include "CoreMinimal.h"

class UTexture2D;

/** Shared game-thread ownership for transient assets returned through managed bindings. */
namespace RuntimeAssetStore
{
	RUNTIMETEXTURE_API void Retain(UObject* Asset);
	RUNTIMETEXTURE_API UTexture2D* RegisterTexture(UTexture2D* Texture);
	RUNTIMETEXTURE_API void Release(UObject* Asset);
	RUNTIMETEXTURE_API void RequestCollection();
	RUNTIMETEXTURE_API FString Stats(int32 Binds);
}
