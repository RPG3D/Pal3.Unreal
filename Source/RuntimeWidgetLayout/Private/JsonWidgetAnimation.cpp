#include "JsonWidget.h"
#include "Algo/BinarySearch.h"
#include "JsonWidgetPropertyBinding.h"
#include "Components/Border.h"
#include "Components/Image.h"
#include "Dom/JsonObject.h"
#include "Materials/MaterialInterface.h"

namespace JsonAnim
{
using FValues = TArray<TSharedPtr<FJsonValue>>;

static bool Number(const TSharedPtr<FJsonValue>& Value, float& Out)
{
	return Value.IsValid() && Value->Type == EJson::Number && Value->TryGetNumber(Out) && FMath::IsFinite(Out);
}

static bool ReadValue(const FBinding& Binding, const TSharedPtr<FJsonValue>& Value, FLinearColor& Out)
{
	if (Binding.Kind == EKind::Boolean)
	{
		if (Value->Type != EJson::Boolean) return false;
		Out.R = Value->AsBool() ? 1.f : 0.f;
		return true;
	}
	if (UEnum* Enum = Binding.Enum.Get())
	{
		if (Value->Type != EJson::String) return false;
		const int64 N = Enum->GetValueByNameString(Value->AsString());
		if (N < 0 || N > 255 || Enum->GetNameStringByValue(N).EndsWith(TEXT("_MAX"))) return false;
		Out.R = static_cast<float>(N);
		return true;
	}
	const int32 Width = Binding.Width();
	if (Width == 1) return Number(Value, Out.R);
	const FValues* Components = nullptr;
	if (!Value->TryGetArray(Components) || Components->Num() != Width) return false;
	for (int32 I = 0; I < Width; ++I)
		if (!Number((*Components)[I], Out.Component(I))) return false;
	return true;
}

enum class EEase : uint8 { Linear, Step, InCubic, OutCubic, InOutCubic, InOutSine };

struct FKey
{
	float Time = 0;
	FLinearColor Value = FLinearColor::Black;
};

struct FTrack
{
	FBinding Binding;
	TArray<FKey> Keys;
	EEase Ease = EEase::Linear;
	bool bOwned = false;

	bool Parse(UWidget* Target, const FString& Property, const FJsonObject& Object, float Duration)
	{
		const FValues* Entries = nullptr;
		if (!Object.TryGetArrayField(TEXT("keys"), Entries) || Entries->IsEmpty()) return false;
		FString Mode;
		Object.TryGetStringField(TEXT("ease"), Mode);
		if (Mode == TEXT("Step")) Ease = EEase::Step;
		else if (Mode == TEXT("InCubic")) Ease = EEase::InCubic;
		else if (Mode == TEXT("OutCubic")) Ease = EEase::OutCubic;
		else if (Mode == TEXT("InOutCubic")) Ease = EEase::InOutCubic;
		else if (Mode == TEXT("InOutSine")) Ease = EEase::InOutSine;
		else if (!Mode.IsEmpty() && Mode != TEXT("Linear")) return false;

		for (const auto& Entry : *Entries)
		{
			const FValues* Parts = nullptr;
			FKey Key;
			if (!Entry->TryGetArray(Parts) || Parts->Num() != 2 || !Number((*Parts)[0], Key.Time) ||
				Key.Time < 0 || Key.Time > Duration || (!Keys.IsEmpty() && Key.Time <= Keys.Last().Time))
				return false;
			if (Keys.IsEmpty() && !Binding.Bind(Target, Property, (*Parts)[1]->Type == EJson::Array)) return false;
			if (!ReadValue(Binding, (*Parts)[1], Key.Value)) return false;
			Keys.Add(Key);
		}
		if (Binding.IsDiscrete()) Ease = EEase::Step;
		return true;
	}

	FLinearColor Sample(float T) const
	{
		if (T <= Keys[0].Time) return Keys[0].Value;
		if (T >= Keys.Last().Time) return Keys.Last().Value;
		const int32 Right = Algo::UpperBoundBy(Keys, T, &FKey::Time);
		const FKey& A = Keys[Right - 1];
		const FKey& B = Keys[Right];
		float V = (T - A.Time) / (B.Time - A.Time);
		switch (Ease)
		{
		case EEase::Step: return A.Value;
		case EEase::InCubic: V = V * V * V; break;
		case EEase::OutCubic: V = 1 - FMath::Cube(1 - V); break;
		case EEase::InOutCubic: V = FMath::InterpEaseInOut(0.f, 1.f, V, 3.f); break;
		case EEase::InOutSine: V = 0.5f - 0.5f * FMath::Cos(PI * V); break;
		default: break;
		}
		return FMath::Lerp(A.Value, B.Value, V);
	}
};

struct FClip
{
	TArray<FTrack> Tracks;
	float Duration = 0;
	double Time = 0;
	float Speed = 1;
	bool bDefaultLoop = false;
	bool bLoop = false;
	bool bActive = false;
	bool bPaused = false;

	bool Owns(const FBinding& Binding) const
	{
		return Tracks.ContainsByPredicate([&](const FTrack& Track)
		{
			return Track.Binding.Widget == Binding.Widget && Track.Binding.Property == Binding.Property;
		});
	}
};
}

