// ---------------------------------------------------------------------------------------------
//  Copyright (c) 2021-2025, Jiaqi (0x7c13) Liu. All rights reserved.
//  See LICENSE file in the project root for license information.
// ---------------------------------------------------------------------------------------------

namespace Pal3.Game.Rendering.Renderer
{
    using System;
    using System.Collections;
    using System.Collections.Generic;
    using System.Threading;
    using Core.DataReader.Cvd;
    using global::Pal.Rendering;
    using global::Pal3.Rendering;
    using Engine.Core.Abstraction;
    using Engine.Core.Implementation;
    using Engine.Logging;
    using Engine.Renderer;
    using Material;
    using global::Pal3.Presentation;
    using Color = Core.Primitives.Color;

    /// <summary>
    /// CVD(.cvd) model renderer
    /// </summary>
    public sealed class CvdModelRenderer : GameEntityScript, IDisposable
    {
        private readonly Dictionary<string, ITexture2D> _textureCache = new ();
        private readonly List<RenderMeshComponent> _renderers = new();
        private Pal3CvdBindings<RenderMeshComponent?>? _animation;

        private Color _tintColor;

        private float _currentAnimationTime;
        private float _animationDuration;
        private CancellationTokenSource _animationCts = new ();


        protected override void OnEnableGameEntity()
        {
        }

        protected override void OnDisableGameEntity()
        {
            Dispose();
        }

        public void Init(CvdFile cvdFile,
            ITextureResourceProvider textureProvider,
            Color? tintColor = default,
            float initTime = 0f)
        {
            _animationDuration = cvdFile.AnimationDuration;
            _tintColor = tintColor ?? Color.White;
            _currentAnimationTime = initTime;

            var root = GameEntityFactory.Create("Cvd Mesh", GameEntity, worldPositionStays: false);
            _animation = new Pal3CvdBindings<RenderMeshComponent?>(cvdFile, section =>
            {
                if (!_textureCache.TryGetValue(section.Texture, out var texture))
                {
                    texture = textureProvider.GetModelTexture(section.Texture, out _);
                    if (texture == null) return null;
                    _textureCache.Add(section.Texture, texture);
                }

                var entity = GameEntityFactory.Create(section.Name, root, worldPositionStays: false);
                var material = Pal3Surface.Create(RendererType.Cvd, (section.Texture, texture), default,
                    _tintColor, section.Blend);
                material.SetPropColors(section.Material);
                var renderer = entity.Attach(new StaticMeshRenderer(entity.Actor));
                var mesh = section.Mesh;
                var indices = mesh.View.CopyIndices(true);
                // The procedural bridge expects the original GameBox array in reverse order.
                Array.Reverse(indices);
                int count = mesh.Positions.Length;
                var buffer = new MeshDataBuffer(count, count, count, 0) { TriangleBuffer = indices };
                CopyChannels(buffer, mesh, MeshChannels.All);
                var output = renderer.Render(buffer.VertexBuffer, indices, buffer.NormalBuffer,
                    (0, buffer.UvBuffer), default, material, isDynamic: true);
                output.RecalculateTangents();
                output.RecalculateBounds();
                var component = new RenderMeshComponent
                {
                    Mesh = output, MeshRenderer = renderer, MeshDataBuffer = buffer
                };
                _renderers.Add(component);
                return component;
            }, ApplyChange, initTime);
        }

        public float GetCurrentAnimationTime()
        {
            return _currentAnimationTime;
        }

        public void SetCurrentTime(float time)
        {
            UpdateMesh(time);
        }

        public float GetDefaultAnimationDuration(float timeScale = 1f)
        {
            if (timeScale == 0f) return 0f;
            return _animationDuration / MathF.Abs(timeScale);
        }

        public Bounds GetRendererBounds() => BoundsFor(world: true);
        public Bounds GetMeshBounds() => BoundsFor(world: false);

        private Bounds BoundsFor(bool world)
        {
            Bounds bounds = new(world ? Transform.Position : Vector3.Zero, Vector3.One);
            for (int i = 0; i < _renderers.Count; i++)
            {
                var renderer = _renderers[i].MeshRenderer;
                var part = world ? renderer.GetRendererBounds() : renderer.GetMeshBounds();
                if (i == 0) bounds = part;
                else bounds.Encapsulate(part);
            }
            return bounds;
        }

        private static void CopyChannels(MeshDataBuffer target, DynamicMesh source, MeshChannels channels)
        {
            if ((channels & MeshChannels.Position) != 0)
                CopyVectors(source.Positions, target.VertexBuffer);
            if ((channels & MeshChannels.Normal) != 0)
                CopyVectors(source.Normals, target.NormalBuffer);
            if ((channels & MeshChannels.Uv) != 0)
                for (int i = 0; i < source.Uv.Length; i++)
                    target.UvBuffer[i] = new Vector2(source.Uv[i].X, source.Uv[i].Y);
        }

