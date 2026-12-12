#pragma once

#include "CoreMinimal.h"
#include "PropertyPathHelpers.h"
#include "Slate/WidgetTransform.h"
#include "Styling/SlateColor.h"
#include "UObject/WeakFieldPtr.h"

class UWidget;
class UMaterialInstanceDynamic;

namespace JsonAnim
{
// One value container for scalar, pair and RGBA keys. Discrete types are
// always stepped. Object references never keep a widget or its old MID alive.
enum class EKind : uint8
{
	Opacity, Translation, Scale, Angle, Shear, Pivot, Visibility, TextColor,
	Scalar, Pair, Color, Boolean, Enum, MaterialScalar, MaterialVector
};

struct FBinding
{
	TWeakObjectPtr<UWidget> Widget;
	FName Property;
	EKind Kind = EKind::Opacity;
	FName Parameter;
	TWeakObjectPtr<UMaterialInstanceDynamic> Material;
	TWeakFieldPtr<FProperty> Resolved;
	TWeakObjectPtr<UEnum> Enum;
	FLinearColor Initial = FLinearColor::Black;
	FSlateColor InitialTextColor;

	bool Bind(UWidget* Target, const FString& Name, bool bVector);
	bool Capture();
	void Apply(const FLinearColor& Value, TMap<UWidget*, FWidgetTransform>& Transforms, bool bRestore);
	bool IsMaterial() const { return !Parameter.IsNone(); }
	bool IsDiscrete() const { return Kind == EKind::Boolean || Kind == EKind::Enum || Kind == EKind::Visibility; }
	int32 Width() const;
};
}
