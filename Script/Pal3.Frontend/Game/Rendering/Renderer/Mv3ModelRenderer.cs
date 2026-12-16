// ---------------------------------------------------------------------------------------------
//  Copyright (c) 2021-2025, Jiaqi (0x7c13) Liu. All rights reserved.
//  See LICENSE file in the project root for license information.
// ---------------------------------------------------------------------------------------------

namespace Pal3.Game.Rendering.Renderer
{
    using System;
    using System.Collections;
    using System.Threading;
    using Core.DataReader.Mv3;
    using Core.DataReader.Pol;
    using Core.Primitives;
    using Core.Utilities;
    using Engine.Core.Abstraction;
    using Engine.Core.Implementation;
    using Engine.Extensions;
    using Engine.Renderer;
    using Material;
    using Rendering;
    using global::Pal3.Presentation;
    using Color = Core.Primitives.Color;

    /// <summary>
    /// MV3(.mv3) model renderer
    /// </summary>
    public sealed class Mv3ModelRenderer : GameEntityScript, IDisposable
    {
        public event EventHandler<int> AnimationLoopPointReached;
        public event EventHandler<string> AnimationEventTriggered;

        private const string MV3_ANIMATION_HOLD_EVENT_NAME = "hold";
        private const string MV3_MODEL_DEFAULT_TEXTURE_EXTENSION = ".tga";

        private static readonly bool ProfileMv3 = UnrealSharp.Engine.SystemLibrary.ParseParam(
            UnrealSharp.Engine.SystemLibrary.CommandLine, "ProfileMv3");

        private ITextureResourceProvider _textureProvider;
        private Color _tintColor;

        private Mv3AnimationEvent[] _events;
        private uint _totalGameBoxTicks;
        private Mv3Mesh[] _meshes;
        private int _meshCount;

        // Mv3 mesh data
        private RenderMeshComponent[] _renderMeshComponents;
        private GameBoxMaterial[] _gbMaterials;
        private ITexture2D[] _textures;
        private bool[] _textureHasAlphaChannel;
        private Pal3Surface[] _materials;
        private string[] _animationName;
        private GameEntity[] _meshEntities;

        // Tag node
        private PolFile _tagNodePolFile;
        private Mv3TagNode[] _tagNodesInfo;
        private uint[][] _tagNodeFrameTicks;
        private GameEntity[] _tagNodes;

        // State
        public bool IsInitialized { get; private set; }
        private bool _isActionInHoldState;
        private uint _actionHoldingTick;
        private int _lastCheckedTick = -1; // Track the last checked tick
        private CancellationTokenSource _animationCts;

        protected override void OnEnableGameEntity()
        {
        }

        protected override void OnDisableGameEntity()
        {
            Dispose();
        }

