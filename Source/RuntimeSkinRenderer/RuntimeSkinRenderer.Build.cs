using UnrealBuildTool;

public class RuntimeSkinRenderer : ModuleRules
{
    public RuntimeSkinRenderer(ReadOnlyTargetRules Target) : base(Target)
    {
        PCHUsage = PCHUsageMode.UseExplicitOrSharedPCHs;
        PublicDependencyModuleNames.AddRange(new[] { "Core", "CoreUObject", "Engine", "RenderCore", "RHI" });
        PrivateDependencyModuleNames.Add("Renderer");
    }
}
