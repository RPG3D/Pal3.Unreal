// UGP (Unreal Game Platform) hooks are declared weak_import by iOS Launch and
// ApplicationCore. Xcode 26's linker rejects undefined weak imports in an
// executable, and UBT's per-config AdditionalLinkerFlags is not reliable for
// Test/Shipping even when IOSEngine.ini defines it. Provide the two no-op
// definitions here; the engine guards both calls with a null check.
#include "HAL/Platform.h"

#if PLATFORM_IOS
#import <Foundation/Foundation.h>

void RunUGPIOSBeforeEnginePreInit()
{
}

bool UGPIOSHandleBackgroundSession(NSString* Identifier, void (^Completion)(void))
{
	return false;
}
#endif