        public void Init(Mv3File mv3File,
            ITextureResourceProvider textureProvider,
            Color? tintColor = default,
            PolFile tagNodePolFile = default,
            ITextureResourceProvider tagNodeTextureProvider = default,
            Color? tagNodeTintColor = default)
        {
            Dispose();

            _textureProvider = textureProvider;
            _tintColor = tintColor ?? Color.White;
            _tagNodePolFile = tagNodePolFile;

            _events = mv3File.AnimationEvents;
            _totalGameBoxTicks = mv3File.TotalGameBoxTicks;
            _meshes = mv3File.Meshes;
            _meshCount = mv3File.Meshes.Length;
            _tagNodesInfo = mv3File.TagNodes;

            // Only allocate memory when needed, reuse memory when possible
            if (_renderMeshComponents == null || _renderMeshComponents.Length != _meshCount)
            {
                _renderMeshComponents = new RenderMeshComponent[_meshCount];
                _gbMaterials = new GameBoxMaterial[_meshCount];
                _textures = new ITexture2D[_meshCount];
                _textureHasAlphaChannel = new bool[_meshCount];
                _materials = new Pal3Surface[_meshCount];
                _animationName = new string[_meshCount];
                _meshEntities = new GameEntity[_meshCount];
            }

            // Same for tag nodes
            if (_tagNodesInfo.Length > 0)
            {
                if (_tagNodeFrameTicks == null || _tagNodeFrameTicks.Length != _tagNodesInfo.Length)
                {
                    _tagNodeFrameTicks = new uint[_tagNodesInfo.Length][];
                }

                if (_tagNodes == null || _tagNodes.Length != _tagNodesInfo.Length)
                {
                    _tagNodes = new GameEntity[_tagNodesInfo.Length];
                }
            }

            for (int i = 0; i < _tagNodesInfo.Length; i++)
            {
                Mv3TagFrame[] tagFrames = _tagNodesInfo[i].TagFrames;
                int tagFramesCount = tagFrames.Length;

                if (_tagNodeFrameTicks[i] == null || _tagNodeFrameTicks[i].Length != tagFramesCount)
                {
                    _tagNodeFrameTicks[i] = new uint[tagFramesCount];
                }

                for (int j = 0; j < tagFramesCount; j++)
                {
                    _tagNodeFrameTicks[i][j] = tagFrames[j].GameBoxTick;
                }
            }

            for (int i = 0; i < _meshCount; i++)
            {
                Mv3Mesh mesh = mv3File.Meshes[i];
                int materialId = mesh.Attributes[0].MaterialId;
                GameBoxMaterial material = mv3File.Materials[materialId];

                InitSubMeshes(i, ref mesh, ref material);
            }

            if (_tagNodePolFile != null)
            {
                for (int i = 0; i < _tagNodesInfo.Length; i++)
                {
                    if (_tagNodesInfo[i].Name.Equals("tag_weapon3", StringComparison.OrdinalIgnoreCase))
                    {
                        _tagNodes[i] = null;
                        continue;
                    }

                    _tagNodes[i] = GameEntityFactory.Create(_tagNodePolFile.NodeDescriptions[0].Name,
                        GameEntity, worldPositionStays: true);

                    PolyModelRenderer tagNodeRenderer = _tagNodes[i].Attach(new PolyModelRenderer());
                    tagNodeRenderer.Render(_tagNodePolFile,
                        tagNodeTextureProvider,
                        isStaticObject: false,
                        tagNodeTintColor);

                    _tagNodes[i].Transform.SetLocalPositionAndRotation(
                        mv3File.TagNodes[i].TagFrames[0].GameBoxPosition
                            .ToEnginePosition(UnrealPrimitivesConvertor.GameBoxMv3UnitToEngineUnit),
                        mv3File.TagNodes[i].TagFrames[0].GameBoxRotation
                            .Mv3QuaternionToEngineQuaternion());
                }
            }

            IsInitialized = true;
        }

