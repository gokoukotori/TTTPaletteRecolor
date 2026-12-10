using System;
using System.Collections.Generic;
using nadena.dev.ndmf.runtime;
using net.rs64.TexTransCore;
using net.rs64.TexTransCore.UVIsland;
using net.rs64.TexTransTool;
using net.rs64.TexTransTool.MultiLayerImage;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;
using NumericsVector2 = System.Numerics.Vector2;
using Object = UnityEngine.Object;

namespace TTTPaletteRecolor
{
    [Serializable]
    internal struct UvIslandId : IEquatable<UvIslandId>
    {
        [SerializeField] private int submesh;
        [SerializeField] private Vector4 textureTransform;
        [SerializeField] private long signature;

        internal UvIslandId(int submesh, Vector4 textureTransform, long signature)
        {
            this.submesh = submesh;
            this.textureTransform = textureTransform;
            this.signature = signature;
        }

        internal (int submesh, Vector4 transform) Placement => (submesh, textureTransform);

        public bool Equals(UvIslandId other) => Placement.Equals(other.Placement) && signature == other.signature;
        public override bool Equals(object obj) => obj is UvIslandId other && Equals(other);
        public override int GetHashCode() => HashCode.Combine(Placement, signature);
    }

    internal sealed class UvIsland
    {
        internal readonly UvIslandId Id;
        internal readonly (Vector2 a, Vector2 b, Vector2 c)[] Triangles;

        internal UvIsland(UvIslandId id, (Vector2 a, Vector2 b, Vector2 c)[] triangles)
        {
            Id = id;
            Triangles = triangles;
        }
    }

    internal static class UvCoverageMask
    {
        internal static Transform FindScope(MultiLayerImageCanvas canvas)
        {
            var domain = canvas.GetComponentInParent<DomainDefinition>(true);
            if (domain)
                return domain.transform;
            var avatar = RuntimeUtil.FindAvatarInParents(canvas.transform);
            return avatar ? avatar : canvas.transform.root;
        }

        internal static Texture2D Create(MultiLayerImageCanvas canvas, int width, int height, out byte[] pixels,
            IReadOnlyCollection<UvIslandId> selection = null)
        {
            pixels = CreatePixels(canvas, width, height, selection);
            if (pixels == null)
                return null;

            var mask = new Texture2D(width, height, TextureFormat.R8, false, true)
            {
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Clamp,
                hideFlags = HideFlags.HideAndDontSave,
                name = "Palette Recolor UV Coverage"
            };
            try
            {
                mask.SetPixelData(pixels, 0);
                mask.Apply(false, true);
                return mask;
            }
            catch
            {
                Object.DestroyImmediate(mask);
                throw;
            }
        }

        internal static byte[] CreatePixels(MultiLayerImageCanvas canvas, int width, int height,
            IReadOnlyCollection<UvIslandId> selection)
        {
            var target = canvas ? canvas.TargetTexture?.SelectTexture : null;
            if (!target)
                return null;

            var rasterizer = new Rasterizer(width, height, target.wrapModeU, target.wrapModeV);
            var selected = selection?.Count > 0 ? new HashSet<UvIslandId>(selection) : null;
            VisitMeshes(canvas, target, rasterizer, selected, null);
            return rasterizer.HasCoverage ? rasterizer.Pixels : null;
        }

        internal static int[] CreateIslandMap(MultiLayerImageCanvas canvas, int width, int height,
            IReadOnlyCollection<UvIslandId> selection)
        {
            var islands = FindIslands(canvas);
            if (selection?.Count > 0)
            {
                var selected = new HashSet<UvIslandId>(selection);
                islands.RemoveAll(island => !selected.Contains(island.Id));
            }
            return CreateIslandMap(islands, canvas.TargetTexture.SelectTexture, width, height);
        }

        internal static List<UvIsland> FindIslands(MultiLayerImageCanvas canvas)
        {
            var islands = new List<UvIsland>();
            var target = canvas ? canvas.TargetTexture?.SelectTexture : null;
            if (target)
                VisitMeshes(canvas, target, null, null, islands);
            var unique = new HashSet<UvIslandId>();
            islands.RemoveAll(island => !unique.Add(island.Id));
            return islands;
        }

