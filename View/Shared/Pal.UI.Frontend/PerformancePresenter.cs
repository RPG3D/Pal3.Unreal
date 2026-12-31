using PalUiFramework;

namespace Pal.UI.Frontend;

/// <summary>All hosts refresh only the metric rows present in the current profile mode.</summary>
public static class PerformancePresenter
{
    public static void Refresh(UiDocument view, PerformanceProfile profile)
    {
        view.SetText(PerformanceHudLayout.FpsId, profile.FpsText);
        view.SetText(PerformanceHudLayout.FrameId, profile.FrameText);
        view.SetText(PerformanceHudLayout.PeakId, profile.PeakText);
        view.SetText(PerformanceHudLayout.ProcessId, profile.ProcessMaxText);
        view.SetText(PerformanceHudLayout.PhysicsId, profile.PhysicsMaxText);
        view.SetText(PerformanceHudLayout.RenderCpuId, profile.RenderCpuText);
        view.SetText(PerformanceHudLayout.GpuId, profile.GpuText);
        if (!profile.Details) return;
        view.SetText(PerformanceHudLayout.DrawCallsId, profile.DrawCallsText);
        view.SetText(PerformanceHudLayout.PrimitivesId, profile.PrimitivesText);
        view.SetText(PerformanceHudLayout.VramId, profile.VramText);
        view.SetText(PerformanceHudLayout.RamId, profile.RamText);
        view.SetText(PerformanceHudLayout.RamPeakId, profile.RamPeakText);
        view.SetText(PerformanceHudLayout.ManagedId, profile.ManagedText);
        view.SetText(PerformanceHudLayout.ViewportId, profile.ViewportText);
        if (!profile.HasStory) return;
        view.SetText(PerformanceHudLayout.StoryDirectorId, profile.StoryDirectorText);
        view.SetText(PerformanceHudLayout.StoryActorsId, profile.StoryActorsText);
        view.SetText(PerformanceHudLayout.StoryCameraId, profile.StoryCameraText);
        view.SetText(PerformanceHudLayout.StoryWorldId, profile.StoryWorldText);
        view.SetText(PerformanceHudLayout.StoryHudId, profile.StoryHudText);
    }
}