        private void InitSubMeshes(int index,
            ref Mv3Mesh mv3Mesh,
            ref GameBoxMaterial material)
        {
            string textureName = material.TextureFileNames[0];

            _gbMaterials[index] = material;
            _textures[index] = _textureProvider.GetModelTexture(textureName, out bool hasAlphaChannel);
            _textureHasAlphaChannel[index]= hasAlphaChannel;
            _animationName[index] = mv3Mesh.Name;

            _meshEntities[index] = GameEntityFactory.Create(mv3Mesh.Name,
                GameEntity, worldPositionStays: false);

            // Attach BlendFlag and GameBoxMaterial to the GameEntity for better debuggability
            StaticMeshRenderer meshRenderer = _meshEntities[index].Attach(new StaticMeshRenderer(_meshEntities[index].Actor));

            var materials = Pal3Surface.Create(
                RendererType.Mv3,
                mainTexture: (textureName, _textures[index]),
                shadowTexture: default, // MV3 models don't have shadow textures
                tintColor: _tintColor,
                blendFlag: _textureHasAlphaChannel[index] ? GameBoxBlendFlag.AlphaBlend : GameBoxBlendFlag.Opaque);

            _materials[index] = materials;

            _renderMeshComponents[index] ??= new RenderMeshComponent();
            _renderMeshComponents[index].MeshDataBuffer ??= new MeshDataBuffer();
            _renderMeshComponents[index].MeshRenderer = meshRenderer;

            _renderMeshComponents[index].MeshDataBuffer
                .AllocateOrResizeBuffers(vertexBufferSize: mv3Mesh.VertexIndices.Length,
                    normalBufferSize: mv3Mesh.GameBoxNormals.Length,
                    uvBufferSize: mv3Mesh.Uvs.Length,
                    triangleBufferSize: mv3Mesh.GameBoxTriangles.Length);

            mv3Mesh.GameBoxTriangles.ToEngineTriangles(
                _renderMeshComponents[index].MeshDataBuffer.TriangleBuffer);

            mv3Mesh.GameBoxNormals.ToEngineNormals(
                _renderMeshComponents[index].MeshDataBuffer.NormalBuffer);

            mv3Mesh.Uvs.ToEngineVector2s(
                _renderMeshComponents[index].MeshDataBuffer.UvBuffer);

            if (meshRenderer.TryRenderMv3(mv3Mesh, _renderMeshComponents[index].MeshDataBuffer, materials))
            {
                _renderMeshComponents[index].Mesh = null;
                return;
            }

            StaticMeshRenderer.SampleMv3Vertices(mv3Mesh, 0, 0, 0,
                _renderMeshComponents[index].MeshDataBuffer.VertexBuffer);

            Mesh renderMesh = meshRenderer.Render(
                vertices: _renderMeshComponents[index].MeshDataBuffer.VertexBuffer,
                triangles: _renderMeshComponents[index].MeshDataBuffer.TriangleBuffer,
                normals: _renderMeshComponents[index].MeshDataBuffer.NormalBuffer,
                mainTextureUvs: (channel: 0, uvs: _renderMeshComponents[index].MeshDataBuffer.UvBuffer),
                secondaryTextureUvs: default, // MV3 models don't have secondary texture
                modelMaterial: _materials[index],
                isDynamic: true);

            renderMesh.RecalculateTangents();

            _renderMeshComponents[index].Mesh = renderMesh;
        }

        public void StartAnimation(int loopCount = -1)
        {
            if (!IsInitialized)
            {
                throw new Exception("Animation model not initialized");
            }

            PauseAnimation();

            _animationCts = new CancellationTokenSource();
            StartCoroutine(PlayAnimationInternalAsync(loopCount, _animationCts.Token));
        }

        public void ChangeTexture(string textureName)
        {
            if (!textureName.Contains(".")) textureName += MV3_MODEL_DEFAULT_TEXTURE_EXTENSION;

            _textures[0] = _textureProvider.GetModelTexture(textureName, out var hasAlphaChannel);
            _textureHasAlphaChannel[0] = hasAlphaChannel;

            // Change the texture for the first sub-mesh only
            _materials[0].ChangeMv3Texture(_textures[0], hasAlphaChannel);
        }

        public void PauseAnimation()
        {
            if (_animationCts is {IsCancellationRequested: false})
            {
                _animationCts.Cancel();
            }
        }

        public Bounds GetRendererBounds()
        {
            if (_renderMeshComponents.Length == 0)
            {
                return new Bounds(Transform.Position, Vector3.One);
            }
            Bounds bounds = _renderMeshComponents[0].MeshRenderer.GetRendererBounds();
            for (int i = 1; i < _renderMeshComponents.Length; i++)
            {
                bounds.Encapsulate(_renderMeshComponents[i].MeshRenderer.GetRendererBounds());
            }
            return bounds;
        }

        public Bounds GetMeshBounds()
        {
            if (_renderMeshComponents.Length == 0)
            {
                return new Bounds(Vector3.Zero, Vector3.One);
            }
            Bounds bounds = _renderMeshComponents[0].MeshRenderer.GetMeshBounds();
            for (int i = 1; i < _renderMeshComponents.Length; i++)
            {
                bounds.Encapsulate(_renderMeshComponents[i].MeshRenderer.GetMeshBounds());
            }
            return bounds;
        }

        public bool IsActionInHoldState()
        {
            return _isActionInHoldState;
        }

        public void ResumeAction()
        {
            StartCoroutine(ResumeActionInternalAsync());
        }

