using UnrealBuildTool;

public class Pal4EffectRenderer : ModuleRules
{
	public Pal4EffectRenderer(ReadOnlyTargetRules Target) : base(Target)
	{
		PCHUsage = PCHUsageMode.UseExplicitOrSharedPCHs;
		PublicDependencyModuleNames.AddRange(new string[] { "Core", "CoreUObject", "Engine", "RenderCore", "RHI" });
		PrivateDependencyModuleNames.Add("Renderer");
	}
}
