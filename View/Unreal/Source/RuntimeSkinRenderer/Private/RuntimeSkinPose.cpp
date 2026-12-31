#include "RuntimeSkinComponent.h"
#include "RuntimeSkinStream.h"

#include "GlobalShader.h"
#include "RenderGraphUtils.h"
#include "RHIUtilities.h"
#include "ShaderParameterStruct.h"

class FRuntimeSkinPoseCS final : public FGlobalShader
{
	DECLARE_GLOBAL_SHADER(FRuntimeSkinPoseCS);
	SHADER_USE_PARAMETER_STRUCT(FRuntimeSkinPoseCS, FGlobalShader);

	BEGIN_SHADER_PARAMETER_STRUCT(FParameters, )
		SHADER_PARAMETER_SRV(StructuredBuffer<float4>, Animation)
		SHADER_PARAMETER_UAV(RWStructuredBuffer<float4>, SkinMatrices)
		SHADER_PARAMETER(uint32, NumFrames)
		SHADER_PARAMETER(uint32, NumBones)
		SHADER_PARAMETER(uint32, ClipId)
		SHADER_PARAMETER(float, ClipTime)
		SHADER_PARAMETER(uint32, PreviousClip)
		SHADER_PARAMETER(float, PreviousTime)
		SHADER_PARAMETER(float, Blend)
	END_SHADER_PARAMETER_STRUCT()

	static bool ShouldCompilePermutation(const FGlobalShaderPermutationParameters& Parameters)
	{
		return !IsOpenGLPlatform(Parameters.Platform) &&
			IsFeatureLevelSupported(Parameters.Platform, ERHIFeatureLevel::ES3_1);
	}
};

IMPLEMENT_GLOBAL_SHADER(FRuntimeSkinPoseCS, "/RuntimeSkinRenderer/RuntimeSkinPose.usf", "EvaluatePose", SF_Compute);

void DispatchRuntimeSkinPose(FRHIComputeCommandList& RHICmdList, ERHIFeatureLevel::Type FeatureLevel,
	FRHIShaderResourceView* Animation, const FRWBufferStructured& Matrices,
	uint32 FrameCount, uint32 BoneCount, const FRuntimeSkinPose& Pose)
{
	TShaderMapRef<FRuntimeSkinPoseCS> Shader(GetGlobalShaderMap(FeatureLevel));
	FRuntimeSkinPoseCS::FParameters Parameters;
	Parameters.Animation = Animation;
	Parameters.SkinMatrices = Matrices.UAV;
	Parameters.NumFrames = FrameCount;
	Parameters.NumBones = BoneCount;
	Parameters.ClipId = Pose.Clip;
	Parameters.ClipTime = Pose.Time;
	Parameters.PreviousClip = Pose.PreviousClip;
	Parameters.PreviousTime = Pose.PreviousTime;
	Parameters.Blend = Pose.Blend;

	RHICmdList.Transition(FRHITransitionInfo(Matrices.Buffer, ERHIAccess::SRVGraphics, ERHIAccess::UAVCompute));
	FComputeShaderUtils::Dispatch(RHICmdList, Shader, Parameters, FIntVector(1, 1, 1));
	RHICmdList.Transition(FRHITransitionInfo(Matrices.Buffer, ERHIAccess::UAVCompute, ERHIAccess::SRVGraphics));
}
