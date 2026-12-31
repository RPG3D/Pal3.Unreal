// UETransform over a real UE actor/scene component. Every Unity-space value that
// crosses this boundary goes through SceneCoordinates: the game code keeps speaking
// Unity coordinates (meters, X-right/Y-up/Z-forward) exactly like upstream
// PAL3.Unity, while the UE actors hold UE coordinates (cm, X-forward/Y-right/Z-up).
//
// LIFETIME: game code destroys entities while controllers keep ticking (Unity
// tolerates that: destroyed objects compare == null and every access is a no-op).
// UE has no such protection — calling into a destroyed UObject is an access
// violation, so every member below is guarded by IsValid().
using System;
using System.Runtime.CompilerServices;
using Engine.Core.Abstraction;
using UnrealSharp.CoreUObject;
using UnrealSharp.Engine;

namespace Engine.Core.Implementation
{
    public sealed class UETransform : IManagedObject
    {
        readonly AActor _actor;
        readonly USceneComponent _component;

        public object NativeObject => _actor;
        public bool IsNativeObjectDisposed => !IsAlive;

        bool IsAlive => _actor != null && _actor.IsValid();

        // Diagnostic switch: with PAL3_FREEZE_CAMERA=1 the port stops driving the
        // camera actor, so an external tool (ue_remote.py) can place it and the view
        // stays put. Used to separate "conversion is wrong" from "camera animation is
        // wrong" without rebuilding gameplay code.
        static readonly bool s_FreezeCamera =
            System.Environment.GetEnvironmentVariable("PAL3_FREEZE_CAMERA") == "1";

        bool IsFrozenCamera =>
            s_FreezeCamera
            && GameEntityFactory.CameraActor != null
            && _actor == GameEntityFactory.CameraActor;
        bool IsComponentAlive => _component != null && _component.IsValid();

        public UETransform(AActor actor) { _actor = actor; _component = actor.RootComponent ?? throw new InvalidOperationException("No root component"); }
        public UETransform(USceneComponent c) { _component = c; _actor = c.Owner ?? throw new InvalidOperationException("No owner"); }

        public Vector3 Position
        {
            get => IsAlive ? SceneCoordinates.ToEnginePosition(_actor.ActorLocation) : default;
            set { if (IsAlive && !IsFrozenCamera) _actor.SetActorLocation(SceneCoordinates.ToUePosition(value)); }
        }

        public Vector3 LocalPosition
        {
            get => IsComponentAlive ? SceneCoordinates.ToEnginePosition(_component.RelativeLocation) : default;
            set
            {
                if (IsComponentAlive)
                {
                    _component.SetRelativeLocation(SceneCoordinates.ToUePosition(value), false, out _, false);
                }
            }
        }

        public global::Pal3.Presentation.Quaternion Rotation
        {
            get => IsAlive ? SceneCoordinates.ToEngineQuaternion(_actor.ActorRotation.ToQuaternion) : global::Pal3.Presentation.Quaternion.identity;
            set
            {
                if (!IsAlive) return;

                ApplyWorldRotation(value);
            }
        }

        public global::Pal3.Presentation.Quaternion LocalRotation
        {
            get => IsComponentAlive ? SceneCoordinates.ToEngineQuaternion(_component.RelativeRotation.ToQuaternion) : global::Pal3.Presentation.Quaternion.identity;
            set { if (IsComponentAlive) ApplyLocalRotation(value); }
        }

        public Vector3 LocalScale
        {
            get => IsComponentAlive
                ? new Vector3((float)_component.RelativeScale3D.X, (float)_component.RelativeScale3D.Y, (float)_component.RelativeScale3D.Z)
                : Vector3.One;
            set { if (IsComponentAlive) _component.RelativeScale3D = new FVector(value.X, value.Y, value.Z); }
        }

        public Vector3 Forward
        {
            get => IsAlive ? SceneCoordinates.ToEngineDirection(_actor.ActorForwardVector) : Vector3.UnitZ;
            set
            {
                float lengthSquared = value.LengthSquared();
                if (IsAlive && !IsFrozenCamera && float.IsFinite(lengthSquared) && lengthSquared > 1e-10f)
                {
                    _actor.SetActorRotation(new FRotator(SceneCoordinates.ToUeDirection(value)));
                }
            }
        }

        public Vector3 Right
        {
            get => IsAlive ? SceneCoordinates.ToEngineDirection(_actor.ActorRightVector) : Vector3.UnitX;
            set { }
        }

