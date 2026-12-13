#pragma once

#include "CoreMinimal.h"

class UTexture2D;

/** Shared game-thread ownership for transient assets returned through managed bindings. */
namespace RuntimeAssetStore
{
	RUNTIMEASSETS_API void Retain(UObject* Asset);
	RUNTIMEASSETS_API UTexture2D* RegisterTexture(UTexture2D* Texture);
	RUNTIMEASSETS_API void Release(UObject* Asset);
	RUNTIMEASSETS_API void RequestCollection();
	RUNTIMEASSETS_API FString Stats(int32 Binds);
}
