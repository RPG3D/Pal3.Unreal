// ---------------------------------------------------------------------------------------------
//  Copyright (c) 2021-2025, Jiaqi (0x7c13) Liu. All rights reserved.
//  See LICENSE file in the project root for license information.
// ---------------------------------------------------------------------------------------------

namespace Pal3.Game.Camera
{
    using System;
    using Engine.Core.Abstraction;
    using Engine.Core.Implementation;
    using Engine.Utilities;
    using Runtime;
    using Scene;
    using ManagedPalUnreal.Rendering;
    using global::Pal.Rendering;
    using global::Pal3.Rendering;
    using global::Pal3.Presentation;
    using V3 = System.Numerics.Vector3;

    public sealed class CameraManager : IDisposable
    {
        private static readonly bool Frozen = Environment.GetEnvironmentVariable("PAL3_FREEZE_CAMERA") == "1";
        private readonly Camera _camera;
        private readonly UETransform _transform;
        private readonly Pal3CameraRig _rig;

        public CameraManager(SceneManager scenes, Pal3StoryController story, Camera camera, UETransform transform)
        {
            _camera = camera;
            _transform = transform;
            _camera.fieldOfView = Pal3CameraState.InitialVerticalFov;
            _rig = new Pal3CameraRig(ActivePal3.Session, story,
                id => Position(scenes.GetCurrentScene()?.GetActorGameEntity(id)),
                id => Position(scenes.GetCurrentScene()?.GetSceneObject(id)?.GetGameEntity()), Apply);
        }

        private static V3? Position(GameEntity? entity)
        {
            if (entity == null || entity.IsNullOrDisposed()) return null;
            var p = entity.Transform.Position;
            return new V3(p.X, p.Y, p.Z);
        }

        private void Apply(CameraFrame frame, bool lensOnly)
        {
            _camera.fieldOfView = frame.VerticalFov;
            _camera.nearClipPlane = _rig.Near;
            _camera.farClipPlane = _rig.Far;
            var lens = Pal3Boot.CameraLens;
            // Combat owns the actor transform while it changes the lens.
            if (lensOnly || Frozen)
            {
                if (lens != null) UnrealCamera.SetLens(lens, frame.VerticalFov);
            }
            else if (Pal3Boot.CameraActor is { } actor)
                UnrealCamera.Apply(actor, lens, frame, units: 100f);
        }

        public Color CurtainColor
        {
            get
            {
                var fade = _rig.Curtain;
                float c = fade.White ? 1 : 0;
                return new Color(c, c, c, fade.Alpha);
            }
        }

        internal void SetCurtainColor(Color color) => _rig.SetCurtain(new CameraFade(color.r > .5f, color.a));
        public bool CanRotateByUser => _rig.CanRotateByUser;
        public int GetCurrentAppliedDefaultTransformOption() => _rig.Option;
        public UETransform GetCameraTransform() => _transform;
        public float GetFieldOfView() => _rig.FieldOfView;
        internal void AdvanceAnimations(float dt) => _rig.AdvanceAnimations(dt);
        public void LateUpdate(float dt) => _rig.LateUpdate(dt);
        public void Dispose() => _rig.Dispose();
    }
}
