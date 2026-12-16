// ---------------------------------------------------------------------------------------------
//  Copyright (c) 2021-2025, Jiaqi (0x7c13) Liu. All rights reserved.
//  See LICENSE file in the project root for license information.
// ---------------------------------------------------------------------------------------------

namespace Pal3.Game.Effect
{
    using System;
    using Data;
    using Engine.Core.Abstraction;
    using Engine.Core.Implementation;
    using Engine.Renderer;
    using UnrealSharp.Core;
    using UnrealSharp.CoreUObject;
    using UnrealSharp.Engine;
    using Core.Contract.Constants;
    using Core.Contract.Enums;
    using Core.DataReader.Cpk;
    using Core.DataReader.Pol;
    using Core.Utilities;
    using Engine.Extensions;
    using Rendering.Material;
    using Rendering.Renderer;

    public sealed class RotatingSpriteEffect : TickableGameEntityScript, IDisposable
    {
        private GameEntity _root;
        private USceneComponent? _rootComponent;
        private AnimatedBillboardRenderer _spriteRenderer;

        private float _rotationSpeed;
        private float _rotationDegrees;

        protected override void OnDisableGameEntity()
        {
            Dispose();
        }

        public void Init(GameResourceProvider resourceProvider,
            string textureName,
            Vector3 scale,
            float rotationSpeed)
        {
            _rotationSpeed = rotationSpeed;
            _rotationDegrees = 0f;

            ITexture2D texture = resourceProvider.GetEffectTexture(textureName, out var hasAlphaChannel);
            if (texture == null) return;

            _root = GameEntityFactory.Create($"RotatingSpriteEffect_{textureName}",
                GameEntity, worldPositionStays: false);

            _rootComponent = (_root.NativeObject as AActor)?.RootComponent;
            if (_rootComponent is { } root && root.IsValid())
            {
                // Offset the plane by 2 cm so it stays above the floor surface.
                root.SetRelativeTransform(new FTransform(new FRotator(0, 0, 0),
                    new FVector(0, 0, 2), new FVector(scale.Z, scale.X, scale.Y)), false, out _, false);
            }

            ISprite sprite = texture.CreateSprite(0f, 0f, texture.Width, texture.Height, 0.5f, 0.5f);
            _spriteRenderer = _root.Attach(new AnimatedBillboardRenderer());
            _spriteRenderer.ShowGroundSprite(sprite, useAdditiveBlend: !hasAlphaChannel);
        }

        protected override void OnUpdateGameEntity(float deltaTime)
        {
            if (_rootComponent is { } root && root.IsValid())
            {
                _rotationDegrees = (_rotationDegrees + _rotationSpeed * deltaTime) % 360f;
                root.SetRelativeRotation(new FRotator(0, _rotationDegrees, 0), false, out _, false);
            }
        }

        public void Dispose()
        {
            if (_spriteRenderer != null)
            {
                _spriteRenderer.Destroy();
                _spriteRenderer = null;
            }

            _rootComponent = null;
            if (_root != null)
            {
                _root.Destroy();
                _root = null;
            }
        }
    }

    public sealed class FireEffect : GameEntityScript, IEffect
    {
        private GameEntity? _flame;
        public FireEffectType FireEffectType { get; private set; }

        private PolyModelRenderer? _sceneObjectRenderer;
        private GameEntity? _glow;

        protected override void OnDisableGameEntity()
        {
            Dispose();
        }

