// JsonWidget.cpp — JSON → UMG tree builder.
#include "JsonWidget.h"
#include "JsonButton.h"
#include "JsonColorTagDecorator.h"
#include "JsonWidgetLibrary.h"

#include "Blueprint/WidgetTree.h"
#include "Engine/Font.h"
#include "Fonts/SlateFontInfo.h"
#include "Blueprint/SlateBlueprintLibrary.h"
#include "Brushes/SlateRoundedBoxBrush.h"
#include "Components/Border.h"
#include "Components/CanvasPanel.h"
#include "Components/CanvasPanelSlot.h"
#include "Components/Image.h"
#include "Components/ProgressBar.h"
#include "Components/RichTextBlock.h"
#include "Components/ScaleBox.h"
#include "Components/ScrollBox.h"
#include "Components/TextBlock.h"
#include "Widgets/Text/STextBlock.h"
#include "Components/WidgetSwitcher.h"
#include "Dom/JsonObject.h"
#include "Engine/Texture2D.h"
#include "Serialization/JsonReader.h"
#include "Serialization/JsonSerializer.h"
#include "Styling/SlateBrush.h"
#include "Styling/SlateColor.h"
#include "Framework/Application/SlateApplication.h"
#include "Components/Button.h"
#include "Components/ButtonSlot.h"
#include "GameFramework/PlayerController.h"
#include "InputCoreTypes.h"
#include "HAL/PlatformMisc.h"

namespace
{
	bool IsActiveButton(const UWidget* Button, bool bAllowHitTestInvisible = false)
	{
		for (const UWidget* Widget = Button; Widget; Widget = Widget->GetParent())
		{
			if (!Widget->IsVisible() || (!bAllowHitTestInvisible && Widget->GetVisibility() == ESlateVisibility::HitTestInvisible) ||
				!Widget->GetIsEnabled())
			{
				return false;
			}
			if (const UWidgetSwitcher* Switcher = Cast<UWidgetSwitcher>(Widget->GetParent()))
			{
				if (Switcher->GetActiveWidget() != Widget) return false;
			}
		}
		return true;
	}

	FString GetString(const TSharedPtr<FJsonObject>& Object, const TCHAR* Field, const FString& Default = TEXT(""))
	{
		FString Value;
		return Object->TryGetStringField(Field, Value) ? Value : Default;
	}

	double GetNumber(const TSharedPtr<FJsonObject>& Object, const TCHAR* Field, double Default)
	{
		double Value;
		return Object->TryGetNumberField(Field, Value) ? Value : Default;
	}

	bool GetBool(const TSharedPtr<FJsonObject>& Object, const TCHAR* Field, bool Default)
	{
		bool Value;
		return Object->TryGetBoolField(Field, Value) ? Value : Default;
	}

	bool GetColor(const TSharedPtr<FJsonObject>& Object, const TCHAR* Field, FLinearColor& Out)
	{
		const TArray<TSharedPtr<FJsonValue>>* Array = nullptr;
		if (!Object->TryGetArrayField(Field, Array) || Array == nullptr || Array->Num() < 3)
		{
			return false;
		}
		const float R = (float)(*Array)[0]->AsNumber();
		const float G = (float)(*Array)[1]->AsNumber();
		const float B = (float)(*Array)[2]->AsNumber();
		const float A = Array->Num() > 3 ? (float)(*Array)[3]->AsNumber() : 1.0f;
		Out = FLinearColor(R, G, B, A);
		return true;
	}

	void ApplyFontOutline(const TSharedPtr<FJsonObject>& Element, FSlateFontInfo& Font)
	{
		const int32 OutlineSize = FMath::Max(0, (int32)GetNumber(Element, TEXT("outlineSize"), 0.0));
		if (OutlineSize == 0)
		{
			return;
		}
		FLinearColor OutlineColor(0.0f, 0.0f, 0.0f, 1.0f);
		GetColor(Element, TEXT("outlineColor"), OutlineColor);
		Font.OutlineSettings.OutlineSize = OutlineSize;
		Font.OutlineSettings.OutlineColor = OutlineColor;
		Font.OutlineSettings.bApplyOutlineToDropShadows = true;
	}

	// Named typefaces use the layout's pixel size. Slate takes points at 96 DPI.
	float LayoutFontSize(const FSlateFontInfo& Font, int32 Size)
	{
		if (Font.CompositeFont.IsValid() && Font.CompositeFont != URuntimeJsonWidgetLibrary::ResolveFontFile())
			return FMath::Max(1.f, Size * (72.f / 96.f));
		return URuntimeJsonWidgetLibrary::ResolveFontSize(Size);
	}

	FSlateFontInfo ResolveJsonFont(FSlateFontInfo Font, const TSharedPtr<FJsonObject>& Element)
	{
		Font.Size = URuntimeJsonWidgetLibrary::ResolveFontSize((int32)GetNumber(Element, TEXT("fontSize"), Font.Size));
		const FString Role = GetString(Element, TEXT("fontRole"));
		const auto NamedFont = Role.IsEmpty() ? TSharedPtr<const FCompositeFont>() : URuntimeJsonWidgetLibrary::ResolveFontFile(Role);
		if (NamedFont)
		{
			Font = FSlateFontInfo(NamedFont, Font.Size, NAME_None, Font.OutlineSettings);
			Font.Size = LayoutFontSize(Font, (int32)GetNumber(Element, TEXT("fontSize"), Font.Size));
		}
		else if (UFont* FontAsset = URuntimeJsonWidgetLibrary::ResolveFont(GetString(Element, TEXT("fontAsset"))))
		{
			Font.FontObject = FontAsset;
			Font.TypefaceFontName = NAME_None;
		}
		else if (TSharedPtr<const FCompositeFont> FontFile = URuntimeJsonWidgetLibrary::ResolveFontFile())
		{
			Font = FSlateFontInfo(FontFile, Font.Size, NAME_None, Font.OutlineSettings);
		}
		ApplyFontOutline(Element, Font);
		return Font;
	}

	bool GetVector2(const TSharedPtr<FJsonObject>& Object, const TCHAR* Field, FVector2D& Out)
	{
		const TArray<TSharedPtr<FJsonValue>>* Array = nullptr;
		if (!Object->TryGetArrayField(Field, Array) || Array == nullptr || Array->Num() < 2)
		{
			return false;
		}
		Out = FVector2D((float)(*Array)[0]->AsNumber(), (float)(*Array)[1]->AsNumber());
		return true;
	}

	// Device-only touch problems are hard to reproduce on a desktop, and a
	// failing tap is silent. A console variable lets a device session turn the
	// trace on; environment variables do not exist for Android apps.
	TAutoConsoleVariable<int32> CVarJsonWidgetLogTouch(
		TEXT("Slate.JsonWidget.LogTouch"), 0,
		TEXT("Log JSON widget touch taps and drags (0/1)."), ECVF_Default);

