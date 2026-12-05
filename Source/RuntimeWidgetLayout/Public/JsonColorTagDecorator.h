// JsonColorTagDecorator.h — runtime <colour ...> decorator for URichTextBlock.
#pragma once

#include "CoreMinimal.h"
#include "Components/RichTextBlockDecorator.h"
#include "JsonColorTagDecorator.generated.h"

/**
 * Applies a per-run colour from markup such as
 * <colour red="255" green="187" blue="0" alpha="255">.
 *
 * URichTextBlock::SetDecorators instantiates concrete decorator classes at
 * runtime, so JSON layouts can register this without any asset or data table.
 */
UCLASS()
class RUNTIMEWIDGETLAYOUT_API UJsonColorTagDecorator : public URichTextBlockDecorator
{
	GENERATED_BODY()

public:
	virtual TSharedPtr<ITextDecorator> CreateDecorator(URichTextBlock* InOwner) override;
};
