#include "RuntimeSkinComponent.h"

#include "Engine/World.h"
#include "Materials/Material.h"
#include "Materials/MaterialInterface.h"
#include "MeshElementCollector.h"
#include "Misc/EngineVersionComparison.h"
#include "PrimitiveSceneProxy.h"
#include "RHICommandList.h"
#include "RHIUtilities.h"
#include "RuntimeSkinStream.h"
#include "SceneInterface.h"

namespace
{
constexpr int32 MaxAnimationRows = 64 * 1024 * 1024 / sizeof(FVector4f);

struct FRuntimeSkinSection
{
	int32 FirstIndex;
	int32 IndexCount;
	uint32 MinVertex;
	uint32 MaxVertex;
};
}

struct FRuntimeSkinBuffers
{
	FVertexBuffer Vertices;
	FIndexBuffer Indices;
	FBufferRHIRef Animation;
	FShaderResourceViewRHIRef AnimationView;
	TArray<FRuntimeSkinSection> Sections;
	FBoxSphereBounds Bounds{ForceInit};
	int32 VertexCount = 0;
	int32 FrameCount = 0;
	int32 BoneCount = 0;
	int32 ClipCount = 0;

	~FRuntimeSkinBuffers()
	{
		Vertices.ReleaseResource();
		Indices.ReleaseResource();
	}

	void Initialize(FRHICommandListBase& RHICmdList, const TArray<FRuntimeSkinVertex>& VertexData,
		const TArray<uint32>& IndexData, const TArray<FVector4f>& AnimationData)
	{
		Vertices.InitResource(RHICmdList);
		Indices.InitResource(RHICmdList);
		const auto Usage = EBufferUsageFlags::Static;
		auto VertexUpload = RHICmdList.CreateBufferInitializer(
			FRHIBufferCreateDesc::CreateVertex<FRuntimeSkinVertex>(TEXT("RuntimeSkinVertices"), VertexData.Num())
				.AddUsage(Usage).SetInitialState(ERHIAccess::VertexOrIndexBuffer).SetInitActionInitializer());
		VertexUpload.WriteData(VertexData.GetData(), VertexData.Num() * sizeof(FRuntimeSkinVertex));
		Vertices.VertexBufferRHI = VertexUpload.Finalize();

		auto IndexUpload = RHICmdList.CreateBufferInitializer(
			FRHIBufferCreateDesc::CreateIndex<uint32>(TEXT("RuntimeSkinIndices"), IndexData.Num())
				.AddUsage(Usage).SetInitialState(ERHIAccess::VertexOrIndexBuffer).SetInitActionInitializer());
		IndexUpload.WriteData(IndexData.GetData(), IndexData.Num() * sizeof(uint32));
		Indices.IndexBufferRHI = IndexUpload.Finalize();

		const uint32 AnimationBytes = AnimationData.Num() * sizeof(FVector4f);
		auto AnimationUpload = RHICmdList.CreateBufferInitializer(
			FRHIBufferCreateDesc::CreateStructured(TEXT("RuntimeSkinAnimation"), AnimationBytes, sizeof(FVector4f))
				.AddUsage(Usage | EBufferUsageFlags::ShaderResource)
				.SetInitialState(ERHIAccess::SRVCompute).SetInitActionInitializer());
		AnimationUpload.WriteData(AnimationData.GetData(), AnimationBytes);
		Animation = AnimationUpload.Finalize();
		AnimationView = RHICmdList.CreateShaderResourceView(Animation, FRHIViewDesc::CreateBufferSRV().SetTypeFromBuffer(Animation));
	}
};