	bool ShouldLogTouch()
	{
		return CVarJsonWidgetLogTouch.GetValueOnAnyThread() != 0;
	}

	FMargin ParsePadding(const TSharedPtr<FJsonObject>& Object, const TCHAR* Field, const FMargin& Default)
	{
		const TArray<TSharedPtr<FJsonValue>>* Array = nullptr;
		if (Object->TryGetArrayField(Field, Array) && Array != nullptr)
		{
			if (Array->Num() >= 4)
			{
				return FMargin((float)(*Array)[0]->AsNumber(), (float)(*Array)[1]->AsNumber(),
					(float)(*Array)[2]->AsNumber(), (float)(*Array)[3]->AsNumber());
			}
			if (Array->Num() == 1)
			{
				const float All = (float)(*Array)[0]->AsNumber();
				return FMargin(All);
			}
		}

		double Scalar;
		if (Object->TryGetNumberField(Field, Scalar))
		{
			return FMargin((float)Scalar);
		}
		return Default;
	}

	void ApplyCanvasSlot(UCanvasPanel* Canvas, UWidget* Child, const TSharedPtr<FJsonObject>& Element)
	{
		UCanvasPanelSlot* Slot = Canvas->AddChildToCanvas(Child);
		if (Slot == nullptr)
		{
			return;
		}

		const FString Anchor = GetString(Element, TEXT("anchor"), TEXT("top_left"));
		FVector2D Position(0.0, 0.0);
		GetVector2(Element, TEXT("position"), Position);

		if (Anchor.Equals(TEXT("full"), ESearchCase::IgnoreCase))
		{
			Slot->SetAnchors(FAnchors(0.0f, 0.0f, 1.0f, 1.0f));
			Slot->SetOffsets(FMargin(0.0f));
			Slot->SetAlignment(FVector2D(0.0f, 0.0f));
		}
		else
		{
			if (Anchor.Equals(TEXT("center"), ESearchCase::IgnoreCase))
			{
				Slot->SetAnchors(FAnchors(0.5f, 0.5f));
				Slot->SetAlignment(FVector2D(0.5f, 0.5f));
			}
			else if (Anchor.Equals(TEXT("top_center"), ESearchCase::IgnoreCase))
			{
				Slot->SetAnchors(FAnchors(0.5f, 0.0f));
				Slot->SetAlignment(FVector2D(0.5f, 0.0f));
			}
			else if (Anchor.Equals(TEXT("bottom_center"), ESearchCase::IgnoreCase))
			{
				Slot->SetAnchors(FAnchors(0.5f, 1.0f));
				Slot->SetAlignment(FVector2D(0.5f, 1.0f));
			}
			else if (Anchor.Equals(TEXT("bottom_left"), ESearchCase::IgnoreCase))
			{
				Slot->SetAnchors(FAnchors(0.0f, 1.0f));
				Slot->SetAlignment(FVector2D(0.0f, 1.0f));
			}
			else if (Anchor.Equals(TEXT("top_right"), ESearchCase::IgnoreCase))
			{
				Slot->SetAnchors(FAnchors(1.0f, 0.0f));
				Slot->SetAlignment(FVector2D(1.0f, 0.0f));
			}
			else if (Anchor.Equals(TEXT("bottom_right"), ESearchCase::IgnoreCase))
			{
				Slot->SetAnchors(FAnchors(1.0f, 1.0f));
				Slot->SetAlignment(FVector2D(1.0f, 1.0f));
			}
			else
			{
				Slot->SetAnchors(FAnchors(0.0f, 0.0f));
				Slot->SetAlignment(FVector2D(0.0f, 0.0f));
			}

			Slot->SetPosition(Position);

			FVector2D Size(200.0, 48.0);
			if (GetVector2(Element, TEXT("size"), Size))
			{
				Slot->SetAutoSize(false);
				Slot->SetSize(Size);
			}
			else
			{
				Slot->SetAutoSize(true);
			}
		}

		Slot->SetZOrder((int32)GetNumber(Element, TEXT("zorder"), 0));
	}

	UTextBlock* MakeText(UWidgetTree* Tree, const TSharedPtr<FJsonObject>& Element, const FString& DefaultText)
	{
		UTextBlock* Text = Tree->ConstructWidget<UTextBlock>(UTextBlock::StaticClass());
		const FString Content = GetString(Element, TEXT("text"), DefaultText);
		Text->SetText(URuntimeJsonWidgetLibrary::GetLocalizedText(GetString(Element, TEXT("textKey")), Content));
		bool bWrap = false;
		Element->TryGetBoolField(TEXT("wrap"), bWrap);
		Text->SetAutoWrapText(bWrap);

		Text->SetFont(ResolveJsonFont(Text->GetFont(), Element));

		FVector2D ShadowOffset;
		if (GetVector2(Element, TEXT("shadowOffset"), ShadowOffset)) Text->SetShadowOffset(ShadowOffset);
		FLinearColor ShadowColor;
		if (GetColor(Element, TEXT("shadowColor"), ShadowColor)) Text->SetShadowColorAndOpacity(ShadowColor);

		FLinearColor Color(1.0f, 1.0f, 1.0f, 1.0f);
		if (GetColor(Element, TEXT("color"), Color))
		{
			Text->SetColorAndOpacity(FSlateColor(Color));
		}

		FString Align = GetString(Element, TEXT("align"), TEXT("center"));
		if (Align.Equals(TEXT("left"), ESearchCase::IgnoreCase))
		{
			Text->SetJustification(ETextJustify::Left);
		}
		else if (Align.Equals(TEXT("right"), ESearchCase::IgnoreCase))
		{
			Text->SetJustification(ETextJustify::Right);
		}
		else
		{
			Text->SetJustification(ETextJustify::Center);
		}

		return Text;
	}

