// JsonColorTagDecorator.cpp — byte-channel colour markup for URichTextBlock.
#include "JsonColorTagDecorator.h"

#include "Components/RichTextBlock.h"
#include "Framework/Text/ITextDecorator.h"
#include "Styling/SlateColor.h"
#include "Styling/SlateTypes.h"

namespace
{
	class FJsonColorTagDecorator final : public FRichTextDecorator
	{
	public:
		explicit FJsonColorTagDecorator(URichTextBlock* InOwner)
			: FRichTextDecorator(InOwner)
		{
		}

		virtual bool Supports(const FTextRunParseResults& RunParseResult, const FString& Text) const override
		{
			return RunParseResult.Name.Equals(TEXT("colour"), ESearchCase::IgnoreCase) ||
				RunParseResult.Name.Equals(TEXT("color"), ESearchCase::IgnoreCase);
		}

	protected:
		virtual void CreateDecoratorText(const FTextRunInfo& RunInfo, FTextBlockStyle& InOutTextStyle,
			FString& InOutString) const override
		{
			// The base decorator leaves the model text empty; append the run
			// content before changing the colour.
			InOutString += RunInfo.Content.ToString();

			uint8 R = 0;
			uint8 G = 0;
			uint8 B = 0;
			uint8 A = 255;
			ReadChannel(RunInfo, TEXT("red"), TEXT("r"), R);
			ReadChannel(RunInfo, TEXT("green"), TEXT("g"), G);
			ReadChannel(RunInfo, TEXT("blue"), TEXT("b"), B);
			ReadChannel(RunInfo, TEXT("alpha"), TEXT("a"), A);

			// Byte colour channels follow sRGB; Slate expects linear colour.
			InOutTextStyle.ColorAndOpacity =
				FSlateColor(FLinearColor::FromSRGBColor(FColor(R, G, B, A)));
		}

	private:
		static void ReadChannel(const FTextRunInfo& RunInfo, const TCHAR* LongName,
			const TCHAR* ShortName, uint8& OutValue)
		{
			for (const TPair<FString, FString>& Pair : RunInfo.MetaData)
			{
				if (Pair.Key.Equals(LongName, ESearchCase::IgnoreCase) ||
					Pair.Key.Equals(ShortName, ESearchCase::IgnoreCase))
				{
					OutValue = static_cast<uint8>(FMath::Clamp(FCString::Atoi(*Pair.Value), 0, 255));
					return;
				}
			}
		}
	};
}

TSharedPtr<ITextDecorator> UJsonColorTagDecorator::CreateDecorator(URichTextBlock* InOwner)
{
	return MakeShared<FJsonColorTagDecorator>(InOwner);
}
