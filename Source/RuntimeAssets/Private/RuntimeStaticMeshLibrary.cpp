#include "RuntimeStaticMeshLibrary.h"

#include "Components/InstancedStaticMeshComponent.h"
#include "Engine/StaticMesh.h"
#include "GameFramework/Actor.h"
#include "Materials/MaterialInterface.h"
#include "MeshDescription.h"
#include "MeshUVChannelInfo.h"
#include "Materials/Material.h"
#include "Misc/EngineVersionComparison.h"
#include "PhysicsEngine/BodySetup.h"
#include "StaticMeshAttributes.h"

static UStaticMesh* BuildTransientMesh(UObject* Outer, bool bQuery, const TArray<FVector>& Positions,
	const TArray<int32>& Indices, const TArray<FVector>& Normals, const TArray<FVector4>& Tangents,
	const TArray<FVector2D>& UV0, const TArray<FVector2D>& UV1,
	const TArray<FVector2D>& UV2, const TArray<FVector2D>& UV3,
	const TArray<FColor>& Colors, const TArray<int32>& SectionIndexCounts,
	const TArray<UMaterialInterface*>& Materials)
{
	check(IsInGameThread());
	TRACE_CPUPROFILER_EVENT_SCOPE(RuntimeAssets_BuildStaticMesh);
	const int32 Count = Positions.Num();
	const TArray<FVector2D>* Channels[] = { &UV0, &UV1, &UV2, &UV3 };
	if (Count < 3 || Normals.Num() != Count || Tangents.Num() != Count ||
		(!Colors.IsEmpty() && Colors.Num() != Count) ||
		Materials.IsEmpty() || Materials.Num() != SectionIndexCounts.Num()) return nullptr;

	int32 NumUVs = 1;
	for (int32 Channel = 0; Channel < UE_ARRAY_COUNT(Channels); ++Channel)
	{
		if (Channels[Channel]->IsEmpty()) continue;
		if (Channels[Channel]->Num() != Count) return nullptr;
		NumUVs = Channel + 1;
	}
	int32 Offset = 0;
	for (int32 Slot = 0; Slot < Materials.Num(); ++Slot)
	{
		const int32 Size = SectionIndexCounts[Slot];
		if (!IsValid(Materials[Slot]) || Size <= 0 || Size % 3 || Size > Indices.Num() - Offset) return nullptr;
		Offset += Size;
	}
	if (Offset != Indices.Num()) return nullptr;
	for (int32 Index : Indices)
		if (!Positions.IsValidIndex(Index)) return nullptr;

	FMeshDescription Description;
	FStaticMeshAttributes Attributes(Description);
	Attributes.Register();
	auto Points = Attributes.GetVertexPositions();
	auto N = Attributes.GetVertexInstanceNormals();
	auto T = Attributes.GetVertexInstanceTangents();
	auto Signs = Attributes.GetVertexInstanceBinormalSigns();
	auto UVs = Attributes.GetVertexInstanceUVs();
	auto VertexColors = Attributes.GetVertexInstanceColors();
	auto SlotNames = Attributes.GetPolygonGroupMaterialSlotNames();
	UVs.SetNumChannels(NumUVs);
	Description.ReserveNewVertices(Count);
	Description.ReserveNewVertexInstances(Count);
	Description.ReserveNewTriangles(Indices.Num() / 3);

	for (int32 I = 0; I < Count; ++I)
	{
		const FVector3f P(Positions[I]), Normal(Normals[I]);
		const FVector4f Tangent(Tangents[I]);
		if (P.ContainsNaN() || Normal.ContainsNaN() || Tangent.ContainsNaN()) return nullptr;
		const FVertexID Vertex = Description.CreateVertex();
		Points[Vertex] = P;
		const FVertexInstanceID Instance = Description.CreateVertexInstance(Vertex);
		check(Instance.GetValue() == I);
		N[Instance] = Normal;
		T[Instance] = FVector3f(Tangent.X, Tangent.Y, Tangent.Z);
		Signs[Instance] = Tangent.W < 0 ? -1.f : 1.f;
		// UE's fast build converts linear vertex colors back to sRGB bytes.
		if (!Colors.IsEmpty()) VertexColors[Instance] = FVector4f(FLinearColor::FromSRGBColor(Colors[I]));
		for (int32 Channel = 0; Channel < NumUVs; ++Channel)
		{
			const auto& Values = *Channels[Channel];
			const FVector2f UV = Values.IsEmpty() ? FVector2f::ZeroVector : FVector2f(Values[I]);
			if (UV.ContainsNaN()) return nullptr;
			UVs.Set(Instance, Channel, UV);
		}
	}

	UStaticMesh* Mesh = NewObject<UStaticMesh>(Outer, NAME_None, RF_Transient);
	Offset = 0;
	for (int32 Slot = 0; Slot < Materials.Num(); ++Slot)
	{
		const FPolygonGroupID Group = Description.CreatePolygonGroup();
		const FName Name(*FString::Printf(TEXT("Section_%d"), Slot));
		SlotNames[Group] = Name;
		Mesh->GetStaticMaterials().Emplace_GetRef(Materials[Slot], Name).UVChannelData = FMeshUVChannelInfo(1.f);
		const int32 End = Offset + SectionIndexCounts[Slot];
		const bool bMeasure = UV0.Num() == Count && Materials[Slot] && Materials[Slot]->UseAnyStreamingTexture();
		double WorldArea = 0, TexArea = 0;
		int32 Triangles = 0;
		for (; Offset < End; Offset += 3)
		{
			const int32 A = Indices[Offset], B = Indices[Offset + 1], C = Indices[Offset + 2];
			if (A == B || A == C || B == C) continue;
			const FVertexInstanceID Corners[] = { FVertexInstanceID(A), FVertexInstanceID(B), FVertexInstanceID(C) };
			Description.CreateTriangle(Group, Corners);
			if (bMeasure)
			{
				const double U = FMath::Abs(FVector2D::CrossProduct(UV0[B]-UV0[A], UV0[C]-UV0[A]));
				const double W = FVector::CrossProduct(Positions[B]-Positions[A], Positions[C]-Positions[A]).Size();
				if (U > UE_SMALL_NUMBER && W > UE_SMALL_NUMBER) { WorldArea += W; TexArea += U; }
			}
			++Triangles;
		}
		if (!Triangles) return nullptr;
		if (TexArea > 0)
			Mesh->GetStaticMaterials()[Slot].UVChannelData.LocalUVDensities[0] = float(FMath::Sqrt(WorldArea / TexArea));
	}

	UStaticMesh::FBuildMeshDescriptionsParams Params;
	Params.bFastBuild = true;
	Params.bAllowCpuAccess = bQuery;
	Mesh->bAllowCPUAccess = bQuery;
	Params.bCommitMeshDescription = false;
	Params.bMarkPackageDirty = false;
	Params.bBuildSimpleCollision = false;
	const TArray<const FMeshDescription*> LODs{ &Description };
	return Mesh->BuildFromMeshDescriptions(LODs, Params) && Mesh->HasValidRenderData() ? Mesh : nullptr;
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
