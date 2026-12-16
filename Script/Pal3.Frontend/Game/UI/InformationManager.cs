// ---------------------------------------------------------------------------------------------
//  Copyright (c) 2021-2025, Jiaqi (0x7c13) Liu. All rights reserved.
//  See LICENSE file in the project root for license information.
// ---------------------------------------------------------------------------------------------

namespace Pal3.Game.UI
{
    using Engine.Core.Implementation;
    using System;
    using System.Collections;
    using Command;
    using Command.Extensions;
    using Constants;
    using Core.Command;
    using Core.Command.SceCommands;
    using Core.Utilities;
    using Engine.Animation;
    using Engine.Coroutine;
    using global::Pal3.Presentation;

    public sealed class InformationManager : IDisposable,
        ICommandExecutor<UIDisplayNoteCommand>,
        ICommandExecutor<SceneLeavingCurrentSceneNotification>
    {
        private const float NOTE_LAST_TIME_IN_SECONDS = 2.5f;
        private const float NOTE_DISAPPEAR_ANIMATION_TIME_IN_SECONDS = 1f;

        private Engine.Core.Implementation.RoutineHandle? _noteAnimation;
        private bool _isNoteShowingEnabled = true;

        public string NoteText { get; private set; } = string.Empty;
        public float NoteOpacity { get; private set; }

        public InformationManager() => ActivePal3.Session.Executors.Register(this);

        public void Dispose()
        {
            if (_noteAnimation != null) CoroutineScheduler.Stop(_noteAnimation);
            ActivePal3.Session.Executors.UnRegister(this);
        }

        private IEnumerator AnimateNoteUIAsync()
        {
            NoteOpacity = 1f;
            yield return CoroutineYieldInstruction.WaitForSeconds(NOTE_LAST_TIME_IN_SECONDS);
            yield return CoreAnimation.EnumerateValueAsync(
                1f, 0f, NOTE_DISAPPEAR_ANIMATION_TIME_IN_SECONDS, AnimationCurveType.Linear,
                alpha =>
                {
                    NoteOpacity = alpha;
                });
            NoteOpacity = 0f;
        }

        public void EnableNoteDisplay(bool enable)
        {
            _isNoteShowingEnabled = enable;
        }

        public void Execute(UIDisplayNoteCommand command)
        {
            if (!_isNoteShowingEnabled) return;

            if (NoteOpacity > 0f)
            {
                string currentText = NoteText;
                if (_noteAnimation != null)
                {
                    CoroutineScheduler.Stop(_noteAnimation);
                }

                if (!string.Equals(currentText, command.Note) &&
                    !string.Equals(currentText.Split('\n')[^1], command.Note))
                {
                    NoteText = currentText + '\n' + command.Note;
                }
            }
            else
            {
                NoteText = command.Note;
            }

            _noteAnimation = CoroutineScheduler.Run(AnimateNoteUIAsync());
        }

        public void Execute(SceneLeavingCurrentSceneNotification command)
        {
            if (_noteAnimation != null)
            {
                CoroutineScheduler.Stop(_noteAnimation);
            }
            NoteOpacity = 0f;
            NoteText = string.Empty;
        }
    }

    internal static class UITheme
    {
        public static Color MinimapObstacleColor = new Color(0f, 0f, 0f, 0f);
        public static Color MinimapWallColor = new Color(1f, 0.9f, 0.1f, 0.7f);

        public static Color MinimapFloorColor => ActivePal3.IsPal3A
            ? new Color(160f / 255f, 40f / 255f, 110f / 255f, 100f / 255f)
            : new Color(30f / 255f, 75f / 255f, 140f / 255f, 100f / 255f);

    }
}
