// ---------------------------------------------------------------------------------------------
//  Copyright (c) 2021-2025, Jiaqi (0x7c13) Liu. All rights reserved.
//  See LICENSE file in the project root for license information.
// ---------------------------------------------------------------------------------------------

namespace Pal3.Game.GameSystems.Minimap
{
    using System;
    using Command;
    using Command.Extensions;
    using Core.Command;
    using Core.Contract.Enums;
    using Core.DataReader.Nav;
    using Core.Utilities;
    using Engine.Core.Abstraction;
    using Engine.Core.Implementation;
    using Scene;
    using State;
    using global::Pal3.Presentation;
    using System.Buffers;
    using Color32 = global::Pal3.Presentation.Color32;

    public sealed class MinimapManager : IDisposable,
        ICommandExecutor<PlayerActorTilePositionUpdatedNotification>,
        ICommandExecutor<SceneLeavingCurrentSceneNotification>,
        ICommandExecutor<ScenePostLoadingNotification>,
        ICommandExecutor<GameStateChangedNotification>,
        ICommandExecutor<ResetGameStateCommand>
    {
        private const float MINIMAP_SCALE = 2.5f;

        private readonly UETransform _cameraTransform;
        private readonly SceneManager _sceneManager;

        // UI state in layout units, independent of the original 280px prefab.
        public ITexture2D? Texture => _currentLayerIndex < 0 ? null : _miniMapTextures[_currentLayerIndex];
        public float Rotation => _cameraTransform.EulerAngles.Y + 180f;
        public float Side { get; private set; }
        public Vector2 Offset { get; private set; }
        public bool Visible { get; private set; }
        private readonly MinimapTextureCreator _miniMapTextureCreator;

        private ITexture2D[] _miniMapTextures;

        private Tilemap _currentTilemap;
        private int _currentLayerIndex = -1;
        private GameState _currentGameState = GameState.UI;

        public MinimapManager(UETransform cameraTransform,
            SceneManager sceneManager,
            MinimapTextureCreator minimapTextureCreator)
        {
            _cameraTransform = Requires.IsNotNull(cameraTransform, nameof(cameraTransform));
            _sceneManager = Requires.IsNotNull(sceneManager, nameof(sceneManager));

            _miniMapTextureCreator = Requires.IsNotNull(minimapTextureCreator, nameof(minimapTextureCreator));

            Visible = false;

            ActivePal3.Session.Executors.Register(this);
        }

        public void Dispose()
        {
            ActivePal3.Session.Executors.UnRegister(this);
            DisposeCurrentMapAndReset();
        }

        public void Execute(PlayerActorTilePositionUpdatedNotification command)
        {
            if (_currentTilemap == null) return;

            NavLayer layer = _currentTilemap.GetLayer(command.LayerIndex);

            // Swap the sprite if the player has moved to another layer
            if (_currentLayerIndex != command.LayerIndex)
            {
                _currentLayerIndex = command.LayerIndex;
                Side = MathF.Max(layer.Width, layer.Height) * MINIMAP_SCALE;
            }

            Vector2 playerPixelPosition = new Vector2(command.TileXPosition, layer.Height - command.TileYPosition - 1);
            Vector2 textureCenter = new Vector2(layer.Width / 2f, layer.Height / 2f);
            Vector2 offset = playerPixelPosition - textureCenter;

            Offset = -offset * MINIMAP_SCALE;

            if (_currentGameState == GameState.Gameplay &&
                !Visible)
            {
                Visible = true;
            }
        }

        public void Execute(ResetGameStateCommand command)
        {
            Visible = false;
        }

        public void Execute(ScenePostLoadingNotification command)
        {
            if (command.NewSceneInfo.SceneType == SceneType.InDoor) return;

            _currentTilemap = _sceneManager.GetCurrentScene().GetTilemap();
            _miniMapTextures = new ITexture2D[_currentTilemap.GetLayerCount()];

            for (int i = 0; i < _currentTilemap.GetLayerCount(); i++)
            {
                NavLayer layer = _currentTilemap.GetLayer(i);
                _miniMapTextures[i] = _miniMapTextureCreator.CreateMinimapTexture(layer);

            }

            _currentLayerIndex = -1;
        }

        private void DisposeCurrentMapAndReset()
        {
            Visible = false;

            if (_miniMapTextures != null)
            {
                foreach (ITexture2D texture in _miniMapTextures)
                {
                    texture.Destroy();
                }

                _miniMapTextures = null;
            }

            _currentTilemap = null;
            _currentLayerIndex = -1;
        }

        public void Execute(SceneLeavingCurrentSceneNotification command)
        {
            DisposeCurrentMapAndReset();
        }

        public void Execute(GameStateChangedNotification command)
        {
            _currentGameState = command.NewState;
            Visible = command.NewState == GameState.Gameplay && Texture != null;
        }
    }

    public sealed class MinimapTextureCreator
    {
        private readonly ITextureFactory _textureFactory;

        private readonly Color32 _obstacleColor;
        private readonly Color32 _wallColor;
        private readonly Color32 _floorColor;

        public MinimapTextureCreator(ITextureFactory textureFactory,
            Color32 obstacleColor,
            Color32 wallColor,
            Color32 floorColor)
        {
            _textureFactory = textureFactory;
            _obstacleColor = obstacleColor;
            _wallColor = wallColor;
            _floorColor = floorColor;
        }

        /// <summary>
        /// Creates a Texture2D for the given NavLayer, representing a minimap of the layer.
        /// </summary>
        /// <param name="layer">The NavLayer to create the minimap for.</param>
        /// <returns>A Texture2D representing the minimap of the NavLayer.</returns>
        public ITexture2D CreateMinimapTexture(NavLayer layer)
        {
            byte[] rgbaDataBuffer = ArrayPool<byte>.Shared.Rent(layer.Width * layer.Height * 4);

            for (int i = 0; i < layer.Width; i++)
            {
                for (int j = 0; j < layer.Height; j++)
                {
                    NavTile tile = layer.Tiles[i + j * layer.Width];

                    Color32 color = tile.DistanceToNearestObstacle switch
                    {
                        0 => _obstacleColor,
                        1 => _wallColor,
                        _ => _floorColor
                    };

                    // NOTE: the texture is flipped vertically compared to the tilemap space
                    int colorIndex = (i + (layer.Height - j - 1) * layer.Width) * 4;
                    rgbaDataBuffer[colorIndex + 0] = color.r;
                    rgbaDataBuffer[colorIndex + 1] = color.g;
                    rgbaDataBuffer[colorIndex + 2] = color.b;
                    rgbaDataBuffer[colorIndex + 3] = color.a;
                }
            }

            try
            {
                return _textureFactory.CreateTexture(layer.Width, layer.Height, rgbaDataBuffer);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(rgbaDataBuffer);
            }
        }
    }
}
