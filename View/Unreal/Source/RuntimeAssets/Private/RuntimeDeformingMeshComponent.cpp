#include "RuntimeDeformingMeshComponent.h"
#include "RuntimeStaticMeshLibrary.h"
#include "DynamicMesh/MeshAttributeUtil.h"
#include "GameFramework/Actor.h"
#include "Materials/MaterialInterface.h"

UMeshComponent* URuntimeStaticMeshLibrary::AttachDeformingMesh(AActor* Owner,
	const TArray<FVector>& Positions, const TArray<int32>& Indices, const TArray<FVector>& Normals,
	const TArray<FVector2D>& UVs, UMaterialInterface* Material)
{
	using namespace UE::Geometry;
	check(IsInGameThread());
	if (!IsValid(Owner) || !IsValid(Material) || Positions.Num() < 3 || Indices.Num() % 3 ||
		Normals.Num() != Positions.Num() || UVs.Num() != Positions.Num()) return nullptr;

	FDynamicMesh3 Mesh;
	Mesh.EnableVertexNormals(FVector3f::UpVector);
	Mesh.EnableVertexUVs(FVector2f::ZeroVector);
	auto Append = [&](int32 Source)
	{
		const int32 Id = Mesh.AppendVertex(Positions[Source]);
		Mesh.SetVertexNormal(Id, FVector3f(Normals[Source]));
		Mesh.SetVertexUV(Id, FVector2f(UVs[Source]));
		return Id;
	};
	for (int32 I = 0; I < Positions.Num(); ++I)
	{
		if (Positions[I].ContainsNaN() || Normals[I].ContainsNaN() || UVs[I].ContainsNaN()) return nullptr;
		Append(I);
	}
	TArray<int32> Extra;
	for (int32 I = 0; I < Indices.Num(); I += 3)
	{
		const int32 A = Indices[I], B = Indices[I + 1], C = Indices[I + 2];
		if (!Positions.IsValidIndex(A) || !Positions.IsValidIndex(B) || !Positions.IsValidIndex(C)) return nullptr;
		if (A == B || A == C || B == C) continue;
		if (Mesh.AppendTriangle(A, B, C) < 0)
		{
			const int32 First = Append(A);
			Append(B);
			Append(C);
			Extra.Append({ A, B, C });
			if (Mesh.AppendTriangle(First, First + 1, First + 2) < 0) return nullptr;
		}
	}
	if (!Mesh.TriangleCount()) return nullptr;
	Mesh.EnableAttributes();
	if (!CopyVertexNormalsToOverlay(Mesh, *Mesh.Attributes()->PrimaryNormals()) ||
		!CopyVertexUVsToOverlay(Mesh, *Mesh.Attributes()->PrimaryUV())) return nullptr;
	auto* Component = Cast<URuntimeDeformingMeshComponent>(Owner->AddComponentByClass(
		URuntimeDeformingMeshComponent::StaticClass(), false, FTransform::Identity, true));
	if (!Component) return nullptr;
	Component->SourceCount = Positions.Num();
	Component->ExtraSources = MoveTemp(Extra);
	Component->SetCanEverAffectNavigation(false);
	Component->SetCollisionEnabled(ECollisionEnabled::NoCollision);
	Component->SetGenerateOverlapEvents(false);
	Component->SetCastShadow(true);
	Component->SetMaterial(0, Material);
	Component->SetMesh(MoveTemp(Mesh));
	Owner->FinishAddComponent(Component, false, FTransform::Identity);
	if (Component->IsRegistered()) return Component;
	Component->DestroyComponent();
	return nullptr;
}

bool URuntimeStaticMeshLibrary::UpdateDeformingMesh(UMeshComponent* Component, const TArray<FVector>& Positions)
{
	check(IsInGameThread());
	auto* Target = Cast<URuntimeDeformingMeshComponent>(Component);
	if (!IsValid(Target) || Target->SourceCount != Positions.Num()) return false;
	auto* Mesh = Target->GetMesh();
	if (!Mesh || !Mesh->IsCompactV() || Mesh->VertexCount() != Positions.Num() + Target->ExtraSources.Num()) return false;
	for (const auto& P : Positions)
		if (P.ContainsNaN()) return false;
	for (int32 I = 0; I < Positions.Num(); ++I) Mesh->SetVertex(I, Positions[I], false);
	for (int32 I = 0; I < Target->ExtraSources.Num(); ++I)
		Mesh->SetVertex(Positions.Num() + I, Positions[Target->ExtraSources[I]], false);
	Target->FastNotifyPositionsUpdated();
	return true;
}
