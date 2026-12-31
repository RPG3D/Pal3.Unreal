#pragma once

#include "Components/DynamicMeshComponent.h"
#include "RuntimeDeformingMeshComponent.generated.h"

// Some imported triangles share a non-manifold edge. Only split those
// triangles, and remember which source position drives each extra vertex.
UCLASS(Transient)
class URuntimeDeformingMeshComponent final : public UDynamicMeshComponent
{
	GENERATED_BODY()
public:
	int32 SourceCount = 0;
	TArray<int32> ExtraSources;
};