        private IEnumerator ResumeActionInternalAsync()
        {
            if (!_isActionInHoldState) yield break;
            _animationCts = new CancellationTokenSource();
            CancellationToken cancellationToken = _animationCts.Token;
            yield return PlayOneTimeAnimationInternalAsync(_actionHoldingTick,
                _totalGameBoxTicks, cancellationToken);
            _isActionInHoldState = false;
            _actionHoldingTick = 0;

            if (!cancellationToken.IsCancellationRequested)
            {
                AnimationLoopPointReached?.Invoke(this, -2);
            }
        }

        private IEnumerator PlayAnimationInternalAsync(int loopCount,
            CancellationToken cancellationToken)
        {
            const uint startTick = 0;

            switch (loopCount)
            {
                // Infinite loop until cancelled
                case -1:
                {
                    while (!cancellationToken.IsCancellationRequested)
                    {
                        yield return PlayOneTimeAnimationInternalAsync(startTick, _totalGameBoxTicks, cancellationToken);
                        if (!cancellationToken.IsCancellationRequested)
                        {
                            AnimationLoopPointReached?.Invoke(this, loopCount);
                        }
                    }

                    break;
                }
                // Finite loop
                case > 0:
                {
                    while (!cancellationToken.IsCancellationRequested && --loopCount >= 0)
                    {
                        yield return PlayOneTimeAnimationInternalAsync(startTick, _totalGameBoxTicks, cancellationToken);
                        if (!cancellationToken.IsCancellationRequested)
                        {
                            AnimationLoopPointReached?.Invoke(this, loopCount);
                        }
                    }

                    break;
                }
                // Play until action holding point
                case -2:
                {
                    if (TryGetLastHoldingTick(out uint holdingTick))
                    {
                        _actionHoldingTick = holdingTick;
                        yield return PlayOneTimeAnimationInternalAsync(startTick, _actionHoldingTick, cancellationToken);
                        _isActionInHoldState = true;
                    }
                    else
                    {
                        yield return PlayOneTimeAnimationInternalAsync(startTick, _totalGameBoxTicks, cancellationToken);
                    }

                    if (!cancellationToken.IsCancellationRequested)
                    {
                        AnimationLoopPointReached?.Invoke(this, loopCount);
                    }

                    break;
                }
            }
        }

        private bool TryGetLastHoldingTick(out uint holdingTick)
        {
            for (int i = _events.Length - 1; i >= 0; i--)
            {
                Mv3AnimationEvent currentEvent = _events[i];
                if (currentEvent.Name.Equals(MV3_ANIMATION_HOLD_EVENT_NAME, StringComparison.OrdinalIgnoreCase))
                {
                    holdingTick = currentEvent.GameBoxTick;
                    return true;
                }
            }

            holdingTick = 0;
            return false;
        }

        private void CheckForAnimationEvents(uint currentTick)
        {
            foreach (Mv3AnimationEvent animationEvent in _events)
            {
                if (animationEvent.GameBoxTick > _lastCheckedTick && animationEvent.GameBoxTick <= currentTick)
                {
                    AnimationEventTriggered?.Invoke(this, animationEvent.Name);
                    break;
                }
            }

            _lastCheckedTick = (int)currentTick;
        }

