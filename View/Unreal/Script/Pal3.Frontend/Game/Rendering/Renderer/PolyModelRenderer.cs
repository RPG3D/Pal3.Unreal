// ---------------------------------------------------------------------------------------------
//  Copyright (c) 2021-2025, Jiaqi (0x7c13) Liu. All rights reserved.
//  See LICENSE file in the project root for license information.
// ---------------------------------------------------------------------------------------------

namespace Pal3.Game.Rendering.Renderer
{
    using System;
    using System.Collections;
    using System.Collections.Generic;
    using System.Linq;
    using System.Threading;
    using global::Pal3.Rendering;
    using Core.DataReader.Pol;
    using Core.Primitives;
    using Engine.Core.Abstraction;
    using Engine.Core.Implementation;
    using Engine.Coroutine;
    using Engine.Extensions;
    using Engine.Logging;
    using Engine.Renderer;
    using Data;
    using Material;
    using global::Pal3.Presentation;
    using Color = Core.Primitives.Color;

    /// <summary>
    /// Poly(.pol) model renderer
    /// </summary>
    public sealed class PolyModelRenderer : GameEntityScript, IDisposable
    {
        private const string ANIMATED_WATER_TEXTURE_DEFAULT_NAME_PREFIX = "w00";
        private const string ANIMATED_WATER_TEXTURE_DEFAULT_NAME = "w0001";
        private const string ANIMATED_WATER_TEXTURE_DEFAULT_EXTENSION = ".dds";
        private const int ANIMATED_WATER_ANIMATION_FRAMES = 30;
        private const float ANIMATED_WATER_ANIMATION_FPS = 20f;

        private ITextureResourceProvider _textureProvider;
        private Dictionary<string, ITexture2D> _textureCache = new ();
        private readonly Dictionary<string, PolLightmapAtlas.Tile> _lightmaps = new();

        private bool _isStaticObject;
        private Color _tintColor;
        private bool _isWaterSurfaceOpaque;
        private CancellationTokenSource _animationCts;


        protected override void OnDisableGameEntity()
        {
            Dispose();
        }

        public void Render(PolFile polFile,
            ITextureResourceProvider textureProvider,
            bool isStaticObject,
            Color? tintColor = default,
            bool isWaterSurfaceOpaque = default)
        {
            foreach (var _ in RenderBatches(polFile, textureProvider,
                         isStaticObject, tintColor, isWaterSurfaceOpaque)) { }
        }

        internal IEnumerable<(bool IsTexture, float Fraction)> RenderBatches(PolFile polFile,
            ITextureResourceProvider textureProvider,
            bool isStaticObject,
            Color? tintColor = default,
            bool isWaterSurfaceOpaque = default)
        {
            _textureProvider = textureProvider;
            _isStaticObject = isStaticObject;
            _tintColor = tintColor ?? Color.White;
            _isWaterSurfaceOpaque = isWaterSurfaceOpaque;
            _textureCache = new();
            _lightmaps.Clear();
            foreach (float fraction in LoadTextures(polFile, textureProvider))
            {
                yield return (true, fraction);
            }

            _animationCts = new CancellationTokenSource();

            int sections = polFile.Meshes.Sum(mesh => mesh.Textures.Length);
            int rendered = 0;
            for (int i = 0; i < polFile.Meshes.Length; i++)
            {
                foreach (var _ in RenderMeshInternal(
                    polFile.NodeDescriptions[i],
                    polFile.Meshes[i], i,
                    _animationCts.Token))
                {
                    yield return (false, (float)++rendered / sections);
                }
            }
        }

        public Bounds GetRendererBounds()
        {
            StaticMeshRenderer[] renderers = GameEntity.GetComponentsInChildren<StaticMeshRenderer>();
            if (renderers.Length == 0)
            {
                return new Bounds(Transform.Position, Vector3.One);
            }
            Bounds bounds = renderers[0].GetRendererBounds();
            for (int i = 1; i < renderers.Length; i++)
            {
                bounds.Encapsulate(renderers[i].GetRendererBounds());
            }
            return bounds;
        }

