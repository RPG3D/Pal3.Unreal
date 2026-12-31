#include "JsonWidgetPropertyBinding.h"

#include "Components/Border.h"
#include "Components/Image.h"
#include "Components/TextBlock.h"
#include "Materials/MaterialInstanceDynamic.h"

namespace JsonAnim
{
int32 FBinding::Width() const
{
	switch (Kind)
	{
	case EKind::Translation: case EKind::Scale: case EKind::Shear: case EKind::Pivot: case EKind::Pair:
		return 2;
	case EKind::Color: case EKind::TextColor: case EKind::MaterialVector:
		return 4;
	default:
		return 1;
	}
}

bool FBinding::Bind(UWidget* Target, const FString& Name, bool bVector)
{
	Widget = Target;
	Property = FName(*Name);
	if (Property == TEXT("RenderOpacity")) Kind = EKind::Opacity;
	else if (Property == TEXT("RenderTransform.Translation")) Kind = EKind::Translation;
	else if (Property == TEXT("RenderTransform.Scale")) Kind = EKind::Scale;
	else if (Property == TEXT("RenderTransform.Angle")) Kind = EKind::Angle;
	else if (Property == TEXT("RenderTransform.Shear")) Kind = EKind::Shear;
	else if (Property == TEXT("RenderTransformPivot")) Kind = EKind::Pivot;
	else if (Property == TEXT("Visibility"))
	{
		Kind = EKind::Visibility;
		Enum = StaticEnum<ESlateVisibility>();
	}
	else if (Target->IsA<UTextBlock>() && Property == TEXT("ColorAndOpacity"))
	{
		Kind = EKind::TextColor;
	}
	else if (Name.StartsWith(TEXT("Material.")))
	{
		Parameter = FName(*Name.Mid(9));
		Kind = bVector ? EKind::MaterialVector : EKind::MaterialScalar;
		return !Parameter.IsNone() && (Target->IsA<UImage>() || Target->IsA<UBorder>());
	}
	else
	{
		// Resolve only writable value properties on the widget itself. No
		// function names, raw memory writes, object traversal or array indices.
		if (Name.Contains(TEXT(".")) || Name.Contains(TEXT("["))) return false;
		const FCachedPropertyPath Path(Name);
		if (Path.GetNumSegments() != 1) return false;
		FProperty* Field = CastField<FProperty>(Path.GetLastSegment().Resolve(Target->GetClass()).ToField());
		if (!Field || Field->ArrayDim != 1 || !Field->HasSetter() || !Field->HasGetter() ||
			!Field->HasAnyPropertyFlags(CPF_BlueprintVisible) || Field->HasAnyPropertyFlags(CPF_BlueprintReadOnly))
			return false;
		if (Field->IsA<FFloatProperty>()) Kind = EKind::Scalar;
		else if (Field->IsA<FBoolProperty>()) Kind = EKind::Boolean;
		else if (FStructProperty* Struct = CastField<FStructProperty>(Field))
		{
			if (Struct->Struct == TBaseStructure<FVector2D>::Get()) Kind = EKind::Pair;
			else if (Struct->Struct == TBaseStructure<FLinearColor>::Get()) Kind = EKind::Color;
			else return false;
		}
		else if (FEnumProperty* Choice = CastField<FEnumProperty>(Field))
		{
			if (!Choice->GetUnderlyingProperty()->IsA<FByteProperty>()) return false;
			Enum = Choice->GetEnum();
			Kind = EKind::Enum;
		}
		else return false;
		Resolved = Field;
	}
	return true;
}

static FLinearColor Pair(FVector2D V)
{
	return FLinearColor(V.X, V.Y, 0, 0);
}

bool FBinding::Capture()
{
	UWidget* W = Widget.Get();
	if (!W) return false;
	FProperty* Field = Resolved.Get();
	if (!Field && Kind >= EKind::Scalar && Kind <= EKind::Enum) return false;
	const FWidgetTransform& Transform = W->GetRenderTransform();
	switch (Kind)
	{
	case EKind::Translation: Initial = Pair(Transform.Translation); break;
	case EKind::Scale: Initial = Pair(Transform.Scale); break;
	case EKind::Angle: Initial.R = Transform.Angle; break;
	case EKind::Shear: Initial = Pair(Transform.Shear); break;
	case EKind::Pivot: Initial = Pair(W->GetRenderTransformPivot()); break;
	case EKind::Opacity: Initial.R = W->GetRenderOpacity(); break;
	case EKind::Visibility: Initial.R = static_cast<uint8>(W->GetVisibility()); break;
	case EKind::TextColor:
	{
		InitialTextColor = CastChecked<UTextBlock>(W)->GetColorAndOpacity();
		Initial = InitialTextColor.GetSpecifiedColor();
		break;
	}
	case EKind::MaterialScalar:
	case EKind::MaterialVector:
	{
		UImage* Image = Cast<UImage>(W);
		UMaterialInstanceDynamic* MID = Image ? Image->GetDynamicMaterial() : CastChecked<UBorder>(W)->GetDynamicMaterial();
		Material = MID;
		if (!MID) return false;
		return Kind == EKind::MaterialScalar
			? MID->GetScalarParameterValue(Parameter, Initial.R)
			: MID->GetVectorParameterValue(Parameter, Initial);
	}
	case EKind::Scalar: Field->CallGetter(W, &Initial.R); break;
	case EKind::Color: Field->CallGetter(W, &Initial); break;
	case EKind::Pair:
	{
		FVector2D V;
		Field->CallGetter(W, &V);
		Initial = Pair(V);
		break;
	}
	case EKind::Boolean:
	{
		bool V;
		Field->CallGetter(W, &V);
		Initial.R = V ? 1.f : 0.f;
		break;
	}
	case EKind::Enum:
	{
		uint8 V;
		Field->CallGetter(W, &V);
		Initial.R = V;
		break;
	}
	}
	return true;
}

void FBinding::Apply(const FLinearColor& V, TMap<UWidget*, FWidgetTransform>& Transforms, bool bRestore)
{
	UWidget* W = Widget.Get();
	if (!W) return;
	FProperty* Field = Resolved.Get();
	if (!Field && Kind >= EKind::Scalar && Kind <= EKind::Enum) return;
	auto Transform = [&]() -> FWidgetTransform&
	{
		if (FWidgetTransform* Existing = Transforms.Find(W)) return *Existing;
		return Transforms.Add(W, W->GetRenderTransform());
	};
	switch (Kind)
	{
	case EKind::Translation: Transform().Translation = FVector2D(V.R, V.G); break;
	case EKind::Scale: Transform().Scale = FVector2D(V.R, V.G); break;
	case EKind::Angle: Transform().Angle = V.R; break;
	case EKind::Shear: Transform().Shear = FVector2D(V.R, V.G); break;
	case EKind::Pivot: W->SetRenderTransformPivot(FVector2D(V.R, V.G)); break;
	case EKind::Opacity: W->SetRenderOpacity(FMath::Clamp(V.R, 0.f, 1.f)); break;
	case EKind::Visibility: W->SetVisibility(static_cast<ESlateVisibility>(static_cast<uint8>(V.R))); break;
	case EKind::TextColor:
		CastChecked<UTextBlock>(W)->SetColorAndOpacity(bRestore ? InitialTextColor : FSlateColor(V));
		break;
	case EKind::MaterialScalar:
		if (auto* MID = Material.Get()) MID->SetScalarParameterValue(Parameter, V.R);
		break;
	case EKind::MaterialVector:
		if (auto* MID = Material.Get()) MID->SetVectorParameterValue(Parameter, V);
		break;
	case EKind::Scalar: Field->CallSetter(W, &V.R); break;
	case EKind::Color: Field->CallSetter(W, &V); break;
	case EKind::Pair:
	{
		const FVector2D Value(V.R, V.G);
		Field->CallSetter(W, &Value);
		break;
	}
	case EKind::Boolean:
	{
		const bool Value = V.R != 0;
		Field->CallSetter(W, &Value);
		break;
	}
	case EKind::Enum:
	{
		const uint8 Value = static_cast<uint8>(V.R);
		Field->CallSetter(W, &Value);
		break;
	}
	}
}
}
