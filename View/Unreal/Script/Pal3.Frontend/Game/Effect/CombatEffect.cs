// ---------------------------------------------------------------------------------------------
//  Copyright (c) 2021-2025, Jiaqi (0x7c13) Liu. All rights reserved.
//  See LICENSE file in the project root for license information.
// ---------------------------------------------------------------------------------------------

namespace Pal3.Game.Effect
{
    using Data;
    using Engine.Core.Abstraction;
    using Engine.Core.Implementation;
    using Engine.Extensions;


    public sealed class CombatEffect : GameEntityScript, IEffect
    {
        private static string SHUSHAN_BRIDGE_TEXTURE_NAME => ActivePal3.IsPal3A ? "q08qiao.tga" : "q08qiao.dds";
        private const float SHUSHAN_BRIDGE_DEFAULT_SIZE = 3.5f;
        private const float SHUSHAN_BRIDGE_ANIMATION_ROTATION_SPEED = 15f;

        private static string SHUSHAN_BRIDGE_EFFECT_TEXTURE_NAME => ActivePal3.IsPal3A ? "q08qiao2.tga" : "q08qiao2.dds";
        private const float SHUSHAN_BRIDGE_EFFECT_DEFAULT_SIZE = 3.5f;
        private const float SHUSHAN_BRIDGE_EFFECT_ANIMATION_ROTATION_SPEED = 40f;

        private RotatingSpriteEffect _bridgeBaseEffect;
        private RotatingSpriteEffect _bridgeEffect;
        private GameEntity _effect;

        protected override void OnDisableGameEntity()
        {
            Dispose();
        }

        public void Init(GameResourceProvider resourceProvider, uint effectParameter)
        {
            // object vfxPrefab = resourceProvider.GetVfxEffectPrefab((int)effectParameter);
            //
            // if (vfxPrefab != null)
            // {
            //     _effect = PrefabFactory.Instantiate(vfxPrefab, Transform, worldPositionStays: false);
            //     _effect.Name = "VFX_" + effectParameter;
            // }

            if (effectParameter == (ActivePal3.IsPal3A ? 160 : 465))
            {
                _bridgeBaseEffect = GameEntity.Attach(new RotatingSpriteEffect());
                _bridgeBaseEffect.Init(resourceProvider,
                    SHUSHAN_BRIDGE_TEXTURE_NAME,
                    new Vector3(SHUSHAN_BRIDGE_DEFAULT_SIZE,
                        SHUSHAN_BRIDGE_DEFAULT_SIZE,
                        SHUSHAN_BRIDGE_DEFAULT_SIZE),
                    SHUSHAN_BRIDGE_ANIMATION_ROTATION_SPEED);

                _bridgeEffect = GameEntity.Attach(new RotatingSpriteEffect());
                _bridgeEffect.Init(resourceProvider,
                    SHUSHAN_BRIDGE_EFFECT_TEXTURE_NAME,
                    new Vector3(SHUSHAN_BRIDGE_EFFECT_DEFAULT_SIZE,
                        SHUSHAN_BRIDGE_EFFECT_DEFAULT_SIZE,
                        SHUSHAN_BRIDGE_EFFECT_DEFAULT_SIZE),
                    SHUSHAN_BRIDGE_EFFECT_ANIMATION_ROTATION_SPEED);
            }

            if (effectParameter == (ActivePal3.IsPal3A ? 344 : 275))
            {
                _effect = resourceProvider.SpawnEffect?.Invoke((int)effectParameter, GameEntity);
            }
        }

        public void Dispose()
        {
            if (_bridgeBaseEffect != null)
            {
                _bridgeBaseEffect.Dispose();
                _bridgeBaseEffect.Destroy();
                _bridgeBaseEffect = null;
            }

            if (_bridgeEffect != null)
            {
                _bridgeEffect.Dispose();
                _bridgeEffect.Destroy();
                _bridgeEffect = null;
            }

            if (_effect != null)
            {
                _effect.Destroy();
                _effect = null;
            }
        }
    }
}