        public Bounds GetMeshBounds()
        {
            StaticMeshRenderer[] renderers = GameEntity.GetComponentsInChildren<StaticMeshRenderer>();
            if (renderers.Length == 0)
            {
                return new Bounds(Vector3.Zero, Vector3.One);
            }
            Bounds bounds = renderers[0].GetMeshBounds();
            for (int i = 1; i < renderers.Length; i++)
            {
                bounds.Encapsulate(renderers[i].GetMeshBounds());
            }
            return bounds;
        }

        private IEnumerable<float> LoadTextures(PolFile polFile,
            ITextureResourceProvider textureProvider)
        {
            string[] names = polFile.Meshes.SelectMany(mesh => mesh.Textures)
                .SelectMany(texture => texture.Material.TextureFileNames)
                .Where(name => !string.IsNullOrEmpty(name)).Distinct().ToArray();
            // Atlas bindings are local to this POL. Other models and the UI must
            // still resolve the original standalone texture using its regular UVs.
            const int minAtlasTiles = 16;
            var candidates = names.Length >= minAtlasTiles ? PolLightmapAtlas.Candidates(polFile) : null;
            PolLightmapAtlas? page = null;
            int pages = 0;
            List<string> retry = new();

            void Upload(PolLightmapAtlas atlas)
            {
                var texture = Pal3Texture.TryUploadModelDds(atlas.Dds, out _);
                if (texture == null)
                {
                    foreach (var tile in atlas.Tiles) retry.Add(tile.Name);
                    return;
                }
                pages++;
                foreach (var tile in atlas.Tiles)
                {
                    _textureCache[tile.Name] = texture;
                    _lightmaps.Add(tile.Name, tile);
                }
            }

            for (int i = 0; i < names.Length; i++)
            {
                string name = names[i];
                bool packed = false;
                if (candidates is { Count: >= minAtlasTiles } && candidates.Contains(name) &&
                    textureProvider is TextureProvider provider && provider.ReadLightmapDds(name) is { } dds)
                {
                    page ??= new PolLightmapAtlas();
                    var result = page.Add(name, dds);
                    if (result == PolLightmapAtlas.Result.Full)
                    {
                        Upload(page);
                        page = new PolLightmapAtlas();
                        result = page.Add(name, dds);
                    }
                    packed = result == PolLightmapAtlas.Result.Added;
                }
                if (!packed) _textureCache[name] = textureProvider.GetModelTexture(name, out _);
                yield return (i + 1f) / names.Length;
            }
            if (page is { Tiles.Count: > 0 }) Upload(page);
            foreach (string name in retry)
            {
                _textureCache[name] = textureProvider.GetModelTexture(name, out _);
                yield return 1f;
            }
            if (page != null)
                EngineLogger.Log($"POL lightmaps: {_lightmaps.Count}/{candidates!.Count} packed into {pages} pages, {retry.Count} retries");
        }

