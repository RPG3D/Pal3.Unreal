#include "Misc/Paths.h"
#include "Modules/ModuleManager.h"
#include "ShaderCore.h"

class FRuntimeSkinRendererModule final : public IModuleInterface
{
public:
	void StartupModule() override
	{
		AddShaderSourceDirectoryMapping(TEXT("/RuntimeSkinRenderer"),
			FPaths::Combine(FPaths::ProjectDir(), TEXT("Source/RuntimeSkinRenderer/Shaders")));
	}
};

IMPLEMENT_MODULE(FRuntimeSkinRendererModule, RuntimeSkinRenderer)
