// RuntimeJsonWidget.h — UUserWidget built from a JSON layout description.
//
// Initial element set: canvas, border, text, button, progressbar. All coordinates
// are in slate/design pixels (a 1920x1080 design space maps 1:1 at 1080p).
#pragma once

#include "CoreMinimal.h"
#include "Blueprint/UserWidget.h"
#include "JsonWidget.generated.h"

class UWidgetTree;
class UWidget;
class UTexture2D;
class FJsonObject;
class UMaterialInterface;
class FJsonWidgetAnimationPlayer;

DECLARE_DYNAMIC_MULTICAST_DELEGATE_OneParam(FJsonAnimationFinished, FName, AnimationName);

UCLASS()
class RUNTIMEWIDGETLAYOUT_API URuntimeJsonWidget : public UUserWidget
{
	GENERATED_BODY()

public:
	/** Builds the widget tree from the JSON layout. Returns false on parse errors. */
	UFUNCTION(BlueprintCallable, Category = "RuntimeWidgetLayout")
	bool BuildFromJson(const FString& Json);

	/** Resolve once when a shared C# animation binds. Do not depend on UMG child order. */
	UFUNCTION(BlueprintPure, Category = "RuntimeWidgetLayout")
	UWidget* ResolveElement(const FString& ElementId) const;

	/** Update one top-level flow item without rebuilding the tree or resetting input.
	 * A zero font size retains the current font. Coordinates are logical Slate units. */
	UFUNCTION(BlueprintCallable, Category = "RuntimeWidgetLayout")
	bool ApplyFlowSlot(const FString& ElementId, FVector2D Position, FVector2D Size, int32 FontSize);

	/** Reposition a pooled button and capture its logical action before Slate queues a click. */
	UFUNCTION(BlueprintCallable, Category = "RuntimeWidgetLayout")
	bool BindListRow(const FString& ListId, const FString& RowId, int32 Index, float Top, const FString& Action);

	UFUNCTION(BlueprintCallable, Category = "RuntimeWidgetLayout")
	bool SetListExtent(const FString& ListId, const FString& EndId, int32 Count, float Height);

	UFUNCTION(BlueprintCallable, Category = "RuntimeWidgetLayout")
	void SetListOffset(const FString& ListId, float Offset);

	UFUNCTION(BlueprintPure, Category = "RuntimeWidgetLayout")
	float ReadListOffset(const FString& ListId) const;

	/** Measure the localized label at design size. Zero wrap width means one line. */
	UFUNCTION(BlueprintCallable, Category = "RuntimeWidgetLayout")
	FVector2D MeasureLabel(const FString& ElementId, int32 FontSize, float WrapWidth) const;

	/** Update colors only. Preserve brushes, layout, focus and the existing event bindings. */
	UFUNCTION(BlueprintCallable, Category = "RuntimeWidgetLayout")
	bool ApplyPalette(const FString& ElementId, FLinearColor Color, FLinearColor Normal, FLinearColor Hovered, FLinearColor Pressed, FLinearColor Disabled);

	/** Material tracks bind to the current brush when playback starts. */
	UFUNCTION(BlueprintCallable, Category = "RuntimeWidgetLayout")
	bool SetElementMaterial(const FString& ElementId, UMaterialInterface* Material);

	UPROPERTY(BlueprintAssignable, Category = "RuntimeWidgetLayout|Animation")
	FJsonAnimationFinished OnJsonAnimationFinished;

	UFUNCTION(BlueprintCallable, Category = "RuntimeWidgetLayout|Animation")
	bool PlayJsonAnimation(FName AnimationName, bool bLoop = false, float PlaybackSpeed = 1.f);

	UFUNCTION(BlueprintCallable, Category = "RuntimeWidgetLayout|Animation")
	bool StopJsonAnimation(FName AnimationName, bool bRestoreState = false);