	URichTextBlock* MakeRichText(UWidgetTree* Tree, const TSharedPtr<FJsonObject>& Element,
		const FString& DefaultText)
	{
		URichTextBlock* Text = Tree->ConstructWidget<URichTextBlock>(URichTextBlock::StaticClass());
		TArray<TSubclassOf<URichTextBlockDecorator>> Decorators;
		Decorators.Add(UJsonColorTagDecorator::StaticClass());
		Text->SetDecorators(Decorators);

		const FString Content = GetString(Element, TEXT("text"), DefaultText);
		Text->SetText(URuntimeJsonWidgetLibrary::GetLocalizedText(GetString(Element, TEXT("textKey")), Content));
		bool bWrap = false;
		Element->TryGetBoolField(TEXT("wrap"), bWrap);
		Text->SetAutoWrapText(bWrap);

		Text->SetDefaultFont(ResolveJsonFont(Text->GetDefaultTextStyle().Font, Element));

		FVector2D ShadowOffset;
		if (GetVector2(Element, TEXT("shadowOffset"), ShadowOffset)) Text->SetDefaultShadowOffset(ShadowOffset);
		FLinearColor ShadowColor;
		if (GetColor(Element, TEXT("shadowColor"), ShadowColor)) Text->SetDefaultShadowColorAndOpacity(ShadowColor);

		FLinearColor Color(1.0f, 1.0f, 1.0f, 1.0f);
		if (GetColor(Element, TEXT("color"), Color))
		{
			Text->SetDefaultColorAndOpacity(FSlateColor(Color));
		}

		FString Align = GetString(Element, TEXT("align"), TEXT("center"));
		if (Align.Equals(TEXT("left"), ESearchCase::IgnoreCase))
		{
			Text->SetJustification(ETextJustify::Left);
		}
		else if (Align.Equals(TEXT("right"), ESearchCase::IgnoreCase))
		{
			Text->SetJustification(ETextJustify::Right);
		}
		else
		{
			Text->SetJustification(ETextJustify::Center);
		}

		return Text;
	}
}

UWidget* URuntimeJsonWidget::ResolveElement(const FString& ElementId) const
{
	return ElementsById.FindRef(ElementId).Get();
}

bool URuntimeJsonWidget::BuildFromJson(const FString& Json)
{
	TSharedPtr<FJsonObject> Document;
	const TSharedRef<TJsonReader<>> Reader = TJsonReaderFactory<>::Create(Json);
	if (!FJsonSerializer::Deserialize(Reader, Document) || !Document.IsValid())
	{
		UE_LOG(LogTemp, Warning, TEXT("[RuntimeWidgetLayout] JSON parse error"));
		return false;
	}

	TSharedPtr<FJsonObject> RootElement = Document;
	const TSharedPtr<FJsonObject>* RootField = nullptr;
	if (Document->TryGetObjectField(TEXT("root"), RootField) && RootField != nullptr)
	{
		RootElement = *RootField;
	}

	if (!RootElement.IsValid())
	{
		return false;
	}

	if (WidgetTree == nullptr)
	{
		WidgetTree = NewObject<UWidgetTree>(this, TEXT("WidgetTree"));
	}

	JsonPlayer.Reset();
	WidgetTree->RootWidget = nullptr;
	ElementsById.Reset();
	ClearClicks();
	ClickQueueSize = static_cast<uint8>(FMath::Clamp(GetNumber(Document, TEXT("clickQueueSize"), 1.0), 1.0, 64.0));
	KeyActions.Reset();
	const TSharedPtr<FJsonObject>* KeyActionsObject = nullptr;
	if (Document->TryGetObjectField(TEXT("keyActions"), KeyActionsObject) && KeyActionsObject && KeyActionsObject->IsValid())
	{
		for (const auto& Pair : (*KeyActionsObject)->Values)
		{
			FString Action;
			if (Pair.Value.IsValid() && Pair.Value->TryGetString(Action) && !Action.IsEmpty())
			{
				KeyActions.Add(FName(*Pair.Key), MoveTemp(Action));
			}
		}
	}
	SetIsFocusable(!KeyActions.IsEmpty());

	TouchScrollBox.Reset();
	TouchScrollRowPrefix.Reset();
	ListActions.Reset();
	TouchRows.Reset();
	bVirtualTouchList = false;
	TouchScrollRowSpacing = 64.0f;
	TouchScrollRowHeight = 0.0f;
	TouchScrollRowCount = 0;
	FString TouchScrollTargetId;
	const TSharedPtr<FJsonObject>* TouchScrollObject = nullptr;
	if (Document->TryGetObjectField(TEXT("touchScroll"), TouchScrollObject) &&
		TouchScrollObject && TouchScrollObject->IsValid())
	{
		TouchScrollTargetId = GetString(*TouchScrollObject, TEXT("target"));
		TouchScrollRowPrefix = GetString(*TouchScrollObject, TEXT("rowPrefix"), TEXT("row_"));
		TouchScrollRowSpacing = (float)GetNumber(*TouchScrollObject, TEXT("rowSpacing"), 64.0);
		TouchScrollRowHeight = (float)GetNumber(*TouchScrollObject, TEXT("rowHeight"), 0.0);
		TouchScrollRowCount = (int32)GetNumber(*TouchScrollObject, TEXT("rowCount"), 0);
	}

	UWidget* RootWidget = BuildElement(RootElement, WidgetTree);
	if (RootWidget == nullptr)
	{
		return false;
	}

	WidgetTree->RootWidget = RootWidget;

	if (!TouchScrollTargetId.IsEmpty())
	{
		if (UWidget* Target = ElementsById.FindRef(TouchScrollTargetId).Get())
		{
			TouchScrollBox = Cast<UScrollBox>(Target);
			if (TouchScrollBox.IsValid())
			{
				// The row buttons must not capture the touch; this widget
				// handles drag-to-scroll and tap-to-select instead.
				TouchScrollBox->SetVisibility(ESlateVisibility::HitTestInvisible);
			}
		}
	}

	return BuildAnimations(Document);
}

bool URuntimeJsonWidget::IsInTouchScrollArea(const FVector2D& ScreenPosition) const
{
	const UScrollBox* ScrollBox = TouchScrollBox.Get();
	return ScrollBox != nullptr && IsActiveButton(ScrollBox, true) &&
		ScrollBox->GetCachedGeometry().IsUnderLocation(ScreenPosition);
}

void URuntimeJsonWidget::BeginTouchScroll(const FVector2D& ScreenPosition)
{
	if (!TouchScrollBox.IsValid()) return;
	TouchScrollBox->SetScrollOffset(FMath::Clamp(TouchScrollBox->GetScrollOffset(), 0.0f,
		FMath::Max(0.0f, TouchScrollBox->GetScrollOffsetOfEnd())));
	TouchDragStart = ScreenPosition;
	TouchDragStartLocal = TouchScrollBox->GetCachedGeometry().AbsoluteToLocal(ScreenPosition);
	TouchDragStartOffset = TouchScrollBox->GetScrollOffset();
	bTouchMoved = false;
}

void URuntimeJsonWidget::UpdateTouchScroll(const FVector2D& ScreenPosition)
{
	if (!TouchScrollBox.IsValid()) return;
	const FVector2D Delta = ScreenPosition - TouchDragStart;
	// Finger jitter on a tap is routinely 10-20 physical pixels; only a real
	// drag should suppress the row click.
	constexpr double TapSlop = 24.0;
	if (Delta.SizeSquared() > TapSlop * TapSlop) bTouchMoved = true;
	const FVector2D Local = TouchScrollBox->GetCachedGeometry().AbsoluteToLocal(ScreenPosition);
	const float Offset = FMath::Clamp(TouchDragStartOffset - (Local.Y - TouchDragStartLocal.Y), 0.0f,
		FMath::Max(0.0f, TouchScrollBox->GetScrollOffsetOfEnd()));
	TouchScrollBox->SetScrollOffset(Offset);
}