bool URuntimeSkinAsset::UploadSkin(int64 Vertices, int32 VertexCount, int64 Indices, int32 IndexCount,
	int64 AnimationData, int32 RowCount, int32 ClipCount, int32 FrameCount, int32 BoneCount,
	const TArray<int32>& SectionIndexCounts, float BoundsRadius)
{
	if (Buffers || !URuntimeSkinComponent::SupportsRuntimeSkin() || !Vertices || !Indices || !AnimationData ||
		VertexCount <= 0 || VertexCount > 1 << 20 || IndexCount <= 0 || IndexCount > 3 << 20 ||
		RowCount <= ClipCount || RowCount > MaxAnimationRows || ClipCount <= 0 ||
		FrameCount < 1 || FrameCount > 256 || BoneCount < 1 || BoneCount > 256 || SectionIndexCounts.IsEmpty() ||
		!FMath::IsFinite(BoundsRadius) || BoundsRadius <= 0)
	{
		return false;
	}

	const auto* SourceIndices = reinterpret_cast<const uint32*>(Indices);
	const auto* SourceAnimation = reinterpret_cast<const uint8*>(AnimationData);
	FVector4f Header;
	FMemory::Memcpy(&Header, SourceAnimation, sizeof(Header));
	const int32 EndOfSkeleton = 1 + (FrameCount + BoneCount) * 4;
	if (Header.X != 1 || Header.Y != 1 + FrameCount * 4 || Header.Z != RowCount - ClipCount ||
		RowCount - ClipCount < EndOfSkeleton)
	{
		return false;
	}

	TArray<FRuntimeSkinSection> Sections;
	int32 FirstIndex = 0;
	for (int32 Count : SectionIndexCounts)
	{
		if (Count <= 0 || Count % 3 != 0 || Count > IndexCount - FirstIndex) return false;
		uint32 MinVertex = VertexCount;
		uint32 MaxVertex = 0;
		for (int32 Index = FirstIndex; Index < FirstIndex + Count; ++Index)
		{
			const uint32 Vertex = SourceIndices[Index];
			if (Vertex >= uint32(VertexCount)) return false;
			MinVertex = FMath::Min(MinVertex, Vertex);
			MaxVertex = FMath::Max(MaxVertex, Vertex);
		}
		Sections.Add({FirstIndex, Count, MinVertex, MaxVertex});
		FirstIndex += Count;
	}
	if (FirstIndex != IndexCount) return false;

	// The last reference may be released by GC or on the render thread.
	Buffers = MakeShareable(new FRuntimeSkinBuffers, [](FRuntimeSkinBuffers* Resource)
	{
		if (IsInRenderingThread())
		{
			delete Resource;
		}
		else
		{
			ENQUEUE_RENDER_COMMAND(ReleaseRuntimeSkin)([Resource](FRHICommandListBase&) { delete Resource; });
		}
	});
	Buffers->Sections = MoveTemp(Sections);
	Buffers->Bounds = FBoxSphereBounds(FVector::ZeroVector, FVector(BoundsRadius), BoundsRadius);
	Buffers->VertexCount = VertexCount;
	Buffers->FrameCount = FrameCount;
	Buffers->BoneCount = BoneCount;
	Buffers->ClipCount = ClipCount;
	TArray<FRuntimeSkinVertex> VertexData(reinterpret_cast<const FRuntimeSkinVertex*>(Vertices), VertexCount);
	TArray<uint32> IndexData(SourceIndices, IndexCount);
	TArray<FVector4f> Rows;
	Rows.SetNumUninitialized(RowCount);
	FMemory::Memcpy(Rows.GetData(), SourceAnimation, RowCount * sizeof(FVector4f));
	ENQUEUE_RENDER_COMMAND(UploadRuntimeSkin)(
		[Resource = Buffers, Vertices = MoveTemp(VertexData), Indices = MoveTemp(IndexData), Animation = MoveTemp(Rows)]
		(FRHICommandListBase& RHICmdList)
		{
			Resource->Initialize(RHICmdList, Vertices, Indices, Animation);
		});
	return true;
}