	UFUNCTION(BlueprintCallable, Category = "RuntimeWidgetLayout|Animation")
	bool PauseJsonAnimation(FName AnimationName);

	UFUNCTION(BlueprintCallable, Category = "RuntimeWidgetLayout|Animation")
	bool ResumeJsonAnimation(FName AnimationName);

	/** Seeking an inactive clip previews it in the paused state. */
	UFUNCTION(BlueprintCallable, Category = "RuntimeWidgetLayout|Animation")
	bool SeekJsonAnimation(FName AnimationName, float Seconds);

	UFUNCTION(BlueprintCallable, Category = "RuntimeWidgetLayout|Animation")
	bool FinishJsonAnimation(FName AnimationName);

	UFUNCTION(BlueprintPure, Category = "RuntimeWidgetLayout|Animation")
	bool IsJsonAnimationPlaying(FName AnimationName) const;

	/** Also true when paused or previewing a clip via Seek. */
	UFUNCTION(BlueprintPure, Category = "RuntimeWidgetLayout|Animation")
	bool IsJsonAnimationActive(FName AnimationName) const;

	/** Pop the oldest pending id. JSON clickQueueSize defaults to 1 (latest click only). */
	UFUNCTION(BlueprintCallable, Category = "RuntimeWidgetLayout")
	bool ConsumeClickedButton(FName& OutElementId);

	UFUNCTION(BlueprintCallable, Category = "RuntimeWidgetLayout")
	bool SetElementText(const FString& ElementId, const FString& Text);

	UFUNCTION(BlueprintCallable, Category = "RuntimeWidgetLayout|Localization")
	bool SetElementTextValue(const FString& ElementId, const FText& Text);

	UFUNCTION(BlueprintCallable, Category = "RuntimeWidgetLayout")
	bool SetElementProgress(const FString& ElementId, float Percent);

	/** Scrolls a JSON scrollbox back to the top (e.g. a rebuilt save list). */
	UFUNCTION(BlueprintCallable, Category = "RuntimeWidgetLayout")
	bool ResetScrollBox(const FString& ElementId);

	/** Scrolls a JSON scrollbox by DeltaSlateUnits (positive = down). */
	UFUNCTION(BlueprintCallable, Category = "RuntimeWidgetLayout")
	bool ScrollScrollBoxBy(const FString& ElementId, float DeltaSlateUnits);

	UFUNCTION(BlueprintCallable, Category = "RuntimeWidgetLayout")
	bool SetElementVisible(const FString& ElementId, bool bVisible);

	/** Returns an element's laid-out bounds in viewport pixels. */
	UFUNCTION(BlueprintCallable, Category = "RuntimeWidgetLayout")
	bool TryGetElementViewportRect(const FString& ElementId, FVector2D& Origin, FVector2D& Size) const;

	UFUNCTION(BlueprintCallable, Category = "RuntimeWidgetLayout")
	bool SetElementRenderTranslation(const FString& ElementId, FVector2D Translation);

	UFUNCTION(BlueprintCallable, Category = "RuntimeWidgetLayout")
	bool SetElementRenderOpacity(const FString& ElementId, float Opacity);

	/** Selects a direct child by id, independent of its order in the JSON. */
	UFUNCTION(BlueprintCallable, Category = "RuntimeWidgetLayout")
	bool SetSwitcherPage(const FString& SwitcherId, const FString& PageId);

	UFUNCTION(BlueprintCallable, Category = "RuntimeWidgetLayout")
	bool SetElementImage(const FString& ElementId, UTexture2D* Texture,
		float U0 = 0.0f, float V0 = 0.0f, float U1 = 1.0f, float V1 = 1.0f);

	/** Sets one state (0=normal, 1=hovered, 2=pressed, 3=disabled) of a JSON button's image. */
	UFUNCTION(BlueprintCallable, Category = "RuntimeWidgetLayout")
	bool SetElementButtonImage(const FString& ElementId, int32 State, UTexture2D* Texture,
		float U0 = 0.0f, float V0 = 0.0f, float U1 = 1.0f, float V1 = 1.0f);

