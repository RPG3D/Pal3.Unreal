namespace Pal4.Core.UI
{
    using System;

    public readonly record struct Pal4LoadingTextUpdate(bool PhaseChanged, bool DetailChanged);

    /// <summary>
    /// Engine-neutral PAL4 loading-screen state: eased/indeterminate progress,
    /// percentage rounding and destination/phase text formatting. Views only
    /// bind the values to their widget and animate the mascot.
    /// </summary>
    public sealed class Pal4LoadingState
    {
        public const float IndeterminateSeconds = 2.4f;
        public const float EaseRate = 10f;

        public bool HasProgress { get; private set; }
        public float TargetProgress { get; private set; } = -1f;
        public float DisplayedProgress { get; private set; } = -1f;
        public float MaskFraction { get; private set; }
        public int Percent { get; private set; } = -1;
        public float Elapsed { get; private set; }
        public string Destination { get; private set; } = "";
        public string ShownPhase { get; private set; } = "";
        public string ShownDetail { get; private set; } = "";

        public void ResetForShow()
        {
            HasProgress = false;
            TargetProgress = -1f;
            DisplayedProgress = -1f;
            MaskFraction = 0f;
            Percent = -1;
            Elapsed = 0f;
            UpdateDisplayed();
        }

        public void SetDestination(string? destination) => Destination = destination?.Trim() ?? "";

        public Pal4LoadingTextUpdate SetTask(string? phase, string? detail)
        {
            string phaseText = phase ?? "";
            string detailText = detail ?? "";
            string nextPhase = Destination.Length > 0 ? "前往" + Destination : phaseText;
            string nextDetail = Destination.Length > 0
                ? (detailText.Length > 0 ? phaseText + " · " + detailText : phaseText)
                : detailText;
            bool phaseChanged = !string.Equals(nextPhase, ShownPhase, StringComparison.Ordinal);
            bool detailChanged = !string.Equals(nextDetail, ShownDetail, StringComparison.Ordinal);
            ShownPhase = nextPhase;
            ShownDetail = nextDetail;
            return new Pal4LoadingTextUpdate(phaseChanged, detailChanged);
        }

        public void SetProgress(float progress)
        {
            HasProgress = progress >= 0f;
            TargetProgress = progress;
            if (HasProgress)
            {
                if (DisplayedProgress < 0f) DisplayedProgress = 0f;
            }
            else DisplayedProgress = -1f;
            UpdateDisplayed();
        }

        public void Tick(float deltaTime)
        {
            Elapsed += deltaTime;
            if (HasProgress)
            {
                float alpha = 1f - MathF.Exp(-EaseRate * MathF.Max(0f, deltaTime));
                DisplayedProgress += (TargetProgress - DisplayedProgress) * alpha;
            }
            UpdateDisplayed();
        }

        private void UpdateDisplayed()
        {
            if (HasProgress)
            {
                float fraction = Math.Clamp(DisplayedProgress, 0f, 1f);
                MaskFraction = fraction;
                Percent = (int)MathF.Round(fraction * 100f);
                return;
            }
            float t = Elapsed % IndeterminateSeconds / IndeterminateSeconds;
            MaskFraction = t < 0.5f ? t * 2f : (1f - t) * 2f;
            Percent = -1;
        }
    }
}
