#pragma once

#include "Components/PrimitiveComponent.h"
#include "RuntimeSkinComponent.generated.h"

struct FRuntimeSkinBuffers;
struct FRuntimeSkinPose
{
	uint32 Clip = 0;
	float Time = 0;
	bool bShowAttachments = false;
	uint32 PreviousClip = 0;
	float PreviousTime = 0;
	float Blend = 1;

	bool SameSample(const FRuntimeSkinPose& Other) const
	{
		return Clip == Other.Clip && Time == Other.Time && Blend == Other.Blend &&
			PreviousClip == Other.PreviousClip && PreviousTime == Other.PreviousTime;
	}
};

UCLASS()
class RUNTIMESKINRENDERER_API URuntimeSkinAsset : public UObject
{
	GENERATED_BODY()

public:
	// Trusted managed bridge. All three pinned ranges are copied before returning.
	// Vertices: float3 position/normal, float2 UV, uint32 indices, float4 weights.
	// Animation data: float4 records for hierarchy, inverse bind and original rotation/translation keys.
	UFUNCTION(BlueprintCallable, Category = "Runtime Skin", meta = (BlueprintInternalUseOnly = "true"))
	bool UploadSkin(int64 Vertices, int32 VertexCount, int64 Indices, int32 IndexCount,
		int64 AnimationData, int32 RowCount, int32 ClipCount, int32 FrameCount, int32 BoneCount,
		const TArray<int32>& SectionIndexCounts, float BoundsRadius);

	// Actor-private skins only. The caller owns the packed CPU range and
	// can reuse it as soon as this call returns. Indices and palette stay put.
	UFUNCTION(BlueprintCallable, Category = "Runtime Skin", meta = (BlueprintInternalUseOnly = "true"))
	bool UpdateSkinVertices(int32 FirstVertex, int32 Count, int64 Vertices);

	void BeginDestroy() override;

private:
	friend class URuntimeSkinComponent;
	TSharedPtr<FRuntimeSkinBuffers> Buffers;
};

UCLASS(ClassGroup = Rendering)
class RUNTIMESKINRENDERER_API URuntimeSkinComponent : public UPrimitiveComponent
{
	GENERATED_BODY()

public:
	URuntimeSkinComponent();

	UFUNCTION(BlueprintCallable, Category = "Runtime Skin")
	static bool SupportsRuntimeSkin();

	/** Bind the skin asset once for this component's lifetime. */
	UFUNCTION(BlueprintCallable, Category = "Runtime Skin")
	bool BindSkin(URuntimeSkinAsset* Skin, const TArray<UMaterialInterface*>& Materials, int32 FirstAttachmentSection);

	UFUNCTION(BlueprintCallable, Category = "Runtime Skin")
	void SetSkinPose(int32 Clip, float Time, bool bShowAttachments);

	/** Interpolate local keys before accumulating the hierarchy, including rigid attachment frames. */
	UFUNCTION(BlueprintCallable, Category = "Runtime Skin")
	void SetBlendedSkinPose(int32 Clip, float Time, int32 PreviousClip, float PreviousTime, float Blend, bool bShowAttachments);

	FPrimitiveSceneProxy* CreateSceneProxy() override;
	void GetUsedMaterials(TArray<UMaterialInterface*>& OutMaterials, bool bGetDebugMaterials = false) const override;
	FBoxSphereBounds CalcBounds(const FTransform& LocalToWorld) const override;
	void SendRenderDynamicData_Concurrent() override;

private:
	UPROPERTY()
	TObjectPtr<URuntimeSkinAsset> Asset;

	UPROPERTY()
	TArray<TObjectPtr<UMaterialInterface>> SkinMaterials;

	int32 AttachmentSection = 0;
	FRuntimeSkinPose Pose;
};
