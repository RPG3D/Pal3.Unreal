#include "Pal4EffectSpriteVertexFactory.h"

#include "MeshDrawShaderBindings.h"
#include "MeshMaterialShader.h"
#if __has_include("ParticleSharedResources.h")
#include "ParticleSharedResources.h"
#else
#include "ParticleResources.h"
#endif
#include "PipelineStateCache.h"

class FPal4SpriteShaderParameters final : public FVertexFactoryShaderParameters
{
	DECLARE_TYPE_LAYOUT(FPal4SpriteShaderParameters, NonVirtual);

public:
	void Bind(const FShaderParameterMap& ParameterMap)
	{
		Upright.Bind(ParameterMap, TEXT("Pal4SpriteUpright"));
	}

	void GetElementShaderBindings(const FSceneInterface* Scene, const FSceneView* View,
		const FMeshMaterialShader* Shader, EVertexInputStreamType InputStreamType,
		ERHIFeatureLevel::Type FeatureLevel, const FVertexFactory* VertexFactory,
		const FMeshBatchElement& BatchElement, FMeshDrawSingleShaderBindings& ShaderBindings,
		FVertexInputStreamArray& VertexStreams) const
	{
		const auto* SpriteFactory = static_cast<const FPal4EffectSpriteVertexFactory*>(VertexFactory);
		ShaderBindings.Add(Upright, uint32(SpriteFactory->IsUpright()));
	}

private:
	LAYOUT_FIELD(FShaderParameter, Upright);
};

IMPLEMENT_TYPE_LAYOUT(FPal4SpriteShaderParameters);

void FPal4EffectSpriteVertexFactory::InitRHI(FRHICommandListBase& RHICmdList)
{
	Streams.Reset();
	FVertexStream& Corners = Streams.AddDefaulted_GetRef();
	Corners.VertexBuffer = &GParticleTexCoordVertexBuffer;
	Corners.Stride = sizeof(FVector2f);
	Corners.Offset = 0;

	FVertexStream& Sprites = Streams.AddDefaulted_GetRef();
	Sprites.VertexBuffer = &Instances;
	Sprites.Stride = sizeof(FPal4EffectSpriteVertex);
	Sprites.Offset = 0;

	FVertexDeclarationElementList Elements;
	GetPSOPrecacheVertexFetchElements(EVertexInputStreamType::Default, Elements);
	FVertexDeclarationRHIRef SpriteDeclaration = PipelineStateCache::GetOrCreateVertexDeclaration(Elements);
	SetDeclaration(SpriteDeclaration);
}

void FPal4EffectSpriteVertexFactory::SetBatch(uint32 FirstInstance, bool bInUpright)
{
	Streams[1].Offset = FirstInstance * sizeof(FPal4EffectSpriteVertex);
	bUpright = bInUpright;
}

bool FPal4EffectSpriteVertexFactory::ShouldCompilePermutation(
	const FVertexFactoryShaderPermutationParameters& Parameters)
{
	return Parameters.MaterialParameters.bIsUsedWithParticleSprites ||
		Parameters.MaterialParameters.bIsSpecialEngineMaterial;
}

void FPal4EffectSpriteVertexFactory::GetPSOPrecacheVertexFetchElements(
	EVertexInputStreamType InputStreamType, FVertexDeclarationElementList& Elements)
{
	using FSprite = FPal4EffectSpriteVertex;
	constexpr uint16 Stride = sizeof(FSprite);
	Elements.Emplace(0, 0, VET_Float2, 0, sizeof(FVector2f), false);
	Elements.Emplace(1, STRUCT_OFFSET(FSprite, Position), VET_Float3, 1, Stride, true);
	Elements.Emplace(1, STRUCT_OFFSET(FSprite, Rotation), VET_Float1, 2, Stride, true);
	Elements.Emplace(1, STRUCT_OFFSET(FSprite, Size), VET_Float2, 3, Stride, true);
	Elements.Emplace(1, STRUCT_OFFSET(FSprite, Color), VET_Color, 4, Stride, true);
}

IMPLEMENT_VERTEX_FACTORY_PARAMETER_TYPE(FPal4EffectSpriteVertexFactory, SF_Vertex, FPal4SpriteShaderParameters);
IMPLEMENT_VERTEX_FACTORY_TYPE(FPal4EffectSpriteVertexFactory,
	"/Pal4EffectRenderer/Pal4EffectSpriteVertexFactory.ush",
	EVertexFactoryFlags::UsedWithMaterials | EVertexFactoryFlags::SupportsPSOPrecaching);