void URuntimeJsonWidget::EndTouchScroll(const FVector2D& ScreenPosition, bool bTap)
{
	// A drag that ends outside the list must not select a row at the release
	// point; only taps released inside the scroll area count.
	if (bTap && !bTouchMoved && TouchScrollBox.IsValid() && TouchScrollRowCount > 0 &&
		IsInTouchScrollArea(ScreenPosition))
	{
		const FVector2D Local = TouchScrollBox->GetCachedGeometry().AbsoluteToLocal(ScreenPosition);
		const float Offset = TouchScrollBox->GetScrollOffset();
		const float Spacing = FMath::Max(1.0f, TouchScrollRowSpacing);
		const float BandHeight = TouchScrollRowHeight > 0.0f ? TouchScrollRowHeight : Spacing;
		const float LocalY = Local.Y + Offset;
		const int32 Row = FMath::FloorToInt(LocalY / Spacing);
		bool bSelected = false;
		if (Row >= 0 && Row < TouchScrollRowCount)
		{
			const FString* Pooled = bVirtualTouchList ? TouchRows.FindKey(Row) : nullptr;
			const FString RowId = bVirtualTouchList
				? (Pooled ? *Pooled : FString()) : TouchScrollRowPrefix + FString::FromInt(Row);
			const UWidget* RowWidget = ElementsById.FindRef(RowId).Get();
			// Confirm the release point against the row band in the list's own
			// coordinates instead of the row widget's cached geometry: inside a
			// clipped scrollbox that cache can be stale or zero-sized on some
			// platforms, and a stale test swallows the tap without a trace.
			const float Top = Row * Spacing;
			const bool bInsideBand = LocalY >= Top && LocalY < Top + BandHeight;
			const bool bInsideWidth = Local.X >= 0.0f &&
				Local.X <= TouchScrollBox->GetCachedGeometry().GetLocalSize().X;
			// Fixed-height rows can have gaps; a tap in a gap selects nothing.
			if (RowWidget && IsActiveButton(RowWidget, true) && bInsideBand && bInsideWidth)
			{
				NotifyButtonClicked(RowId);
				bSelected = true;
			}
		}
		if (ShouldLogTouch())
		{
			FPlatformMisc::LowLevelOutputDebugStringf(
				TEXT("[JsonWidget] tap local=(%.1f,%.1f) offset=%.1f spacing=%.1f band=%.1f row=%d selected=%d"),
				Local.X, Local.Y, Offset, Spacing, BandHeight, Row, bSelected ? 1 : 0);
		}
	}
	bTouchMoved = false;
}

FReply URuntimeJsonWidget::NativeOnTouchStarted(const FGeometry& InGeometry,
	const FPointerEvent& InGestureEvent)
{
	const FVector2D ScreenPosition = InGestureEvent.GetScreenSpacePosition();
	const bool bInArea = IsInTouchScrollArea(ScreenPosition);
	if (!bTouchDragging && !bMouseDragging && bInArea)
	{
		bTouchDragging = true;
		TouchPointerIndex = InGestureEvent.GetPointerIndex();
		BeginTouchScroll(ScreenPosition);
		if (TSharedPtr<SWidget> CachedWidget = GetCachedWidget())
		{
			return FReply::Handled().CaptureMouse(CachedWidget.ToSharedRef());
		}
		return FReply::Handled();
	}

	return Super::NativeOnTouchStarted(InGeometry, InGestureEvent);
}

FReply URuntimeJsonWidget::NativeOnTouchMoved(const FGeometry& InGeometry,
	const FPointerEvent& InGestureEvent)
{
	if (bTouchDragging && InGestureEvent.GetPointerIndex() == TouchPointerIndex)
	{
		UpdateTouchScroll(InGestureEvent.GetScreenSpacePosition());
		return FReply::Handled();
	}

	return Super::NativeOnTouchMoved(InGeometry, InGestureEvent);
}

FReply URuntimeJsonWidget::NativeOnTouchEnded(const FGeometry& InGeometry,
	const FPointerEvent& InGestureEvent)
{
	if (bTouchDragging && InGestureEvent.GetPointerIndex() == TouchPointerIndex)
	{
		bTouchDragging = false;
		TouchPointerIndex = INDEX_NONE;
		EndTouchScroll(InGestureEvent.GetScreenSpacePosition(), true);
		return FReply::Handled().ReleaseMouseCapture();
	}
	// A cancelled touch or a mismatched pointer used to leave the drag
	// latched, which silently ignored every later tap. Release it instead.
	if (bTouchDragging)
	{
		bTouchDragging = false;
		TouchPointerIndex = INDEX_NONE;
		EndTouchScroll(InGestureEvent.GetScreenSpacePosition(), false);
		return FReply::Handled().ReleaseMouseCapture();
	}

	return Super::NativeOnTouchEnded(InGeometry, InGestureEvent);
}

FReply URuntimeJsonWidget::NativeOnMouseButtonDown(const FGeometry& InGeometry,
	const FPointerEvent& InMouseEvent)
{
	const FVector2D ScreenPosition = InMouseEvent.GetScreenSpacePosition();
	if (!bMouseDragging && !bTouchDragging && InMouseEvent.GetEffectingButton() == EKeys::LeftMouseButton &&
		IsInTouchScrollArea(ScreenPosition))
	{
		bMouseDragging = true;
		BeginTouchScroll(ScreenPosition);
		if (TSharedPtr<SWidget> CachedWidget = GetCachedWidget())
		{
			return FReply::Handled().CaptureMouse(CachedWidget.ToSharedRef());
		}
		return FReply::Handled();
	}

	return Super::NativeOnMouseButtonDown(InGeometry, InMouseEvent);
}

FReply URuntimeJsonWidget::NativeOnMouseMove(const FGeometry& InGeometry,
	const FPointerEvent& InMouseEvent)
{
	if (bMouseDragging)
	{
		UpdateTouchScroll(InMouseEvent.GetScreenSpacePosition());
		return FReply::Handled();
	}

	return Super::NativeOnMouseMove(InGeometry, InMouseEvent);
}

FReply URuntimeJsonWidget::NativeOnMouseButtonUp(const FGeometry& InGeometry,
	const FPointerEvent& InMouseEvent)
{
	if (bMouseDragging && InMouseEvent.GetEffectingButton() == EKeys::LeftMouseButton)
	{
		bMouseDragging = false;
		EndTouchScroll(InMouseEvent.GetScreenSpacePosition(), true);
		return FReply::Handled().ReleaseMouseCapture();
	}

	return Super::NativeOnMouseButtonUp(InGeometry, InMouseEvent);
}

