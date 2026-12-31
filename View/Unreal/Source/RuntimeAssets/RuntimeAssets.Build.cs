using UnrealBuildTool;

public class RuntimeAssets : ModuleRules
{
    public RuntimeAssets(ReadOnlyTargetRules Target) : base(Target)
    {
        PCHUsage = PCHUsageMode.UseExplicitOrSharedPCHs;
        PublicDependencyModuleNames.AddRange(new[] { "Core", "CoreUObject", "Engine" });
        PrivateDependencyModuleNames.AddRange(new[] { "RHI", "RenderCore", "ImageCore", "MeshDescription", "StaticMeshDescription",
            "GeometryCore", "GeometryFramework", "PhysicsCore" });
    }
}
