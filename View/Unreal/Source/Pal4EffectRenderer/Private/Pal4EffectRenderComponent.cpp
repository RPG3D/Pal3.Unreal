#include "Pal4EffectRenderComponent.h"

#include "Engine/World.h"
#include "Materials/MaterialInterface.h"
#include "MeshElementCollector.h"
#include "Pal4EffectSpriteVertexFactory.h"
#if __has_include("ParticleSharedResources.h")
#include "ParticleSharedResources.h"
#else
#include "ParticleResources.h"
#endif
#include "PrimitiveSceneProxy.h"
#include "RHICommandList.h"
#include "SceneInterface.h"
#include "SceneManagement.h"

struct FPal4EffectFrameData
{
	TArray<FPal4EffectSpriteVertex> Vertices;
	TArray<FPal4EffectSpriteBatchDesc> Batches;
};

class FPal4EffectSceneProxy final : public FPrimitiveSceneProxy
{
public:
	FPal4EffectSceneProxy(const UPal4EffectRenderComponent& Component,
		TSharedPtr<const FPal4EffectFrameData> InitialFrame)
		: FPrimitiveSceneProxy(&Component), FrameData(MoveTemp(InitialFrame))
	{
		const EShaderPlatform Platform = Component.GetWorld()->Scene->GetShaderPlatform();
		for (int32 Index = 0; Index < Component.GetSpriteMaterialCount(); ++Index)
		{
			UMaterialInterface* Material = Component.GetSpriteMaterial(Index);
			Materials.Add(Material ? Material->GetRenderProxy() : nullptr);
			if (Material)
			{
				MaterialRelevance |= Material->GetRelevance(Platform);
			}
		}
	}

	void CreateRenderThreadResources(FRHICommandListBase& RHICmdList) override
	{
		InstanceBuffer.InitResource(RHICmdList);
		for (int32 Index = 0; Index < Materials.Num(); ++Index)
		{
			auto Factory = MakeUnique<FPal4EffectSpriteVertexFactory>(GetScene().GetFeatureLevel(), InstanceBuffer);
			Factory->InitResource(RHICmdList);
			Factories.Add(MoveTemp(Factory));
		}
		ApplyFrame(RHICmdList);
	}

	void DestroyRenderThreadResources() override
	{
		for (auto& Factory : Factories)
		{
			Factory->ReleaseResource();
		}
		Factories.Reset();
		InstanceBuffer.ReleaseResource();
		Capacity = 0;
	}

	void SetFrame(FRHICommandListBase& RHICmdList, TSharedPtr<const FPal4EffectFrameData> NewFrame)
	{
		FrameData = MoveTemp(NewFrame);
		ApplyFrame(RHICmdList);
	}

	SIZE_T GetTypeHash() const override
	{
		static int32 Type;
		return PointerHash(&Type);
	}

	uint32 GetMemoryFootprint() const override
	{
		return sizeof(*this) + Materials.GetAllocatedSize() + Factories.GetAllocatedSize();
	}

	FPrimitiveViewRelevance GetViewRelevance(const FSceneView* View) const override
	{
		FPrimitiveViewRelevance Result;
		Result.bDrawRelevance = IsShown(View);
		Result.bDynamicRelevance = true;
		Result.bRenderInMainPass = ShouldRenderInMainPass();
		MaterialRelevance.SetPrimitiveViewRelevance(Result);
		return Result;
	}

	void GetDynamicMeshElements(const TArray<const FSceneView*>& Views,
		const FSceneViewFamily& ViewFamily, uint32 VisibilityMap,
		FMeshElementCollector& Collector) const override
	{
		if (!FrameData || !InstanceBuffer.VertexBufferRHI)
		{
			return;
		}

		for (const FPal4EffectSpriteBatchDesc& Batch : FrameData->Batches)
		{
			if (!Materials[Batch.MaterialIndex])
			{
				continue;
			}
			for (int32 ViewIndex = 0; ViewIndex < Views.Num(); ++ViewIndex)
			{
				if ((VisibilityMap & (1u << ViewIndex)) == 0)
				{
					continue;
				}
				FMeshBatch& Mesh = Collector.AllocateMesh();
				FMeshBatchElement& Element = Mesh.Elements[0];
				Element.IndexBuffer = &GParticleIndexBuffer;
				Element.NumPrimitives = 2;
				Element.NumInstances = Batch.NumInstances;
				Element.FirstIndex = 0;
				Element.MinVertexIndex = 0;
				Element.MaxVertexIndex = 3;
				Element.PrimitiveUniformBuffer = GetUniformBuffer();
				Mesh.VertexFactory = Factories[Batch.MaterialIndex].Get();
				Mesh.MaterialRenderProxy = Materials[Batch.MaterialIndex];
				Mesh.Type = PT_TriangleList;
				Mesh.DepthPriorityGroup = SDPG_World;
				Mesh.CastShadow = false;
				Mesh.bUseAsOccluder = false;
				Mesh.bDisableBackfaceCulling = true;
				Collector.AddMesh(ViewIndex, Mesh);
			}
		}
	}

private:
	void ApplyFrame(FRHICommandListBase& RHICmdList)
	{
		if (!FrameData || FrameData->Batches.IsEmpty())
		{
			return;
		}

		const uint32 Count = FrameData->Vertices.Num();
		if (Count > Capacity)
		{
			Capacity = FMath::RoundUpToPowerOfTwo(Count);
			InstanceBuffer.VertexBufferRHI = RHICmdList.CreateBuffer(
				FRHIBufferCreateDesc::CreateVertex<FPal4EffectSpriteVertex>(TEXT("Pal4SpriteInstances"), Capacity)
					.AddUsage(EBufferUsageFlags::Dynamic)
					.SetInitialState(ERHIAccess::VertexOrIndexBuffer));
		}
		const uint32 Bytes = Count * sizeof(FPal4EffectSpriteVertex);
		void* Destination = RHICmdList.LockBuffer(InstanceBuffer.VertexBufferRHI, 0, Bytes, RLM_WriteOnly);
		FMemory::Memcpy(Destination, FrameData->Vertices.GetData(), Bytes);
		RHICmdList.UnlockBuffer(InstanceBuffer.VertexBufferRHI);

		for (const FPal4EffectSpriteBatchDesc& Batch : FrameData->Batches)
		{
			Factories[Batch.MaterialIndex]->SetBatch(Batch.FirstInstance, (Batch.Flags & 1) != 0);
		}
	}

