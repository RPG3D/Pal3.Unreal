// ---------------------------------------------------------------------------------------------
//  Copyright (c) 2021-2025, Jiaqi (0x7c13) Liu. All rights reserved.
//  See LICENSE file in the project root for license information.
// ---------------------------------------------------------------------------------------------

namespace Pal3.Game.UI
{
    using System;
    using Command;
    using Command.Extensions;
    using Constants;
    using Core.Command;
    using Core.Command.SceCommands;
    using ManagedSharpDemo;
    using Pal.UI;
    using global::Pal3.Presentation;

    public sealed class InformationManager : IDisposable,
        ICommandExecutor<UIDisplayNoteCommand>,
        ICommandExecutor<SceneLeavingCurrentSceneNotification>
    {
        private readonly HudTips _tips = new();
        private bool _enabled = true;
        public bool Visible => _tips.Visible;

        public InformationManager() => ActivePal3.Session.Executors.Register(this);

        public void EnableNoteDisplay(bool enable)
        {
            _enabled = enable;
            if (!enable) _tips.Clear();
        }

        public void Execute(UIDisplayNoteCommand command)
        {
            if (!_enabled || string.IsNullOrWhiteSpace(command.Note)) return;
            string text = command.Note.Replace("\r\n", "\n").Replace(@"\n", "\n")
                .Replace(@"\i", "<color=#ffff05>").Replace(@"\r", "</color>");
            _tips.Enqueue(RichTextMarkup.FromColorTags(text));
        }

        public void Execute(SceneLeavingCurrentSceneNotification command) => _tips.Clear();

        public void Tick(float deltaTime, bool hidden) => _tips.Tick(deltaTime, hidden);

        public void Dispose()
        {
            ActivePal3.Session.Executors.UnRegister(this);
            _tips.Dispose();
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