        internal static int[] CreateIslandMap(IReadOnlyList<UvIsland> islands, Texture2D target, int width, int height)
        {
            var map = new int[checked(width * height)];
            Array.Fill(map, -1);
            if (!target)
                return map;

            var rasterizer = new Rasterizer(width, height, target.wrapModeU, target.wrapModeV, map);
            for (int i = 0; i < islands.Count; i++)
            {
                rasterizer.IslandIndex = i;
                foreach (var (a, b, c) in islands[i].Triangles)
                    rasterizer.AddTriangle(a, b, c);
            }
            return map;
        }

        private static void VisitMeshes(MultiLayerImageCanvas canvas, Texture2D target, Rasterizer rasterizer,
            HashSet<UvIslandId> selected, List<UvIsland> islands)
        {
            var scope = FindScope(canvas);
            HashSet<(int submesh, Vector4 transform)> selectedPlacements = null;
            if (selected != null)
            {
                selectedPlacements = new();
                foreach (var id in selected)
                    selectedPlacements.Add(id.Placement);
            }
            var transformsByMaterial = new Dictionary<Material, List<Vector4>>();
            var rasterized = new HashSet<(Mesh mesh, int submesh, Vector4 transform)>();
            var materials = new List<Material>();
            var textureProperties = new List<int>();
            foreach (var renderer in scope.GetComponentsInChildren<Renderer>(true))
            {
                if (!TryGetMesh(renderer, out var mesh) || !mesh.HasVertexAttribute(VertexAttribute.TexCoord0))
                    continue;
                var rendererDomain = renderer.GetComponentInParent<DomainDefinition>(true);
                if (rendererDomain && rendererDomain.transform != scope)
                    continue;
                var avatar = RuntimeUtil.FindAvatarInParents(renderer.transform);
                if (avatar && avatar != scope && avatar.IsChildOf(scope))
                    continue;

                renderer.GetSharedMaterials(materials);
                var batches = new List<(int submesh, Vector4 transform)>();
                for (int slot = 0; slot < materials.Count; slot++)
                {
                    var material = materials[slot];
                    if (!material)
                        continue;
                    if (!transformsByMaterial.TryGetValue(material, out var transforms))
                    {
                        transforms = new List<Vector4>();
                        material.GetTexturePropertyNameIDs(textureProperties);
                        foreach (int property in textureProperties)
                        {
                            if (material.GetTexture(property) != target)
                                continue;
                            var scale = material.GetTextureScale(property);
                            var offset = material.GetTextureOffset(property);
                            transforms.Add(new Vector4(scale.x, scale.y, offset.x, offset.y));
                        }
                        transformsByMaterial.Add(material, transforms);
                    }

                    // Extra materials are drawn over the final submesh.
                    int submesh = Mathf.Min(slot, mesh.subMeshCount - 1);
                    foreach (var transform in transforms)
                    {
                        var placement = (submesh, transform);
                        if ((selectedPlacements == null || selectedPlacements.Contains(placement)) &&
                            rasterized.Add((mesh, submesh, transform)))
                            batches.Add((submesh, transform));
                    }
                }

                if (batches.Count > 0)
                    VisitMesh(mesh, batches, rasterizer, selected, islands);
            }
        }

        private static bool TryGetMesh(Renderer renderer, out Mesh mesh)
        {
            mesh = null;
            if (renderer is SkinnedMeshRenderer skinned)
                mesh = skinned.sharedMesh;
            else if (renderer is MeshRenderer && renderer.TryGetComponent<MeshFilter>(out var filter))
                mesh = filter.sharedMesh;
            return mesh && mesh.subMeshCount > 0;
        }