        public Vector3 Up
        {
            get => IsAlive ? SceneCoordinates.ToEngineDirection(_actor.ActorUpVector) : Vector3.UnitY;
            set { }
        }

        public Vector3 EulerAngles
        {
            get => IsAlive ? SceneCoordinates.ToEngineEuler(_actor.ActorRotation) : default;
            set { if (IsAlive) _actor.SetActorRotation(SceneCoordinates.ToUeRotator(value)); }
        }

        public void Translate(Vector3 t)
        {
            if (IsAlive) _actor.AddActorWorldOffset(SceneCoordinates.ToUePosition(t), false, out _, false);
        }

        public void GetPositionAndRotation(out Vector3 p, out global::Pal3.Presentation.Quaternion r)
        {
            p = Position;
            r = Rotation;
        }

        public void SetPositionAndRotation(Vector3 p, global::Pal3.Presentation.Quaternion r)
        {
            if (IsAlive)
            {
                // Out-of-bounds write probe: any world placement farther than ~15 m
                // from the origin is almost certainly a conversion bug (orbit/follow
                // paths feeding wrong directions into cutscene keyframes).
                if (p.X * p.X + p.Y * p.Y + p.Z * p.Z > 225f)
                {
                    UnrealSharp.Log.UnrealLogger.Log("Pal3",
                        $"[PosProbe] {_actor.Name} <- ({p.X:F1},{p.Y:F1},{p.Z:F1}) rot=({r.eulerAngles.X:F1},{r.eulerAngles.Y:F1},{r.eulerAngles.Z:F1})");
                }
                _actor.SetActorLocation(SceneCoordinates.ToUePosition(p));
                ApplyWorldRotation(r);
            }
        }

        public void GetLocalPositionAndRotation(out Vector3 p, out global::Pal3.Presentation.Quaternion r)
        {
            p = LocalPosition;
            r = LocalRotation;
        }

        public void SetLocalPositionAndRotation(Vector3 p, global::Pal3.Presentation.Quaternion r)
        {
            if (IsComponentAlive)
            {
                _component.RelativeLocation = SceneCoordinates.ToUePosition(p);
                ApplyLocalRotation(r);
            }
        }

        // Unity LookAt aims +Z (forward) at the target; UE's FRotator(direction) aims
        // +X (forward) — the same semantic under the U.Z→E.X axis mapping.
        public void LookAt(Vector3 t)
        {
            if (!IsAlive) return;
            FVector d = SceneCoordinates.ToUePosition(t) - _actor.ActorLocation;
            _actor.SetActorRotation(new FRotator(d));
        }

        public void RotateAround(Vector3 centerPoint, Vector3 axis, float angle)
        {
            if (!IsAlive) return;
            FVector pt = _actor.ActorLocation;
            FVector c = SceneCoordinates.ToUePosition(centerPoint);
            FQuat q = FQuat.CreateFromAxisAngle(FVector.Normalize(SceneCoordinates.ToUeDirection(axis)), angle * (MathF.PI / 180f));
            _actor.SetActorLocation(c + q.RotateVector(pt - c));
        }

        // Rotation mapping. The shim Quaternion stores UE FQuat components with
        // Unity euler semantics (see Host/Geometry/Quaternion.cs header): the UE
        // rotation it represents is flip(q) = (-x, -y, z, w), which is the exact
        // algebraic form of the previously verified euler path
        //   FRotator(-e.x, e.y, -e.z), e = q.eulerAngles
        // (that path was validated against the Unity build: Unity camera
        // euler=(19.48,146.76,0) → UE rot=(P-19.5,Y146.8) matched PCM ground
        // truth). The flip form is preferred: no euler round trip, roll exact.
        private void ApplyWorldRotation(global::Pal3.Presentation.Quaternion q)
        {
            if (!IsAlive || IsFrozenCamera)
            {
                return;
            }
            _actor.SetActorRotation(new FRotator(SceneCoordinates.ToUeQuaternion(q)));
        }

        private void ApplyLocalRotation(global::Pal3.Presentation.Quaternion q)
        {
            if (!IsComponentAlive)
            {
                return;
            }
            _component.RelativeRotation = new FRotator(SceneCoordinates.ToUeQuaternion(q));
        }

        public void Destroy()
        {
            if (IsAlive) _actor.DestroyActor();
        }

        bool IManagedObject.Equals(IManagedObject? o) => o != null && o.NativeObject is AActor a && a == _actor;
    }
}
