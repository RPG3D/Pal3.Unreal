// JsonWidgetLibrary.cpp
#include "JsonWidgetLibrary.h"
#include "JsonWidget.h"
#include "JsonWidgetLocalization.h"

#include "Blueprint/UserWidget.h"
#include "Engine/Engine.h"
#include "Engine/Font.h"
#include "Engine/World.h"
#include "Fonts/CompositeFont.h"
#include "HAL/FileManager.h"
#include "GameFramework/PlayerController.h"
#include "Kismet/GameplayStatics.h"
#include "Misc/ConfigCacheIni.h"
#include "Misc/FileHelper.h"
#include "Misc/PackageName.h"
#include "Misc/Paths.h"

namespace
{
constexpr const TCHAR* FontConfigSection = TEXT("RuntimeWidgetLayout.Fonts");
TMap<FName, FString> FontMappings;
FString DefaultFontOverride;
FString DefaultFontFileOverride;
TMap<FString, TSharedPtr<const FCompositeFont>> FontFileCache;

URuntimeJsonWidget* CreateWidgetInViewport(UObject* WorldContextObject,
	const FString& Json, int32 ZOrder, bool bInteractive)
{
	UWorld* World = GEngine ? GEngine->GetWorldFromContextObject(WorldContextObject,
		EGetWorldErrorMode::LogAndReturnNull) : nullptr;
	APlayerController* PC = World ? UGameplayStatics::GetPlayerController(World, 0) : nullptr;
	if (PC == nullptr)
	{
		UE_LOG(LogTemp, Warning, TEXT("[RuntimeWidgetLayout] no player controller for JSON widget"));
		return nullptr;
	}

	URuntimeJsonWidget* Widget = CreateWidget<URuntimeJsonWidget>(PC, URuntimeJsonWidget::StaticClass());
	if (Widget == nullptr)
	{
		return nullptr;
	}

	if (!Widget->BuildFromJson(Json))
	{
		UE_LOG(LogTemp, Warning, TEXT("[RuntimeWidgetLayout] JSON build failed"));
		return nullptr;
	}

	Widget->AddToViewport(ZOrder);
	if (!bInteractive)
	{
		Widget->SetVisibility(ESlateVisibility::HitTestInvisible);
		return Widget;
	}

	// Game viewports swallow mouse input by default; switch to a UI-friendly mode so
	// JSON buttons receive clicks (the port has no other UI input path yet).
	PC->bShowMouseCursor = true;
	FInputModeGameAndUI InputMode;
	InputMode.SetLockMouseToViewportBehavior(EMouseLockMode::DoNotLock);
	InputMode.SetHideCursorDuringCapture(false);
	// Give the widget Slate focus; without it PIE keeps routing the mouse to the
	// game viewport instead of the UMG tree.
	InputMode.SetWidgetToFocus(Widget->TakeWidget());
	PC->SetInputMode(InputMode);

	UE_LOG(LogTemp, Display, TEXT("[RuntimeWidgetLayout] widget added: pc=%s cursor=%d zorder=%d path=%s"),
		*PC->GetName(), PC->bShowMouseCursor ? 1 : 0, ZOrder, *Widget->GetPathName());
	return Widget;
}
}

FText URuntimeJsonWidgetLibrary::GetLocalizedText(const FString& TextKey, const FString& NativeText)
{
	return JsonWidgetLocalization::Resolve(TextKey, NativeText);
}

FString URuntimeJsonWidgetLibrary::GetLanguage()
{
	return JsonWidgetLocalization::GetLanguage();
}

bool URuntimeJsonWidgetLibrary::SetLanguage(const FString& Language)
{
	return JsonWidgetLocalization::SetLanguage(Language);
}

void URuntimeJsonWidgetLibrary::AddFontMapping(FName Alias, const FString& FontAssetPath)
{
	if (!Alias.IsNone() && !FontAssetPath.IsEmpty())
	{
		FontMappings.Add(Alias, FontAssetPath);
	}
}

void URuntimeJsonWidgetLibrary::SetDefaultFont(const FString& AliasOrAssetPath)
{
	DefaultFontOverride = AliasOrAssetPath;
}

void URuntimeJsonWidgetLibrary::SetDefaultFontFile(const FString& FontFilePath)
{
	DefaultFontFileOverride = FontFilePath;
	FontFileCache.Reset();
}