        private static void VisitMesh(Mesh mesh, List<(int submesh, Vector4 transform)> batches, Rasterizer rasterizer,
            HashSet<UvIslandId> selected, List<UvIsland> islands)
        {
#if UNITY_EDITOR
            using var meshData = UnityEditor.MeshUtility.AcquireReadOnlyMeshData(mesh);
#else
            if (!mesh.isReadable)
                return;
            using var meshData = Mesh.AcquireReadOnlyMeshData(mesh);
#endif
            var data = meshData[0];
            using var uvs = new NativeArray<Vector2>(data.vertexCount, Allocator.Temp, NativeArrayOptions.UninitializedMemory);
            data.GetUVs(0, uvs);
            NumericsVector2[] islandUvs = null;
            if (selected != null || islands != null)
            {
                islandUvs = new NumericsVector2[uvs.Length];
                for (int i = 0; i < uvs.Length; i++)
                {
                    var uv = uvs[i];
                    islandUvs[i] = new NumericsVector2(uv.x, uv.y);
                }
            }
            foreach (var (submesh, transform) in batches)
            {
                var descriptor = data.GetSubMesh(submesh);
                if (descriptor.topology != MeshTopology.Triangles && descriptor.topology != MeshTopology.Quads)
                    continue;
                using var indices = new NativeArray<int>(descriptor.indexCount, Allocator.Temp, NativeArrayOptions.UninitializedMemory);
                data.GetIndices(indices, submesh, true);

                int corners = descriptor.topology == MeshTopology.Quads ? 4 : 3;
                if (islandUvs != null)
                {
                    VisitIslands(submesh, transform, indices, corners, uvs, islandUvs, rasterizer, selected, islands);
                    continue;
                }

                for (int j = 0; j + corners <= indices.Length; j += corners)
                {
                    var a = TransformUv(uvs[indices[j]], transform);
                    var b = TransformUv(uvs[indices[j + 1]], transform);
                    var c = TransformUv(uvs[indices[j + 2]], transform);
                    rasterizer.AddTriangle(a, b, c);
                    if (corners == 4)
                        rasterizer.AddTriangle(a, c, TransformUv(uvs[indices[j + 3]], transform));
                }
            }
        }

        private static void VisitIslands(int submesh, Vector4 transform, NativeArray<int> indices, int corners,
            NativeArray<Vector2> uvs, NumericsVector2[] islandUvs, Rasterizer rasterizer,
            HashSet<UvIslandId> selected, List<UvIsland> islands)
        {
            var triangles = new TriangleVertexIndices[indices.Length / corners * (corners - 2)];
            int index = 0;
            for (int j = 0; j + corners <= indices.Length; j += corners)
            {
                triangles[index++] = new TriangleVertexIndices(indices[j], indices[j + 1], indices[j + 2]);
                if (corners == 4)
                    triangles[index++] = new TriangleVertexIndices(indices[j], indices[j + 2], indices[j + 3]);
            }

            foreach (var island in IslandUtility.UVtoIsland(triangles, islandUvs))
            {
                // NDMF can render a copy of the mesh. Match its UV shape and placement.
                var signature = IslandSignature(island, uvs);
                var id = new UvIslandId(submesh, transform, signature);
                if (selected != null && !selected.Contains(id))
                    continue;

                var islandTriangles = islands == null ? null : new (Vector2, Vector2, Vector2)[island.Triangles.Count];
                for (int i = 0; i < island.Triangles.Count; i++)
                {
                    var triangle = island.Triangles[i];
                    var a = TransformUv(uvs[triangle.zero], transform);
                    var b = TransformUv(uvs[triangle.one], transform);
                    var c = TransformUv(uvs[triangle.two], transform);
                    if (islandTriangles != null)
                        islandTriangles[i] = (a, b, c);
                    else
                        rasterizer.AddTriangle(a, b, c);
                }
                if (islandTriangles != null)
                    islands.Add(new UvIsland(id, islandTriangles));
            }
        }

        private static long IslandSignature(Island island, NativeArray<Vector2> uvs)
        {
            ulong hash = 14695981039346656037UL;
            foreach (var triangle in island.Triangles)
            {
                hash = HashUv(hash, uvs[triangle.zero]);
                hash = HashUv(hash, uvs[triangle.one]);
                hash = HashUv(hash, uvs[triangle.two]);
            }
            return unchecked((long)hash);
        }

        private static ulong HashUv(ulong hash, Vector2 uv)
        {
            const ulong fnvPrime = 1099511628211UL;
            hash = unchecked((hash ^ (uint)BitConverter.SingleToInt32Bits(uv.x)) * fnvPrime);
            return unchecked((hash ^ (uint)BitConverter.SingleToInt32Bits(uv.y)) * fnvPrime);
        }

        private static Vector2 TransformUv(Vector2 uv, Vector4 transform) =>
            new Vector2(uv.x * transform.x + transform.z, uv.y * transform.y + transform.w);