void URuntimeJsonWidget::NativeOnMouseCaptureLost(const FCaptureLostEvent& CaptureLostEvent)
{
	bMouseDragging = false;
	bTouchDragging = false;
	bTouchMoved = false;
	TouchPointerIndex = INDEX_NONE;
	Super::NativeOnMouseCaptureLost(CaptureLostEvent);
}

FReply URuntimeJsonWidget::NativeOnMouseWheel(const FGeometry& InGeometry,
	const FPointerEvent& InMouseEvent)
{
	if (TouchScrollBox.IsValid() &&
		IsInTouchScrollArea(InMouseEvent.GetScreenSpacePosition()))
	{
		const float Offset = FMath::Clamp(
			TouchScrollBox->GetScrollOffset() - InMouseEvent.GetWheelDelta() * 48.0f,
			0.0f, FMath::Max(0.0f, TouchScrollBox->GetScrollOffsetOfEnd()));
		TouchScrollBox->SetScrollOffset(Offset);
		return FReply::Handled();
	}

	return Super::NativeOnMouseWheel(InGeometry, InMouseEvent);
}

FReply URuntimeJsonWidget::NativeOnPreviewKeyDown(const FGeometry& InGeometry, const FKeyEvent& InKeyEvent)
{
	if (const FString* Action = KeyActions.Find(InKeyEvent.GetKey().GetFName()))
	{
		if (!InKeyEvent.IsRepeat()) NotifyButtonClicked(*Action);
		return FReply::Handled();
	}
	return Super::NativeOnPreviewKeyDown(InGeometry, InKeyEvent);
}

void URuntimeJsonWidget::NotifyButtonClicked(const FString& ElementId)
{
	QueueClick(ElementId, false);
}

void URuntimeJsonWidget::ClearClicks()
{
	PendingClicks.Reset();
	LastNotifiedId = NAME_None;
	bLastMouseFallback = false;
	LastNotifySeconds = 0.0;
}

void URuntimeJsonWidget::QueueClick(const FString& ElementId, bool bMouseFallback)
{
	if (ElementId.IsEmpty()) return;
	// Rows can be recycled between this event and the managed input poll.
	const FString* Action = ListActions.Find(ElementId);
	if (Action && Action->IsEmpty()) return;
	const FName Id(Action ? **Action : *ElementId);
	// Preserve legacy debounce for single-click layouts. In queued layouts
	// only suppress duplicates between Slate and the PIE mouse fallback.
	const double Now = FPlatformTime::Seconds();
	if (Id == LastNotifiedId && Now - LastNotifySeconds < 0.25 &&
		(ClickQueueSize == 1 || bMouseFallback || bLastMouseFallback))
	{
		if (!bMouseFallback) bLastMouseFallback = false;
		return;
	}
	LastNotifiedId = Id;
	bLastMouseFallback = bMouseFallback;
	LastNotifySeconds = Now;
	if (PendingClicks.Num() >= ClickQueueSize)
	{
		PendingClicks.RemoveAt(0, 1, EAllowShrinking::No);
	}
	PendingClicks.Add(Id);
	if (ShouldLogTouch())
		FPlatformMisc::LowLevelOutputDebugStringf(TEXT("[JsonWidget] click %s"), *ElementId);
}

void URuntimeJsonWidget::NativeTick(const FGeometry& MyGeometry, float InDeltaTime)
{
	Super::NativeTick(MyGeometry, InDeltaTime);
	if (JsonPlayer) TickAnimations(InDeltaTime);

	// Fallback for embedded PIE when Slate does not deliver the button event.
	// Cached Slate geometry already includes layout anchors and DPI scaling.
	APlayerController* PC = GetOwningPlayer();
	if (PC == nullptr || !PC->WasInputKeyJustPressed(EKeys::LeftMouseButton) ||
		!FSlateApplication::IsInitialized() || GetVisibility() == ESlateVisibility::HitTestInvisible)
	{
		return;
	}

	const FVector2D CursorPosition = FSlateApplication::Get().GetCursorPos();
	for (const TPair<FString, TObjectPtr<UWidget>>& Pair : ElementsById)
	{
		const UButton* Button = Cast<UButton>(Pair.Value.Get());
		if (Button && IsActiveButton(Button) &&
			Button->GetCachedGeometry().IsUnderLocation(CursorPosition))
		{
			QueueClick(Pair.Key, true);
			break;
		}
	}
}

bool URuntimeJsonWidget::ConsumeClickedButton(FName& OutElementId)
{
	OutElementId = NAME_None;
	if (PendingClicks.IsEmpty())
	{
		return false;
	}
	OutElementId = PendingClicks[0];
	PendingClicks.RemoveAt(0, 1, EAllowShrinking::No);
	return true;
}

bool URuntimeJsonWidget::BindListRow(const FString& ListId, const FString& RowId, int32 Index, float Top, const FString& Action)
{
	UWidget* Row = ElementsById.FindRef(RowId).Get();
	UCanvasPanelSlot* CanvasSlot = Row ? Cast<UCanvasPanelSlot>(Row->Slot) : nullptr;
	if (!CanvasSlot) return false;
	CanvasSlot->SetPosition(FVector2D(0, Top));
	ListActions.Add(RowId, Action);
	if (TouchScrollBox.IsValid() && ResolveElement(ListId) == TouchScrollBox.Get())
	{
		if (Index < 0) TouchRows.Remove(RowId);
		else TouchRows.Add(RowId, Index);
	}
	return true;
}

bool URuntimeJsonWidget::SetListExtent(const FString& ListId, const FString& EndId, int32 Count, float Height)
{
	// The transparent, non-interactive end marker keeps Slate's desired size
	// independent of which rows are currently mounted.
	if (!ApplyFlowSlot(EndId, FVector2D(0, FMath::Max(0.f, Height - 1.f)), FVector2D(1, 1), 0)) return false;
	if (TouchScrollBox.IsValid() && ResolveElement(ListId) == TouchScrollBox.Get())
	{
		bVirtualTouchList = true;
		TouchScrollRowCount = Count;
	}
	return true;
}

void URuntimeJsonWidget::SetListOffset(const FString& ListId, float Offset)
{
	if (UScrollBox* Box = Cast<UScrollBox>(ResolveElement(ListId))) Box->SetScrollOffset(Offset);
}

float URuntimeJsonWidget::ReadListOffset(const FString& ListId) const
{
	const UScrollBox* Box = Cast<UScrollBox>(ResolveElement(ListId));
	return Box ? Box->GetScrollOffset() : 0.f;
}

