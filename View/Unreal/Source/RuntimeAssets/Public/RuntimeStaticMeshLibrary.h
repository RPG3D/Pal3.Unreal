#pragma once

#include "CoreMinimal.h"
#include "Kismet/BlueprintFunctionLibrary.h"
#include "RuntimeStaticMeshLibrary.generated.h"

class UMeshComponent;
class UStaticMesh;
class UStaticMeshComponent;
class UMaterialInterface;

/** Game-thread factories for transient meshes. Attach the result immediately
 *  or retain it through a UPROPERTY. No package is saved and no roots are added. */
UCLASS()
class RUNTIMEASSETS_API URuntimeStaticMeshLibrary : public UBlueprintFunctionLibrary
{
	GENERATED_BODY()

public:
	/** Indexed, already split vertices in UE local space. Tangent W is the
	 *  binormal sign. Optional attribute arrays are empty or match Positions.
	 *  Section counts partition Indices in material slot order. */
	UFUNCTION(BlueprintCallable, Category="Runtime Assets|Mesh")
	static UStaticMesh* BuildStaticMesh(const TArray<FVector>& Positions, const TArray<int32>& Indices,
		const TArray<FVector>& Normals, const TArray<FVector4>& Tangents,
		const TArray<FVector2D>& UV0, const TArray<FVector2D>& UV1,
		const TArray<FVector2D>& UV2, const TArray<FVector2D>& UV3,
		const TArray<FColor>& Colors, const TArray<int32>& SectionIndexCounts,
		const TArray<UMaterialInterface*>& Materials);

	/** Levels run from most to least detailed. Indices reference a common vertex
	 *  array and are partitioned first by LOD, then by section. Each section
	 *  names a material slot. Unused vertices are dropped per level.
	 *  ScreenSizes is empty for UE defaults, or one descending value per LOD
	 *  starting at 1. Only LOD0 defines the mesh bounds. */
	UFUNCTION(BlueprintCallable, Category="Runtime Assets|Mesh")
	static UStaticMesh* BuildStaticMeshWithLODs(const TArray<FVector>& Positions, const TArray<int32>& Indices,
		const TArray<FVector>& Normals, const TArray<FVector4>& Tangents,
		const TArray<FVector2D>& UV0, const TArray<FVector2D>& UV1,
		const TArray<FVector2D>& UV2, const TArray<FVector2D>& UV3,
		const TArray<FColor>& Colors, const TArray<int32>& SectionIndexCounts,
		const TArray<UMaterialInterface*>& Materials, const TArray<int32>& LODSectionCounts,
		const TArray<int32>& SectionMaterialIndices, const TArray<float>& ScreenSizes);

	/** One placement creates a regular component. Multiple placements use ISM.
	 *  Transforms are relative to Owner. Rendering only, no navigation or collision. */
	UFUNCTION(BlueprintCallable, Category="Runtime Assets|Mesh")
	static UStaticMeshComponent* AttachStaticMesh(AActor* Owner, UStaticMesh* Mesh,
		const TArray<FTransform>& LocalTransforms, bool bCastShadow);

	/** Build a hidden, double-sided, query-only triangle mesh in the owner's world. */
	UFUNCTION(BlueprintCallable, Category="Runtime Assets|Mesh")
	static UStaticMeshComponent* AttachQueryMesh(AActor* Owner, const TArray<FVector>& Positions,
		const TArray<int32>& Indices);

	/** Fixed topology, deforming vertices. Only positions change between frames. */
	UFUNCTION(BlueprintCallable, Category="Runtime Assets|Mesh")
	static UMeshComponent* AttachDeformingMesh(AActor* Owner, const TArray<FVector>& Positions,
		const TArray<int32>& Indices, const TArray<FVector>& Normals, const TArray<FVector2D>& UVs,
		UMaterialInterface* Material);

	UFUNCTION(BlueprintCallable, Category="Runtime Assets|Mesh")
	static bool UpdateDeformingMesh(UMeshComponent* Component, const TArray<FVector>& Positions);
};