        private sealed class Rasterizer
        {
            private readonly int width;
            private readonly int height;
            private readonly TextureWrapMode wrapU;
            private readonly TextureWrapMode wrapV;
            private readonly int[] islandMap;
            private readonly Vector2[] input = new Vector2[3];
            private readonly Vector2[] uClip = new Vector2[8];
            private readonly Vector2[] intermediate = new Vector2[8];
            private readonly Vector2[] vClip = new Vector2[8];
            private readonly Vector2[] polygon = new Vector2[8];

            internal byte[] Pixels { get; }
            internal bool HasCoverage { get; private set; }
            internal int IslandIndex { get; set; }

            internal Rasterizer(int width, int height, TextureWrapMode wrapU, TextureWrapMode wrapV, int[] islandMap = null)
            {
                this.width = width;
                this.height = height;
                this.wrapU = wrapU;
                this.wrapV = wrapV;
                this.islandMap = islandMap;
                if (islandMap == null)
                    Pixels = new byte[checked(width * height)];
            }

            internal void AddTriangle(Vector2 a, Vector2 b, Vector2 c)
            {
                if (!Finite(a) || !Finite(b) || !Finite(c))
                    return;

                input[0] = a;
                input[1] = b;
                input[2] = c;
                var min = Vector2.Min(Vector2.Min(a, b), c);
                var max = Vector2.Max(Vector2.Max(a, b), c);
                if (IsBaseTile(min.x, max.x, wrapU) && IsBaseTile(min.y, max.y, wrapV))
                {
                    Rasterize(input, input.Length, Band.Identity, Band.Identity);
                    return;
                }

                // Split at wrap seams before folding each piece back into texture space.
                var bandsU = new Bands(wrapU, min.x, max.x, width);
                var bandsV = new Bands(wrapV, min.y, max.y, height);
                for (int u = bandsU.First; u <= bandsU.Last; u++)
                {
                    var horizontal = bandsU.Get(u);
                    int count = Clip(input, input.Length, intermediate, horizontal.Min, true, true);
                    count = Clip(intermediate, count, uClip, horizontal.Max, true, false);
                    for (int v = bandsV.First; v <= bandsV.Last && count > 0; v++)
                    {
                        var vertical = bandsV.Get(v);
                        int pieceCount = Clip(uClip, count, intermediate, vertical.Min, false, true);
                        pieceCount = Clip(intermediate, pieceCount, vClip, vertical.Max, false, false);
                        if (pieceCount > 0)
                            Rasterize(vClip, pieceCount, horizontal, vertical);
                    }
                }
            }

            private static bool Finite(Vector2 uv) =>
                !float.IsNaN(uv.x) && !float.IsInfinity(uv.x) && !float.IsNaN(uv.y) && !float.IsInfinity(uv.y);

            private static bool IsBaseTile(float min, float max, TextureWrapMode wrap) =>
                min >= 0f && max <= 1f && (min < 1f || wrap != TextureWrapMode.Repeat);

            private static int Clip(Vector2[] input, int count, Vector2[] output, float boundary, bool horizontal, bool keepHigher)
            {
                if (count == 0)
                    return 0;
                int length = 0;
                var previous = input[count - 1];
                float previousAxis = horizontal ? previous.x : previous.y;
                for (int i = 0; i < count; i++)
                {
                    var point = input[i];
                    float axis = horizontal ? point.x : point.y;
                    bool inside = keepHigher ? axis >= boundary : axis <= boundary;
                    bool previousInside = keepHigher ? previousAxis >= boundary : previousAxis <= boundary;
                    if (inside != previousInside && axis != boundary && previousAxis != boundary)
                    {
                        var intersection = Vector2.LerpUnclamped(previous, point, (boundary - previousAxis) / (axis - previousAxis));
                        if (horizontal)
                            intersection.x = boundary;
                        else
                            intersection.y = boundary;
                        output[length++] = intersection;
                    }
                    if (inside)
                        output[length++] = point;
                    previous = point;
                    previousAxis = axis;
                }
                return length;
            }

