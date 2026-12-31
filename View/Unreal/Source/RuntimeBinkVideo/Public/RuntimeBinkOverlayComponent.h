#pragma once

#include "Components/ActorComponent.h"
#include "RuntimeBinkOverlayComponent.generated.h"

class UBinkMediaPlayer;

/** Silent alpha video driven by an external timeline. Owned by the playback actor. */
UCLASS()
class RUNTIMEBINKVIDEO_API URuntimeBinkOverlayComponent : public UActorComponent
{
	GENERATED_BODY()
public:
	UFUNCTION(BlueprintCallable, Category="RuntimeBinkVideo")
	bool OpenOverlay(const TArray<uint8>& Bytes);

	/** Returns the last decoded one-based frame, or zero while priming. */
	UFUNCTION(BlueprintCallable, Category="RuntimeBinkVideo")
	int32 SyncOverlay(double Seconds, bool bPlaying);

	UFUNCTION(BlueprintCallable, Category="RuntimeBinkVideo")
	void CloseOverlay();

	virtual void EndPlay(const EEndPlayReason::Type Reason) override;

private:
	UPROPERTY(Transient)
	TObjectPtr<UBinkMediaPlayer> Player;
	int32 LastRequestedFrame = 0;
};
