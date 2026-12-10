#include "Mv3MeshComponent.h"

#include "GlobalShader.h"
#include "LocalVertexFactory.h"
#include "Materials/Material.h"
#include "MeshElementCollector.h"
#include "Misc/CommandLine.h"
#include "Misc/Crc.h"
#include "Misc/Parse.h"
#include "PrimitiveSceneProxy.h"
#include "PrimitiveUniformShaderParametersBuilder.h"
#include "RHIUtilities.h"
#include "RHIGPUReadback.h"
#include "RenderGraphUtils.h"
#include "Rendering/ColorVertexBuffer.h"
#include "Rendering/StaticMeshVertexBuffer.h"
#include "SceneInterface.h"
#include "SceneManagement.h"

#if WITH_DEV_AUTOMATION_TESTS
#include "Misc/AutomationTest.h"
#endif

namespace
{
constexpr uint32 Mv3PoseGroupSize = 64;
constexpr int64 Mv3RenderBudget = 48 * 1024 * 1024;
std::atomic<int64> GMv3RenderBytes = 0;
constexpr ERHIAccess PositionReadAccess = ERHIAccess::VertexOrIndexBuffer | ERHIAccess::SRVGraphics;

struct FMv3PackedVertex
{
	int16 X;
	int16 Y;
	int16 Z;
	uint16 N;
};
static_assert(sizeof(FMv3PackedVertex) == 8);

bool SupportsMv3Shaders(EShaderPlatform Platform)
{
	return !IsOpenGLPlatform(Platform) && IsFeatureLevelSupported(Platform, ERHIFeatureLevel::ES3_1);
}

class FMv3PoseCS final : public FGlobalShader
{
	DECLARE_GLOBAL_SHADER(FMv3PoseCS);
	SHADER_USE_PARAMETER_STRUCT(FMv3PoseCS, FGlobalShader);

	BEGIN_SHADER_PARAMETER_STRUCT(FParameters, )
		SHADER_PARAMETER_SRV(StructuredBuffer<uint2>, Frames)
		SHADER_PARAMETER_SRV(StructuredBuffer<uint>, SourceIndices)
		SHADER_PARAMETER_UAV(RWBuffer<float>, Positions)
		SHADER_PARAMETER(uint32, SourceVertexCount)
		SHADER_PARAMETER(uint32, CornerCount)
		SHADER_PARAMETER(uint32, FrameA)
		SHADER_PARAMETER(uint32, FrameB)
		SHADER_PARAMETER(float, Alpha)
		SHADER_PARAMETER(float, PositionScale)
	END_SHADER_PARAMETER_STRUCT()

	static bool ShouldCompilePermutation(const FGlobalShaderPermutationParameters& Parameters)
	{
		return SupportsMv3Shaders(Parameters.Platform);
	}
};
IMPLEMENT_GLOBAL_SHADER(FMv3PoseCS, "/RuntimeSkinRenderer/Mv3Pose.usf", "EvaluateMv3Pose", SF_Compute);
}

struct FMv3RenderData
{
	FBufferRHIRef Frames;
	FBufferRHIRef SourceIndices;
	FShaderResourceViewRHIRef FrameView;
	FShaderResourceViewRHIRef SourceIndexView;
	FStaticMeshVertexBuffer Attributes[2];
	FIndexBuffer Indices;

	FBoxSphereBounds Bounds{ForceInit};
	int32 SourceVertexCount = 0;
	int32 CornerCount = 0;
	int32 FrameCount = 0;
	int32 IndexCount = 0;
	float PositionScale = 0;
	int64 AllocatedBytes = 0;

	~FMv3RenderData()
	{
		Indices.ReleaseResource();
		for (auto& Buffer : Attributes)
		{
			Buffer.ReleaseResource();
		}
		GMv3RenderBytes.fetch_sub(AllocatedBytes, std::memory_order_relaxed);
	}