            private void Rasterize(Vector2[] vertices, int count, Band horizontal, Band vertical)
            {
                float bottom = height;
                float top = 0;
                for (int i = 0; i < count; i++)
                {
                    var uv = vertices[i];
                    var point = new Vector2(horizontal.Map(uv.x) * width, vertical.Map(uv.y) * height);
                    polygon[i] = point;
                    bottom = Mathf.Min(bottom, point.y);
                    top = Mathf.Max(top, point.y);
                }

                int firstRow = FirstTexel(bottom, height);
                int lastRow = LastTexel(top, firstRow, height);
                for (int y = firstRow; y <= lastRow; y++)
                {
                    float left = width;
                    float right = 0;
                    var previous = polygon[count - 1];
                    for (int i = 0; i < count; i++)
                    {
                        var point = polygon[i];
                        if (point.y >= y && point.y <= y + 1)
                            Expand(point.x, ref left, ref right);
                        var low = previous.y <= point.y ? previous : point;
                        var high = previous.y <= point.y ? point : previous;
                        if (low.y < y && high.y > y)
                            Expand(InterpolateX(low, high, y), ref left, ref right);
                        if (low.y < y + 1 && high.y > y + 1)
                            Expand(InterpolateX(low, high, y + 1), ref left, ref right);
                        previous = point;
                    }

                    if (left > right)
                        continue;
                    int first = FirstTexel(left, width);
                    int last = LastTexel(right, first, width);
                    if (islandMap == null)
                        Array.Fill(Pixels, byte.MaxValue, y * width + first, last - first + 1);
                    else
                        Array.Fill(islandMap, IslandIndex, y * width + first, last - first + 1);
                    HasCoverage = true;
                }
            }

            private static float InterpolateX(Vector2 low, Vector2 high, float y) =>
                Mathf.LerpUnclamped(low.x, high.x, (y - low.y) / (high.y - low.y));

            private static void Expand(float value, ref float min, ref float max)
            {
                min = Mathf.Min(min, value);
                max = Mathf.Max(max, value);
            }

            private static int FirstTexel(float coordinate, int size) =>
                Mathf.Clamp(Mathf.FloorToInt(coordinate), 0, size - 1);

            // A degenerate UV triangle can still sample a line or a single texel.
            private static int LastTexel(float coordinate, int first, int size) =>
                Mathf.Clamp(Mathf.CeilToInt(coordinate) - 1, first, size - 1);
        }

        private readonly struct Bands
        {
            private readonly TextureWrapMode wrap;
            private readonly float halfTexel;
            internal readonly int First;
            internal readonly int Last;

            internal Bands(TextureWrapMode wrap, float min, float max, int size)
            {
                this.wrap = wrap;
                halfTexel = 0.5f / size;
                int lowerTile = Mathf.FloorToInt(min);
                int upperTile = Mathf.FloorToInt(max);
                if (max > min && max == upperTile)
                    upperTile--;
                switch (wrap)
                {
                    case TextureWrapMode.Clamp:
                        First = Mathf.Clamp(lowerTile, -1, 1);
                        Last = Mathf.Clamp(upperTile, -1, 1);
                        break;
                    case TextureWrapMode.MirrorOnce:
                        First = Mathf.Clamp(lowerTile, -2, 1);
                        Last = Mathf.Clamp(upperTile, -2, 1);
                        break;
                    default:
                        First = lowerTile;
                        Last = upperTile;
                        break;
                }
            }

            internal Band Get(int tile)
            {
                if (wrap == TextureWrapMode.Clamp || wrap == TextureWrapMode.MirrorOnce)
                {
                    if (tile == 0)
                        return Band.Identity;
                    if (tile == 1)
                        return new Band(1, float.PositiveInfinity, 0, 1 - halfTexel);
                    if (wrap == TextureWrapMode.Clamp)
                        return new Band(float.NegativeInfinity, 0, 0, halfTexel);
                    if (tile == -1)
                        return new Band(-1, 0, -1, 0);
                    return new Band(float.NegativeInfinity, -1, 0, 1 - halfTexel);
                }
                if (wrap == TextureWrapMode.Mirror && (tile & 1) != 0)
                    return new Band(tile, tile + 1f, -1, tile + 1f);
                return new Band(tile, tile + 1f, 1, -tile);
            }
        }

        private readonly struct Band
        {
            internal static readonly Band Identity = new Band(0, 1, 1, 0);
            internal readonly float Min;
            internal readonly float Max;
            private readonly float scale;
            private readonly float offset;

            internal Band(float min, float max, float scale, float offset)
            {
                Min = min;
                Max = max;
                this.scale = scale;
                this.offset = offset;
            }

            internal float Map(float coordinate) => Mathf.Clamp01(coordinate * scale + offset);
        }
    }
}