	FVertexBuffer InstanceBuffer;
	uint32 Capacity = 0;
	TArray<const FMaterialRenderProxy*> Materials;
	TArray<TUniquePtr<FPal4EffectSpriteVertexFactory>> Factories;
	FMaterialRelevance MaterialRelevance;
	TSharedPtr<const FPal4EffectFrameData> FrameData;
};

UPal4EffectRenderComponent::UPal4EffectRenderComponent()
{
	CastShadow = false;
	bUseAsOccluder = false;
	SetCollisionEnabled(ECollisionEnabled::NoCollision);
	SetGenerateOverlapEvents(false);
}

void UPal4EffectRenderComponent::SetSpriteMaterial(int32 Index, UMaterialInterface* Material)
{
	if (Index < 0 || (SpriteMaterials.IsValidIndex(Index) && SpriteMaterials[Index] == Material))
	{
		return;
	}
	SpriteMaterials.SetNum(FMath::Max(SpriteMaterials.Num(), Index + 1));
	SpriteMaterials[Index] = Material;
	MarkRenderStateDirty();
}

bool UPal4EffectRenderComponent::SetSpriteData(
	const TArray<FPal4EffectSpriteInstance>& InInstances,
	const TArray<FPal4EffectSpriteBatchDesc>& InBatches)
{
	TSharedRef<FPal4EffectFrameData> NewFrame = MakeShared<FPal4EffectFrameData>();
	TBitArray<> UsedMaterials(false, SpriteMaterials.Num());
	for (const FPal4EffectSpriteBatchDesc& Batch : InBatches)
	{
		if (Batch.FirstInstance < 0 || Batch.FirstInstance >= InInstances.Num() ||
			Batch.NumInstances <= 0 || Batch.NumInstances > InInstances.Num() - Batch.FirstInstance ||
			!UsedMaterials.IsValidIndex(Batch.MaterialIndex) || UsedMaterials[Batch.MaterialIndex])
		{
			continue;
		}
		UsedMaterials[Batch.MaterialIndex] = true;
		NewFrame->Batches.Add(Batch);
	}

	FBox Box(ForceInit);
	if (!NewFrame->Batches.IsEmpty())
	{
		NewFrame->Vertices.Reserve(InInstances.Num());
		for (const FPal4EffectSpriteInstance& Instance : InInstances)
		{
			NewFrame->Vertices.Add({Instance.Position, Instance.Rotation, Instance.Size, Instance.Color.ToFColor(false)});
			const FVector Center(Instance.Position);
			const FVector Extent(FVector2D(Instance.Size).Size() * 0.5);
			Box += FBox(Center - Extent, Center + Extent);
		}
	}

	if (FrameData && FrameData->Vertices == NewFrame->Vertices && FrameData->Batches == NewFrame->Batches)
	{
		return false;
	}
	FrameData = MoveTemp(NewFrame);
	const FBoxSphereBounds NewBounds(Box.IsValid ? FBoxSphereBounds(Box) : FBoxSphereBounds(ForceInit));
	if (NewBounds.Origin != LocalBounds.Origin || NewBounds.BoxExtent != LocalBounds.BoxExtent)
	{
		LocalBounds = NewBounds;
		UpdateBounds();
		MarkRenderTransformDirty();
	}
	MarkRenderDynamicDataDirty();
	return true;
}

FPrimitiveSceneProxy* UPal4EffectRenderComponent::CreateSceneProxy()
{
	return new FPal4EffectSceneProxy(*this, FrameData);
}

void UPal4EffectRenderComponent::GetUsedMaterials(TArray<UMaterialInterface*>& OutMaterials, bool bGetDebugMaterials) const
{
	Super::GetUsedMaterials(OutMaterials, bGetDebugMaterials);
	for (UMaterialInterface* Material : SpriteMaterials)
	{
		if (Material)
		{
			OutMaterials.Add(Material);
		}
	}
}

FBoxSphereBounds UPal4EffectRenderComponent::CalcBounds(const FTransform& LocalToWorld) const
{
	return LocalBounds.TransformBy(LocalToWorld);
}

void UPal4EffectRenderComponent::SendRenderDynamicData_Concurrent()
{
	Super::SendRenderDynamicData_Concurrent();
	auto* Proxy = static_cast<FPal4EffectSceneProxy*>(GetSceneProxy());
	if (Proxy)
	{
		ENQUEUE_RENDER_COMMAND(Pal4SpriteFrame)(
			[Proxy, Frame = FrameData](FRHICommandListImmediate& RHICmdList)
			{
				Proxy->SetFrame(RHICmdList, Frame);
			});
	}
}