	void Initialize(FRHICommandListBase& RHICmdList, TConstArrayView<FMv3PackedVertex> Packed,
		TConstArrayView<int32> Mapping, TConstArrayView<int32> Triangles)
	{
		const auto UploadStructured = [&RHICmdList](const TCHAR* Name, const void* Bytes, uint32 Size,
			uint32 Stride, FBufferRHIRef& Buffer, FShaderResourceViewRHIRef& View)
		{
			auto Upload = RHICmdList.CreateBufferInitializer(FRHIBufferCreateDesc::CreateStructured(Name, Size, Stride)
				.AddUsage(BUF_Static | BUF_ShaderResource).SetInitialState(ERHIAccess::SRVCompute).SetInitActionInitializer());
			Upload.WriteData(Bytes, Size);
			Buffer = Upload.Finalize();
			View = RHICmdList.CreateShaderResourceView(Buffer,
				FRHIViewDesc::CreateBufferSRV().SetTypeFromBuffer(Buffer));
		};
		UploadStructured(TEXT("Mv3Frames"), Packed.GetData(), Packed.Num() * sizeof(FMv3PackedVertex),
			sizeof(FMv3PackedVertex), Frames, FrameView);
		UploadStructured(TEXT("Mv3SourceIndices"), Mapping.GetData(), Mapping.Num() * sizeof(int32),
			sizeof(int32), SourceIndices, SourceIndexView);

		Indices.InitResource(RHICmdList);
		auto IndexUpload = RHICmdList.CreateBufferInitializer(
			FRHIBufferCreateDesc::CreateIndex<uint32>(TEXT("Mv3Triangles"), Triangles.Num())
				.AddUsage(BUF_Static).SetInitialState(ERHIAccess::VertexOrIndexBuffer).SetInitActionInitializer());
		IndexUpload.WriteData(Triangles.GetData(), Triangles.Num() * sizeof(int32));
		Indices.IndexBufferRHI = IndexUpload.Finalize();
		for (auto& Buffer : Attributes)
		{
			Buffer.InitResource(RHICmdList);
		}
	}
};

static void DispatchMv3Pose(FRHIComputeCommandList& RHICmdList, EShaderPlatform Platform,
	const FMv3RenderData& Data, FMv3Pose Pose, const FRWBuffer& Positions)
{
	TRACE_CPUPROFILER_EVENT_SCOPE(Mv3EvaluatePose);
	TShaderMapRef<FMv3PoseCS> Shader(GetGlobalShaderMap(Platform));
	FMv3PoseCS::FParameters Parameters;
	Parameters.Frames = Data.FrameView;
	Parameters.SourceIndices = Data.SourceIndexView;
	Parameters.Positions = Positions.UAV;
	Parameters.SourceVertexCount = Data.SourceVertexCount;
	Parameters.CornerCount = Data.CornerCount;
	Parameters.FrameA = Pose.FrameA;
	Parameters.FrameB = Pose.FrameB;
	Parameters.Alpha = Pose.Alpha;
	Parameters.PositionScale = Data.PositionScale;

	RHICmdList.Transition(FRHITransitionInfo(Positions.Buffer, PositionReadAccess, ERHIAccess::UAVCompute));
	FComputeShaderUtils::Dispatch(RHICmdList, Shader, Parameters,
		FComputeShaderUtils::GetGroupCount(Data.CornerCount, Mv3PoseGroupSize));
	RHICmdList.Transition(FRHITransitionInfo(Positions.Buffer, ERHIAccess::UAVCompute, PositionReadAccess));
}

