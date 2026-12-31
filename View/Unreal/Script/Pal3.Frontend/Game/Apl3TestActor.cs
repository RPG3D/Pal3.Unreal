// Smoke test for UE scene transforms and the PAL3 data readers.

using UnrealSharp.Attributes;
using UnrealSharp.Engine;
using Engine.Core.Abstraction;
using Engine.Core.Implementation;
using global::Pal3.Presentation;

namespace Pal3.Game
{
    /// <summary>
    /// PIE test: spawn this actor in any level, it runs MvpValidation on BeginPlay.
    /// Place in level or set as DefaultPawnClass in GameMode.
    /// </summary>
    [UClass]
    public partial class AApl3TestActor : AActor
    {
        public override void BeginPlay()
        {
            base.BeginPlay();
            Debug.Log("[Apl3Test] BeginPlay — running SmokeTest");
            GameEntity entity = new GameEntity(this);
            MvpValidation.SmokeTest(entity);
        }
    }

    public static class MvpValidation
    {
        public static void SmokeTest(GameEntity entity)
        {
            entity.Name = "MvpTest";
            UETransform t = entity.Transform;
            t.Position = new Vector3(100f, 200f, 300f);
            var pos = t.Position;
            var mag = pos.Length();

            t.Rotation = Quaternion.Euler(0f, 90f, 0f);
            var euler = t.Rotation.eulerAngles;

            // Verify GameBox→Engine coordinate conversion
            var gbPos = new global::Pal3.Core.Primitives.GameBoxVector3(100f, 50f, 200f);
            Vector3 enginePos = new Vector3(-gbPos.X / 20f, gbPos.Y / 20f, gbPos.Z / 20f);

            Debug.Log($"[MVP] Entity: {entity.Name}, Pos: {pos}, Euler: {euler}");
            Debug.Log($"[MVP] GameBox(100,50,200) → Engine({enginePos.X}, {enginePos.Y}, {enginePos.Z})");
        }
    }
}
