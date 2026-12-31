#include "RuntimeStaticMeshLibrary.h"

#if WITH_DEV_AUTOMATION_TESTS
#include "Engine/StaticMesh.h"
#include "Materials/Material.h"
#include "Misc/AutomationTest.h"
#include "StaticMeshResources.h"

IMPLEMENT_SIMPLE_AUTOMATION_TEST(FRuntimeMeshLODTest, "PalUnreal.RuntimeMesh.LODs",
	EAutomationTestFlags::EditorContext | EAutomationTestFlags::ClientContext | EAutomationTestFlags::EngineFilter)

bool FRuntimeMeshLODTest::RunTest(const FString&)
{
	const TArray<FVector> Points{ {0,0,0}, {100,0,0}, {0,100,0}, {100,100,0}, {50,100,0} };
	TArray<FVector> Normals;
	TArray<FVector4> Tangents;
	Normals.Init(FVector::UpVector, Points.Num());
	Tangents.Init(FVector4(1,0,0,1), Points.Num());
	auto* Material = UMaterial::GetDefaultMaterial(MD_Surface);
	TArray<int32> Indices{ 0,1,2, 1,3,2, 0,1,4 };
	auto Build = [&](TArray<int32> Levels, TArray<int32> Slots, TArray<float> Sizes)
	{
		return URuntimeStaticMeshLibrary::BuildStaticMeshWithLODs(Points, Indices, Normals, Tangents,
			{}, {}, {}, {}, {}, {3,3,3}, {Material,Material}, Levels, Slots, Sizes);
	};
	UStaticMesh* Mesh = Build({2,1}, {1,0,1}, {1.f,.2f});
	if (!TestNotNull(TEXT("transient mesh"), Mesh)) return false;
	const FStaticMeshRenderData& Data = *Mesh->GetRenderData();
	if (!TestEqual(TEXT("two levels"), Data.LODResources.Num(), 2)) return false;
	const auto& Near = Data.LODResources[0];
	const auto& Far = Data.LODResources[1];
	TestTrue(TEXT("compact per level"), Near.GetNumVertices() == 4 && Far.GetNumVertices() == 3);
	if (!TestEqual(TEXT("near sections"), Near.Sections.Num(), 2) ||
		!TestEqual(TEXT("far sections"), Far.Sections.Num(), 1)) return false;
	TestEqual(TEXT("near slot A"), Near.Sections[0].MaterialIndex, 1);
	TestEqual(TEXT("near slot B"), Near.Sections[1].MaterialIndex, 0);
	TestEqual(TEXT("far slot"), Far.Sections[0].MaterialIndex, 1);
	TestEqual(TEXT("far triangles"), Far.Sections[0].NumTriangles, 1u);
	TestEqual(TEXT("screen transition"), Data.ScreenSize[1].Default, .2f);
	TestNotNull(TEXT("engine thresholds"), Build({2,1}, {0,1,0}, {}));
	TestNull(TEXT("missing level"), Build({}, {1,0,1}, {}));
	TestNull(TEXT("unclaimed section"), Build({1,1}, {1,0,1}, {}));
	TestNull(TEXT("invalid material"), Build({2,1}, {1,0,2}, {}));
	TestNull(TEXT("unordered sizes"), Build({2,1}, {1,0,1}, {1.f,1.f}));
	TestNull(TEXT("missing size"), Build({2,1}, {1,0,1}, {1.f}));
	Indices.Last() = 5;
	TestNull(TEXT("invalid lower LOD vertex"), Build({2,1}, {1,0,1}, {}));
	Indices.Last() = 1;
	TestNull(TEXT("empty lower LOD"), Build({2,1}, {1,0,1}, {}));
	TestNotNull(TEXT("legacy single mesh"), URuntimeStaticMeshLibrary::BuildStaticMesh(
		Points, {0,1,2}, Normals, Tangents, {}, {}, {}, {}, {}, {3}, {Material}));
	return true;
}
#endif
