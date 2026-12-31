#include "RuntimeStaticMeshLibrary.h"
#include "Misc/EngineVersionComparison.h"

#include "Components/InstancedStaticMeshComponent.h"
#include "Engine/StaticMesh.h"
#include "GameFramework/Actor.h"
#include "Materials/MaterialInterface.h"
#include "RenderUtils.h"
#include "MeshUVChannelInfo.h"
#include "Materials/Material.h"
#include "PhysicsEngine/BodySetup.h"
#include "StaticMeshResources.h"

namespace
{
struct FMeshStreams
{
	const TArray<FVector>& Positions;
	const TArray<FVector>& Normals;
	const TArray<FVector4>& Tangents;
	const TArray<FColor>& Colors;
	const TArray<FVector2D>* Channels[4];
	int32 NumUVs = 1;

	bool BuildLevel(FStaticMeshLODResources& LOD, TConstArrayView<int32> LevelIndices,
		TConstArrayView<int32> Counts, TConstArrayView<int32> Slots, bool Compact) const;
};

FName SlotName(int32 Slot)
{
	return FName(*FString::Printf(TEXT("Section_%d"), Slot));
}

bool FMeshStreams::BuildLevel(FStaticMeshLODResources& LOD, TConstArrayView<int32> LevelIndices,
	TConstArrayView<int32> Counts, TConstArrayView<int32> Slots, bool Compact) const
{
	// A source vertex can occur in several levels. Keep its attributes together
	// when remapping, including split vertices at UV and normal seams.
	TArray<int32> Remap, Used;
	if (Compact)
	{
		Remap.Init(INDEX_NONE, Positions.Num());
		Used.Reserve(FMath::Min(Positions.Num(), LevelIndices.Num()));
		for (int32 I : LevelIndices)
			if (Remap[I] == INDEX_NONE) Remap[I] = Used.Add(I);
	}
	const int32 VertexCount = Compact ? Used.Num() : Positions.Num();
	// Input streams already have a distinct vertex for each normal/UV seam.
	// Building editable triangle topology here only to split it again in the
	// same game-thread tick is especially costly on stitched terrain patches.
	TArray<FStaticMeshBuildVertex> Vertices;
	Vertices.SetNumUninitialized(VertexCount);
	bool bColors = false;
	for (int32 Local = 0; Local < VertexCount; ++Local)
	{
		const int32 I = Compact ? Used[Local] : Local;
		FStaticMeshBuildVertex& Vertex = Vertices[Local];
		Vertex.Position = FVector3f(Positions[I]);
		Vertex.TangentZ = FVector3f(Normals[I]);
		const FVector4f Tangent(Tangents[I]);
		if (Vertex.Position.ContainsNaN() || Vertex.TangentZ.ContainsNaN() || Tangent.ContainsNaN()) return false;
		Vertex.TangentX = FVector3f(Tangent.X,Tangent.Y,Tangent.Z);
		Vertex.TangentY = FVector3f::CrossProduct(Vertex.TangentZ, Vertex.TangentX).GetSafeNormal() *
			(Tangent.W < 0 ? -1.f : 1.f);
		Vertex.Color = Colors.IsEmpty() ? FColor::White : Colors[I];
		bColors |= Vertex.Color != FColor::White;
		for (int32 Channel = 0; Channel < NumUVs; ++Channel)
		{
			const auto& Values = *Channels[Channel];
			Vertex.UVs[Channel] = Values.IsEmpty() ? FVector2f::ZeroVector : FVector2f(Values[I]);
			if (Vertex.UVs[Channel].ContainsNaN()) return false;
		}
	}

	TArray<uint32> Triangles;
	Triangles.Reserve(LevelIndices.Num());
	int32 Offset = 0;
	for (int32 Section = 0; Section < Counts.Num(); ++Section)
	{
		FStaticMeshSection& Part = LOD.Sections.AddDefaulted_GetRef();
		Part.MaterialIndex = Slots.IsEmpty() ? Section : Slots[Section];
		Part.FirstIndex = Triangles.Num();
		Part.MinVertexIndex = MAX_uint32;
		Part.MaxVertexIndex = 0;
		Part.bCastShadow = Part.bEnableCollision = true;
		const int32 End = Offset + Counts[Section];
		for (; Offset < End; Offset += 3)
		{
			const int32 A = LevelIndices[Offset], B = LevelIndices[Offset+1], C = LevelIndices[Offset+2];
			if (A == B || A == C || B == C) continue;
			for (int32 Corner = 0; Corner < 3; ++Corner)
			{
				const int32 I = LevelIndices[Offset+Corner];
				const uint32 Local = Compact ? Remap[I] : I;
				Triangles.Add(Local);
				Part.MinVertexIndex = FMath::Min(Part.MinVertexIndex, Local);
				Part.MaxVertexIndex = FMath::Max(Part.MaxVertexIndex, Local);
			}
		}
		Part.NumTriangles = (Triangles.Num() - Part.FirstIndex) / 3;
		if (Part.NumTriangles == 0) return false;
	}

	auto& Buffers = LOD.VertexBuffers;
	Buffers.PositionVertexBuffer.Init(Vertices);
	FStaticMeshVertexBufferFlags Flags;
	Flags.bUseBackwardsCompatibleF16TruncUVs = false;
	Buffers.StaticMeshVertexBuffer.Init(Vertices, NumUVs, Flags);
	LOD.bHasColorVertexData = bColors;
	if (bColors) Buffers.ColorVertexBuffer.Init(Vertices);
	else Buffers.ColorVertexBuffer.InitFromSingleColor(FColor::White, VertexCount);

	// Already split by input vertex, so depth and surface use identical indices.
	const auto Stride = VertexCount > 65536 ? EIndexBufferStride::Force32Bit : EIndexBufferStride::Force16Bit;
	LOD.IndexBuffer.SetIndices(Triangles, Stride);
	static const auto* Depth = IConsoleManager::Get().FindConsoleVariable(TEXT("r.SupportDepthOnlyIndexBuffers"));
	static const auto* Reversed = IConsoleManager::Get().FindConsoleVariable(TEXT("r.SupportReversedIndexBuffers"));
	if (Depth && Depth->GetInt())
	{
		LOD.DepthOnlyIndexBuffer.SetIndices(Triangles, Stride);
		LOD.DepthOnlyNumTriangles = Triangles.Num()/3;
		LOD.bHasDepthOnlyIndices = true;
	}
	if (Reversed && Reversed->GetInt())
	{
		for (int32 I=0; I<Triangles.Num(); I+=3) Swap(Triangles[I],Triangles[I+2]);
		LOD.AdditionalIndexBuffers = new FAdditionalStaticMeshIndexBuffers();
		LOD.AdditionalIndexBuffers->ReversedIndexBuffer.SetIndices(Triangles, Stride);
		LOD.bHasReversedIndices = true;
		if (LOD.bHasDepthOnlyIndices)
		{
			LOD.AdditionalIndexBuffers->ReversedDepthOnlyIndexBuffer.SetIndices(Triangles, Stride);
			LOD.bHasReversedDepthOnlyIndices = true;
		}
	}
	return true;
}

static UStaticMesh* BuildTransientMesh(UObject* Outer, bool bQuery, const TArray<FVector>& Positions,
	const TArray<int32>& Indices, const TArray<FVector>& Normals, const TArray<FVector4>& Tangents,
	const TArray<FVector2D>& UV0, const TArray<FVector2D>& UV1,
	const TArray<FVector2D>& UV2, const TArray<FVector2D>& UV3,
	const TArray<FColor>& Colors, const TArray<int32>& SectionIndexCounts,
	const TArray<UMaterialInterface*>& Materials, TConstArrayView<int32> LevelCounts = {},
	TConstArrayView<int32> Slots = {}, TConstArrayView<float> ScreenSizes = {})
{
	check(IsInGameThread());
	TRACE_CPUPROFILER_EVENT_SCOPE(RuntimeAssets_BuildStaticMesh);
	const int32 Count = Positions.Num();
	const int32 Sections = SectionIndexCounts.Num();
	const bool Multi = !LevelCounts.IsEmpty();
	if (Count < 3 || Normals.Num() != Count || Tangents.Num() != Count ||
		(!Colors.IsEmpty() && Colors.Num() != Count) || !Sections || Materials.IsEmpty() ||
		(Multi ? Slots.Num() != Sections : Materials.Num() != Sections)) return nullptr;
	FMeshStreams Streams{ Positions, Normals, Tangents, Colors, {&UV0,&UV1,&UV2,&UV3} };
	for (int32 I = 0; I < UE_ARRAY_COUNT(Streams.Channels); ++I)
	{
		if (Streams.Channels[I]->IsEmpty()) continue;
		if (Streams.Channels[I]->Num() != Count) return nullptr;
		Streams.NumUVs = I + 1;
	}
	if (!Multi) LevelCounts = MakeArrayView(&Sections, 1);
	if (LevelCounts.Num() > MAX_STATIC_MESH_LODS ||
		(!ScreenSizes.IsEmpty() && ScreenSizes.Num() != LevelCounts.Num())) return nullptr;
	int32 Remaining = Sections;
	for (int32 L = 0; L < LevelCounts.Num(); ++L)
	{
		if (LevelCounts[L] <= 0 || LevelCounts[L] > Remaining) return nullptr;
		Remaining -= LevelCounts[L];
		if (!ScreenSizes.IsEmpty() && (!FMath::IsFinite(ScreenSizes[L]) || ScreenSizes[L] <= 0 ||
			(L == 0 ? ScreenSizes[L] != 1.f : ScreenSizes[L] >= ScreenSizes[L-1]))) return nullptr;
	}
	if (Remaining != 0) return nullptr;
	Remaining = Indices.Num();
	for (int32 Size : SectionIndexCounts)
	{
		if (Size <= 0 || Size % 3 || Size > Remaining) return nullptr;
		Remaining -= Size;
	}
	if (Remaining != 0) return nullptr;
	for (int32 I : Indices) if (!Positions.IsValidIndex(I)) return nullptr;
	for (int32 Slot : Slots) if (!Materials.IsValidIndex(Slot)) return nullptr;
	for (auto* Material : Materials) if (!IsValid(Material)) return nullptr;

	auto Data = MakeUnique<FStaticMeshRenderData>();
	Data->AllocateLODResources(LevelCounts.Num());
	int32 FirstSection = 0, Offset = 0;
	for (int32 L = 0; L < LevelCounts.Num(); ++L)
	{
		auto Counts = MakeArrayView(SectionIndexCounts).Slice(FirstSection, LevelCounts[L]);
		int32 Size = 0;
		for (int32 N : Counts) Size += N;
		auto LevelSlots = Multi ? Slots.Slice(FirstSection, LevelCounts[L]) : TConstArrayView<int32>();
		if (!Streams.BuildLevel(Data->LODResources[L], MakeArrayView(Indices).Slice(Offset, Size), Counts, LevelSlots, Multi))
			return nullptr;
		FirstSection += LevelCounts[L];
		Offset += Size;
	}

	UStaticMesh* Mesh = NewObject<UStaticMesh>(Outer, NAME_None, RF_Transient);
	for (int32 Slot = 0; Slot < Materials.Num(); ++Slot)
		Mesh->GetStaticMaterials().Emplace_GetRef(Materials[Slot], SlotName(Slot)).UVChannelData = FMeshUVChannelInfo(1.f);
	// Fast-built runtime meshes have no cooked UV density. Measure UV0
	// in the same local units as the uploaded vertices, before ISM scale.
	if (UV0.Num()==Count)
	{
		int32 Start = 0;
		for (int32 Section=0; Section<LevelCounts[0]; ++Section)
		{
			const int32 Slot = Multi ? Slots[Section] : Section;
			const int32 End = Start + SectionIndexCounts[Section];
			if (Materials[Slot] && Materials[Slot]->UseAnyStreamingTexture())
			{
				double Area = 0, UVArea = 0;
				for (int32 I=Start; I<End; I+=3)
				{
					const int32 A=Indices[I], B=Indices[I+1], C=Indices[I+2];
					const double U = FMath::Abs(FVector2D::CrossProduct(UV0[B]-UV0[A],UV0[C]-UV0[A]));
					const double W = FVector::CrossProduct(Positions[B]-Positions[A],Positions[C]-Positions[A]).Size();
					if (U>UE_SMALL_NUMBER && W>UE_SMALL_NUMBER) { Area+=W; UVArea+=U; }
				}
				if (UVArea>0)
				{
					float& Density=Mesh->GetStaticMaterials()[Slot].UVChannelData.LocalUVDensities[0];
					Density=FMath::Max(Density,float(FMath::Sqrt(Area/UVArea)));
				}
			}
			Start=End;
		}
	}
	Mesh->NeverStream = true;
	Mesh->bDoFastBuild = true;
	Mesh->bAllowCPUAccess = bQuery;
	Mesh->SetRenderData(MoveTemp(Data));
	auto& RenderData = *Mesh->GetRenderData();
	const auto& VB = RenderData.LODResources[0].VertexBuffers.PositionVertexBuffer;
	RenderData.Bounds = FBoxSphereBounds(FBoxSphereBounds3f(&VB.VertexPosition(0), VB.GetNumVertices()));
	Mesh->CalculateExtendedBounds();
#if WITH_EDITOR
	for (int32 L = 0; L < LevelCounts.Num(); ++L)
	{
		const auto& Parts = RenderData.LODResources[L].Sections;
		for (int32 I = 0; I < Parts.Num(); ++I)
		{
			FMeshSectionInfo Info;
			Info.MaterialIndex = Parts[I].MaterialIndex;
			Mesh->GetSectionInfoMap().Set(L, I, Info);
		}
	}
#endif
#if RHI_RAYTRACING
	if (Mesh->bSupportRayTracing && IsRayTracingAllowed())
		RenderData.InitializeRayTracingRepresentationFromRenderingLODs();
#endif
	Mesh->InitResources();
	// InitResources computes the editor's default screen sizes. Override
	// these only after initialization, before attaching the first proxy.
	for (int32 L = 0; L < LevelCounts.Num(); ++L)
		RenderData.ScreenSize[L].Default = ScreenSizes.IsEmpty() ? FMath::Pow(.75f,L) : ScreenSizes[L];

	Mesh->CreateBodySetup();
	if (!Mesh->HasValidRenderData()) return nullptr;
	return Mesh;
}
}