bool UMv3AnimationAsset::UploadAnimation(int64 PackedVertices, int32 SourceVertexCount, int32 FrameCount,
	TArray<int32> VertexIndices, TArray<int32> Triangles, TArray<FVector> Normals, TArray<FVector2D> UV,
	float PositionScale)
{
	TRACE_CPUPROFILER_EVENT_SCOPE(Mv3UploadAnimation);

	const int32 CornerCount = VertexIndices.Num();
	if (Data || !UMv3MeshComponent::SupportsGpuMv3() || !PackedVertices || SourceVertexCount <= 0 ||
		FrameCount <= 0 || CornerCount <= 0 || Triangles.IsEmpty() || Triangles.Num() % 3 != 0 ||
		Normals.Num() != CornerCount || UV.Num() != CornerCount ||
		!FMath::IsFinite(PositionScale) || PositionScale <= 0)
	{
		return false;
	}

	const int64 VertexCount = int64(SourceVertexCount) * FrameCount;
	if (VertexCount > Mv3RenderBudget / int64(sizeof(FMv3PackedVertex))) return false;
	// Source frames, render-corner mapping, triangles, and two sets of UVs/tangents.
	const int64 StaticBytes = int64(CornerCount) * (sizeof(int32) + 2 * (8 + 4 * 4)) + int64(Triangles.Num()) * sizeof(int32);
	const int64 ClipBytes = VertexCount * sizeof(FMv3PackedVertex) + StaticBytes;
	if (ClipBytes > Mv3RenderBudget - GMv3RenderBytes.load(std::memory_order_relaxed) ||
		VertexIndices.ContainsByPredicate([SourceVertexCount](int32 Index) { return Index < 0 || Index >= SourceVertexCount; }) ||
		Triangles.ContainsByPredicate([CornerCount](int32 Index) { return Index < 0 || Index >= CornerCount; }))
	{
		return false;
	}

	Data = MakeShareable(new FMv3RenderData, [](FMv3RenderData* Resource)
	{
		if (IsInRenderingThread())
		{
			delete Resource;
		}
		else
		{
			ENQUEUE_RENDER_COMMAND(ReleaseMv3Animation)([Resource](FRHICommandListBase&) { delete Resource; });
		}
	});
	Data->SourceVertexCount = SourceVertexCount;
	Data->CornerCount = CornerCount;
	Data->FrameCount = FrameCount;
	Data->IndexCount = Triangles.Num();
	Data->PositionScale = PositionScale;
	Data->AllocatedBytes = ClipBytes;
	GMv3RenderBytes.fetch_add(ClipBytes, std::memory_order_relaxed);

	TArray<FMv3PackedVertex> Packed(reinterpret_cast<const FMv3PackedVertex*>(PackedVertices), int32(VertexCount));
	FBox Bounds(ForceInit);
	for (const FMv3PackedVertex& V : Packed)
	{
		Bounds += FVector(V.Z, -int32(V.X), V.Y) * PositionScale;
	}
	Data->Bounds = FBoxSphereBounds(Bounds.ExpandBy(0.01));

	for (int32 Flip = 0; Flip < 2; ++Flip)
	{
		FStaticMeshVertexBuffer& Buffer = Data->Attributes[Flip];
		Buffer.Init(CornerCount, 4, false);
		for (int32 Corner = 0; Corner < CornerCount; ++Corner)
		{
			const FVector3f Normal(Normals[Corner]);
			const FVector3f Tangent(1, 0, 0);
			Buffer.SetVertexTangents(Corner, Tangent, FVector3f::CrossProduct(Normal, Tangent), Normal);
			Buffer.SetVertexUV(Corner, 0, FVector2f(UV[Corner].X, Flip ? 1.0 - UV[Corner].Y : UV[Corner].Y));
			for (int32 Channel = 1; Channel < 4; ++Channel)
			{
				Buffer.SetVertexUV(Corner, Channel, FVector2f::ZeroVector);
			}
		}
	}

	ENQUEUE_RENDER_COMMAND(UploadMv3Animation)(
		[Resource = Data, Packed = MoveTemp(Packed), Mapping = MoveTemp(VertexIndices), Triangles = MoveTemp(Triangles)]
		(FRHICommandListBase& RHICmdList) { Resource->Initialize(RHICmdList, Packed, Mapping, Triangles); });
	return true;
}

void UMv3AnimationAsset::BeginDestroy()
{
	Data.Reset();
	Super::BeginDestroy();
}

struct FMv3RenderFeedback
{
	// A recorded command list may be submitted after another visibility collector's list.
	// Only reuse a pose after an update has reached the graphics queue.
	std::atomic<uint64> SubmittedRevisions[MAX_NUM_GPUS]{};
	std::atomic<int64> Fingerprint{-1};
};

