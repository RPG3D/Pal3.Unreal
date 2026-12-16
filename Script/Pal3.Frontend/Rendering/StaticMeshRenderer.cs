using Engine.Core.Abstraction;
using System.Collections;

namespace Engine.Renderer
{
    using global::Pal3.Game.Data;
    using global::Pal3.Game.Rendering.Material;

    /// <summary>Uploads a procedural section or binds the native MV3 animation component.</summary>
    public partial class StaticMeshRenderer : IDisposable
    {
        public bool receiveShadows;
        public bool ReceiveShadows { get => receiveShadows; set => receiveShadows = value; }
        public bool castShadows = true;
        public bool IsVisible { get; set; } = true;

        private UnrealSharp.Engine.AActor? _actor;
        private UnrealSharp.ProceduralMeshComponent.UProceduralMeshComponent? _mesh;
        private global::Pal3.Presentation.Mesh? _animatedMesh;
        private global::Pal3.Presentation.Bounds? _localBounds;
        private Pal3Surface? _mv3Material;
        private Action? _onMeshBindingChanged;

        // Fallback for a missing material during an upload.
        private static UnrealSharp.Engine.UMaterialInterface? _defaultMaterial;

        // Diagnostics: proves the ported level data actually reached UE.
        public static int UploadCount;
        public static int RenderCalls;
        public static int ReuploadCount;
        public static long TotalVertices;
        public static long TotalTriangles;
        // World-space (UE cm) bounds of everything uploaded, for camera placement.
        public static double MinX = double.MaxValue, MinY = double.MaxValue, MinZ = double.MaxValue;
        public static double MaxX = double.MinValue, MaxY = double.MinValue, MaxZ = double.MinValue;
        private static bool _loggedFirstUpload;

        /// <summary>
        /// Resets per-session counters/bounds and the cached default material (PIE
        /// session reset). The material lives in the previous world's package and is
        /// garbage-collected with it.
        /// </summary>
        public static void ResetForNewSession()
        {
            _defaultMaterial = null;
            _loggedFirstUpload = false;
            UploadCount = 0;
            RenderCalls = 0;
            ReuploadCount = 0;
            TotalVertices = 0;
            TotalTriangles = 0;
            MinX = MinY = MinZ = double.MaxValue;
            MaxX = MaxY = MaxZ = double.MinValue;
        }

        internal StaticMeshRenderer(UnrealSharp.Engine.AActor actor) => _actor = actor;

        public global::Pal3.Presentation.Bounds GetRendererBounds()
        {
            if (_mv3Component != null) return GetMv3WorldBounds();
            if (_mesh == null || !UnrealSharp.CoreUObject.UObjectExtensions.IsValid(_mesh))
                return new global::Pal3.Presentation.Bounds(_actor == null ? Vector3.Zero :
                    Engine.Core.Implementation.SceneCoordinates.ToEnginePosition(_actor.ActorLocation), Vector3.Zero);

            UnrealSharp.Engine.SystemLibrary.GetComponentBounds(_mesh, out var origin, out var extent, out _);
            return new global::Pal3.Presentation.Bounds(Engine.Core.Implementation.SceneCoordinates.ToEnginePosition(origin),
                Engine.Core.Implementation.SceneCoordinates.ToEnginePosition(extent) * 2f);
        }
        public global::Pal3.Presentation.Bounds GetMeshBounds() =>
            _localBounds ??= _mv3Component != null ? GetMv3LocalBounds() : CalculateLocalBounds(_animatedMesh?.vertices);

        private static global::Pal3.Presentation.Bounds CalculateLocalBounds(Vector3[]? vertices)
        {
            if (vertices is not { Length: > 0 }) return default;

            var bounds = new global::Pal3.Presentation.Bounds(vertices[0], Vector3.Zero);
            for (int i = 1; i < vertices.Length; ++i) bounds.Encapsulate(vertices[i]);
            return bounds;
        }
        public string FingerprintMesh()
        {
            if (_mv3Component != null) return FingerprintMv3Pose();
            if (_mesh == null) return string.Empty;
            long hash = UnrealSharp.SharpDemo.UPal3DebugOverlay.FingerprintMeshSection(_mesh, 0, out int vertexCount);
            return vertexCount == 0 ? string.Empty : $"{vertexCount}:{hash:x8}";
        }
        public bool IsVertexAnimated => _animatedMesh != null || _mv3Component != null;
        public bool UsesGpuMv3 => _mv3Component != null;
        private Pal3Surface? _surface;

