// ---------------------------------------------------------------------------------------------
//  Copyright (c) 2021-2025, Jiaqi (0x7c13) Liu. All rights reserved.
//  See LICENSE file in the project root for license information.
// ---------------------------------------------------------------------------------------------

namespace Pal3.Game.GameSystems.Combat
{
    using System;
    using System.Collections.Generic;
    using Actor.Controllers;
    using Camera;
    using Command;
    using Command.Extensions;
    using Core.Command;
    using Core.Command.SceCommands;
    using Core.Contract.Constants;
    using Core.Contract.Enums;
    using Core.DataReader.Gdb;
    using Core.DataReader.Ini;
    using Core.Primitives;
    using Core.Utilities;
    using Data;
    using Engine.Core.Abstraction;
    using Engine.Core.Implementation;
    using Engine.Extensions;
    using Game.Scene;
    using Scene;
    using State;
    using Team;

    using Quaternion = global::Pal3.Presentation.Quaternion;

    public sealed class CombatResult
    {
        public bool IsPlayerWin { get; set; }
        public CombatContext CombatContext { get; set; }
    }

    public sealed class CombatManager
    {
        public event EventHandler<CombatResult> OnCombatFinished;

        private const string COMBAT_CAMERA_CONFIG_FILE_NAME = "cbCam.ini";
        private const float COMBAT_CAMERA_DEFAULT_FOV = 39f;

        private readonly SceneManager _sceneManager;
        private readonly CameraManager _cameraManager;

        private readonly IDictionary<int, CombatActorInfo> _combatActorInfos;
        private readonly CombatCameraConfigFile _combatCameraConfigFile;

        private Vector3 _cameraPositionBeforeCombat;
        private Quaternion _cameraRotationBeforeCombat;
        private float _cameraFovBeforeCombat;

        private CombatScene _combatScene;
        private CombatContext _currentCombatContext;

        private readonly Runtime.Pal3StoryController _story;

        public CombatManager(GameResourceProvider resourceProvider,
            Runtime.Pal3StoryController story,
            CameraManager cameraManager,
            SceneManager sceneManager)
        {
            _story = story;
            Requires.IsNotNull(resourceProvider, nameof(resourceProvider));
            _cameraManager = Requires.IsNotNull(cameraManager, nameof(cameraManager));
            _sceneManager = Requires.IsNotNull(sceneManager, nameof(sceneManager));

            _combatActorInfos = resourceProvider.GetCombatActorInfos();
            _combatCameraConfigFile = resourceProvider.GetGameResourceFile<CombatCameraConfigFile>(
                FileConstants.DataScriptFolderVirtualPath + COMBAT_CAMERA_CONFIG_FILE_NAME);
        }

        public void EnterCombat(CombatContext combatContext)
        {
            _currentCombatContext = combatContext;

            _cameraManager.GetCameraTransform().GetPositionAndRotation(out _cameraPositionBeforeCombat,
                out _cameraRotationBeforeCombat);

            _cameraFovBeforeCombat = _cameraManager.GetFieldOfView();

            if (!string.IsNullOrEmpty(combatContext.CombatMusicName))
            {
                _story.Execute(new PlayScriptMusicCommand(combatContext.CombatMusicName, -1));
            }

            _combatScene = _sceneManager.LoadCombatScene(combatContext.CombatSceneName);

            Dictionary<ElementPosition, CombatActorInfo> combatActors = new ();

            int positionIndex = 0;
            foreach (PlayerActorId playerActorId in _story.Team.GetActorsInTeam())
            {
                int combatActorId = ActivePal3.Profile.Actors.MainActorCombatActorIdMap[playerActorId];
                combatActors[(ElementPosition)positionIndex++] = _combatActorInfos[combatActorId];
            }

            for (int i = 0; i < combatContext.EnemyIds.Length; i++)
            {
                uint enemyActorId = combatContext.EnemyIds[i];
                if (enemyActorId == 0) continue;
                combatActors[(ElementPosition)((int)ElementPosition.EnemyWater + i)] =
                    _combatActorInfos[(int)enemyActorId];
            }

            _combatScene.LoadActors(combatActors, combatContext.MeetType);

            SetCameraPosition(_combatCameraConfigFile.DefaultCamConfigs[0]);

            _story.Execute(new CameraFadeInCommand());

            if (combatContext.MeetType != MeetType.RunningIntoEachOther)
            {
                _story.Execute(new UIDisplayNoteCommand(
                    combatContext.MeetType == MeetType.PlayerChasingEnemy
                        ? "偷袭敌方成功！"
                        : "被敌人偷袭！"));
            }
        }

        public void ExitCombat()
        {
            // Stop combat music
            _story.Execute(new StopScriptMusicCommand());
            _story.Execute(new CameraFadeInCommand());
            _sceneManager.UnloadCombatScene();
            ResetCameraPosition();
        }

        private void SetCameraPosition(CombatCameraConfig config)
        {
            Vector3 cameraPosition = new GameBoxVector3(
                    config.GameBoxPositionX,
                    config.GameBoxPositionY,
                    config.GameBoxPositionZ).ToEnginePosition();

            UETransform cameraTransform = _cameraManager.GetCameraTransform();
            cameraTransform.Position = cameraPosition;
            // cameraTransform.Rotation = UnrealPrimitivesConvertor.ToEngineQuaternion(
            //     config.Pitch, config.Yaw, config.Roll);
            cameraTransform.LookAt(Vector3.Zero);

            _story.Execute(new CameraSetFieldOfViewCommand(COMBAT_CAMERA_DEFAULT_FOV));
        }

        private void ResetCameraPosition()
        {
            _cameraManager.GetCameraTransform().SetPositionAndRotation(_cameraPositionBeforeCombat,
                _cameraRotationBeforeCombat);

            _story.Execute(new CameraSetFieldOfViewCommand(_cameraFovBeforeCombat));
        }

        // Debug combat commands are driven by the host, independently of device keys.
        public void FinishPreview() => OnCombatFinished?.Invoke(this,
            new CombatResult { IsPlayerWin = true, CombatContext = _currentCombatContext });

        public void PreviewAttack(int slot, bool enemy)
        {
            if ((uint)slot >= 6) return;
            int fromPosition = (int)(enemy ? ElementPosition.EnemyWater : ElementPosition.AllyWater);
            var fromController = _combatScene.GetCombatActorController((ElementPosition)(fromPosition + slot));
            if (fromController != null)
            {
                CombatActorController toController = null;

                while (true)
                {
                    int min = (int) (fromPosition == 0 ? ElementPosition.EnemyWater : ElementPosition.AllyWater);
                    int max = (int) (fromPosition == 0 ? ElementPosition.EnemyCenter : ElementPosition.AllyCenter);

                    ElementPosition toPosition = (ElementPosition)RandomGenerator.Range(min, max + 1);

                    if (_combatScene.GetCombatActorController(toPosition) is {} controller)
                    {
                        toController = controller;
                        break;
                    }
                }

                CoroutineScheduler.Run(fromController.StartNormalAttackAsync(toController, _combatScene));
            }
        }
    }
}