FVector2D URuntimeJsonWidget::MeasureLabel(const FString& ElementId, int32 FontSize, float WrapWidth) const
{
	UWidget* Element = ElementsById.FindRef(ElementId).Get();
	if (const UButton* Button = Cast<UButton>(Element)) Element = Button->GetContent();
	const UTextBlock* Label = Cast<UTextBlock>(Element);
	if (!Label || Label->GetText().IsEmpty()) return FVector2D::ZeroVector;

	FSlateFontInfo Font = Label->GetFont();
	Font.Size = LayoutFontSize(Font, FontSize);
	const TSharedRef<STextBlock> Probe = SNew(STextBlock)
		.Text(Label->GetText()).Font(Font).WrapTextAt(WrapWidth);
	Probe->SlatePrepass(1.f);
	return FVector2D(Probe->GetDesiredSize());
}

bool URuntimeJsonWidget::ApplyPalette(const FString& ElementId, FLinearColor Color, FLinearColor Normal,
	FLinearColor Hovered, FLinearColor Pressed, FLinearColor Disabled)
{
	UWidget* Element = ElementsById.FindRef(ElementId).Get();
	if (UButton* Button = Cast<UButton>(Element))
	{
		FButtonStyle ButtonStyle = Button->GetStyle();
		ButtonStyle.Normal.TintColor = FSlateColor(Normal);
		ButtonStyle.Hovered.TintColor = FSlateColor(Hovered);
		ButtonStyle.Pressed.TintColor = FSlateColor(Pressed);
		ButtonStyle.Disabled.TintColor = FSlateColor(Disabled);
		Button->SetStyle(ButtonStyle);
		Element = Button->GetContent();
	}
	if (UTextBlock* Label = Cast<UTextBlock>(Element)) Label->SetColorAndOpacity(FSlateColor(Color));
	else if (UBorder* Panel = Cast<UBorder>(Element)) Panel->SetBrushColor(Color);
	else if (UImage* Image = Cast<UImage>(Element)) Image->SetColorAndOpacity(Color);
	else return false;
	return true;
}

bool URuntimeJsonWidget::ApplyFlowSlot(const FString& ElementId, FVector2D Position, FVector2D Size, int32 FontSize)
{
	UWidget* Element = ElementsById.FindRef(ElementId).Get();
	if (!Element) return false;
	// A preserveAspect image is named on its inner image, not its canvas slot.
	UWidget* Item = Cast<UScaleBox>(Element->GetParent()) ? Element->GetParent() : Element;
	UCanvasPanelSlot* CanvasSlot = Cast<UCanvasPanelSlot>(Item->Slot);
	if (!CanvasSlot) return false;
	CanvasSlot->SetPosition(Position);
	CanvasSlot->SetSize(Size);

	if (FontSize <= 0) return true;
	if (UButton* Button = Cast<UButton>(Element)) Element = Button->GetContent();
	else if (UScrollBox* Scroll = Cast<UScrollBox>(Element)) Element = Scroll->GetChildAt(0);
	// Preserve the font face, outline, localized FText and current scroll offset.
	if (UTextBlock* Label = Cast<UTextBlock>(Element))
	{
		FSlateFontInfo Font = Label->GetFont();
		Font.Size = LayoutFontSize(Font, FontSize);
		Label->SetFont(Font);
	}
	else if (URichTextBlock* Rich = Cast<URichTextBlock>(Element))
	{
		FSlateFontInfo Font = Rich->GetDefaultTextStyle().Font;
		Font.Size = LayoutFontSize(Font, FontSize);
		Rich->SetDefaultFont(Font);
	}
	return true;
}

bool URuntimeJsonWidget::SetElementText(const FString& ElementId, const FString& Text)
{
	return SetElementTextValue(ElementId, FText::FromString(Text));
}

bool URuntimeJsonWidget::SetElementTextValue(const FString& ElementId, const FText& Text)
{
	UWidget* Element = ElementsById.FindRef(ElementId).Get();
	if (UButton* Button = Cast<UButton>(Element))
	{
		Element = Button->GetContent();
	}
	if (URichTextBlock* RichText = Cast<URichTextBlock>(Element))
	{
		RichText->SetText(Text);
		if (UScrollBox* ScrollBox = Cast<UScrollBox>(RichText->GetParent())) ScrollBox->ScrollToStart();
		return true;
	}
	if (UTextBlock* TextBlock = Cast<UTextBlock>(Element))
	{
		TextBlock->SetText(Text);
		if (UScrollBox* ScrollBox = Cast<UScrollBox>(TextBlock->GetParent())) ScrollBox->ScrollToStart();
		return true;
	}
	return false;
}

bool URuntimeJsonWidget::SetElementProgress(const FString& ElementId, float Percent)
{
	if (UProgressBar* Bar = Cast<UProgressBar>(ElementsById.FindRef(ElementId).Get()))
	{
		Bar->SetPercent(FMath::Clamp(Percent, 0.0f, 1.0f));
		return true;
	}
	return false;
}

bool URuntimeJsonWidget::ResetScrollBox(const FString& ElementId)
{
	if (UScrollBox* ScrollBox = Cast<UScrollBox>(ElementsById.FindRef(ElementId).Get()))
	{
		ScrollBox->ScrollToStart();
		return true;
	}
	return false;
}

bool URuntimeJsonWidget::ScrollScrollBoxBy(const FString& ElementId, float DeltaSlateUnits)
{
	if (UScrollBox* ScrollBox = Cast<UScrollBox>(ElementsById.FindRef(ElementId).Get()))
	{
		ScrollBox->SetScrollOffset(FMath::Max(0.0f, ScrollBox->GetScrollOffset() + DeltaSlateUnits));
		return true;
	}
	return false;
}

bool URuntimeJsonWidget::TryGetElementViewportRect(const FString& ElementId,
	FVector2D& Origin, FVector2D& Size) const
{
	Origin = FVector2D::ZeroVector;
	Size = FVector2D::ZeroVector;
	const UWidget* Element = ElementsById.FindRef(ElementId).Get();
	if (Element == nullptr)
	{
		return false;
	}

	const FGeometry& Geometry = Element->GetCachedGeometry();
	FVector2D End, ViewportPosition;
	USlateBlueprintLibrary::LocalToViewport(this, Geometry, FVector2D::ZeroVector, Origin, ViewportPosition);
	USlateBlueprintLibrary::LocalToViewport(this, Geometry, Geometry.GetLocalSize(), End, ViewportPosition);
	Size = End - Origin;
	return Size.X > 0 && Size.Y > 0 && !Size.ContainsNaN() && !Origin.ContainsNaN();
}

bool URuntimeJsonWidget::SetElementRenderTranslation(const FString& ElementId, FVector2D Translation)
{
	if (UWidget* Element = ElementsById.FindRef(ElementId).Get())
	{
		Element->SetRenderTranslation(Translation);
		return true;
	}
	return false;
}