        public global::Pal3.Presentation.Mesh Render(
            Vector3[] vertices,
            int[] triangles,
            Vector3[] normals,
            (int channel, Vector2[] uvs) mainTextureUvs,
            (int channel, Vector2[] uvs) secondaryTextureUvs,
            Pal3Surface modelMaterial,
            bool isDynamic)
        {
            ++RenderCalls;
            if (_actor == null || vertices == null || vertices.Length == 0
                || triangles == null || triangles.Length < 3)
            {
                return new global::Pal3.Presentation.Mesh();
            }

            // NOTE: Render is called once per model/action switch (Mv3ModelRenderer.Init
            // → Render with fresh buffers); per-frame vertex animation flows through
            // Mesh.SetVertices → OnMeshDataChanged (wired below), not through Render.

            // Sanitise before crossing into UE: real game data has nodes whose normal /
            // UV arrays do not match the vertex count, and mismatched buffer lengths
            // crash the engine side of CreateMeshSection.
            int vertexCount = vertices.Length;
            bool hasNormals = normals != null && normals.Length == vertexCount;
            bool hasUv0 = mainTextureUvs.uvs != null && mainTextureUvs.uvs.Length == vertexCount;
            bool hasUv1 = secondaryTextureUvs.uvs != null && secondaryTextureUvs.uvs.Length == vertexCount;
            bool trianglesValid = true;
            for (int i = 0; i + 2 < triangles.Length; i += 3)
            {
                if (triangles[i] < 0 || triangles[i] >= vertexCount
                    || triangles[i + 1] < 0 || triangles[i + 1] >= vertexCount
                    || triangles[i + 2] < 0 || triangles[i + 2] >= vertexCount)
                {
                    trianglesValid = false;
                    break;
                }
            }
            if (!trianglesValid)
            {
                global::Pal3.Presentation.Debug.LogWarning($"[StaticMeshRenderer] dropped mesh with out-of-range indices ({vertexCount} verts)");
                return new global::Pal3.Presentation.Mesh();
            }

            var ueVertices = new UnrealSharp.CoreUObject.FVector[vertexCount];
            Action? meshBindingChanged = null;
            Action? uploadCvdFrame = null;
            void CopyVertices(Vector3[] source)
            {
                for (int i = 0; i < vertexCount; i++)
                {
                    ueVertices[i] = Engine.Core.Implementation.SceneCoordinates.ToUePosition(source[i]);
                }
            }

            try
            {
                _mesh ??= _actor.AddComponentByClass<UnrealSharp.ProceduralMeshComponent.UProceduralMeshComponent>(
                    false, new UnrealSharp.CoreUObject.FTransform());

                _mesh.SetMaterial(0, modelMaterial.UeMaterial ?? GetDefaultMaterial());
                _surface = modelMaterial;

                CopyVertices(vertices);

                var ueNormals = new System.Collections.Generic.List<UnrealSharp.CoreUObject.FVector>(
                    hasNormals ? vertexCount : 0);
                if (hasNormals)
                {
                    foreach (Vector3 n in normals)
                    {
                        ueNormals.Add(Engine.Core.Implementation.SceneCoordinates.ToUeDirection(n));
                    }
                }

                var uv0 = new System.Collections.Generic.List<UnrealSharp.CoreUObject.FVector2D>(
                    hasUv0 ? vertexCount : 0);
                bool flipV = modelMaterial?.FlipMainTextureV == true;
                void CopyMainTextureUvs()
                {
                    if (!hasUv0) return;
                    uv0.Clear();
                    foreach (Vector2 uv in mainTextureUvs.uvs)
                    {
                        uv0.Add(new UnrealSharp.CoreUObject.FVector2D(uv.X, TextureCoordinates.ConvertV(uv.Y, flipV)));
                    }
                }
                CopyMainTextureUvs();

                var uv1 = new System.Collections.Generic.List<UnrealSharp.CoreUObject.FVector2D>(
                    hasUv1 ? vertexCount : 0);
                if (hasUv1)
                {
                    foreach (Vector2 uv in secondaryTextureUvs.uvs)
                    {
                        uv1.Add(new UnrealSharp.CoreUObject.FVector2D(uv.X, uv.Y));
                    }
                }

                // Unity winds triangles clockwise seen from the front; UE culls those.
                // Swap the last two indices so faces survive backface culling.
                var ueTriangles = new System.Collections.Generic.List<int>(triangles.Length);
                for (int i = 0; i + 2 < triangles.Length; i += 3)
                {
                    ueTriangles.Add(triangles[i]);
                    ueTriangles.Add(triangles[i + 2]);
                    ueTriangles.Add(triangles[i + 1]);
                }

                // Static level geometry keeps collision; animated sections only upload positions after creation.
                UnrealSharp.SharpDemo.UPal3DebugOverlay.CreateProceduralSection(
                    _mesh, 0, ueVertices, ueTriangles, ueNormals, uv0, uv1, !isDynamic);
                ++UploadCount;
                if (isDynamic && modelMaterial?.IsCvd == true && hasNormals && hasUv0)
                {
                    // CVD updates all three streams in place before signalling a frame.
                    uploadCvdFrame = () =>
                    {
                        for (int i = 0; i < vertexCount; ++i)
                            ueNormals[i] = Engine.Core.Implementation.SceneCoordinates.ToUeDirection(normals![i]);
                        CopyMainTextureUvs();
                        _mesh.UpdateMeshSection(0, ueVertices, ueNormals, uv0,
                            Array.Empty<UnrealSharp.CoreUObject.FVector2D>(), Array.Empty<UnrealSharp.CoreUObject.FVector2D>(),
                            Array.Empty<UnrealSharp.CoreUObject.FVector2D>(), Array.Empty<UnrealSharp.CoreUObject.FLinearColor>(),
                            Array.Empty<UnrealSharp.ProceduralMeshComponent.FProcMeshTangent>());
                    };
                }
                if (modelMaterial is { UsesMv3TextureCoordinates: true } mv3Material)
                {
                    var meshComponent = _mesh;
                    var currentMaterial = mv3Material.UeMaterial;
                    meshBindingChanged = () =>
                    {
                        if (_mesh != meshComponent || !UnrealSharp.CoreUObject.UObjectExtensions.IsValid(meshComponent))
                            return;
                        if (hasUv0 && flipV != mv3Material.FlipMainTextureV)
                        {
                            flipV = mv3Material.FlipMainTextureV;
                            CopyMainTextureUvs();
                            UnrealSharp.SharpDemo.UPal3DebugOverlay.CreateProceduralSection(
                                meshComponent, 0, ueVertices, ueTriangles, ueNormals, uv0, uv1, !isDynamic);
                            ++RenderCalls;
                            ++UploadCount;
                        }
                        if (currentMaterial != mv3Material.UeMaterial && mv3Material.UeMaterial is { } updatedMaterial)
                        {
                            meshComponent.SetMaterial(0, updatedMaterial);
                            currentMaterial = updatedMaterial;
                        }
                    };
                }
                UnrealSharp.CoreUObject.FVector actorPos = _actor.ActorLocation;
                foreach (UnrealSharp.CoreUObject.FVector p in ueVertices)
                {
                    double wx = p.X + actorPos.X, wy = p.Y + actorPos.Y, wz = p.Z + actorPos.Z;
                    if (wx < MinX) MinX = wx; if (wx > MaxX) MaxX = wx;
                    if (wy < MinY) MinY = wy; if (wy > MaxY) MaxY = wy;
                    if (wz < MinZ) MinZ = wz; if (wz > MaxZ) MaxZ = wz;
                }
                TotalVertices += ueVertices.Length;
                TotalTriangles += ueTriangles.Count / 3;
                if (!_loggedFirstUpload && ueVertices.Length > 0)
                {
                    _loggedFirstUpload = true;
                    double minX = double.MaxValue, minY = double.MaxValue, minZ = double.MaxValue;
                    double maxX = double.MinValue, maxY = double.MinValue, maxZ = double.MinValue;
                    foreach (UnrealSharp.CoreUObject.FVector p in ueVertices)
                    {
                        if (p.X < minX) minX = p.X; if (p.X > maxX) maxX = p.X;
                        if (p.Y < minY) minY = p.Y; if (p.Y > maxY) maxY = p.Y;
                        if (p.Z < minZ) minZ = p.Z; if (p.Z > maxZ) maxZ = p.Z;
                    }
                    global::Pal3.Presentation.Debug.Log($"[StaticMeshRenderer] first mesh: verts={ueVertices.Length} tris={ueTriangles.Count / 3} "
                        + $"bounds=({minX:F0},{minY:F0},{minZ:F0})..({maxX:F0},{maxY:F0},{maxZ:F0})"
                        + $" actor={_actor.Name} at=({actorPos.X:F0},{actorPos.Y:F0},{actorPos.Z:F0})");
                    float uMin = float.MaxValue, uMax = float.MinValue, vMin = float.MaxValue, vMax = float.MinValue;
                    if (mainTextureUvs.uvs != null)
                    {
                        foreach (Vector2 uv in mainTextureUvs.uvs)
                        {
                            if (uv.X < uMin) uMin = uv.X; if (uv.X > uMax) uMax = uv.X;
                            if (uv.Y < vMin) vMin = uv.Y; if (uv.Y > vMax) vMax = uv.Y;
                        }
                        global::Pal3.Presentation.Debug.Log($"[StaticMeshRenderer] uv0 range=({uMin:F2},{vMin:F2})..({uMax:F2},{vMax:F2}) count={mainTextureUvs.uvs.Length}");
                    }
                }
            }
            catch (Exception e)
            {
                global::Pal3.Presentation.Debug.LogError("[StaticMeshRenderer] UE mesh upload failed: " + e.Message);
                return new global::Pal3.Presentation.Mesh();
            }

            global::Pal3.Presentation.Mesh result = new();
            DetachMaterial();
            if (meshBindingChanged != null)
            {
                _mv3Material = modelMaterial!;
                _onMeshBindingChanged = meshBindingChanged;
                _mv3Material.MeshBindingChanged += _onMeshBindingChanged;
            }
            _animatedMesh = isDynamic ? result : null;
            _localBounds = isDynamic ? null : CalculateLocalBounds(vertices);
            if (isDynamic)
            {
                result.vertices = vertices;
                result.OnMeshDataChanged = () =>
                {
                    if (_mesh == null || result.vertices.Length != vertexCount) return;
                    _localBounds = null;
                    CopyVertices(result.vertices);
                    if (uploadCvdFrame != null) uploadCvdFrame();
                    else UnrealSharp.SharpDemo.UPal3DebugOverlay.UpdateProceduralVertices(_mesh, 0, ueVertices);
                    ++UploadCount;
                    ++ReuploadCount;
                };
            }
            return result;
        }