class FMv3SceneProxy final : public FPrimitiveSceneProxy
{
public:
	FMv3SceneProxy(const UMv3MeshComponent& Component, TSharedPtr<FMv3RenderData> InData,
		TSharedRef<FMv3RenderFeedback> InFeedback, FMv3Pose InPose, bool bFlipV)
		: FPrimitiveSceneProxy(&Component)
		, Data(MoveTemp(InData))
		, Feedback(MoveTemp(InFeedback))
		, Pose(InPose)
		, Material(Component.GetMaterial(0))
		, MaterialRelevance(Material->GetRelevance(GetScene().GetShaderPlatform()))
		, Factory(GetScene().GetFeatureLevel(), "Mv3LocalVertexFactory")
		, UVVariant(bFlipV ? 1 : 0)
	{
	}

	void CreateRenderThreadResources(FRHICommandListBase& RHICmdList) override
	{
		Positions.Initialize(RHICmdList, TEXT("Mv3PosePositions"), sizeof(float), Data->CornerCount * 3,
			PF_R32_FLOAT, PositionReadAccess, BUF_Static | BUF_SourceCopy);
		PositionStream.InitResource(RHICmdList);
		PositionStream.VertexBufferRHI = Positions.Buffer;

		FLocalVertexFactory::FDataType Streams;
		Streams.PositionComponent = FVertexStreamComponent(&PositionStream, 0, sizeof(FVector3f), VET_Float3);
		Streams.PositionComponentSRV = Positions.SRV;
		const auto& Attributes = Data->Attributes[UVVariant];
		Attributes.BindTangentVertexBuffer(&Factory, Streams);
		Attributes.BindPackedTexCoordVertexBuffer(&Factory, Streams);
		Attributes.BindLightMapVertexBuffer(&Factory, Streams, 0);
		FColorVertexBuffer::BindDefaultColorVertexBuffer(&Factory, Streams, FColorVertexBuffer::NullBindStride::ZeroForDefaultBufferBind);
		Factory.SetData(RHICmdList, Streams);
		Factory.InitResource(RHICmdList);
	}

	void DestroyRenderThreadResources() override
	{
		Factory.ReleaseResource();
		PositionStream.ReleaseResource();
		Positions.Release();
	}

	void SetPose(FMv3Pose InPose)
	{
		if (Pose == InPose) return;
		Pose = InPose;
		++PoseRevision;
	}

	void PollPoseFingerprint(FRHICommandListImmediate& RHICmdList)
	{
		if (bReadbackPending)
		{
			if (Readback->IsReady())
			{
				const void* Vertices = Readback->Lock(Positions.NumBytes);
				Feedback->Fingerprint.store(FCrc::MemCrc32(Vertices, Positions.NumBytes), std::memory_order_relaxed);
				Readback->Unlock();
				bReadbackPending = false;
			}
			return;
		}

		// Only sample a pose that reached a visibility collector.
		const uint32 GPUIndex = RHICmdList.GetGPUMask().GetFirstIndex();
		if (!Feedback->SubmittedRevisions[GPUIndex].load(std::memory_order_relaxed)) return;
		if (!Readback)
		{
			Readback = MakeUnique<FRHIGPUBufferReadback>(TEXT("Mv3RenderedPose"));
		}

		SCOPED_GPU_MASK(RHICmdList, FRHIGPUMask::FromIndex(GPUIndex));
		RHICmdList.Transition(FRHITransitionInfo(Positions.Buffer, PositionReadAccess, ERHIAccess::CopySrc));
		Readback->EnqueueCopy(RHICmdList, Positions.Buffer, Positions.NumBytes);
		RHICmdList.Transition(FRHITransitionInfo(Positions.Buffer, ERHIAccess::CopySrc, PositionReadAccess));
		bReadbackPending = true;
	}

	SIZE_T GetTypeHash() const override
	{
		static int32 Type;
		return PointerHash(&Type);
	}

	uint32 GetMemoryFootprint() const override { return sizeof(*this); }