        private IEnumerator PlayOneTimeAnimationInternalAsync(uint startTick,
            uint endTick,
            CancellationToken cancellationToken)
        {
            double startTime = GameClock.Seconds;
            _lastCheckedTick = -1;

            CheckForAnimationEvents(startTick); // In case the startTick is an event tick

            while (!cancellationToken.IsCancellationRequested)
            {
                uint tick = ((float)(GameClock.Seconds - startTime)).SecondsToGameBoxTick() + startTick;

                // Trigger animation events
                CheckForAnimationEvents(tick);

                if (tick >= endTick)
                {
                    yield break;
                }

                if (!IsVisibleToCamera())
                {
                    yield return null;
                    continue;
                }

                if (cancellationToken.IsCancellationRequested) yield break;

                if (ProfileMv3)
                {
                    using var scope = UnrealSharp.Profiler.TraceScope("Pal3.Mv3.UpdateMeshPose");
                    UpdateMeshPose(tick, endTick);
                }
                else
                {
                    UpdateMeshPose(tick, endTick);
                }

                // Animates the tag nodes
                if (_tagNodePolFile != null)
                {
                    for (int i = 0; i < _tagNodesInfo.Length; i++)
                    {
                        if (_tagNodes[i] == null) continue;

                        uint[] frameTicks = _tagNodeFrameTicks[i];

                        int currentFrameIndex = CoreUtility.GetFloorIndex(frameTicks, tick);
                        uint currentFrameTick = _tagNodeFrameTicks[i][currentFrameIndex];
                        int nextFrameIndex = currentFrameIndex < frameTicks.Length - 1 ? currentFrameIndex + 1 : 0;
                        uint nextFrameTick = nextFrameIndex == 0 ? endTick : _tagNodeFrameTicks[i][nextFrameIndex];

                        float influence = (float)(tick - currentFrameTick) / (nextFrameTick - currentFrameTick);

                        Vector3 position = Vector3.Lerp(
                            _tagNodesInfo[i].TagFrames[currentFrameIndex].GameBoxPosition.ToEnginePosition(),
                            _tagNodesInfo[i].TagFrames[nextFrameIndex].GameBoxPosition.ToEnginePosition(), influence);
                        Quaternion rotation = Quaternion.Slerp(
                            _tagNodesInfo[i].TagFrames[currentFrameIndex].GameBoxRotation.Mv3QuaternionToEngineQuaternion(),
                            _tagNodesInfo[i].TagFrames[nextFrameIndex].GameBoxRotation.Mv3QuaternionToEngineQuaternion(), influence);

                        _tagNodes[i].Transform.SetLocalPositionAndRotation(position, rotation);
                    }
                }

                yield return null;
            }
        }

        private void UpdateMeshPose(uint tick, uint endTick)
        {
            for (int i = 0; i < _meshCount; i++)
            {
                RenderMeshComponent meshComponent = _renderMeshComponents[i];
                uint[] frameTicks = _meshes[i].FrameTicks;
                int currentFrame = CoreUtility.GetFloorIndex(frameTicks, tick);
                int nextFrame = currentFrame < frameTicks.Length - 1 ? currentFrame + 1 : 0;
                uint currentTick = frameTicks[currentFrame];
                uint nextTick = nextFrame == 0 ? endTick : frameTicks[nextFrame];
                float influence = (float)(tick - currentTick) / (nextTick - currentTick);

                // GPU-backed sections never have a CPU mesh. A released GPU component
                // during scene teardown must not fall through to the CPU upload path.
                if (meshComponent.Mesh == null)
                {
                    meshComponent.MeshRenderer.SetGpuMv3Pose(currentFrame, nextFrame, influence);
                    continue;
                }

                Vector3[] vertices = meshComponent.MeshDataBuffer.VertexBuffer;
                StaticMeshRenderer.SampleMv3Vertices(_meshes[i], currentFrame, nextFrame, influence, vertices);
                meshComponent.Mesh.SetVertices(vertices);
                meshComponent.Mesh.RecalculateBounds();
            }
        }

        public bool IsVisibleToCamera()
        {
            if (!IsInitialized) return false;

            foreach (RenderMeshComponent renderMeshComponent in _renderMeshComponents)
            {
                if (renderMeshComponent.MeshRenderer.IsVisible) return true;
            }

            return false;
        }

        public void Dispose()
        {
            if (!IsInitialized) return;

            IsInitialized = false;

            PauseAnimation();

            if (_renderMeshComponents != null)
            {
                foreach (RenderMeshComponent renderMeshComponent in _renderMeshComponents)
                {
                    renderMeshComponent.Mesh?.Destroy();
                    renderMeshComponent.MeshRenderer.Dispose();
                    renderMeshComponent.MeshRenderer.Destroy();
                }
            }

            if (_meshEntities != null)
            {
                foreach (GameEntity meshEntity in _meshEntities)
                {
                    meshEntity?.Destroy();
                }
            }

            if (_tagNodes != null)
            {
                foreach (GameEntity tagNode in _tagNodes)
                {
                    tagNode?.Destroy(); // tagNode can be null
                }
            }

            _isActionInHoldState = false;
            _actionHoldingTick = 0;
        }
    }
}
