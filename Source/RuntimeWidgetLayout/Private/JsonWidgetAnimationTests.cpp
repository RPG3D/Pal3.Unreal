#include "JsonWidget.h"

#if WITH_DEV_AUTOMATION_TESTS
#include "Components/ProgressBar.h"
#include "Components/Image.h"
#include "Misc/AutomationTest.h"

IMPLEMENT_SIMPLE_AUTOMATION_TEST(FJsonWidgetClickQueueTest, "SharpDemo.Widget.ClickQueue",
	EAutomationTestFlags::EditorContext | EAutomationTestFlags::CommandletContext | EAutomationTestFlags::EngineFilter)

bool FJsonWidgetClickQueueTest::RunTest(const FString&)
{
	URuntimeJsonWidget* View = NewObject<URuntimeJsonWidget>();
	FName Id;
	if (!TestTrue(TEXT("Queue layout"), View->BuildFromJson(TEXT(R"({
		"clickQueueSize":3,
		"root":{"type":"switcher","id":"pages","children":[
			{"type":"canvas","id":"one"},{"type":"canvas","id":"two"}
		]}
	})")))) return false;

	View->NotifyButtonClicked(TEXT("oldest"));
	View->NotifyButtonClicked(TEXT("first"));
	View->NotifyButtonClicked(TEXT("first"));
	View->NotifyButtonClicked(TEXT("last"));
	TestEqual(TEXT("Peek newest"), View->GetLastClickedButton(), FName(TEXT("last")));
	for (const TCHAR* Expected : { TEXT("first"), TEXT("first"), TEXT("last") })
	{
		TestTrue(TEXT("Dequeue"), View->ConsumeClickedButton(Id));
		TestEqual(TEXT("FIFO"), Id, FName(Expected));
	}
	TestFalse(TEXT("Empty"), View->ConsumeClickedButton(Id));
	TestTrue(TEXT("Reset output"), Id.IsNone());
	View->NotifyButtonClicked(TEXT("pending"));
	TestTrue(TEXT("Switch page"), View->SetSwitcherPage(TEXT("pages"), TEXT("two")));
	TestFalse(TEXT("Page discarded stale events"), View->ConsumeClickedButton(Id));
	View->NotifyButtonClicked(TEXT("pending"));
	TestTrue(TEXT("Rebuild legacy layout"), View->BuildFromJson(TEXT(R"({"type":"canvas"})")));
	TestFalse(TEXT("Rebuild cleared queue"), View->ConsumeClickedButton(Id));
	View->NotifyButtonClicked(TEXT("first"));
	View->NotifyButtonClicked(TEXT("last"));
	TestTrue(TEXT("Legacy read"), View->ConsumeClickedButton(Id));
	TestEqual(TEXT("Legacy last click wins"), Id, FName(TEXT("last")));
	TestFalse(TEXT("No backlog"), View->ConsumeClickedButton(Id));
	return true;
}

IMPLEMENT_SIMPLE_AUTOMATION_TEST(FJsonWidgetAnimationTest, "SharpDemo.Widget.JsonAnimation",
	EAutomationTestFlags::EditorContext | EAutomationTestFlags::CommandletContext | EAutomationTestFlags::EngineFilter)

bool FJsonWidgetAnimationTest::RunTest(const FString&)
{
	URuntimeJsonWidget* View = NewObject<URuntimeJsonWidget>();
	if (!TestTrue(TEXT("Parse"), View->BuildFromJson(TEXT(R"({
		"root":{"type":"progressbar","id":"bar"},
		"animations":{
			"enter":{"duration":2,"tracks":[
				{"target":"bar","property":"RenderOpacity","keys":[[0,0],[2,1]]},
				{"target":"bar","property":"RenderTransform.Scale","keys":[[0,[2,2]],[2,[1,1]]]},
				{"target":"bar","property":"RenderTransform.Translation","ease":"OutCubic","keys":[[0,[0,80]],[2,[0,0]]]},
				{"target":"bar","property":"Visibility","keys":[[0,"Hidden"],[1,"SelfHitTestInvisible"]]},
				{"target":"bar","property":"Percent","keys":[[0,0],[2,1]]},
				{"target":"bar","property":"FillColorAndOpacity","keys":[[0,[1,0,0,1]],[2,[0,1,0,1]]]}
			]},
			"cover":{"duration":1,"tracks":[
				{"target":"bar","property":"RenderOpacity","keys":[[0,1],[1,0]]}
			]}
		}
	})")))) return false;

	auto* Bar = CastChecked<UProgressBar>(View->GetRootWidget());
	Bar->SetPercent(0.25f);
	TestTrue(TEXT("play"), View->PlayJsonAnimation(TEXT("enter")));
	TestEqual(TEXT("first discrete key"), Bar->GetVisibility(), ESlateVisibility::Hidden);
	TestTrue(TEXT("pause"), View->PauseJsonAnimation(TEXT("enter")));
	TestTrue(TEXT("paused still active"), View->IsJsonAnimationActive(TEXT("enter")));
	TestFalse(TEXT("paused"), View->IsJsonAnimationPlaying(TEXT("enter")));
	TestTrue(TEXT("seek"), View->SeekJsonAnimation(TEXT("enter"), 1));
	TestEqual(TEXT("enum step"), Bar->GetVisibility(), ESlateVisibility::SelfHitTestInvisible);
	TestEqual(TEXT("percent"), Bar->GetPercent(), 0.5f);
	TestEqual(TEXT("tint"), Bar->GetFillColorAndOpacity(), FLinearColor(0.5, 0.5, 0, 1));
	TestEqual(TEXT("scale"), Bar->GetRenderTransform().Scale, FVector2D(1.5, 1.5));
	TestEqual(TEXT("translation"), Bar->GetRenderTransform().Translation, FVector2D(0, 10));
	TestTrue(TEXT("resume"), View->ResumeJsonAnimation(TEXT("enter")));
	TestTrue(TEXT("transfer opacity"), View->PlayJsonAnimation(TEXT("cover")));
	View->SeekJsonAnimation(TEXT("cover"), 0.2f);
	View->StopJsonAnimation(TEXT("enter"), true);
	TestEqual(TEXT("other owner retained"), Bar->GetRenderOpacity(), 0.8f);
	TestEqual(TEXT("restore"), Bar->GetPercent(), 0.25f);
	TestTrue(TEXT("finish"), View->FinishJsonAnimation(TEXT("cover")));
	TestFalse(TEXT("inactive"), View->IsJsonAnimationPlaying(TEXT("cover")));
	TestEqual(TEXT("final"), Bar->GetRenderOpacity(), 0.f);
	TestTrue(TEXT("preview"), View->SeekJsonAnimation(TEXT("enter"), 0.5f));
	TestFalse(TEXT("preview paused"), View->IsJsonAnimationPlaying(TEXT("enter")));
	View->TickAnimations(0.5f);
	TestEqual(TEXT("paused time holds"), Bar->GetPercent(), 0.25f);
	View->ResumeJsonAnimation(TEXT("enter"));
	View->TickAnimations(3.f);
	TestFalse(TEXT("natural finish"), View->IsJsonAnimationPlaying(TEXT("enter")));
	TestEqual(TEXT("end held"), Bar->GetPercent(), 1.f);
	View->PlayJsonAnimation(TEXT("enter"), true, 2.f);
	View->TickAnimations(2.25f);
	TestEqual(TEXT("loop carries remainder at speed"), Bar->GetPercent(), 0.25f);
	TestTrue(TEXT("rebuild"), View->BuildFromJson(TEXT(R"({"type":"image","id":"other"})")));
	TestFalse(TEXT("old binding discarded"), View->PlayJsonAnimation(TEXT("enter")));
	AddExpectedError(TEXT("Invalid track bad"), EAutomationExpectedErrorFlags::Contains, 1);
	TestFalse(TEXT("reject unordered keys"), View->BuildFromJson(TEXT(R"({
		"root":{"type":"image","id":"a"},
		"animations":{"bad":{"duration":1,"tracks":[
			{"target":"a","property":"RenderOpacity","keys":[[1,1],[0,0]]}
		]}}
	})")));
	return true;
}
#endif