bool URuntimeSkinAsset::UpdateSkinVertices(int32 FirstVertex, int32 Count, int64 Vertices)
{
	if (!Buffers || !Vertices || FirstVertex < 0 || Count <= 0 || Count > Buffers->VertexCount - FirstVertex)
	{
		return false;
	}

	TArray<FRuntimeSkinVertex> Data(reinterpret_cast<const FRuntimeSkinVertex*>(Vertices), Count);
	ENQUEUE_RENDER_COMMAND(UpdateRuntimeSkinRange)(
		[Resource = Buffers, FirstVertex, Data = MoveTemp(Data)](FRHICommandListImmediate& RHICmdList)
		{
			// A discard lock could invalidate all the other sections of the mesh.
			// Copy a bounded range into the existing pre-skin vertex buffer.
			const uint32 Bytes = Data.Num() * sizeof(FRuntimeSkinVertex);
			auto Upload = RHICmdList.CreateBufferInitializer(
				FRHIBufferCreateDesc::CreateVertex<FRuntimeSkinVertex>(TEXT("RuntimeSkinRange"), Data.Num())
					.AddUsage(EBufferUsageFlags::Static | EBufferUsageFlags::SourceCopy)
					.SetInitialState(ERHIAccess::CopySrc).SetInitActionInitializer());
			Upload.WriteData(Data.GetData(), Bytes);
			FBufferRHIRef Source = Upload.Finalize();
			FRHIBuffer* Target = Resource->Vertices.VertexBufferRHI;
			RHICmdList.Transition(FRHITransitionInfo(Target, ERHIAccess::VertexOrIndexBuffer, ERHIAccess::CopyDest));
			RHICmdList.CopyBufferRegion(Target, FirstVertex * sizeof(FRuntimeSkinVertex), Source, 0, Bytes);
			RHICmdList.Transition(FRHITransitionInfo(Target, ERHIAccess::CopyDest, ERHIAccess::VertexOrIndexBuffer));
		});
	return true;
}

void URuntimeSkinAsset::BeginDestroy()
{
	Buffers.Reset();
	Super::BeginDestroy();
}

class FRuntimeSkinSceneProxy final : public FPrimitiveSceneProxy
{
public:
	FRuntimeSkinSceneProxy(const URuntimeSkinComponent& Component, TSharedPtr<FRuntimeSkinBuffers> InBuffers,
		const TArray<TObjectPtr<UMaterialInterface>>& InMaterials, int32 InAttachmentSection, FRuntimeSkinPose InPose)
		: FPrimitiveSceneProxy(&Component), Buffers(MoveTemp(InBuffers)), Pose(InPose), AttachmentSection(InAttachmentSection)
	{
		const EShaderPlatform Platform = Component.GetWorld()->Scene->GetShaderPlatform();
		for (UMaterialInterface* Material : InMaterials)
		{
			Materials.Add(Material->GetRenderProxy());
			MaterialRelevance |= Material->GetRelevance(Platform);
		}
	}

	void CreateRenderThreadResources(FRHICommandListBase& RHICmdList) override
	{
		Matrices.Initialize(RHICmdList, TEXT("RuntimeSkinMatrices"), sizeof(FVector4f), Buffers->BoneCount * 3,
			BUF_None, false, false, ERHIAccess::SRVGraphics);
		Factory = MakeUnique<FRuntimeSkinVertexFactory>(GetScene().GetFeatureLevel(), Buffers->Vertices,
			Matrices.SRV, Buffers->BoneCount);
		Factory->InitResource(RHICmdList);
		EvaluatePose(static_cast<FRHIComputeCommandList&>(RHICmdList), Pose);
	}

	void DestroyRenderThreadResources() override
	{
		Factory->ReleaseResource();
		Factory.Reset();
		Matrices.Release();
	}

	void ApplyPose(FRHIComputeCommandList& RHICmdList, FRuntimeSkinPose InPose)
	{
		if (!Pose.SameSample(InPose))
		{
			EvaluatePose(RHICmdList, InPose);
		}
		Pose = InPose;
	}

	SIZE_T GetTypeHash() const override
	{
		static int32 Type;
		return PointerHash(&Type);
	}

	uint32 GetMemoryFootprint() const override { return sizeof(*this) + Materials.GetAllocatedSize(); }