UStaticMesh* URuntimeStaticMeshLibrary::BuildStaticMeshWithLODs(const TArray<FVector>& Positions,
	const TArray<int32>& Indices, const TArray<FVector>& Normals, const TArray<FVector4>& Tangents,
	const TArray<FVector2D>& UV0, const TArray<FVector2D>& UV1,
	const TArray<FVector2D>& UV2, const TArray<FVector2D>& UV3,
	const TArray<FColor>& Colors, const TArray<int32>& SectionIndexCounts,
	const TArray<UMaterialInterface*>& Materials, const TArray<int32>& LODSectionCounts,
	const TArray<int32>& SectionMaterialIndices, const TArray<float>& ScreenSizes)
{
	if (LODSectionCounts.IsEmpty()) return nullptr;
	return BuildTransientMesh(GetTransientPackage(), false, Positions, Indices, Normals, Tangents,
		UV0, UV1, UV2, UV3, Colors, SectionIndexCounts, Materials, LODSectionCounts, SectionMaterialIndices, ScreenSizes);
}

UStaticMesh* URuntimeStaticMeshLibrary::BuildStaticMesh(const TArray<FVector>& Positions,
	const TArray<int32>& Indices, const TArray<FVector>& Normals, const TArray<FVector4>& Tangents,
	const TArray<FVector2D>& UV0, const TArray<FVector2D>& UV1,
	const TArray<FVector2D>& UV2, const TArray<FVector2D>& UV3,
	const TArray<FColor>& Colors, const TArray<int32>& SectionIndexCounts,
	const TArray<UMaterialInterface*>& Materials)
{
	return BuildTransientMesh(GetTransientPackage(), false, Positions, Indices, Normals, Tangents,
		UV0, UV1, UV2, UV3, Colors, SectionIndexCounts, Materials);
}