bool URuntimeJsonWidget::SetSwitcherPage(const FString& SwitcherId, const FString& PageId)
{
	UWidgetSwitcher* Switcher = Cast<UWidgetSwitcher>(ElementsById.FindRef(SwitcherId).Get());
	UWidget* Page = ElementsById.FindRef(PageId).Get();
	if (!Switcher || !Page || Page->GetParent() != Switcher)
	{
		return false;
	}
	if (Switcher->GetActiveWidget() != Page)
	{
		Switcher->SetActiveWidget(Page);
		ClearClicks();
	}
	return true;
}

bool URuntimeJsonWidget::SetElementRenderOpacity(const FString& ElementId, float Opacity)
{
	if (UWidget* Element = ElementsById.FindRef(ElementId).Get())
	{
		Element->SetRenderOpacity(FMath::Clamp(Opacity, 0.f, 1.f));
		return true;
	}
	return false;
}

bool URuntimeJsonWidget::SetElementVisible(const FString& ElementId, bool bVisible)
{
	if (UWidget* Element = ElementsById.FindRef(ElementId).Get())
	{
		Element->SetVisibility(bVisible
			? (Element->IsA<UButton>() || Element->IsA<UScrollBox>() ? ESlateVisibility::Visible : ESlateVisibility::SelfHitTestInvisible)
			: ESlateVisibility::Collapsed);
		return true;
	}
	return false;
}

bool URuntimeJsonWidget::SetElementImage(const FString& ElementId, UTexture2D* Texture,
	float U0, float V0, float U1, float V1)
{
	if (UImage* Image = Cast<UImage>(ElementsById.FindRef(ElementId).Get()))
	{
		FSlateBrush Brush;
		if (Texture != nullptr)
		{
			Brush.SetResourceObject(Texture);
			Brush.DrawAs = ESlateBrushDrawType::Image;
			Brush.SetUVRegion(FBox2f(FVector2f(U0, V0), FVector2f(U1, V1)));
			Brush.SetImageSize(FVector2D(Texture->GetSizeX() * (U1 - U0), Texture->GetSizeY() * (V1 - V0)));
		}
		else
		{
			Brush.DrawAs = ESlateBrushDrawType::NoDrawType;
		}
		UE_LOG(LogTemp, Verbose,
			TEXT("[JsonImage] %s tex=%dx%d mips=%d uv=(%.3f,%.3f,%.3f,%.3f) imageSize=(%.0f,%.0f)"),
			*ElementId, Texture ? Texture->GetSizeX() : 0, Texture ? Texture->GetSizeY() : 0,
			Texture ? Texture->GetNumMips() : 0,
			U0, V0, U1, V1, Brush.ImageSize.X, Brush.ImageSize.Y);
		InvalidateMaterialTracks(Image);
		Image->SetBrush(Brush);
		return true;
	}
	return false;
}

bool URuntimeJsonWidget::SetElementButtonImage(const FString& ElementId, int32 State, UTexture2D* Texture,
	float U0, float V0, float U1, float V1)
{
	UButton* Button = Cast<UButton>(ElementsById.FindRef(ElementId).Get());
	if (Button == nullptr)
	{
		return false;
	}

	FSlateBrush Brush;
	if (Texture != nullptr)
	{
		Brush.SetResourceObject(Texture);
		Brush.DrawAs = ESlateBrushDrawType::Image;
		Brush.SetUVRegion(FBox2f(FVector2f(U0, V0), FVector2f(U1, V1)));
		Brush.SetImageSize(FVector2D(Texture->GetSizeX() * (U1 - U0), Texture->GetSizeY() * (V1 - V0)));
	}
	else
	{
		Brush.DrawAs = ESlateBrushDrawType::NoDrawType;
	}

	FButtonStyle Style = Button->GetStyle();
	switch (State)
	{
	case 0: Style.Normal = Brush; break;
	case 1: Style.Hovered = Brush; break;
	case 2: Style.Pressed = Brush; break;
	case 3: Style.Disabled = Brush; break;
	default: return false;
	}

	// The atlas images are already sized; style padding would inset them.
	Style.NormalPadding = FMargin(0.0f);
	Style.PressedPadding = FMargin(0.0f);
	Button->SetStyle(Style);
	return true;
}

