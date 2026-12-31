#include "PalUnreal.h"
#include "PalPerformanceHelper.h"
#include "Modules/ModuleManager.h"

class FPalUnrealModule : public FDefaultGameModuleImpl
{
public:
	virtual void StartupModule() override
	{
		FDefaultGameModuleImpl::StartupModule();
		UPalPerformanceHelper::RegisterPhysicsHooks();
	}

	virtual void ShutdownModule() override
	{
		UPalPerformanceHelper::UnregisterPhysicsHooks();
		FDefaultGameModuleImpl::ShutdownModule();
	}
};

IMPLEMENT_PRIMARY_GAME_MODULE(FPalUnrealModule, PalUnreal, "PalUnreal");