	FPrimitiveViewRelevance GetViewRelevance(const FSceneView* View) const override
	{
		FPrimitiveViewRelevance Result;
		Result.bDrawRelevance = IsShown(View);
		Result.bDynamicRelevance = true;
		Result.bShadowRelevance = IsShadowCast(View);
		Result.bRenderInMainPass = ShouldRenderInMainPass();
		Result.bRenderInDepthPass = ShouldRenderInDepthPass();
		Result.bRenderCustomDepth = ShouldRenderCustomDepth();
		Result.bUsesLightingChannels = GetLightingChannelMask() != GetDefaultLightingChannelMask();
		MaterialRelevance.SetPrimitiveViewRelevance(Result);
		Result.bVelocityRelevance = DrawsVelocity() && Result.bOpaque && Result.bRenderInMainPass;
		return Result;
	}

	bool CanBeOccluded() const override { return !MaterialRelevance.bDisableDepthTest; }

	void GetDynamicMeshElements(const TArray<const FSceneView*>& Views, const FSceneViewFamily& ViewFamily,
		uint32 VisibilityMap, FMeshElementCollector& Collector) const override
	{
		if (VisibilityMap == 0) return;
		FRHICommandList& RHICmdList = Collector.GetRHICommandList();
		EvaluateVisiblePose(RHICmdList);

		for (int32 ViewIndex = 0; ViewIndex < Views.Num(); ++ViewIndex)
		{
			if (!(VisibilityMap & (1u << ViewIndex))) continue;

			FMeshBatch& Mesh = Collector.AllocateMesh();
			FMeshBatchElement& Element = Mesh.Elements[0];
			Element.IndexBuffer = &Data->Indices;
			Element.FirstIndex = 0;
			Element.NumPrimitives = Data->IndexCount / 3;
			Element.MinVertexIndex = 0;
			Element.MaxVertexIndex = Data->CornerCount - 1;

			FDynamicPrimitiveUniformBuffer& Uniform = Collector.AllocateOneFrameResource<FDynamicPrimitiveUniformBuffer>();
			FPrimitiveUniformShaderParametersBuilder Builder;
			BuildUniformShaderParameters(Builder);
			Uniform.Set(RHICmdList, Builder);
			Element.PrimitiveUniformBufferResource = &Uniform.UniformBuffer;

			Mesh.VertexFactory = &Factory;
			Mesh.MaterialRenderProxy = Material->GetRenderProxy();
			Mesh.Type = PT_TriangleList;
			Mesh.DepthPriorityGroup = SDPG_World;
			Mesh.ReverseCulling = IsLocalToWorldDeterminantNegative();
			Mesh.bCanApplyViewModeOverrides = false;
			Collector.AddMesh(ViewIndex, Mesh);
		}
	}

private:
	void EvaluateVisiblePose(FRHICommandList& RHICmdList) const
	{
		const FRHIGPUMask GPUMask = RHICmdList.GetGPUMask();
		bool bNeedsUpdate = false;
		for (uint32 GPUIndex : GPUMask)
		{
			bNeedsUpdate |= Feedback->SubmittedRevisions[GPUIndex].load(std::memory_order_relaxed) != PoseRevision;
		}
		if (!bNeedsUpdate) return;

		// Use the consumer's graphics list. Overlapping collectors can both queue an
		// update, but each draw has the required pose regardless of submission order.
		DispatchMv3Pose(RHICmdList, GetScene().GetShaderPlatform(), *Data, Pose, Positions);
		RHICmdList.EnqueueLambda(TEXT("MarkMv3PoseSubmitted"),
			[State = Feedback, Revision = PoseRevision, GPUMask](FRHICommandList&)
			{
				for (uint32 GPUIndex : GPUMask)
				{
					State->SubmittedRevisions[GPUIndex].store(Revision, std::memory_order_relaxed);
				}
			});
	}

	const TSharedPtr<FMv3RenderData> Data;
	const TSharedRef<FMv3RenderFeedback> Feedback;
	FMv3Pose Pose;
	uint64 PoseRevision = 1;
	UMaterialInterface* const Material;
	const FMaterialRelevance MaterialRelevance;
	FLocalVertexFactory Factory;
	const int32 UVVariant;
	FRWBuffer Positions;
	FVertexBuffer PositionStream;
	TUniquePtr<FRHIGPUBufferReadback> Readback;
	bool bReadbackPending = false;
};

UMv3MeshComponent::UMv3MeshComponent()
{
	SetCollisionEnabled(ECollisionEnabled::NoCollision);
	SetGenerateOverlapEvents(false);
}

