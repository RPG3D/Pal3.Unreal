// ---------------------------------------------------------------------------------------------
//  Copyright (c) 2021-2025, Jiaqi (0x7c13) Liu. All rights reserved.
//  See LICENSE file in the project root for license information.
// ---------------------------------------------------------------------------------------------

namespace Pal3.Game.GameSystems.Caption
{
    using Engine.Core.Implementation;
    using System;
    using System.Collections;
    using Command;
    using Command.Extensions;
    using Core.Command;
    using Core.Command.SceCommands;
    using Core.Utilities;
    using Data;
    using Engine.Animation;
    using Engine.Core.Abstraction;
    using Engine.Coroutine;
    using Runtime;
    using Script.Waiter;
    using global::Pal3.Presentation;
    using UnrealSharp.Engine;

    public sealed class CaptionRenderer : IDisposable,
        ICommandExecutor<UIDisplayNextCaptionCommand>,
        ICommandExecutor<UIDisplayCaptionCommand>
    {
        private const float FadeInSeconds = 10f;
        private const float AutoHoldSeconds = 2f;

        private readonly GameResourceProvider _gameResourceProvider;
        private readonly Pal3Input _playerInputActions;

        private WaitUntilCanceled _skipCaptionWaiter;
        private bool _skipCaptionRequested;
        private ITexture2D _texture;

        public UTexture2D DisplayTexture => (_texture as Pal3Texture)?.UeTexture;
        public float Opacity { get; private set; }

        private readonly Runtime.Pal3StoryController _story;

        public CaptionRenderer(GameResourceProvider gameResourceProvider,
            Runtime.Pal3StoryController story, Pal3Input playerInputActions)
        {
            _story = story;
            _gameResourceProvider = Requires.IsNotNull(gameResourceProvider, nameof(gameResourceProvider));
            _playerInputActions = Requires.IsNotNull(playerInputActions, nameof(playerInputActions));

            _playerInputActions.Continue += RequestContinue;

            ActivePal3.Session.Executors.Register(this);
        }

        public void Dispose()
        {
            FinishCaption();
            _playerInputActions.Continue -= RequestContinue;
            ActivePal3.Session.Executors.UnRegister(this);
        }


        public void RequestContinue()
        {
            _skipCaptionRequested = true;
        }

        private void StartCaption(string textureName)
        {
            FinishCaption();
            _skipCaptionWaiter = new WaitUntilCanceled();
            _story.Execute(new ScriptRunnerAddWaiterRequest(_skipCaptionWaiter));
            CoroutineScheduler.Run(AnimateCaptionAsync(textureName, _skipCaptionWaiter));
        }

        private IEnumerator AnimateCaptionAsync(string textureName, WaitUntilCanceled waiter)
        {
            if (waiter != _skipCaptionWaiter) yield break;
            try
            {
                _texture = _gameResourceProvider.GetCaptionTexture(textureName);
                if (_texture == null) throw new InvalidOperationException("Caption texture is missing.");
            }
            catch (Exception e)
            {
                Debug.LogWarning($"Could not display PAL3 caption {textureName}: {e.Message}");
                FinishCaption();
            }
            if (waiter != _skipCaptionWaiter) yield break;

            Opacity = 0f;

            yield return CoreAnimation.EnumerateValueAsync(0f, 1f, FadeInSeconds,
                AnimationCurveType.Linear, alpha =>
                {
                    if (waiter == _skipCaptionWaiter) Opacity = alpha;
                });

            if (waiter != _skipCaptionWaiter) yield break;
            _skipCaptionRequested = false;
            yield return CoroutineYieldInstruction.WaitUntil(() =>
                waiter != _skipCaptionWaiter || _skipCaptionRequested || Pal3Boot.AutoDialogueEnabled);

            if (waiter != _skipCaptionWaiter) yield break;
            if (!_skipCaptionRequested)
                yield return CoroutineYieldInstruction.WaitForSeconds(AutoHoldSeconds);
            if (waiter == _skipCaptionWaiter) FinishCaption();
        }

        private void FinishCaption()
        {
            Opacity = 0f;
            _texture?.Destroy();
            _texture = null;
            _skipCaptionWaiter?.CancelWait();
            _skipCaptionWaiter = null;
        }

        public void Execute(UIDisplayCaptionCommand command)
        {
            StartCaption(command.TextureName);
        }

        public void Execute(UIDisplayNextCaptionCommand command)
        {
            StartCaption(command.TextureName);
        }
    }
}
