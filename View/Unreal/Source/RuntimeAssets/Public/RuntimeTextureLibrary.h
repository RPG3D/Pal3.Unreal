#pragma once

#include "CoreMinimal.h"
#include "Kismet/BlueprintFunctionLibrary.h"
#include "RuntimeTextureLibrary.generated.h"

class UTexture2D;

/** Optional CPU compositing for clients with procedural masks. Holds decoded
 * sources only for the duration of a batch. All methods run on the game thread. */
UCLASS(BlueprintType)
class RUNTIMEASSETS_API URuntimeTextureMixer : public UObject
{
	GENERATED_BODY()
public:
	UFUNCTION(BlueprintCallable, Category="RuntimeTexture")
	static URuntimeTextureMixer* CreateMixer(int32 Size);
	UFUNCTION(BlueprintCallable, Category="RuntimeTexture")
	void AddLayer(const FString& Path, const TArray<uint8>& Weights, int32 MaskSize,
		float Repeat, bool bSwapAxes, bool bOverlay);
	/** Return a retained texture and reset the output tile for the next blend. */
	UFUNCTION(BlueprintCallable, Category="RuntimeTexture")
	UTexture2D* FinishTile();
	UFUNCTION(BlueprintCallable, Category="RuntimeTexture")
	void ReleaseMixer();
private:
	struct FSource
	{
		int32 Width = 0, Height = 0;
		TArray<FColor> Colors;
		FVector3f Sample(float U, float V) const;
	};
	TMap<FString, FSource> Sources;
	TArray<FVector4f> Accum;
	TArray<FColor> Fallback;
	int32 Edge = 0;
	int64 CacheSize = 0;
};

USTRUCT(BlueprintType)
struct RUNTIMEASSETS_API FRuntimeTextureOptions
{
	GENERATED_BODY()

	/** Optional crop (x,y,width,height). Zero selects the whole image. */
	UPROPERTY(EditAnywhere, BlueprintReadWrite, Category="Texture")
	FVector4 Region = FVector4(0, 0, 0, 0);
	UPROPERTY(EditAnywhere, BlueprintReadWrite, Category="Texture")
	bool bNormalizedRegion = false;
	/** Encode linear channels for an sRGB texture. BC5 is always sampled as linear RG. */
	UPROPERTY(EditAnywhere, BlueprintReadWrite, Category="Texture")
	bool bEncodeLinear = false;
	UPROPERTY(EditAnywhere, BlueprintReadWrite, Category="Texture")
	bool bBlackMask = false;
	/** Preserve supported DDS blocks (BC1/2/3 or unsigned BC5) when no pixel conversion is needed. */
	UPROPERTY(EditAnywhere, BlueprintReadWrite, Category="Texture")
	bool bAllowCompressed = false;
	/** Preserve level-zero sampling for atlases and surfaces without mip filtering. */
	UPROPERTY(EditAnywhere, BlueprintReadWrite, Category="Texture")
	bool bTopMipOnly = false;
	/** Immutable, one-shot uploads only. Reload from source instead of calling
	 * UpdateResource again or reading back the texture's CPU mips. */
	UPROPERTY(EditAnywhere, BlueprintReadWrite, Category="Texture")
	bool bDiscardAfterUpload = false;
	/** Total source levels already removed, including FirstSourceMip. */
	UPROPERTY(EditAnywhere, BlueprintReadWrite, Category="Texture")
	int32 SourceMipBias = 0;
	/** Levels permanently excluded by the size cap. The rest can be streamed back. */
	UPROPERTY(EditAnywhere, BlueprintReadWrite, Category="Texture")
	int32 FirstSourceMip = 0;
	/** Give skinned character maps the engine's character streaming priority. */
	UPROPERTY(EditAnywhere, BlueprintReadWrite, Category="Texture")
	bool bCharacterPriority = false;
	/** A complete DDS starting at the resident tail. Streaming must restore
	 * all omitted levels or return null so the caller can retry with full data. */
	UPROPERTY(EditAnywhere, BlueprintReadWrite, Category="Texture")
	bool bStreamTailOnly = false;
	/** BC1 selector 3 occurs in three-colour mode in an omitted source level. */
	UPROPERTY(EditAnywhere, BlueprintReadWrite, Category="Texture")
	bool bSourcePunchThrough = false;
};

USTRUCT(BlueprintType)
struct RUNTIMEASSETS_API FRuntimeTextureInfo
{
	GENERATED_BODY()

