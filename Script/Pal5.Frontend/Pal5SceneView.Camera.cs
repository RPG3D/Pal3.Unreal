namespace ManagedSharpDemo;

using System.Numerics;
using Pal.SceneRuntime;
using Pal5.Core.Game;

internal sealed partial class Pal5SceneView
{
    private readonly Pal5FollowCamera _follow = new();

    private void AddCameraPlant(StaticModel model, Matrix4x4 transform)
    {
        if (model.Sections.Count == 0) return;
        if (model.CameraPlant == null)
        {
            var faces = new List<Triangle3>();
            var bounds = new Bounds3(new(float.PositiveInfinity), new(float.NegativeInfinity));
            foreach (var section in model.Sections)
            {
                if (section.BeamFrame.HasValue || section.Flow.HasValue) continue;
                var p = section.Positions;
                var indices = section.Triangles;
                for (int i = 0; i < indices.Length; i += 3)
                    faces.Add(new(p[indices[i]], p[indices[i + 1]], p[indices[i + 2]]));
                foreach (var point in p) bounds = bounds.Include(point);
            }
            if (faces.Count == 0) return;
            model.CameraPlant = new(new TriangleMesh(faces), bounds);
        }
        _follow.AddPlant(model.CameraPlant, transform);
    }

    public void ResolveCamera(Vector3 player, Pal5Scene scene, float dt, ref Vector3 eye, ref Vector3 look) =>
        _follow.ResolveCamera(player, scene, dt, ref eye, ref look);

    public Pal5FollowCamera FollowCamera => _follow;

    public void ResetCameraArm() => _follow.ResetCameraArm();
    public float CameraArm => _follow.CameraArm;
    public float ClearArm => _follow.ClearArm;
}
