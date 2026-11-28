#include "ProjectStorageLibrary.h"

#include "HAL/PlatformFile.h"
#include "Misc/ConfigCacheIni.h"
#include "Misc/Paths.h"

#if PLATFORM_DESKTOP && WITH_EDITOR
#include "DesktopPlatformModule.h"
#include "Framework/Application/SlateApplication.h"
#include "GenericPlatform/GenericWindow.h"
#include "IDesktopPlatform.h"
#include "Widgets/SWindow.h"
#endif

#if PLATFORM_ANDROID
#include "Android/AndroidApplication.h"
#include "Android/AndroidJNI.h"

namespace
{
	bool CallStorageActivityMethod(const ANSICHAR* MethodName)
	{
		JNIEnv* Env = FAndroidApplication::GetJavaEnv();
		if (Env == nullptr || FJavaWrapper::GameActivityThis == nullptr)
		{
			return false;
		}
		const jmethodID Method = FJavaWrapper::FindMethod(
			Env, FJavaWrapper::GameActivityClassID, MethodName, "()Z", true);
		return Method != nullptr && Env->CallBooleanMethod(FJavaWrapper::GameActivityThis, Method);
	}
}
#endif

FString UProjectStorageLibrary::ResolveWritableSavedDirectory()
{
	return IPlatformFile::GetPlatformPhysical().ConvertToAbsolutePathForExternalAppForWrite(
		*FPaths::ProjectSavedDir());
}

float UProjectStorageLibrary::GetEngineConfigFloat(const FString& Section, const FString& Key, float DefaultValue)
{
	float Value = DefaultValue;
	return GConfig && GConfig->GetFloat(*Section, *Key, Value, GEngineIni) ? Value : DefaultValue;
}

bool UProjectStorageLibrary::HasSharedStorageAccess()
{
#if PLATFORM_ANDROID
	return CallStorageActivityMethod("AndroidThunkJava_HasSharedStorageAccess");
#else
	return true;
#endif
}

bool UProjectStorageLibrary::RequestSharedStorageAccess()
{
#if PLATFORM_ANDROID
	return CallStorageActivityMethod("AndroidThunkJava_RequestSharedStorageAccess");
#else
	return false;
#endif
}

#if !PLATFORM_IOS
FString UProjectStorageLibrary::ResolveAuthorizedPal3Folder() { return {}; }
FString UProjectStorageLibrary::ResolveAuthorizedFolder(const FString&) { return {}; }
void UProjectStorageLibrary::RequestPal3FolderSelection(const FString&) {}
void UProjectStorageLibrary::RequestFolderSelection(const FString&, const FString&) {}
EPal3FolderSelectionResult UProjectStorageLibrary::ConsumePal3FolderSelectionResult() { return EPal3FolderSelectionResult::None; }
#endif

bool UProjectStorageLibrary::SupportsDesktopFolderSelection()
{
#if PLATFORM_DESKTOP && WITH_EDITOR
	return FDesktopPlatformModule::Get() != nullptr;
#else
	return false;
#endif
}

FString UProjectStorageLibrary::SelectDesktopFolder(const FString& Title, const FString& DefaultPath)
{
#if PLATFORM_DESKTOP && WITH_EDITOR
	if (IDesktopPlatform* DesktopPlatform = FDesktopPlatformModule::Get())
	{
		const void* ParentWindowHandle = nullptr;
		if (FSlateApplication::IsInitialized())
		{
			if (TSharedPtr<SWindow> ActiveWindow = FSlateApplication::Get().GetActiveTopLevelWindow())
			{
				if (TSharedPtr<FGenericWindow> NativeWindow = ActiveWindow->GetNativeWindow())
				{
					ParentWindowHandle = NativeWindow->GetOSWindowHandle();
				}
			}
		}

		FString SelectedFolder;
		if (DesktopPlatform->OpenDirectoryDialog(ParentWindowHandle, Title, DefaultPath, SelectedFolder))
		{
			return SelectedFolder;
		}
	}
#endif
	return FString();
}