	FPrimitiveViewRelevance GetViewRelevance(const FSceneView* View) const override
	{
		FPrimitiveViewRelevance Result;
		Result.bDrawRelevance = IsShown(View);
		Result.bShadowRelevance = IsShadowCast(View);
		Result.bDynamicRelevance = true;
		Result.bRenderInMainPass = ShouldRenderInMainPass();
		Result.bRenderInDepthPass = ShouldRenderInDepthPass();
		Result.bRenderCustomDepth = ShouldRenderCustomDepth();
		MaterialRelevance.SetPrimitiveViewRelevance(Result);
		Result.bVelocityRelevance = DrawsVelocity() && Result.bOpaque && Result.bRenderInMainPass;
		return Result;
	}

	bool CanBeOccluded() const override { return !MaterialRelevance.bDisableDepthTest; }

	void GetDynamicMeshElements(const TArray<const FSceneView*>& Views, const FSceneViewFamily& ViewFamily,
		uint32 VisibilityMap, FMeshElementCollector& Collector) const override
	{
		const int32 SectionCount = Pose.bShowAttachments ? Buffers->Sections.Num() : AttachmentSection;
		for (int32 ViewIndex = 0; ViewIndex < Views.Num(); ++ViewIndex)
		{
			if (!(VisibilityMap & (1u << ViewIndex))) continue;
			for (int32 SectionIndex = 0; SectionIndex < SectionCount; ++SectionIndex)
			{
				const FRuntimeSkinSection& Section = Buffers->Sections[SectionIndex];
				FMeshBatch& Mesh = Collector.AllocateMesh();
				FMeshBatchElement& Element = Mesh.Elements[0];
				Element.IndexBuffer = &Buffers->Indices;
				Element.FirstIndex = Section.FirstIndex;
				Element.NumPrimitives = Section.IndexCount / 3;
				Element.MinVertexIndex = Section.MinVertex;
				Element.MaxVertexIndex = Section.MaxVertex;
				Element.PrimitiveUniformBuffer = GetUniformBuffer();
				Mesh.VertexFactory = Factory.Get();
				Mesh.MaterialRenderProxy = Materials[SectionIndex];
				Mesh.Type = PT_TriangleList;
				Mesh.DepthPriorityGroup = SDPG_World;
				Mesh.ReverseCulling = IsLocalToWorldDeterminantNegative();
				Mesh.CastShadow = CastsDynamicShadow();
				Mesh.bCanApplyViewModeOverrides = false;
				Collector.AddMesh(ViewIndex, Mesh);
			}
		}
	}

private:
	void EvaluatePose(FRHIComputeCommandList& RHICmdList, FRuntimeSkinPose InPose)
	{
		DispatchRuntimeSkinPose(RHICmdList, GetScene().GetFeatureLevel(), Buffers->AnimationView,
			Matrices, Buffers->FrameCount, Buffers->BoneCount, InPose);
	}

	TSharedPtr<FRuntimeSkinBuffers> Buffers;
	FRWBufferStructured Matrices;
	TUniquePtr<FRuntimeSkinVertexFactory> Factory;
	TArray<const FMaterialRenderProxy*> Materials;
	FMaterialRelevance MaterialRelevance;
	FRuntimeSkinPose Pose;
	int32 AttachmentSection;
};

URuntimeSkinComponent::URuntimeSkinComponent()
{
	CastShadow = false;
	SetCollisionEnabled(ECollisionEnabled::NoCollision);
	SetGenerateOverlapEvents(false);
}

bool URuntimeSkinComponent::SupportsRuntimeSkin()
{
	return GDynamicRHI && !IsOpenGLPlatform(GMaxRHIShaderPlatform) &&
		IsFeatureLevelSupported(GMaxRHIShaderPlatform, ERHIFeatureLevel::ES3_1);
}