	UFUNCTION(BlueprintCallable, Category = "RuntimeWidgetLayout")
	FName GetLastClickedButton() const { return PendingClicks.IsEmpty() ? NAME_None : PendingClicks.Last(); }

	/** Called by UJsonButton when the user clicks it. */
	void NotifyButtonClicked(const FString& ElementId);

	virtual void NativeTick(const FGeometry& MyGeometry, float InDeltaTime) override;
	virtual FReply NativeOnPreviewKeyDown(const FGeometry& InGeometry, const FKeyEvent& InKeyEvent) override;
	virtual FReply NativeOnMouseButtonDown(const FGeometry& InGeometry, const FPointerEvent& InMouseEvent) override;
	virtual FReply NativeOnMouseButtonUp(const FGeometry& InGeometry, const FPointerEvent& InMouseEvent) override;
	virtual FReply NativeOnMouseMove(const FGeometry& InGeometry, const FPointerEvent& InMouseEvent) override;
	virtual FReply NativeOnMouseWheel(const FGeometry& InGeometry, const FPointerEvent& InMouseEvent) override;
	virtual void NativeOnMouseCaptureLost(const FCaptureLostEvent& CaptureLostEvent) override;
	virtual FReply NativeOnTouchStarted(const FGeometry& InGeometry, const FPointerEvent& InGestureEvent) override;
	virtual FReply NativeOnTouchMoved(const FGeometry& InGeometry, const FPointerEvent& InGestureEvent) override;
	virtual FReply NativeOnTouchEnded(const FGeometry& InGeometry, const FPointerEvent& InGestureEvent) override;

private:
	friend class FJsonWidgetAnimationTest;
	TSharedPtr<FJsonWidgetAnimationPlayer> JsonPlayer;
	bool BuildAnimations(const TSharedPtr<FJsonObject>& Document);
	void TickAnimations(float Delta);
	void InvalidateMaterialTracks(UWidget* Element);
	virtual void NativeDestruct() override;

	UWidget* BuildElement(const TSharedPtr<FJsonObject>& Element, UWidgetTree* Tree);

	/** Configures drag-to-scroll on a JSON scrollbox (see "touchScroll"). */
	bool IsInTouchScrollArea(const FVector2D& ScreenPosition) const;
	void BeginTouchScroll(const FVector2D& ScreenPosition);
	void UpdateTouchScroll(const FVector2D& ScreenPosition);
	void EndTouchScroll(const FVector2D& ScreenPosition, bool bTap);

	TWeakObjectPtr<class UScrollBox> TouchScrollBox;
	FString TouchScrollRowPrefix;
	TMap<FString, FString> ListActions;
	TMap<FString, int32> TouchRows;
	bool bVirtualTouchList = false;
	float TouchScrollRowSpacing = 64.0f;
	/** Row height inside the spacing; 0 means the full spacing band. */
	float TouchScrollRowHeight = 0.0f;
	int32 TouchScrollRowCount = 0;
	FVector2D TouchDragStart = FVector2D::ZeroVector;
	FVector2D TouchDragStartLocal = FVector2D::ZeroVector;
	float TouchDragStartOffset = 0.0f;
	bool bTouchDragging = false;
	bool bTouchMoved = false;
	int32 TouchPointerIndex = INDEX_NONE;
	bool bMouseDragging = false;

	UPROPERTY()
	TMap<FString, TObjectPtr<UWidget>> ElementsById;
	TMap<FName, FString> KeyActions;

	void QueueClick(const FString& ElementId, bool bMouseFallback);
	void ClearClicks();
	TArray<FName> PendingClicks;
	FName LastNotifiedId;
	uint8 ClickQueueSize = 1;
	bool bLastMouseFallback = false;
	double LastNotifySeconds = 0.0;
};