UStaticMeshComponent* URuntimeStaticMeshLibrary::AttachQueryMesh(AActor* Owner,
	const TArray<FVector>& Positions, const TArray<int32>& Indices)
{
	if (!IsValid(Owner) || !Owner->GetWorld()) return nullptr;
	TArray<FVector> Normals;
	TArray<FVector4> Tangents;
	Normals.Init(FVector::UpVector, Positions.Num());
	Tangents.Init(FVector4(1, 0, 0, 1), Positions.Num());
	// BodySetup resolves runtime cooking via the outer's world.
	UStaticMesh* Mesh = BuildTransientMesh(Owner, true, Positions, Indices, Normals, Tangents,
		{}, {}, {}, {}, {}, { Indices.Num() }, { UMaterial::GetDefaultMaterial(MD_Surface) });
	if (!Mesh || !Mesh->GetBodySetup()) return nullptr;
	UBodySetup* Body = Mesh->GetBodySetup();
	Body->CollisionTraceFlag = CTF_UseComplexAsSimple;
	Body->bDoubleSidedGeometry = true;
	Body->CreatePhysicsMeshes();
	auto* Component = AttachStaticMesh(Owner, Mesh, { FTransform::Identity }, false);
	if (Component)
	{
		Component->SetVisibility(false);
		Component->SetCollisionEnabled(ECollisionEnabled::QueryOnly);
	}
	return Component;
}

