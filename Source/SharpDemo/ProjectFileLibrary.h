#pragma once

#include "CoreMinimal.h"
#include "Kismet/BlueprintFunctionLibrary.h"
#include "ProjectFileLibrary.generated.h"

/** Platform-file access, including files mounted inside a PAK. */
UCLASS()
class SHARPDEMO_API UProjectFileLibrary : public UBlueprintFunctionLibrary
{
	GENERATED_BODY()
public:
	UFUNCTION(BlueprintCallable, Category = "SharpDemo|Files")
	static bool ReadText(const FString& Path, FString& Text);

	UFUNCTION(BlueprintCallable, Category = "SharpDemo|Files")
	static bool ReadBytes(const FString& Path, TArray<uint8>& Bytes);

	UFUNCTION(BlueprintCallable, Category = "SharpDemo|Files")
	static bool WriteTextAtomic(const FString& Path, const FString& Text);

	UFUNCTION(BlueprintPure, Category = "SharpDemo|Files")
	static bool FileExists(const FString& Path);

	UFUNCTION(BlueprintCallable, Category = "SharpDemo|Files")
	static bool CreateDirectory(const FString& Path);

	/** Returns matching file names (not full paths), without recursion. */
	UFUNCTION(BlueprintCallable, Category = "SharpDemo|Files")
	static TArray<FString> FindFiles(const FString& Directory, const FString& Pattern);

	/** Returns false when the file could not be deleted, including when absent. */
	UFUNCTION(BlueprintCallable, Category = "SharpDemo|Files")
	static bool DeleteFile(const FString& Path);

	UFUNCTION(BlueprintPure, Category = "SharpDemo|Files")
	static FString GetProjectDirectory();

	UFUNCTION(BlueprintPure, Category = "SharpDemo|Files")
	static FString GetSavedDirectory();
};