        private static UnrealSharp.Engine.UMaterialInterface? GetDefaultMaterial()
        {
            if (_defaultMaterial != null) return _defaultMaterial;
            _defaultMaterial = UnrealSharp.CoreUObject.UObject.StaticLoadObject<UnrealSharp.Engine.UMaterial>(
                "/Engine/BasicShapes/BasicShapeMaterial.BasicShapeMaterial");
            _defaultMaterial ??= UnrealSharp.CoreUObject.UObject.StaticLoadObject<UnrealSharp.Engine.UMaterial>(
                "/Engine/EngineMaterials/DefaultMaterial.DefaultMaterial");
            global::Pal3.Presentation.Debug.Log(_defaultMaterial != null
                ? "[StaticMeshRenderer] default material loaded: " + _defaultMaterial.Name
                : "[StaticMeshRenderer] NO default material found");
            return _defaultMaterial;
        }

        private void DetachMaterial()
        {
            if (_mv3Material != null) _mv3Material.MeshBindingChanged -= _onMeshBindingChanged;
            _mv3Material = null;
            _onMeshBindingChanged = null;
        }

        public void Dispose()
        {
            DetachMaterial();
            _surface?.Dispose();
            _surface = null;
            if (UnrealSharp.CoreUObject.UObjectExtensions.IsValid(_mv3Component)
                && UnrealSharp.CoreUObject.UObjectExtensions.IsValid(_actor))
            {
                _mv3Component!.DestroyComponent(_actor!);
            }
            _mv3Component = null;
            _mv3Mesh = default;
            if (UnrealSharp.CoreUObject.UObjectExtensions.IsValid(_mesh)
                && UnrealSharp.CoreUObject.UObjectExtensions.IsValid(_actor))
            {
                _mesh!.DestroyComponent(_actor!);
            }
            _animatedMesh?.Destroy();
            _mesh = null;
            _animatedMesh = null;
            _localBounds = null;
        }

        public void Destroy() => Dispose();
    }

}
