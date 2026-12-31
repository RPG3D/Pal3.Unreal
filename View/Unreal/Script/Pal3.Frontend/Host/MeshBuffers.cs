namespace Pal3.Presentation
{
    public class Mesh
    {
        public Vector3[] vertices = Array.Empty<Vector3>();
        public int[] triangles = Array.Empty<int>();
        public Vector2[] uv = Array.Empty<Vector2>();
        public Vector3[] normals = Array.Empty<Vector3>();
        public Vector4[] tangents = Array.Empty<Vector4>();
        public void RecalculateBounds() { }
        public void RecalculateNormals() { }
        public void RecalculateTangents() { }
        // Mv3 vertex animation mutates these buffers every frame; when the mesh is
        // backed by a UE ProceduralMeshSection (wired up by StaticMeshRenderer) the
        // callback re-uploads the section, otherwise animation writes are invisible.
        public System.Action? OnMeshDataChanged;

        public void SetVertices(Vector3[] v) { vertices = v; OnMeshDataChanged?.Invoke(); }
        public void SetTriangles(int[] t, int submesh = 0) { triangles = t; OnMeshDataChanged?.Invoke(); }
        public void SetNormals(Vector3[] n) { normals = n; OnMeshDataChanged?.Invoke(); }
        public void SetTangents(Vector4[] t) { tangents = t; OnMeshDataChanged?.Invoke(); }
        public void SetUVs(int channel, Vector2[] uv2) { uv = uv2; OnMeshDataChanged?.Invoke(); }
        public void Destroy() { OnMeshDataChanged = null; }
    }
}
