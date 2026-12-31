#include "RuntimeBinkOverlayComponent.h"
#include "BinkMediaPlayer.h"
#include "HAL/FileManager.h"
#include "Misc/FileHelper.h"
#include "Misc/Paths.h"

bool URuntimeBinkOverlayComponent::OpenOverlay(const TArray<uint8>& Bytes)
{
	CloseOverlay();
	if (Bytes.Num() < 44 || Bytes.Num() > 32 * 1024 * 1024 || FMemory::Memcmp(Bytes.GetData(), "KB2", 3) != 0)
		return false;

	// The UE player accepts a filename. Preload the small clip so its source
	// can be removed immediately, even if the owner stops during a seek.
	const FString Dir = FPaths::ConvertRelativePathToFull(FPaths::ProjectSavedDir() / TEXT("BinkOverlays"));
	IFileManager& Files = IFileManager::Get();
	if (!Files.MakeDirectory(*Dir, true)) return false;
	const FString File = FPaths::CreateTempFilename(*Dir, TEXT("Overlay"), TEXT(".bk2"));
	Player = NewObject<UBinkMediaPlayer>(this);
	Player->BinkDrawStyle = BMASM_Bink_DS_OverlayFillScreenWithAspectRatio;
	Player->BinkSoundTrack = BMASM_Bink_Sound_None;
	Player->BinkBufferMode = BMASM_Bink_PreloadAll;
	Player->Looping = false;
	Player->StartImmediately = false;
	const bool bOpened = FFileHelper::SaveArrayToFile(Bytes, *File) && Player->OpenUrl(File);
	Files.Delete(*File);
	FBinkMediaPlayerInfo Info{};
	if (bOpened) Player->GetInfo(Info);
	if (!Info.NeedAlpha || !Info.FrameRate || !Info.FrameRateDiv || !Info.Frames)
	{
		CloseOverlay();
		return false;
	}
	return true;
}

int32 URuntimeBinkOverlayComponent::SyncOverlay(double Seconds, bool bPlaying)
{
	if (!Player || !FMath::IsFinite(Seconds)) return 0;
	FBinkMediaPlayerInfo Info{};
	Player->GetInfo(Info);
	if (Info.ReadError || !Info.Frames || !Info.FrameRateDiv)
	{
		CloseOverlay();
		return 0;
	}
	const int32 Frame = 1 + static_cast<int32>(FMath::Clamp(Seconds * Info.FrameRate / Info.FrameRateDiv + 1.e-6, 0., double(Info.Frames-1)));
	if (Info.PlaybackState == 2) return int32(Info.TextureDrawFrame); // Seek in progress.
	const int32 Delta = Frame - int32(Info.TextureDrawFrame);
	const bool bRewind = Frame < LastRequestedFrame;
	LastRequestedFrame = Frame;
	// Some overlays have only one keyframe. Seeking backwards even one
	// frame can restart decoding from zero. Hold if the decoder runs ahead.
	const bool bHold = !bPlaying || (Delta < -2 && !bRewind);
	if (Player->IsPaused() != bHold) Player->Pause(bHold);
	if (bRewind || Delta > (bPlaying ? 2 : 0))
		Player->GotoFrame(Frame, 12);
	return int32(Info.TextureDrawFrame);
}

void URuntimeBinkOverlayComponent::CloseOverlay()
{
	if (Player) Player->Stop();
	Player = nullptr;
	LastRequestedFrame = 0;
}

void URuntimeBinkOverlayComponent::EndPlay(const EEndPlayReason::Type Reason)
{
	CloseOverlay();
	Super::EndPlay(Reason);
}