TSharedPtr<const FCompositeFont> URuntimeJsonWidgetLibrary::ResolveFontFile(const FString& Role)
{
	FString FontFile;
	if (!Role.IsEmpty())
	{
		// A layout may choose a configured alias, never a path on disk.
		GConfig->GetString(FontConfigSection, *(TEXT("FontFile.") + Role), FontFile, GGameIni);
		if (FontFile.IsEmpty()) return nullptr;
	}
	else if (!DefaultFontFileOverride.IsEmpty())
	{
		FontFile = DefaultFontFileOverride;
	}
	else
	{
		GConfig->GetString(FontConfigSection, TEXT("DefaultFontFile"), FontFile, GGameIni);
	}
	if (FontFile.IsEmpty()) return nullptr;

	const FString FullPath = FPaths::IsRelative(FontFile)
		? FPaths::ConvertRelativePathToFull(FPaths::ProjectDir(), FontFile)
		: FPaths::ConvertRelativePathToFull(FontFile);
	const FString CacheKey = Role + TEXT("|") + FullPath;
	if (const TSharedPtr<const FCompositeFont>* Cached = FontFileCache.Find(CacheKey))
	{
		return *Cached;
	}

	if (!IFileManager::Get().FileExists(*FullPath))
	{
		UE_LOG(LogTemp, Warning, TEXT("[RuntimeWidgetLayout] font file not found: %s"), *FullPath);
		FontFileCache.Add(CacheKey, nullptr);
		return nullptr;
	}

	TSharedRef<FCompositeFont> Composite = MakeShared<FCompositeFont>();
	Composite->DefaultTypeface.Fonts.Emplace(FName(TEXT("Regular")), FullPath,
		EFontHinting::Default, EFontLoadingPolicy::LazyLoad);

	// ZhenKai also contains Latin glyphs. Route Western labels, digits and
	// paths to the configured text face explicitly, including mixed runs.
	FString LatinFile;
	if (GConfig->GetString(FontConfigSection, TEXT("LatinFontFile"), LatinFile, GGameIni) && !LatinFile.IsEmpty())
	{
		const FString LatinPath = FPaths::ConvertRelativePathToFull(FPaths::ProjectDir(), LatinFile);
		if (IFileManager::Get().FileExists(*LatinPath))
		{
			auto& Latin = Composite->SubTypefaces.AddDefaulted_GetRef();
			Latin.CharacterRanges.Add(FInt32Range::Inclusive(0x0020, 0x007E));
			Latin.CharacterRanges.Add(FInt32Range::Inclusive(0x00A0, 0x024F));
			Latin.Typeface.Fonts.Emplace(FName(TEXT("Regular")), LatinPath,
				EFontHinting::Default, EFontLoadingPolicy::LazyLoad);
		}
	}

	// Engine's bundled CJK fallback covers glyphs missing from the primary font.
	const FString FallbackPath = FPaths::ConvertRelativePathToFull(
		FPaths::EngineContentDir(), TEXT("Slate/Fonts/DroidSansFallback.ttf"));
	if (IFileManager::Get().FileExists(*FallbackPath))
	{
		Composite->FallbackTypeface.Typeface.Fonts.Emplace(FName(TEXT("Regular")), FallbackPath,
			EFontHinting::Default, EFontLoadingPolicy::LazyLoad);
	}

	FontFileCache.Add(CacheKey, Composite);
	UE_LOG(LogTemp, Display, TEXT("[RuntimeWidgetLayout] font file: %s"), *FullPath);
	return Composite;
}

UFont* URuntimeJsonWidgetLibrary::ResolveFont(const FString& AliasOrAssetPath)
{
	FString Font = AliasOrAssetPath;
	if (Font.IsEmpty())
	{
		Font = DefaultFontOverride;
		if (Font.IsEmpty())
		{
			GConfig->GetString(FontConfigSection, TEXT("Default"), Font, GGameIni);
		}
	}

	if (Font.IsEmpty()) return nullptr;
	if (!Font.Contains(TEXT("/")))
	{
		if (const FString* Override = FontMappings.Find(FName(*Font)))
		{
			Font = *Override;
		}
		else
		{
			FString MappedPath;
			if (!GConfig->GetString(FontConfigSection, *Font, MappedPath, GGameIni)) return nullptr;
			Font = MoveTemp(MappedPath);
		}
	}

	if (FPackageName::IsValidLongPackageName(Font))
	{
		Font = FString::Printf(TEXT("%s.%s"), *Font, *FPackageName::GetShortName(Font));
	}
	return LoadObject<UFont>(nullptr, *Font, nullptr, LOAD_NoWarn | LOAD_Quiet);
}

int32 URuntimeJsonWidgetLibrary::ResolveFontSize(int32 LayoutSize)
{
	int32 Offset = 0;
	GConfig->GetInt(FontConfigSection, TEXT("FontSizeOffset"), Offset, GGameIni);
	return static_cast<int32>(FMath::Clamp<int64>(static_cast<int64>(LayoutSize) + Offset, 1, MAX_int32));
}

URuntimeJsonWidget* URuntimeJsonWidgetLibrary::CreateJsonWidgetFromFile(UObject* WorldContextObject,
	const FString& Path, int32 ZOrder, bool bInteractive)
{
	FString Json;
	const FString Filename = FPaths::ConvertRelativePathToFull(FPaths::ProjectDir(), Path);
	if (Path.IsEmpty() || !FFileHelper::LoadFileToString(Json, *Filename))
	{
		UE_LOG(LogTemp, Error, TEXT("[RuntimeWidgetLayout] cannot read layout: %s"), *Filename);
		return nullptr;
	}
	return CreateWidgetInViewport(WorldContextObject, Json, ZOrder, bInteractive);
}

URuntimeJsonWidget* URuntimeJsonWidgetLibrary::CreateJsonWidget(UObject* WorldContextObject,
	const FString& Json, int32 ZOrder)
{
	return CreateWidgetInViewport(WorldContextObject, Json, ZOrder, true);
}

URuntimeJsonWidget* URuntimeJsonWidgetLibrary::CreatePassiveJsonWidget(UObject* WorldContextObject,
	const FString& Json, int32 ZOrder)
{
	return CreateWidgetInViewport(WorldContextObject, Json, ZOrder, false);
}

void URuntimeJsonWidgetLibrary::RemoveJsonWidget(URuntimeJsonWidget* Widget)
{
	if (Widget != nullptr)
	{
		Widget->RemoveFromParent();
	}
}

void URuntimeJsonWidgetLibrary::SetJsonWidgetVisible(URuntimeJsonWidget* Widget, bool bVisible)
{
	if (Widget != nullptr)
	{
		Widget->SetVisibility(bVisible ? ESlateVisibility::SelfHitTestInvisible : ESlateVisibility::Collapsed);
	}
}
