#pragma once

#include "MeshBatch.h"
#include "ShaderParameterStruct.h"
#include "VertexFactory.h"

class FRHIComputeCommandList;
struct FRWBufferStructured;
struct FRuntimeSkinPose;

void DispatchRuntimeSkinPose(FRHIComputeCommandList& RHICmdList, ERHIFeatureLevel::Type FeatureLevel,
	FRHIShaderResourceView* Animation, const FRWBufferStructured& Matrices,
	uint32 FrameCount, uint32 BoneCount, const FRuntimeSkinPose& Pose);

struct FRuntimeSkinVertex
{
	FVector3f Position;
	FVector3f Normal;
	FVector2f UV;
	uint32 Bones;
	float Weights[4];
};

static_assert(sizeof(FRuntimeSkinVertex) == 52);

BEGIN_GLOBAL_SHADER_PARAMETER_STRUCT(FRuntimeSkinUniformParameters, )
	SHADER_PARAMETER(uint32, BoneCount)
	SHADER_PARAMETER_SRV(StructuredBuffer<float4>, Matrices)
END_GLOBAL_SHADER_PARAMETER_STRUCT()

class FRuntimeSkinVertexFactory final : public FVertexFactory
{
	DECLARE_VERTEX_FACTORY_TYPE(FRuntimeSkinVertexFactory);

public:
	FRuntimeSkinVertexFactory(ERHIFeatureLevel::Type Level, const FVertexBuffer& InVertices,
		FRHIShaderResourceView* InSkinMatrices, uint32 InBoneCount)
		: FVertexFactory(Level), Vertices(InVertices), SkinMatrices(InSkinMatrices), BoneCount(InBoneCount)
	{
	}

	void InitRHI(FRHICommandListBase& RHICmdList) override;
	void ReleaseRHI() override;
	static bool SupportsLitModel(const FMaterialShadingModelField& Models)
	{
		return Models.HasShadingModel(MSM_DefaultLit) || Models.HasShadingModel(MSM_SubsurfaceProfile) ||
			Models.HasShadingModel(MSM_Cloth);
	}
	static bool ShouldCompilePermutation(const FVertexFactoryShaderPermutationParameters& Parameters);
	const TUniformBufferRef<FRuntimeSkinUniformParameters>& GetSkinUniformBuffer() const { return SkinUniformBuffer; }

private:
	const FVertexBuffer& Vertices;
	FRHIShaderResourceView* const SkinMatrices;
	const uint32 BoneCount;
	TUniformBufferRef<FRuntimeSkinUniformParameters> SkinUniformBuffer;
};
