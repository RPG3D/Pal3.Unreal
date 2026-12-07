#include "Modules/ModuleManager.h"
#include "Misc/Paths.h"
#include "ShaderCore.h"

class FPal4EffectRendererModule final : public IModuleInterface
{
public:
	void StartupModule() override
	{
		AddShaderSourceDirectoryMapping(TEXT("/Pal4EffectRenderer"),
			FPaths::Combine(FPaths::ProjectDir(), TEXT("Source/Pal4EffectRenderer/Shaders")));
	}
};

IMPLEMENT_MODULE(FPal4EffectRendererModule, Pal4EffectRenderer);