UStaticMeshComponent* URuntimeStaticMeshLibrary::AttachStaticMesh(AActor* Owner, UStaticMesh* Mesh,
	const TArray<FTransform>& LocalTransforms, bool bCastShadow)
{
	check(IsInGameThread());
	if (!IsValid(Owner) || !IsValid(Mesh) || !Mesh->HasValidRenderData() || LocalTransforms.IsEmpty()) return nullptr;
	for (const FTransform& Transform : LocalTransforms)
		if (!Transform.IsValid()) return nullptr;

	const bool bInstanced = LocalTransforms.Num() > 1;
	if (bInstanced)
	{
		for (const FStaticMaterial& Slot : Mesh->GetStaticMaterials())
		{
			if (!Slot.MaterialInterface) return nullptr;
#if UE_VERSION_OLDER_THAN(5, 9, 0)
			const UMaterial* BaseMaterial = Slot.MaterialInterface->GetBaseMaterial();
			if (!BaseMaterial || !BaseMaterial->GetUsageByFlag(MATUSAGE_InstancedStaticMeshes)) return nullptr;
#else
			if (!Slot.MaterialInterface->GetUsageByFlag(MATUSAGE_InstancedStaticMeshes)) return nullptr;
#endif
		}
	}

	// A real root prevents the first mesh placement from offsetting all siblings.
	if (!Owner->GetRootComponent() &&
		!Owner->AddComponentByClass(USceneComponent::StaticClass(), false, FTransform::Identity, false)) return nullptr;
	UClass* Type = bInstanced ? UInstancedStaticMeshComponent::StaticClass() : UStaticMeshComponent::StaticClass();
	auto* Component = Cast<UStaticMeshComponent>(Owner->AddComponentByClass(Type, false, FTransform::Identity, true));
	if (!Component) return nullptr;
	Component->SetCanEverAffectNavigation(false);
	Component->SetCollisionEnabled(ECollisionEnabled::NoCollision);
	Component->SetGenerateOverlapEvents(false);
	Component->SetCastShadow(bCastShadow);
	if (!Component->SetStaticMesh(Mesh))
	{
		Component->DestroyComponent();
		return nullptr;
	}
	if (auto* Instances = Cast<UInstancedStaticMeshComponent>(Component))
	{
		Instances->AddInstances(LocalTransforms, false, false, false);
		if (Instances->GetInstanceCount() != LocalTransforms.Num())
		{
			Component->DestroyComponent();
			return nullptr;
		}
	}
	Owner->FinishAddComponent(Component, false, bInstanced ? FTransform::Identity : LocalTransforms[0]);
	if (Component->IsRegistered()) return Component;
	Component->DestroyComponent();
	return nullptr;
}
