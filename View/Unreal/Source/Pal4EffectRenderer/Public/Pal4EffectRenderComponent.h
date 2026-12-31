#pragma once

#include "CoreMinimal.h"
#include "Components/PrimitiveComponent.h"
#include "Pal4EffectRenderComponent.generated.h"

struct FPal4EffectFrameData;

USTRUCT(BlueprintType)
struct FPal4EffectSpriteInstance
{
	GENERATED_BODY()

	UPROPERTY() FVector3f Position = FVector3f::ZeroVector;
	UPROPERTY() FVector2f Size = FVector2f(1.f, 1.f);
	UPROPERTY() float Rotation = 0.f;
	UPROPERTY() FLinearColor Color = FLinearColor::White;
};

USTRUCT(BlueprintType)
struct FPal4EffectSpriteBatchDesc
{
	GENERATED_BODY()

	UPROPERTY() int32 FirstInstance = 0;
	UPROPERTY() int32 NumInstances = 0;
	UPROPERTY() int32 MaterialIndex = 0;
	/** 1 = upright billboard (lock sprite up axis to world Z). */
	UPROPERTY() int32 Flags = 0;

	bool operator==(const FPal4EffectSpriteBatchDesc&) const = default;
};

UCLASS(ClassGroup = Rendering, meta = (BlueprintSpawnableComponent))
class PAL4EFFECTRENDERER_API UPal4EffectRenderComponent : public UPrimitiveComponent
{
	GENERATED_BODY()

public:
	UPal4EffectRenderComponent();

	/** One call per effect instance per update; arrays are effect-local. */
	UFUNCTION(BlueprintCallable, Category = "PAL4|Effects")
	bool SetSpriteData(const TArray<FPal4EffectSpriteInstance>& InInstances,
		const TArray<FPal4EffectSpriteBatchDesc>& InBatches);

	UFUNCTION(BlueprintCallable, Category = "PAL4|Effects")
	void SetSpriteMaterial(int32 Index, UMaterialInterface* Material);

	UMaterialInterface* GetSpriteMaterial(int32 Index) const
	{
		return SpriteMaterials.IsValidIndex(Index) ? SpriteMaterials[Index].Get() : nullptr;
	}

	int32 GetSpriteMaterialCount() const { return SpriteMaterials.Num(); }

	virtual FPrimitiveSceneProxy* CreateSceneProxy() override;
	virtual void GetUsedMaterials(TArray<UMaterialInterface*>& OutMaterials,
		bool bGetDebugMaterials = false) const override;
	virtual FBoxSphereBounds CalcBounds(const FTransform& LocalToWorld) const override;
	virtual void SendRenderDynamicData_Concurrent() override;

private:
	TSharedPtr<const FPal4EffectFrameData> FrameData;
	UPROPERTY()
	TArray<TObjectPtr<UMaterialInterface>> SpriteMaterials;
	FBoxSphereBounds LocalBounds{ForceInit};
};
