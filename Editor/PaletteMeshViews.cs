using System;
using System.Collections.Generic;
using System.Linq;
using net.rs64.TexTransTool.MultiLayerImage;
using Unity.Collections;
using UnityEngine;

namespace TTTPaletteRecolor.Editor
{
    internal static class PaletteMeshViews
    {
        private readonly struct Vertex
        {
            internal readonly Vector3 Position;
            internal readonly Vector2 Uv;

            internal Vertex(Vector3 position, Vector2 uv)
            {
                Position = position;
                Uv = uv;
            }
        }

        // Each top-down view pixel points back to a bottom-up GetPixels32 texel.
        // Rendering indices directly keeps the view and its UV correspondence identical.
        internal static IEnumerable<int[]> Capture(MultiLayerImageCanvas canvas, int width, int height, int size, Color32[] pixels)
        {
            var target = canvas ? canvas.TargetTexture?.SelectTexture : null;
            if (!target) yield break;
            var triangles = Collect(canvas, target, out var bounds);
            if (triangles.Count == 0) yield break;

            var wrapU = target.wrapModeU;
            var wrapV = target.wrapModeV;
            var depth = new float[checked(size * size)];
            foreach (var axis in new[] { Vector3.forward, Vector3.back, Vector3.right, Vector3.left })
            {
                var right = Vector3.Cross(axis, Vector3.up);
                float extent = Mathf.Max(bounds.size.y, Mathf.Abs(Vector3.Dot(right, bounds.size)));
                float scale = extent > 0f ? size * 0.94f / extent : 0f;
                float center = (size - 1) * 0.5f;
                var view = new int[depth.Length];
                Array.Fill(view, -1);
                Array.Fill(depth, float.PositiveInfinity);
                foreach (var (a, b, c) in triangles)
                {
                    var p = Project(a.Position);
                    var q = Project(b.Position);
                    var r = Project(c.Position);
                    var u = q - p;
                    var v = r - p;
                    float det = u.x * v.y - u.y * v.x;
                    if (Mathf.Abs(det) < 1e-6f) continue;
                    var min = Vector3.Min(p, Vector3.Min(q, r));
                    var max = Vector3.Max(p, Vector3.Max(q, r));
                    int x0 = Mathf.Max(0, Mathf.CeilToInt(min.x));
                    int y0 = Mathf.Max(0, Mathf.CeilToInt(min.y));
                    int x1 = Mathf.Min(size - 1, Mathf.FloorToInt(max.x));
                    int y1 = Mathf.Min(size - 1, Mathf.FloorToInt(max.y));
                    for (int y = y0; y <= y1; y++)
                    for (int x = x0; x <= x1; x++)
                    {
                        float s = ((x - p.x) * v.y - (y - p.y) * v.x) / det;
                        float t = ((y - p.y) * u.x - (x - p.x) * u.y) / det;
                        if (s < 0f || t < 0f || s + t > 1f) continue;
                        int index = y * size + x;
                        float z = p.z + s * u.z + t * v.z;
                        if (z >= depth[index]) continue;
                        var uv = a.Uv + s * (b.Uv - a.Uv) + t * (c.Uv - a.Uv);
                        int texel = UvCoverageMask.TexelIndex(uv.y, wrapV, height) * width +
                                    UvCoverageMask.TexelIndex(uv.x, wrapU, width);
                        if (pixels[texel].a < 13) continue;
                        view[index] = texel;
                        depth[index] = z;
                    }
                }
                yield return view;

                Vector3 Project(Vector3 position)
                {
                    var delta = position - bounds.center;
                    return new Vector3(center + Vector3.Dot(right, delta) * scale,
                        center - delta.y * scale, -Vector3.Dot(axis, delta));
                }
            }
        }

        private static List<(Vertex, Vertex, Vertex)> Collect(MultiLayerImageCanvas canvas, Texture2D target, out Bounds bounds)
        {
            var scope = UvCoverageMask.FindScope(canvas);
            var worldToScope = Matrix4x4.TRS(scope.position, scope.rotation, Vector3.one).inverse;
            var triangles = new List<(Vertex, Vertex, Vertex)>();
            bounds = default;
            foreach (var group in UvCoverageMask.EnumerateDraws(canvas, target).GroupBy(draw => draw.renderer))
            {
                var renderer = group.Key;
                Mesh baked = null;
                try
                {
                    if (renderer is SkinnedMeshRenderer skinned)
                    {
                        baked = new Mesh { hideFlags = HideFlags.HideAndDontSave };
                        skinned.BakeMesh(baked);
                    }
                    var matrix = worldToScope * renderer.transform.localToWorldMatrix;
                    using var meshes = UnityEditor.MeshUtility.AcquireReadOnlyMeshData(baked ? baked : group.First().mesh);
                    var data = meshes[0];
                    using var positions = new NativeArray<Vector3>(data.vertexCount, Allocator.Temp);
                    using var uvs = new NativeArray<Vector2>(data.vertexCount, Allocator.Temp);
                    data.GetVertices(positions);
                    data.GetUVs(0, uvs);
                    foreach (var (_, _, submesh, st) in group.Distinct())
                    {
                        var part = data.GetSubMesh(submesh);
                        if (part.topology != MeshTopology.Triangles && part.topology != MeshTopology.Quads) continue;
                        using var indices = new NativeArray<int>(part.indexCount, Allocator.Temp);
                        data.GetIndices(indices, submesh, true);
                        int corners = part.topology == MeshTopology.Quads ? 4 : 3;
                        for (int i = 0; i + corners <= indices.Length; i += corners)
                        {
                            var a = Read(indices[i]);
                            var b = Read(indices[i + 1]);
                            var c = Read(indices[i + 2]);
                            if (triangles.Count == 0) bounds = new Bounds(a.Position, Vector3.zero);
                            bounds.Encapsulate(a.Position);
                            bounds.Encapsulate(b.Position);
                            bounds.Encapsulate(c.Position);
                            triangles.Add((a, b, c));
                            if (corners == 4)
                            {
                                var d = Read(indices[i + 3]);
                                bounds.Encapsulate(d.Position);
                                triangles.Add((a, c, d));
                            }
                        }

                        Vertex Read(int index)
                        {
                            var uv = uvs[index];
                            return new Vertex(matrix.MultiplyPoint3x4(positions[index]),
                                new Vector2(uv.x * st.x + st.z, uv.y * st.y + st.w));
                        }
                    }
                }
                finally
                {
                    if (baked) UnityEngine.Object.DestroyImmediate(baked);
                }
            }
            return triangles;
        }
    }
}