UWidget* URuntimeJsonWidget::BuildElement(const TSharedPtr<FJsonObject>& Element, UWidgetTree* Tree)
{
	if (!Element.IsValid() || Tree == nullptr)
	{
		return nullptr;
	}

	const FString Type = GetString(Element, TEXT("type"), TEXT("canvas"));
	const FString Id = GetString(Element, TEXT("id"));

	UWidget* Result = nullptr;

	if (Type.Equals(TEXT("canvas"), ESearchCase::IgnoreCase))
	{
		UCanvasPanel* Canvas = Tree->ConstructWidget<UCanvasPanel>(UCanvasPanel::StaticClass());
		Result = Canvas;

		const TArray<TSharedPtr<FJsonValue>>* Children = nullptr;
		if (Element->TryGetArrayField(TEXT("children"), Children) && Children != nullptr)
		{
			for (const TSharedPtr<FJsonValue>& ChildValue : *Children)
			{
				const TSharedPtr<FJsonObject> ChildObject = ChildValue.IsValid() ? ChildValue->AsObject() : nullptr;
				if (UWidget* Child = BuildElement(ChildObject, Tree))
				{
					ApplyCanvasSlot(Canvas, Child, ChildObject);
				}
			}
		}
	}
	else if (Type.Equals(TEXT("border"), ESearchCase::IgnoreCase))
	{
		UBorder* Border = Tree->ConstructWidget<UBorder>(UBorder::StaticClass());
		FLinearColor Color(0.05f, 0.06f, 0.09f, 0.85f);
		const double CornerRadius = GetNumber(Element, TEXT("cornerRadius"), 0.0);
		if (CornerRadius > 0)
		{
			Border->SetBrush(FSlateRoundedBoxBrush(FLinearColor::White, static_cast<float>(CornerRadius)));
		}
		if (GetColor(Element, TEXT("color"), Color))
		{
			Border->SetBrushColor(Color);
		}
		Border->SetPadding(ParsePadding(Element, TEXT("padding"), FMargin(0.0f)));

		const TSharedPtr<FJsonObject>* ChildField = nullptr;
		if (Element->TryGetObjectField(TEXT("child"), ChildField) && ChildField != nullptr)
		{
			if (UWidget* Child = BuildElement(*ChildField, Tree))
			{
				Border->SetContent(Child);
			}
		}
		Result = Border;
	}
	else if (Type.Equals(TEXT("switcher"), ESearchCase::IgnoreCase))
	{
		UWidgetSwitcher* Switcher = Tree->ConstructWidget<UWidgetSwitcher>(UWidgetSwitcher::StaticClass());
		const TArray<TSharedPtr<FJsonValue>>* Children = nullptr;
		if (Element->TryGetArrayField(TEXT("children"), Children) && Children)
		{
			for (const TSharedPtr<FJsonValue>& ChildValue : *Children)
			{
				if (ChildValue.IsValid() && ChildValue->Type == EJson::Object)
				{
					if (UWidget* Child = BuildElement(ChildValue->AsObject(), Tree))
					{
						Switcher->AddChild(Child);
					}
				}
			}
		}
		Switcher->SetActiveWidgetIndex(0);
		Result = Switcher;
	}
	else if (Type.Equals(TEXT("text"), ESearchCase::IgnoreCase))
	{
		Result = MakeText(Tree, Element, TEXT(""));
	}
	else if (Type.Equals(TEXT("richtext"), ESearchCase::IgnoreCase))
	{
		Result = MakeRichText(Tree, Element, TEXT(""));
	}
	else if (Type.Equals(TEXT("image"), ESearchCase::IgnoreCase))
	{
		UImage* Image = Tree->ConstructWidget<UImage>(UImage::StaticClass());
		FLinearColor ImageColor(1.0f, 1.0f, 1.0f, 1.0f);
		if (GetColor(Element, TEXT("color"), ImageColor))
		{
			Image->SetColorAndOpacity(ImageColor);
		}
		bool bPreserveAspect = false;
		Element->TryGetBoolField(TEXT("preserveAspect"), bPreserveAspect);
		if (bPreserveAspect)
		{
			UScaleBox* ScaleBox = Tree->ConstructWidget<UScaleBox>(UScaleBox::StaticClass());
			ScaleBox->SetStretch(EStretch::ScaleToFit);
			ScaleBox->AddChild(Image);
			if (!Id.IsEmpty()) ElementsById.Add(Id, Image);
			return ScaleBox;
		}
		Result = Image;
	}
	else if (Type.Equals(TEXT("scrollbox"), ESearchCase::IgnoreCase))
	{
		UScrollBox* ScrollBox = Tree->ConstructWidget<UScrollBox>(UScrollBox::StaticClass());
		bool bShowScrollbar = false;
		if (Element->TryGetBoolField(TEXT("scrollbar"), bShowScrollbar) && bShowScrollbar)
		{
			ScrollBox->SetScrollBarVisibility(ESlateVisibility::Visible);
			double Thickness = 10.0;
			Element->TryGetNumberField(TEXT("scrollbarThickness"), Thickness);
			const float Size = static_cast<float>(Thickness);
			ScrollBox->SetScrollbarThickness(FVector2D(Size, Size));
		}
		const TSharedPtr<FJsonObject>* ChildField = nullptr;
		if (Element->TryGetObjectField(TEXT("child"), ChildField) && ChildField)
		{
			if (UWidget* Child = BuildElement(*ChildField, Tree)) ScrollBox->AddChild(Child);
		}
		Result = ScrollBox;
	}
	else if (Type.Equals(TEXT("button"), ESearchCase::IgnoreCase))
	{
		UJsonButton* Button = Tree->ConstructWidget<UJsonButton>(UJsonButton::StaticClass());
		Button->InitJsonButton(this, Id);
		Button->BindClickHandler();

		FLinearColor Normal(0.16f, 0.22f, 0.34f, 1.0f);
		GetColor(Element, TEXT("normalColor"), Normal);
		FLinearColor Hover = Normal * 1.4f;
		GetColor(Element, TEXT("hoverColor"), Hover);
		FLinearColor Pressed = Normal * 0.7f;
		GetColor(Element, TEXT("pressedColor"), Pressed);

		FButtonStyle ButtonStyle = Button->GetStyle();
		const double CornerRadius = GetNumber(Element, TEXT("cornerRadius"), 0.0);
		if (CornerRadius > 0)
		{
			const float Radius = static_cast<float>(CornerRadius);
			ButtonStyle.SetNormal(FSlateRoundedBoxBrush(FLinearColor::White, Radius));
			ButtonStyle.SetHovered(FSlateRoundedBoxBrush(FLinearColor::White, Radius));
			ButtonStyle.SetPressed(FSlateRoundedBoxBrush(FLinearColor::White, Radius));
			ButtonStyle.SetDisabled(FSlateRoundedBoxBrush(FLinearColor::White, Radius));
		}
		ButtonStyle.Normal.TintColor = FSlateColor(Normal);
		ButtonStyle.Hovered.TintColor = FSlateColor(Hover);
		ButtonStyle.Pressed.TintColor = FSlateColor(Pressed);
		Button->SetStyle(ButtonStyle);

		UTextBlock* Label = MakeText(Tree, Element, TEXT("Button"));
		Button->AddChild(Label);

		// Auto-wrapped labels must fill the button, otherwise the Slate
		// button slot centers the text block at its own desired width. That
		// width is stale after SetElementText: a slot that showed the short
		// "empty" text first re-wraps a newly saved title at the old width,
		// adding line breaks that disappear when the menu is rebuilt.
		bool bWrapLabel = false;
		Element->TryGetBoolField(TEXT("wrap"), bWrapLabel);
		if (bWrapLabel)
		{
			if (UButtonSlot* ButtonSlot = Cast<UButtonSlot>(Button->GetContentSlot()))
			{
				ButtonSlot->SetHorizontalAlignment(HAlign_Fill);
				ButtonSlot->SetVerticalAlignment(VAlign_Center);
				ButtonSlot->SetPadding(FMargin(16.0f, 0.0f));
			}
		}

		Result = Button;
	}
	else if (Type.Equals(TEXT("progressbar"), ESearchCase::IgnoreCase))
	{
		UProgressBar* Progress = Tree->ConstructWidget<UProgressBar>(UProgressBar::StaticClass());
		Progress->SetPercent((float)FMath::Clamp(GetNumber(Element, TEXT("percent"), 0.0), 0.0, 1.0));

		FLinearColor Fill(0.2f, 0.8f, 0.4f, 1.0f);
		if (GetColor(Element, TEXT("fillColor"), Fill))
		{
			Progress->SetFillColorAndOpacity(Fill);
		}
		Result = Progress;
	}
	else
	{
		UE_LOG(LogTemp, Warning, TEXT("[RuntimeWidgetLayout] unknown element type '%s'"), *Type);
		return nullptr;
	}

	if (Result != nullptr)
	{
		if (!Id.IsEmpty())
		{
			ElementsById.Add(Id, Result);
		}
		// Buttons must stay hit-testable; canvases pass clicks through to children.
		if (Type.Equals(TEXT("canvas"), ESearchCase::IgnoreCase) || Type.Equals(TEXT("switcher"), ESearchCase::IgnoreCase))
		{
			Result->SetVisibility(ESlateVisibility::SelfHitTestInvisible);
		}
		else if (Type.Equals(TEXT("button"), ESearchCase::IgnoreCase))
		{
			Result->SetVisibility(ESlateVisibility::Visible);
		}
	}

	return Result;
}