class FJsonWidgetAnimationPlayer
{
	using FClip = JsonAnim::FClip;
	using FTrack = JsonAnim::FTrack;
	using FBinding = JsonAnim::FBinding;
	TMap<UWidget*, FWidgetTransform> Transforms;
public:
	TMap<FName, FClip> Clips;
	int32 Active = 0;

	void Cancel(FClip& Clip)
	{
		if (Clip.bActive) --Active;
		Clip.bActive = false;
	}

	template<class Predicate>
	void Release(Predicate ShouldRelease)
	{
		if (!Active) return;
		for (auto& Item : Clips)
		{
			FClip& Clip = Item.Value;
			if (!Clip.bActive) continue;
			bool bAny = false;
			for (FTrack& Track : Clip.Tracks)
			{
				if (Track.bOwned && ShouldRelease(Clip, Track.Binding)) Track.bOwned = false;
				bAny |= Track.bOwned;
			}
			if (!bAny) Cancel(Clip);
		}
	}

	void Flush()
	{
		for (auto& Pair : Transforms) Pair.Key->SetRenderTransform(Pair.Value);
		Transforms.Reset();
	}

	void Apply(FClip& Clip, bool bRestore = false)
	{
		for (FTrack& Track : Clip.Tracks)
			if (Track.bOwned)
				Track.Binding.Apply(bRestore ? Track.Binding.Initial : Track.Sample(static_cast<float>(Clip.Time)), Transforms, bRestore);
	}

	bool Start(FClip& Clip, float Time, float Speed, bool bLoop, bool bPaused)
	{
		// Validate late-bound materials before taking any other clip's channels.
		for (FTrack& Track : Clip.Tracks)
		{
			if (Clip.bActive && Track.bOwned) continue;
			if (!Track.Binding.Capture())
			{
				UE_LOG(LogTemp, Warning, TEXT("[JsonAnim] Unable to bind %s on %s"),
					*Track.Binding.Property.ToString(), *GetNameSafe(Track.Binding.Widget.Get()));
				return false;
			}
		}
		Release([&](FClip& Other, const FBinding& B) { return &Clip != &Other && Clip.Owns(B); });
		for (FTrack& Track : Clip.Tracks) Track.bOwned = true;
		if (!Clip.bActive) ++Active;
		Clip.bActive = true;
		Clip.bPaused = bPaused;
		Clip.bLoop = bLoop || Clip.bDefaultLoop;
		Clip.Speed = Speed;
		Clip.Time = Time;
		Apply(Clip);
		Flush();
		return true;
	}

	void Tick(float Dt, URuntimeJsonWidget& Owner)
	{
		if (!Active || Dt <= 0 || !FMath::IsFinite(Dt)) return;
		TArray<FName, TInlineAllocator<4>> Finished;
		for (auto& Item : Clips)
		{
			FClip& Clip = Item.Value;
			if (!Clip.bActive || Clip.bPaused) continue;
			Clip.Time += static_cast<double>(Dt) * Clip.Speed;
			if (Clip.Time >= Clip.Duration)
			{
				if (Clip.bLoop) Clip.Time = FMath::Fmod(Clip.Time, static_cast<double>(Clip.Duration));
				else
				{
					Clip.Time = Clip.Duration;
					Cancel(Clip);
					Finished.Add(Item.Key);
				}
			}
			Apply(Clip);
		}
		Flush();
		// Completion handlers may rebuild the tree, remove it or start another clip.
		for (FName Name : Finished) Owner.OnJsonAnimationFinished.Broadcast(Name);
	}
};

bool URuntimeJsonWidget::BuildAnimations(const TSharedPtr<FJsonObject>& Document)
{
	using namespace JsonAnim;
	if (!Document->HasField(TEXT("animations"))) return true;
	const TSharedPtr<FJsonObject>* Definitions = nullptr;
	if (!Document->TryGetObjectField(TEXT("animations"), Definitions)) return false;
	auto Player = MakeShared<FJsonWidgetAnimationPlayer>();
	for (const auto& Pair : (*Definitions)->Values)
	{
		FName Name(*Pair.Key);
		const TSharedPtr<FJsonObject>* Object = nullptr;
		const FValues* Tracks = nullptr;
		FClip Clip;
		if (Name.IsNone() || Player->Clips.Contains(Name) || !Pair.Value->TryGetObject(Object) ||
			!Number((*Object)->TryGetField(TEXT("duration")), Clip.Duration) || Clip.Duration <= 0 ||
			!(*Object)->TryGetArrayField(TEXT("tracks"), Tracks) || Tracks->IsEmpty())
		{
			UE_LOG(LogTemp, Warning, TEXT("[JsonAnim] Invalid animation '%s'"), *Pair.Key);
			return false;
		}
		(*Object)->TryGetBoolField(TEXT("loop"), Clip.bDefaultLoop);
		for (const auto& Value : *Tracks)
		{
			const TSharedPtr<FJsonObject>* TrackJson = nullptr;
			FString Id, Property;
			FTrack Track;
			if (!Value->TryGetObject(TrackJson) ||
				!(*TrackJson)->TryGetStringField(TEXT("target"), Id) ||
				!(*TrackJson)->TryGetStringField(TEXT("property"), Property) ||
				!ElementsById.Contains(Id) ||
				!Track.Parse(ElementsById[Id], Property, **TrackJson, Clip.Duration) || Clip.Owns(Track.Binding))
			{
				UE_LOG(LogTemp, Warning, TEXT("[JsonAnim] Invalid track %s[%d] '%s.%s'"),
					*Pair.Key, Clip.Tracks.Num(), *Id, *Property);
				return false;
			}
			Clip.Tracks.Add(MoveTemp(Track));
		}
		Player->Clips.Add(Name, MoveTemp(Clip));
	}
	JsonPlayer = MoveTemp(Player);
	return true;
}