	UPROPERTY(BlueprintReadOnly, Category="Texture")
	int32 Width = 0;
	UPROPERTY(BlueprintReadOnly, Category="Texture")
	int32 Height = 0;
	UPROPERTY(BlueprintReadOnly, Category="Texture")
	int32 MipCount = 0;
	/** CPU mip bytes relinquished to the initial texture resource. */
	UPROPERTY(BlueprintReadOnly, Category="Texture")
	int64 DiscardedBytes = 0;
	UPROPERTY(BlueprintReadOnly, Category="Texture")
	bool bBlockCompressed = false;
	UPROPERTY(BlueprintReadOnly, Category="Texture")
	bool bHasAlpha = false;
	UPROPERTY(BlueprintReadOnly, Category="Texture")
	bool bUsesAlphaCutout = false;
	UPROPERTY(BlueprintReadOnly, Category="Texture")
	bool bUsesAlphaBlend = false;
	UPROPERTY(BlueprintReadOnly, Category="Texture")
	bool bTransparentCorner = false;
	/** Width of the horizontal span whose alpha exceeds 32. */
	UPROPERTY(BlueprintReadOnly, Category="Texture")
	int32 VisibleWidth = 0;
};

/** Each successful load transfers one retained texture to the caller.
 * Release it after detaching its widgets and mesh components. */
UCLASS()
class RUNTIMEASSETS_API URuntimeTextureLibrary : public UBlueprintFunctionLibrary
{
	GENERATED_BODY()
public:
	/** Non-blocking snapshot for callers monitoring runtime texture streaming.
	 * Returns the number of streamable textures currently held by RuntimeAssets. */
	UFUNCTION(BlueprintCallable, Category="RuntimeTexture")
	static int32 GetRuntimeMipActivity(int32& Pending, int32& ResidentLevels);
	/** On-demand runtime texture counters and engine-wide pool statistics. */
	UFUNCTION(BlueprintCallable, Category="RuntimeTexture")
	static FString GetRuntimeMipBudget();

	/** Upload tightly packed top-down RGBA8. The caller owns one retained reference. */
	UFUNCTION(BlueprintCallable, Category="RuntimeTexture")
	static UTexture2D* CreateRgbaTexture(int32 Width, int32 Height, const TArray<uint8>& Rgba,
		bool bGenerateMips, bool bLinear);

	/** Copy a pinned RGBA8 frame into an existing non-streaming texture. */
	UFUNCTION(BlueprintCallable, Category="RuntimeTexture")
	static bool UpdateRgbaFrame(UTexture2D* Texture, int64 Pixels, int32 ByteCount);

	UFUNCTION(BlueprintCallable, Category="RuntimeTexture")
	static UTexture2D* LoadDDS(const FString& Path, FRuntimeTextureOptions Options, FRuntimeTextureInfo& Info);
	/** Same decoder and ownership as LoadDDS, for an already unpacked archive entry. */
	UFUNCTION(BlueprintCallable, Category="RuntimeTexture")
	static UTexture2D* LoadDDSFromBytes(TArray<uint8> Bytes, FRuntimeTextureOptions Options, FRuntimeTextureInfo& Info);

	/** Stream authored mips, expanding BC blocks on demand if necessary. Bytes can be a capped DDS.
	 * Chunks are (relative file offset, Oodle bytes, raw bytes). Skip is
	 * the number of bytes preceding the mip in the first decoded chunk. */
	UFUNCTION(BlueprintCallable, Category="RuntimeTexture")
	static UTexture2D* LoadStreamableDDS(TArray<uint8> Bytes, FRuntimeTextureOptions Options,
		const FString& Path, int64 BaseOffset, const TArray<FIntVector>& Chunks, int32 Skip, FRuntimeTextureInfo& Info);

	/** Load a DDS once and bound alpha coverage within normalized (minU,minV,maxU,maxV)
	 * rectangles. Results include padding and the footprint of filtered lower mips.
	 * Empty or invalid regions retain their input bounds. */
	UFUNCTION(BlueprintCallable, Category="RuntimeTexture")
	static UTexture2D* LoadDDSAtlas(const FString& Path, const TArray<FVector4>& Regions,
		uint8 MinAlpha, int32 Padding, TArray<FVector4>& Bounds, FRuntimeTextureInfo& Info);
	UFUNCTION(BlueprintCallable, Category="RuntimeTexture")
	static UTexture2D* LoadTGA(const FString& Path, FRuntimeTextureOptions Options, FRuntimeTextureInfo& Info);

	/** Submit on the game thread. Zero means the bounded queue is full. */
	UFUNCTION(BlueprintCallable, Category="RuntimeTexture")
	static int32 BeginLoadDDS(const FString& Path, FRuntimeTextureOptions Options);
	/** Poll on the game thread. Ready consumes the handle, including on failure. */
	UFUNCTION(BlueprintCallable, Category="RuntimeTexture")
	static UTexture2D* FinishLoadDDS(int32 Handle, bool& bReady, FRuntimeTextureInfo& Info);
	UFUNCTION(BlueprintCallable, Category="RuntimeTexture")
	static void CancelLoadDDS(int32 Handle);
	UFUNCTION(BlueprintCallable, Category="RuntimeTexture")
	static void ReleaseTexture(UTexture2D* Texture);

	/** Schedule collection of released transient assets after a bulk unload. */
	UFUNCTION(BlueprintCallable, Category="RuntimeTexture")
	static void RequestAssetCollection();
};