bool UMv3MeshComponent::SupportsGpuMv3()
{
	static const bool bForceCpu = FParse::Param(FCommandLine::Get(), TEXT("CPUMv3"));
	return !bForceCpu && GDynamicRHI && !GUsingNullRHI && SupportsMv3Shaders(GMaxRHIShaderPlatform) &&
		(!IsVulkanPlatform(GMaxRHIShaderPlatform) ||
			EnumHasAllFlags(GPixelFormats[PF_R32_FLOAT].Capabilities,
				EPixelFormatCapabilities::BufferLoad | EPixelFormatCapabilities::BufferStore)) &&
		GetGlobalShaderMap(GMaxRHIShaderPlatform)->HasShader(&FMv3PoseCS::GetStaticType(), 0);
}

bool UMv3MeshComponent::BindAnimation(UMv3AnimationAsset* Animation, UMaterialInterface* Material, bool bFlipV)
{
	if (Asset || !Animation || !Animation->Data || !GetWorld() || !GetWorld()->Scene ||
		!SupportsMv3Shaders(GetWorld()->Scene->GetShaderPlatform()) ||
		!GetGlobalShaderMap(GetWorld()->Scene->GetShaderPlatform())->HasShader(&FMv3PoseCS::GetStaticType(), 0))
	{
		return false;
	}
	Asset = Animation;
	SetAnimationMaterial(Material, bFlipV);
	UpdateBounds();
	return true;
}

void UMv3MeshComponent::SetAnimationMaterial(UMaterialInterface* Material, bool bFlipV)
{
	const bool bUvChanged = bFlipTextureV != bFlipV;
	bFlipTextureV = bFlipV;
	SetMaterial(0, Material ? Material : UMaterial::GetDefaultMaterial(MD_Surface));
	if (bUvChanged) MarkRenderStateDirty();
}

void UMv3MeshComponent::SetAnimationPose(int32 FrameA, int32 FrameB, float Alpha)
{
	if (!Asset || !Asset->Data || FrameA < 0 || FrameA >= Asset->Data->FrameCount ||
		FrameB < 0 || FrameB >= Asset->Data->FrameCount || !FMath::IsFinite(Alpha)) return;

	const FMv3Pose NewPose{FrameA, FrameB, Alpha};
	if (Pose == NewPose) return;
	Pose = NewPose;
	MarkRenderDynamicDataDirty();
}

void UMv3MeshComponent::TransformPoseBounds(FVector Min, FVector Max, FVector& Origin, FVector& Extent) const
{
	const FBoxSphereBounds WorldBounds = FBoxSphereBounds(FBox(Min, Max)).TransformBy(GetComponentTransform());
	Origin = WorldBounds.Origin;
	Extent = WorldBounds.BoxExtent;
}

int64 UMv3MeshComponent::FingerprintRenderedPose(int32& VertexCount)
{
	VertexCount = 0;
	auto* Proxy = static_cast<FMv3SceneProxy*>(SceneProxy);
	if (!Proxy || !RenderFeedback || !Asset || !Asset->Data) return 0;

	const int64 Fingerprint = RenderFeedback->Fingerprint.load(std::memory_order_relaxed);
	ENQUEUE_RENDER_COMMAND(ProbeMv3RenderedPose)(
		[Proxy](FRHICommandListImmediate& RHICmdList) { Proxy->PollPoseFingerprint(RHICmdList); });
	if (Fingerprint < 0) return 0;
	VertexCount = Asset->Data->CornerCount;
	return Fingerprint;
}

FPrimitiveSceneProxy* UMv3MeshComponent::CreateSceneProxy()
{
	RenderFeedback.Reset();
	if (!Asset || !Asset->Data) return nullptr;
	auto Feedback = MakeShared<FMv3RenderFeedback>();
	RenderFeedback = Feedback;
	return new FMv3SceneProxy(*this, Asset->Data, MoveTemp(Feedback), Pose, bFlipTextureV);
}