void URuntimeJsonWidget::TickAnimations(float Delta)
{
	// Keep playback storage alive through reentrant completion callbacks.
	const auto Player = JsonPlayer;
	Player->Tick(Delta, *this);
}

void URuntimeJsonWidget::NativeDestruct()
{
	ClearClicks();
	if (JsonPlayer)
		for (auto& Item : JsonPlayer->Clips) JsonPlayer->Cancel(Item.Value);
	Super::NativeDestruct();
}

bool URuntimeJsonWidget::PlayJsonAnimation(FName Name, bool bLoop, float PlaybackSpeed)
{
	auto* Clip = JsonPlayer ? JsonPlayer->Clips.Find(Name) : nullptr;
	return Clip && FMath::IsFinite(PlaybackSpeed) && PlaybackSpeed > 0 &&
		JsonPlayer->Start(*Clip, 0, PlaybackSpeed, bLoop, false);
}

bool URuntimeJsonWidget::PauseJsonAnimation(FName Name)
{
	auto* Clip = JsonPlayer ? JsonPlayer->Clips.Find(Name) : nullptr;
	if (!Clip || !Clip->bActive) return false;
	Clip->bPaused = true;
	return true;
}

bool URuntimeJsonWidget::ResumeJsonAnimation(FName Name)
{
	auto* Clip = JsonPlayer ? JsonPlayer->Clips.Find(Name) : nullptr;
	if (!Clip || !Clip->bActive) return false;
	Clip->bPaused = false;
	return true;
}

bool URuntimeJsonWidget::IsJsonAnimationPlaying(FName Name) const
{
	const auto* Clip = JsonPlayer ? JsonPlayer->Clips.Find(Name) : nullptr;
	return Clip && Clip->bActive && !Clip->bPaused;
}

bool URuntimeJsonWidget::IsJsonAnimationActive(FName Name) const
{
	const auto* Clip = JsonPlayer ? JsonPlayer->Clips.Find(Name) : nullptr;
	return Clip && Clip->bActive;
}

bool URuntimeJsonWidget::SeekJsonAnimation(FName Name, float Seconds)
{
	auto* Clip = JsonPlayer ? JsonPlayer->Clips.Find(Name) : nullptr;
	if (!Clip || !FMath::IsFinite(Seconds)) return false;
	const float Time = FMath::Clamp(Seconds, 0.f, Clip->Duration);
	if (!Clip->bActive) return JsonPlayer->Start(*Clip, Time, 1, false, true);
	Clip->Time = Time;
	JsonPlayer->Apply(*Clip);
	JsonPlayer->Flush();
	return true;
}

bool URuntimeJsonWidget::StopJsonAnimation(FName Name, bool bRestoreState)
{
	auto* Clip = JsonPlayer ? JsonPlayer->Clips.Find(Name) : nullptr;
	if (!Clip || !Clip->bActive) return false;
	if (bRestoreState)
	{
		JsonPlayer->Apply(*Clip, true);
		JsonPlayer->Flush();
	}
	JsonPlayer->Cancel(*Clip);
	return true;
}

bool URuntimeJsonWidget::FinishJsonAnimation(FName Name)
{
	auto* Clip = JsonPlayer ? JsonPlayer->Clips.Find(Name) : nullptr;
	if (!Clip || !Clip->bActive) return false;
	SeekJsonAnimation(Name, Clip->Duration);
	JsonPlayer->Cancel(*Clip);
	OnJsonAnimationFinished.Broadcast(Name);
	return true;
}

void URuntimeJsonWidget::InvalidateMaterialTracks(UWidget* Element)
{
	if (JsonPlayer)
		JsonPlayer->Release([Element](JsonAnim::FClip&, const JsonAnim::FBinding& B)
		{
			return B.IsMaterial() && B.Widget.Get() == Element;
		});
}

bool URuntimeJsonWidget::SetElementMaterial(const FString& Id, UMaterialInterface* Material)
{
	UWidget* Target = ElementsById.FindRef(Id).Get();
	if (!Material || !Target) return false;
	InvalidateMaterialTracks(Target);
	if (UImage* Image = Cast<UImage>(Target)) Image->SetBrushFromMaterial(Material);
	else if (UBorder* Border = Cast<UBorder>(Target)) Border->SetBrushFromMaterial(Material);
	else return false;
	return true;
}
