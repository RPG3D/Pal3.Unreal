#pragma once

#include "CoreMinimal.h"
#include "VertexFactory.h"

struct FPal4EffectSpriteVertex
{
	FVector3f Position;
	float Rotation;
	FVector2f Size;
	FColor Color;

	bool operator==(const FPal4EffectSpriteVertex&) const = default;
};
static_assert(sizeof(FPal4EffectSpriteVertex) == 28);

class FPal4EffectSpriteVertexFactory final : public FVertexFactory
{
	DECLARE_VERTEX_FACTORY_TYPE(FPal4EffectSpriteVertexFactory);

public:
	FPal4EffectSpriteVertexFactory(ERHIFeatureLevel::Type FeatureLevel, const FVertexBuffer& InInstances)
		: FVertexFactory(FeatureLevel), Instances(InInstances)
	{
	}

	void InitRHI(FRHICommandListBase& RHICmdList) override;
	bool RendersPrimitivesAsCameraFacingSprites() const override { return true; }

	void SetBatch(uint32 FirstInstance, bool bInUpright);
	bool IsUpright() const { return bUpright; }

	static bool ShouldCompilePermutation(const FVertexFactoryShaderPermutationParameters& Parameters);
	static void GetPSOPrecacheVertexFetchElements(EVertexInputStreamType InputStreamType,
		FVertexDeclarationElementList& Elements);

private:
	const FVertexBuffer& Instances;
	bool bUpright = false;
};
