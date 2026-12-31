#pragma once

#include "Components/MeshComponent.h"
#include "Mv3MeshComponent.generated.h"

struct FMv3RenderData;
struct FMv3RenderFeedback;

struct FMv3Pose
{
	int32 FrameA = 0;
	int32 FrameB = 0;
	float Alpha = 0;

	bool operator==(const FMv3Pose&) const = default;
};

UCLASS()
class RUNTIMESKINRENDERER_API UMv3AnimationAsset : public UObject
{
	GENERATED_BODY()

public:
	// PackedVertices points to frame-major MV3 records (int16 XYZ, uint16 N).
	UFUNCTION(BlueprintCallable, Category = "MV3")
	bool UploadAnimation(int64 PackedVertices, int32 SourceVertexCount, int32 FrameCount,
		TArray<int32> VertexIndices, TArray<int32> Triangles, TArray<FVector> Normals, TArray<FVector2D> UV,
		float PositionScale);

	virtual void BeginDestroy() override;

private:
	friend class UMv3MeshComponent;
	TSharedPtr<FMv3RenderData> Data;
};

UCLASS()
class RUNTIMESKINRENDERER_API UMv3MeshComponent : public UMeshComponent
{
	GENERATED_BODY()

public:
	UMv3MeshComponent();

	UFUNCTION(BlueprintCallable, Category = "MV3")
	static bool SupportsGpuMv3();

	UFUNCTION(BlueprintCallable, Category = "MV3")
	bool BindAnimation(UMv3AnimationAsset* Animation, UMaterialInterface* Material, bool bFlipV);

	UFUNCTION(BlueprintCallable, Category = "MV3")
	void SetAnimationMaterial(UMaterialInterface* Material, bool bFlipV);

	UFUNCTION(BlueprintCallable, Category = "MV3")
	void SetAnimationPose(int32 FrameA, int32 FrameB, float Alpha);

	UFUNCTION(BlueprintCallable, Category = "MV3")
	void TransformPoseBounds(FVector Min, FVector Max, FVector& Origin, FVector& Extent) const;

	// Returns the last completed probe while requesting another from the live scene proxy.
	UFUNCTION(BlueprintCallable, Category = "MV3")
	int64 FingerprintRenderedPose(int32& VertexCount);

	virtual int32 GetNumMaterials() const override { return 1; }
	virtual FPrimitiveSceneProxy* CreateSceneProxy() override;
	virtual FBoxSphereBounds CalcBounds(const FTransform& LocalToWorld) const override;
	virtual void SendRenderDynamicData_Concurrent() override;

private:
	UPROPERTY()
	TObjectPtr<UMv3AnimationAsset> Asset;

	FMv3Pose Pose;
	TSharedPtr<FMv3RenderFeedback> RenderFeedback;
	bool bFlipTextureV = false;
};
