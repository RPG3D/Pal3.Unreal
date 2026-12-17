using Engine.Core.Implementation;
// ---------------------------------------------------------------------------------------------
//  Copyright (c) 2021-2025, Jiaqi (0x7c13) Liu. All rights reserved.
//  See LICENSE file in the project root for license information.
// ---------------------------------------------------------------------------------------------

namespace Engine.Animation
{
    using System;
    using System.Collections;
    using System.Threading;
    using Core.Abstraction;
    using Pal3.Core.Utilities;
    using global::Pal3.Presentation;

    using Quaternion = global::Pal3.Presentation.Quaternion;

    public enum AnimationCurveType
    {
        // OG game only has these two
        Linear = 0,
        Sine   = 1,

        // New ones added by me
        Quadratic    = 2,
        Cubic        = 3,
        Exponential  = 4,
        EaseIn       = 5,
        EaseOut      = 6,
    }

    /// <summary>
    /// Provides helper functions to do Transform animations etc.
    /// </summary>
    public static class CoreAnimation
    {
        // Progress -> (0,1)
        private static float GetInterpolationRatio(float progress, AnimationCurveType curveType) =>
            Pal3.Runtime.Pal3Animation.Curve(progress, (int)curveType);

        private static float Clamp01(float value)
        {
            if ((double) value < 0.0) return 0.0f;
            return (double) value > 1.0 ? 1f : value;
        }

        private static float Lerp(float a, float b, float t) => a + (b - a) * Clamp01(t);

        public static IEnumerator EnumerateValueAsync(float from,
            float to,
            float duration,
            AnimationCurveType curveType,
            Action<float> onValueChanged,
            CancellationToken cancellationToken = default)
        {
            if (MathF.Abs(duration) < float.Epsilon)
            {
                onValueChanged?.Invoke(to);
                yield break;
            }

            float timePast = 0f;
            while (timePast < duration && !cancellationToken.IsCancellationRequested)
            {
                float newValue = Lerp(from, to, GetInterpolationRatio(timePast / duration, curveType));
                onValueChanged?.Invoke(newValue);
                timePast += GameClock.DeltaTime;
                yield return null;
            }

            if (!cancellationToken.IsCancellationRequested)
            {
                onValueChanged?.Invoke(to);
            }
            yield return null;
        }

        public static IEnumerator MoveAsync(this UETransform target,
            Vector3 toPosition,
            float duration,
            AnimationCurveType curveType = AnimationCurveType.Linear,
            CancellationToken cancellationToken = default)
        {
            Vector3 oldPosition = target.Position;

            float timePast = 0f;
            while (timePast < duration && !target.IsNativeObjectDisposed && !cancellationToken.IsCancellationRequested)
            {
                target.Position = oldPosition + (toPosition - oldPosition) *
                    GetInterpolationRatio(timePast / duration, curveType);
                timePast += GameClock.DeltaTime;
                yield return null;
            }

            if (!target.IsNativeObjectDisposed && !cancellationToken.IsCancellationRequested) target.Position = toPosition;
            yield return null;
        }

        public static IEnumerator RotateAsync(this UETransform target,
            Quaternion toRotation,
            float duration,
            AnimationCurveType curveType,
            CancellationToken cancellationToken = default)
        {
            Quaternion startRotation = target.Rotation;

            float timePast = 0f;
            while (timePast < duration && !target.IsNativeObjectDisposed && !cancellationToken.IsCancellationRequested)
            {
                Quaternion rotation = Quaternion.Slerp(startRotation, toRotation,
                    GetInterpolationRatio(timePast / duration, curveType));

                target.Rotation = rotation;

                timePast += GameClock.DeltaTime;
                yield return null;
            }

            if (!target.IsNativeObjectDisposed && !cancellationToken.IsCancellationRequested) target.Rotation = toRotation;
            yield return null;
        }
    }
}