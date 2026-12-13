#include "RuntimeSkinStream.h"

#include "MeshDrawShaderBindings.h"
#include "MeshMaterialShader.h"
#include "PipelineStateCache.h"

IMPLEMENT_GLOBAL_SHADER_PARAMETER_STRUCT(FRuntimeSkinUniformParameters, "RuntimeSkinVF");

class FRuntimeSkinShaderParameters final : public FVertexFactoryShaderParameters
{
	DECLARE_TYPE_LAYOUT(FRuntimeSkinShaderParameters, NonVirtual);

public:
	void GetElementShaderBindings(const FSceneInterface*, const FSceneView*, const FMeshMaterialShader* Shader,
		EVertexInputStreamType, ERHIFeatureLevel::Type, const FVertexFactory* Factory,
		const FMeshBatchElement&, FMeshDrawSingleShaderBindings& Bindings, FVertexInputStreamArray&) const
	{
		const auto* Skin = static_cast<const FRuntimeSkinVertexFactory*>(Factory);
		// Bind through the vertex factory uniform buffer's resource table.
		Bindings.Add(Shader->GetUniformBufferParameter<FRuntimeSkinUniformParameters>(), Skin->GetSkinUniformBuffer());
	}
};

IMPLEMENT_TYPE_LAYOUT(FRuntimeSkinShaderParameters);

void FRuntimeSkinVertexFactory::InitRHI(FRHICommandListBase& RHICmdList)
{
	using FVertex = FRuntimeSkinVertex;
	constexpr uint16 Stride = sizeof(FVertex);
	Streams.Reset();
	FVertexStream& Stream = Streams.AddDefaulted_GetRef();
	Stream.VertexBuffer = &Vertices;
	Stream.Stride = Stride;
	Stream.Offset = 0;

	FVertexDeclarationElementList Elements;
	Elements.Emplace(0, STRUCT_OFFSET(FVertex, Position), VET_Float3, 0, Stride, false);
	Elements.Emplace(0, STRUCT_OFFSET(FVertex, Normal), VET_Float3, 1, Stride, false);
	Elements.Emplace(0, STRUCT_OFFSET(FVertex, UV), VET_Float2, 2, Stride, false);
	Elements.Emplace(0, STRUCT_OFFSET(FVertex, Bones), VET_UByte4, 3, Stride, false);
	Elements.Emplace(0, STRUCT_OFFSET(FVertex, Weights), VET_Float4, 4, Stride, false);
	FVertexDeclarationRHIRef SkinDeclaration = PipelineStateCache::GetOrCreateVertexDeclaration(Elements);
	SetDeclaration(SkinDeclaration);

	FRuntimeSkinUniformParameters Parameters;
	Parameters.BoneCount = BoneCount;
	Parameters.Matrices = SkinMatrices;
	SkinUniformBuffer = TUniformBufferRef<FRuntimeSkinUniformParameters>::CreateUniformBufferImmediate(
		Parameters, UniformBuffer_MultiFrame);
}

void FRuntimeSkinVertexFactory::ReleaseRHI()
{
	SkinUniformBuffer.SafeRelease();
	FVertexFactory::ReleaseRHI();
}

bool FRuntimeSkinVertexFactory::ShouldCompilePermutation(const FVertexFactoryShaderPermutationParameters& Parameters)
{
	return !IsOpenGLPlatform(Parameters.Platform) &&
		(Parameters.MaterialParameters.bIsSpecialEngineMaterial ||
			Parameters.MaterialParameters.ShadingModels.HasShadingModel(MSM_Unlit) ||
			(Parameters.MaterialParameters.bIsUsedWithSkeletalMesh &&
			 Parameters.MaterialParameters.ShadingModels.HasShadingModel(MSM_DefaultLit)));
}

IMPLEMENT_VERTEX_FACTORY_PARAMETER_TYPE(FRuntimeSkinVertexFactory, SF_Vertex, FRuntimeSkinShaderParameters);
IMPLEMENT_VERTEX_FACTORY_TYPE(FRuntimeSkinVertexFactory,
	"/RuntimeSkinRenderer/RuntimeSkinVertexFactory.ush", EVertexFactoryFlags::UsedWithMaterials);
