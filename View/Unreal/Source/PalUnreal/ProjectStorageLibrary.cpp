#include "ProjectStorageLibrary.h"

#include "HAL/PlatformFile.h"
#include "Misc/App.h"
#include "Misc/ConfigCacheIni.h"
#include "Misc/Paths.h"

#if (PLATFORM_DESKTOP && WITH_EDITOR) || PLATFORM_WINDOWS
#include "Framework/Application/SlateApplication.h"
#include "GenericPlatform/GenericWindow.h"
#include "Widgets/SWindow.h"
#endif

#if PLATFORM_DESKTOP && WITH_EDITOR
#include "DesktopPlatformModule.h"
#include "IDesktopPlatform.h"
#elif PLATFORM_WINDOWS
#include "Windows/WindowsHWrapper.h"
#include "Microsoft/COMPointer.h"
#include "Misc/ScopeExit.h"
#include "Windows/WindowsPlatformMisc.h"
#include "Windows/AllowWindowsPlatformTypes.h"
#include <shlobj.h>
#include "Windows/HideWindowsPlatformTypes.h"
#elif PLATFORM_MAC
FString SelectMacDesktopFolder(const FString& Title, const FString& DefaultPath);
#endif

#if (PLATFORM_DESKTOP && WITH_EDITOR) || PLATFORM_WINDOWS
namespace
{
	const void* GetDirectoryDialogOwner()
	{
		if (FSlateApplication::IsInitialized())
		{
			if (TSharedPtr<SWindow> Window = FSlateApplication::Get().GetActiveTopLevelWindow())
			{
				if (TSharedPtr<FGenericWindow> NativeWindow = Window->GetNativeWindow())
				{
					return NativeWindow->GetOSWindowHandle();
				}
			}
		}
		return nullptr;
	}
}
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
	if (FApp::IsUnattended() || !FApp::CanEverRender())
	{
		return false;
	}
#if PLATFORM_DESKTOP && WITH_EDITOR
	return FDesktopPlatformModule::Get() != nullptr;
#elif PLATFORM_WINDOWS || PLATFORM_MAC
	return true;
#else
	return false;
#endif
}

FString UProjectStorageLibrary::SelectDesktopFolder(const FString& Title, const FString& DefaultPath)
{
	if (!SupportsDesktopFolderSelection()) return {};

#if PLATFORM_DESKTOP && WITH_EDITOR
	if (IDesktopPlatform* DesktopPlatform = FDesktopPlatformModule::Get())
	{
		FString SelectedFolder;
		if (DesktopPlatform->OpenDirectoryDialog(GetDirectoryDialogOwner(), Title, DefaultPath, SelectedFolder))
		{
			return SelectedFolder;
		}
	}
	return FString();
#elif PLATFORM_WINDOWS
	if (!FWindowsPlatformMisc::CoInitialize()) return {};
	ON_SCOPE_EXIT { FWindowsPlatformMisc::CoUninitialize(); };
	TComPtr<IFileOpenDialog> Dialog;
	if (FAILED(::CoCreateInstance(CLSID_FileOpenDialog, nullptr, CLSCTX_INPROC_SERVER, IID_PPV_ARGS(&Dialog)))) return {};

	DWORD Options = 0;
	if (FAILED(Dialog->GetOptions(&Options)) || FAILED(Dialog->SetOptions(Options | FOS_PICKFOLDERS))) return {};
	Dialog->SetTitle(*Title);
	if (!DefaultPath.IsEmpty())
	{
		FString InitialPath = FPaths::ConvertRelativePathToFull(DefaultPath);
		FPaths::MakePlatformFilename(InitialPath);
		TComPtr<IShellItem> InitialFolder;
		if (SUCCEEDED(::SHCreateItemFromParsingName(*InitialPath, nullptr, IID_PPV_ARGS(&InitialFolder))))
		{
			Dialog->SetFolder(InitialFolder);
		}
	}

	if (FAILED(Dialog->Show(static_cast<HWND>(const_cast<void*>(GetDirectoryDialogOwner()))))) return {};
	TComPtr<IShellItem> Selection;
	if (FAILED(Dialog->GetResult(&Selection))) return {};
	PWSTR SelectedPath = nullptr;
	if (FAILED(Selection->GetDisplayName(SIGDN_FILESYSPATH, &SelectedPath))) return {};
	FString SelectedFolder(SelectedPath);
	::CoTaskMemFree(SelectedPath);
	FPaths::NormalizeDirectoryName(SelectedFolder);
	return SelectedFolder;
#elif PLATFORM_MAC
	return SelectMacDesktopFolder(Title, DefaultPath);
#else
	return FString();
#endif
}