        private IEnumerable<int> RenderMeshInternal(PolGeometryNode meshNode,
            PolMesh mesh, int meshIndex,
            CancellationToken cancellationToken)
        {
            ITexture2D Texture(string name) =>
                !string.IsNullOrEmpty(name) && _textureCache.TryGetValue(name, out var texture)
                    ? texture : new Pal3Texture(1, 1, [255, 255, 255, 255]);

            for (int i = 0; i < mesh.Textures.Length; i++)
            {
                var section = new Pal3PolSection(mesh, meshIndex, i, _textureCache.ContainsKey);
                if (!section.Valid || mesh.Textures[i].Material.TextureFileNames.Length == 0)
                {
                    EngineLogger.LogWarning($"Skipped invalid POL section {section.Name}");
                    continue;
                }

                GameEntity meshEntity = GameEntityFactory.Create(meshNode.Name, GameEntity, worldPositionStays: false);
                meshEntity.IsStatic = _isStaticObject;

                // Attach BlendFlag and GameBoxMaterial to the GameEntity for better debuggability
                StaticMeshRenderer meshRenderer = meshEntity.Attach(new StaticMeshRenderer(meshEntity.Actor));
                var main = (name: section.Diffuse, texture: Texture(section.Diffuse));
                var shadow = section.HasSecondaryUv
                    ? (name: section.Lightmap, texture: Texture(section.Lightmap)) : default;
                bool water = main.name.StartsWith(ANIMATED_WATER_TEXTURE_DEFAULT_NAME, StringComparison.OrdinalIgnoreCase);
                var materials = water
                    ? Pal3Surface.Water(main.texture, shadow.texture, _isWaterSurfaceOpaque || section.Blend == GameBoxBlendFlag.Opaque)
                    : Pal3Surface.Create(RendererType.Pol, main, shadow, _tintColor, section.Blend);
                if (water) StartWaterSurfaceAnimation(materials, main.texture, cancellationToken);

                var positions = new Vector3[section.VertexCount];
                var uv = new Vector2[section.VertexCount];
                var baked = new Vector2[section.VertexCount];
                for (int v = 0; v < positions.Length; v++)
                {
                    var vertex = section.Vertex(v, default, false);
                    // The procedural component API uses the game's metre space.
                    positions[v] = new Vector3(-vertex.Position.X, vertex.Position.Y, vertex.Position.Z);
                    uv[v] = new Vector2(vertex.Uv.X, vertex.Uv.Y);
                    baked[v] = section.HasSecondaryUv ? new Vector2(vertex.LightmapUv.X, vertex.LightmapUv.Y) : uv[v];
                }
                if (section.HasSecondaryUv && _lightmaps.TryGetValue(section.Lightmap, out var tile))
                    for (int v = 0; v < baked.Length; v++) baked[v] = tile.Offset + baked[v] * tile.Scale;

                _ = meshRenderer.Render(
                    vertices: positions,
                    triangles: mesh.Textures[i].GameBoxTriangles.ToEngineTriangles(),
                    normals: mesh.VertexInfo.GameBoxNormals.ToEngineNormals(),
                    mainTextureUvs: (channel: 0, uvs: uv),
                    secondaryTextureUvs: (channel: 1, uvs: baked),
                    modelMaterial: materials, isDynamic: false);

                yield return i;
            }
        }

        private IEnumerator AnimateWaterTextureAsync(Pal3Surface material,
            ITexture2D defaultTexture,
            CancellationToken cancellationToken)
        {
            List<ITexture2D> waterTextures = new() { defaultTexture };

            for (int i = 2; i <= ANIMATED_WATER_ANIMATION_FRAMES; i++)
            {
                ITexture2D texture = _textureProvider.GetModelTexture(
                    ANIMATED_WATER_TEXTURE_DEFAULT_NAME_PREFIX +
                    $"{i:00}" +
                    ANIMATED_WATER_TEXTURE_DEFAULT_EXTENSION, out _);
                waterTextures.Add(texture);
            }

            object waterAnimationDelay = CoroutineYieldInstruction.WaitForSeconds(1 / ANIMATED_WATER_ANIMATION_FPS);

            while (!cancellationToken.IsCancellationRequested)
            {
                for (int i = 0; i < ANIMATED_WATER_ANIMATION_FRAMES; i++)
                {
                    if (cancellationToken.IsCancellationRequested) break;
                    material.SetMainTexture(waterTextures[i]);
                    yield return waterAnimationDelay;
                }
            }
        }

        private void StartWaterSurfaceAnimation(Pal3Surface material,
            ITexture2D defaultTexture,
            CancellationToken cancellationToken)
        {
            StartCoroutine(AnimateWaterTextureAsync(material, defaultTexture, cancellationToken));
        }

        public void Dispose()
        {
            if (_animationCts is {IsCancellationRequested: false})
            {
                _animationCts.Cancel();
            }

            foreach (StaticMeshRenderer meshRenderer in GameEntity.GetComponentsInChildren<StaticMeshRenderer>())
            {
                meshRenderer.Dispose();
                meshRenderer.Destroy();
            }
        }
    }
}