bool URuntimeSkinComponent::BindSkin(URuntimeSkinAsset* Skin, const TArray<UMaterialInterface*>& Materials,
	int32 FirstAttachmentSection)
{
	if (Asset || !Skin || !Skin->Buffers || !GetWorld() || !GetWorld()->Scene ||
		Materials.Num() != Skin->Buffers->Sections.Num() || FirstAttachmentSection < 1 ||
		FirstAttachmentSection > Materials.Num())
	{
		return false;
	}

	for (UMaterialInterface* Material : Materials)
	{
		// Keep this in sync with the vertex factory's shader permutations.
		// Unlit meshes retain their existing path. Lit materials must opt in.
		if (!Material) return false;
		const auto Models = Material->GetShadingModels();
		if (Models.HasShadingModel(MSM_Unlit)) continue;
		if (!FRuntimeSkinVertexFactory::SupportsLitModel(Models)) return false;
#if UE_VERSION_OLDER_THAN(5, 9, 0)
		const UMaterial* BaseMaterial = Material->GetBaseMaterial();
		if (!BaseMaterial || !BaseMaterial->GetUsageByFlag(MATUSAGE_SkeletalMesh)) return false;
#else
		if (!Material->GetUsageByFlag(MATUSAGE_SkeletalMesh)) return false;
#endif
	}
	Asset = Skin;
	SkinMaterials.Reset(Materials.Num());
	for (UMaterialInterface* Material : Materials) SkinMaterials.Add(Material);
	AttachmentSection = FirstAttachmentSection;
	UpdateBounds();
	MarkRenderStateDirty();
	return true;
}

void URuntimeSkinComponent::SetSkinPose(int32 Clip, float Time, bool bShowAttachments)
{
	SetBlendedSkinPose(Clip, Time, 0, 0, 1, bShowAttachments);
}

void URuntimeSkinComponent::SetBlendedSkinPose(int32 Clip, float Time, int32 PreviousClip, float PreviousTime,
	float Blend, bool bShowAttachments)
{
	if (!Asset || !Asset->Buffers || Clip < 0 || Clip >= Asset->Buffers->ClipCount || !FMath::IsFinite(Time) ||
		!FMath::IsFinite(Blend) || Blend < 0 || Blend > 1) return;
	FRuntimeSkinPose Next{uint32(Clip), Time, bShowAttachments};
	if (Blend < 1)
	{
		if (PreviousClip < 0 || PreviousClip >= Asset->Buffers->ClipCount || !FMath::IsFinite(PreviousTime)) return;
		Next.PreviousClip = uint32(PreviousClip);
		Next.PreviousTime = PreviousTime;
		Next.Blend = Blend;
	}
	if (Pose.SameSample(Next) && Pose.bShowAttachments == bShowAttachments) return;
	Pose = Next;
	MarkRenderDynamicDataDirty();
}

FPrimitiveSceneProxy* URuntimeSkinComponent::CreateSceneProxy()
{
	return Asset && Asset->Buffers
		? new FRuntimeSkinSceneProxy(*this, Asset->Buffers, SkinMaterials, AttachmentSection, Pose) : nullptr;
}

void URuntimeSkinComponent::GetUsedMaterials(TArray<UMaterialInterface*>& OutMaterials, bool bGetDebugMaterials) const
{
	for (UMaterialInterface* Material : SkinMaterials) OutMaterials.Add(Material);
}

FBoxSphereBounds URuntimeSkinComponent::CalcBounds(const FTransform& LocalToWorld) const
{
	return Asset && Asset->Buffers ? Asset->Buffers->Bounds.TransformBy(LocalToWorld)
		: Super::CalcBounds(LocalToWorld);
}

void URuntimeSkinComponent::SendRenderDynamicData_Concurrent()
{
	Super::SendRenderDynamicData_Concurrent();
	if (auto* Proxy = static_cast<FRuntimeSkinSceneProxy*>(SceneProxy))
	{
		ENQUEUE_RENDER_COMMAND(SelectRuntimeSkinPose)(
			[Proxy, NewPose = Pose](FRHICommandListImmediate& RHICmdList) { Proxy->ApplyPose(RHICmdList, NewPose); });
	}
}