        private static void CopyVectors(System.Numerics.Vector3[] source, Vector3[] target)
        {
            for (int i = 0; i < source.Length; i++)
                target[i] = new Vector3(-source[i].X, source[i].Y, source[i].Z);
        }

        private static void ApplyChange(RenderMeshComponent? component, InstanceChange change)
        {
            if (component == null || change.Geometry == null) return;
            CopyChannels(component.MeshDataBuffer, change.Geometry, change.Channels);
            // SetVertices notifies the existing procedural bridge. UE sends
            // its complete section together, including the updated normals and UVs.
            component.Mesh.SetVertices(component.MeshDataBuffer.VertexBuffer);
            if ((change.Channels & MeshChannels.Position) != 0) component.Mesh.RecalculateBounds();
        }

        private void UpdateMesh(float time)
        {
            _animation?.Seek(time);
            _currentAnimationTime = _animation?.Time ?? 0;
        }

        public IEnumerator PlayOneTimeAnimationAsync(bool startFromBeginning, float timeScale = 1f)
        {
            yield return PlayAnimationAsync(timeScale, 1, 1f, startFromBeginning);
        }

        public void StartOneTimeAnimation(bool startFromBeginning, float timeScale = 1f, Action? onFinished = null)
        {
            StartCoroutine(PlayAnimationAsync(timeScale, 1, 1f, startFromBeginning, onFinished));
        }

        public void LoopAnimation(float timeScale = 1f)
        {
            StartCoroutine(PlayAnimationAsync(timeScale, -1, 1f, true));
        }

        /// <summary>
        /// Play CVD animation.
        /// </summary>
        /// <param name="timeScale">1f: default scale of time, -1f: reverse animation with default speed</param>
        /// <param name="loopCount">Loop count, -1 means loop forever</param>
        /// <param name="durationPercentage">1f: full length of the animation, .5f: half of the animation</param>
        /// <param name="startFromBeginning">Start the animation from beginning instead of current time</param>
        /// <param name="onFinished">On animation finished playing</param>
        public IEnumerator PlayAnimationAsync(float timeScale,
            int loopCount,
            float durationPercentage,
            bool startFromBeginning,
            Action? onFinished = null)
        {
            if (timeScale == 0f ||
                durationPercentage is <= 0f or > 1f ||
                _animationDuration < float.Epsilon ||
                _renderers.Count == 0)
            {
                EngineLogger.LogError("Invalid parameters for playing CVD animation");
                yield break;
            }

            StopCurrentAnimation();

            if (!_animationCts.IsCancellationRequested) _animationCts.Cancel();

            _animationCts = new CancellationTokenSource();

            yield return PlayAnimationInternalAsync(timeScale,
                _animationDuration * durationPercentage,
                loopCount,
                startFromBeginning,
                onFinished,
                _animationCts.Token);
        }

        private IEnumerator PlayAnimationInternalAsync(float timeScale,
            float duration,
            int loopCount,
            bool startFromBeginning,
            Action? onFinished,
            CancellationToken cancellationToken)
        {
            if (loopCount == -1)
            {
                while (!cancellationToken.IsCancellationRequested)
                {
                    yield return PlayOneTimeAnimationInternalAsync(timeScale, duration, startFromBeginning, cancellationToken);
                    startFromBeginning = true;
                }
            }
            else if (loopCount > 0)
            {
                while (!cancellationToken.IsCancellationRequested && --loopCount >= 0)
                {
                    yield return PlayOneTimeAnimationInternalAsync(timeScale, duration, startFromBeginning, cancellationToken);
                    startFromBeginning = true;
                }
            }

            onFinished?.Invoke();
        }

        private IEnumerator PlayOneTimeAnimationInternalAsync(float timeScale,
            float duration,
            bool startFromBeginning,
            CancellationToken cancellationToken)
        {
            double startTime = GameClock.Seconds;
            float start = startFromBeginning ? (timeScale > 0 ? 0 : duration) : _currentAnimationTime;
            while (!cancellationToken.IsCancellationRequested)
            {
                float sample = start + (float)(GameClock.Seconds - startTime) * timeScale;
                UpdateMesh(Math.Clamp(sample, 0, duration));
                if (timeScale > 0 ? sample >= duration : sample <= 0) yield break;
                yield return null;
            }
        }

        public void StopCurrentAnimation()
        {
            if (!_animationCts.IsCancellationRequested)
            {
                _animationCts.Cancel();
            }
        }

        public void Dispose()
        {
            StopCurrentAnimation();

            _animation?.Dispose();
            _animation = null;
            _renderers.Clear();
            _textureCache.Clear();
            foreach (StaticMeshRenderer meshRenderer in GameEntity.GetComponentsInChildren<StaticMeshRenderer>())
            {
                meshRenderer.Dispose();
                meshRenderer.Destroy();
            }
        }
    }
}