FBoxSphereBounds UMv3MeshComponent::CalcBounds(const FTransform& LocalToWorld) const
{
	return Asset && Asset->Data ? Asset->Data->Bounds.TransformBy(LocalToWorld) : Super::CalcBounds(LocalToWorld);
}

void UMv3MeshComponent::SendRenderDynamicData_Concurrent()
{
	Super::SendRenderDynamicData_Concurrent();
	if (auto* Proxy = static_cast<FMv3SceneProxy*>(SceneProxy))
	{
		ENQUEUE_RENDER_COMMAND(SelectMv3Pose)(
			[Proxy, NewPose = Pose](FRHICommandListBase&) { Proxy->SetPose(NewPose); });
	}
}

#if WITH_DEV_AUTOMATION_TESTS
class FMv3GpuAutomationTestBase : public FAutomationTestBase
{
public:
	using FAutomationTestBase::FAutomationTestBase;

	bool CanRunInEnvironment(const FString&, FString* OutReason, bool* OutWarn) const override
	{
		if (UMv3MeshComponent::SupportsGpuMv3()) return true;
		if (OutReason) *OutReason = TEXT("GPU MV3 is unavailable or disabled.");
		if (OutWarn) *OutWarn = false;
		return false;
	}
};

IMPLEMENT_CUSTOM_SIMPLE_AUTOMATION_TEST(FMv3GpuPoseTest, FMv3GpuAutomationTestBase, "SharpDemo.Mv3.GpuPose",
	EAutomationTestFlags::EditorContext | EAutomationTestFlags::ClientContext | EAutomationTestFlags::NonNullRHI |
	EAutomationTestFlags::EngineFilter)

bool FMv3GpuPoseTest::RunTest(const FString& Parameters)
{
	TArray<FVector3f> Output;
	ENQUEUE_RENDER_COMMAND(ReadBackMv3TestPose)([&Output](FRHICommandListImmediate& RHICmdList)
	{
		const FMv3PackedVertex Frames[] = {{-8, 40, 12, 0xffff}, {12, -8, -28, 1},
			{8, 12, -20, 0x8000}, {-36, 24, 20, 2}};
		const int32 Mapping[] = {1, 0, 1};
		const int32 Triangles[] = {0, 1, 2};
		FMv3RenderData Data;
		Data.CornerCount = UE_ARRAY_COUNT(Mapping);
		Data.SourceVertexCount = 2;
		Data.PositionScale = 0.5f;
		for (auto& Attributes : Data.Attributes) Attributes.Init(Data.CornerCount, 4, false);
		Data.Initialize(RHICmdList, MakeArrayView(Frames), MakeArrayView(Mapping), MakeArrayView(Triangles));

		FRWBuffer Positions;
		Positions.Initialize(RHICmdList, TEXT("Mv3TestPositions"), sizeof(float), Data.CornerCount * 3,
			PF_R32_FLOAT, PositionReadAccess, BUF_Static | BUF_SourceCopy);
		DispatchMv3Pose(RHICmdList, GMaxRHIShaderPlatform, Data, {1, 0, 0.25f}, Positions);

		FRHIGPUBufferReadback Readback(TEXT("Mv3TestReadback"));
		RHICmdList.Transition(FRHITransitionInfo(Positions.Buffer, PositionReadAccess, ERHIAccess::CopySrc));
		Readback.EnqueueCopy(RHICmdList, Positions.Buffer, Positions.NumBytes);
		RHICmdList.SubmitAndBlockUntilGPUIdle();
		const auto* Result = static_cast<const FVector3f*>(Readback.Lock(Positions.NumBytes));
		Output.Append(Result, Data.CornerCount);
		Readback.Unlock();
	});
	FlushRenderingCommands();

	TestEqual(TEXT("Rendered corner count"), Output.Num(), 3);
	if (Output.Num() != 3) return false;
	TestTrue(TEXT("Signed vertex and loop interpolation"), Output[0].Equals(FVector3f(4, 12, 8)));
	TestTrue(TEXT("Axis and unit conversion"), Output[1].Equals(FVector3f(-6, -2, 9.5f)));
	TestTrue(TEXT("UV seam shares the same animated position"), Output[2].Equals(Output[0]));
	return true;
}
#endif