        public void Init(GameResourceProvider resourceProvider, uint effectParameter)
        {
            FireEffectType = (FireEffectType)effectParameter;
            var info = ActivePal3.Profile.Effects.FireEffectInfo[FireEffectType];

            if (!string.IsNullOrEmpty(info.ModelPath))
            {
                PolFile polFile = resourceProvider.GetGameResourceFile<PolFile>(info.ModelPath);
                ITextureResourceProvider textureProvider = resourceProvider.CreateTextureResourceProvider(
                    CoreUtility.GetDirectoryName(info.ModelPath, CpkConstants.DirectorySeparatorChar));
                _sceneObjectRenderer = GameEntity.Attach(new PolyModelRenderer());
                _sceneObjectRenderer.Render(polFile,
                    textureProvider,
                    isStaticObject: false);
            }

            var layout = info.Layout;
            var frames = resourceProvider.GetEffectTextures(GraphicsEffectType.Fire, info.TexturePathFormat);
            var sprites = new System.Collections.Generic.List<ISprite>(frames.Length);
            foreach (var (texture, _) in frames)
            {
                if (texture is not { Width: > 0, Height: > 0 }) continue;
                sprites.Add(texture.CreateSprite(0, 0, texture.Width, texture.Height, 0.5f, 0f));
            }
            if (sprites.Count > 0)
            {
                _flame = CreateLayer("FireFlame", sprites[0].Texture, layout.Width, layout.Height, layout.Base);
                var renderer = _flame.Attach(new AnimatedBillboardRenderer());
                renderer.Init(sprites.ToArray(), EffectConstants.AnimatedFireEffectFrameRate, crossed: true);
                renderer.StartAnimation(-1);
            }

            // TextureProvider resolves the DDS replacement first (PAL3), then BMP (PAL3A).
            var glow = resourceProvider.GetEffectTexture("flare4.bmp", out _);
            if (glow is { Width: > 0, Height: > 0 })
            {
                _glow = CreateLayer("FireGlow", glow, layout.GlowSize, layout.GlowSize, layout.GlowCenter);
                _glow.Attach(new AnimatedBillboardRenderer()).ShowGlow(
                    glow.CreateSprite(0, 0, glow.Width, glow.Height, 0.5f, 0.5f));
            }
        }

        private GameEntity CreateLayer(string name, ITexture2D texture, float width, float height, float y)
        {
            var layer = GameEntityFactory.Create(name, GameEntity, worldPositionStays: false);
            layer.Transform.LocalPosition = Vector3.UnitY * y.ToEngineDistance();
            // The billboard's unscaled vertices use texel dimensions in UE centimetres.
            float horizontal = width.ToEngineDistance() * 100f / texture.Width;
            layer.Transform.LocalScale = new Vector3(horizontal, horizontal, height.ToEngineDistance() * 100f / texture.Height);
            return layer;
        }

        public void Dispose()
        {
            _glow?.Destroy();
            _glow = null;
            _flame?.Destroy();
            _flame = null;

            if (_sceneObjectRenderer != null)
            {
                _sceneObjectRenderer.Dispose();
                _sceneObjectRenderer.Destroy();
                _sceneObjectRenderer = null;
            }
        }
    }

    public sealed class PortalEffect : GameEntityScript, IEffect
    {
        private static string PORTAL_BASE_TEXTURE_NAME => ActivePal3.IsPal3A ? "trans.tga" : "trans.dds";

        private const float PORTAL_DEFAULT_SIZE = 1.3f;
        private const float PORTAL_ANIMATION_ROTATION_SPEED = 5f;
        private const int PORTAL_RAY_EFFECT_ID = 0;

        private RotatingSpriteEffect _baseEffect;
        private GameEntity _rayEffect;

        protected override void OnDisableGameEntity()
        {
            Dispose();
        }

        public void Init(GameResourceProvider resourceProvider, uint _)
        {
            _baseEffect = GameEntity.Attach(new RotatingSpriteEffect());
            _baseEffect.Init(resourceProvider,
                PORTAL_BASE_TEXTURE_NAME,
                new Vector3(PORTAL_DEFAULT_SIZE, PORTAL_DEFAULT_SIZE, PORTAL_DEFAULT_SIZE),
                PORTAL_ANIMATION_ROTATION_SPEED);

            _rayEffect = resourceProvider.SpawnEffect?.Invoke(PORTAL_RAY_EFFECT_ID, GameEntity);
        }

        public void Dispose()
        {
            if (_baseEffect != null)
            {
                _baseEffect.Dispose();
                _baseEffect.Destroy();
                _baseEffect = null;
            }

            if (_rayEffect != null)
            {
                _rayEffect.Destroy();
                _rayEffect = null;
            }
        }
    }
}
