#include "CoreMinimal.h"

#if PLATFORM_MAC && !WITH_EDITOR

#include "Mac/CocoaThread.h"

#import <AppKit/AppKit.h>

FString SelectMacDesktopFolder(const FString& Title, const FString& DefaultPath)
{
	return MainThreadReturn<FString>(^FString {
		@autoreleasepool
		{
			NSOpenPanel* Panel = [NSOpenPanel openPanel];
			[Panel setCanChooseFiles:NO];
			[Panel setCanChooseDirectories:YES];
			[Panel setAllowsMultipleSelection:NO];
			[Panel setTitle:[NSString stringWithUTF8String:TCHAR_TO_UTF8(*Title)]];
			if (!DefaultPath.IsEmpty())
			{
				[Panel setDirectoryURL:[NSURL fileURLWithPath:[NSString stringWithUTF8String:TCHAR_TO_UTF8(*DefaultPath)]
					isDirectory:YES]];
			}
			if ([Panel runModal] != NSModalResponseOK) return {};

			const char* Path = [[[Panel URL] path] UTF8String];
			return Path == nullptr ? FString() : FString(UTF8_TO_TCHAR(Path));
		}
	});
}

#endif
